using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace StarMaster {
    // ===== Authenticode: only ever run an installer the owner signed (v101, SecurityStack #41) =====
    // Releases are signed with the owner's Certum open-source certificate (v96). The self-updater downloads
    // Setup.exe from GitHub and runs it silently - with StarMaster's elevation when installed - so a release
    // published by a stolen GitHub token would otherwise reach every user within the hour. A download runs only if
    // Windows accepts its signature (valid, chains to a trusted root, revocation checked when reachable) AND the
    // signer is the owner's certificate: its full identity (CN, O, L, S, C - each exactly once) pinned, issued by a
    // Certum CA. Pinned by identity, not thumbprint, so the Nov 2027 renewal keeps working while the details stay the
    // same; if they change, ship the new values in a release signed with the OLD certificate first.
    // Accepted risk: if Certum's revocation server is unreachable the file is re-checked WITHOUT revocation (else any
    // proxy would stall updates forever); that only matters if the owner's cloud-held key were stolen AND revoked
    // AND the attacker controlled the network.
    public static class Signing {
        public const string OwnerCN = "Open Source Developer Elliot Borst", OwnerO = "Open Source Developer",
            OwnerL = "Wollongong", OwnerS = "New South Wales", OwnerC = "AU";
        public const string IssuerPrefix = "Certum ";
        const int CryptENoRevocationCheck = unchecked((int)0x80092012), CryptERevocationOffline = unchecked((int)0x80092013),
            CertERevocationFailure = unchecked((int)0x800B010E);
        // WinVerifyTrust results that are a property of the FILE, not of the network: retrying won't change them
        static readonly int[] DefiniteFailures = {
            unchecked((int)0x800B0100),   // TRUST_E_NOSIGNATURE
            unchecked((int)0x80096010),   // TRUST_E_BAD_DIGEST (modified after signing)
            unchecked((int)0x800B010C),   // CERT_E_REVOKED
            unchecked((int)0x800B0111),   // TRUST_E_EXPLICIT_DISTRUST
        };
        // pure, so Tests.cs can cover the pin without a signed file
        public static bool IsOwnerCert(string cn, string o, string l, string st, string c, string issuerCN) {
            return cn == OwnerCN && o == OwnerO && l == OwnerL && st == OwnerS && c == OwnerC
                && issuerCN != null && issuerCN.StartsWith(IssuerPrefix, StringComparison.Ordinal);
        }
        // The value of an attribute that appears EXACTLY once in a one-RDN-per-line name (X500DistinguishedName
        // .Format(true)); null if it's missing or repeated, so a second "L=" can't smuggle in a different value.
        public static string UniqueRdn(string multiLineDn, string key) {
            if (multiLineDn == null) return null;
            string found = null; int count = 0;
            foreach (string line in multiLineDn.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                string t = line.Trim();
                if (t.StartsWith(key + "=", StringComparison.Ordinal)) { found = t.Substring(key.Length + 1); count++; }
            }
            return count == 1 ? found : null;
        }
        // ===== Which version is it? (v169, StarMaster #76) =====
        // The signer check alone would let anyone who can publish a GitHub release serve an OLDER owner-signed installer
        // as "the update" (a downgrade to a build with a since-fixed bug). Since v169 installer.iss writes the product name
        // and the release number into the setup's version info, which the Authenticode signature covers; after the
        // signature check the updater requires that name, the release tag's number, and a number newer than the running
        // copy (and at least MinInstallerVersion, the first release that carries it). Installers from v168 and older
        // carry no version info, so none of them can ever be installed by the updater again.
        public const string InstallerProduct = "StarMaster";
        public const int MinInstallerVersion = 169;
        // pure, so Tests.cs can cover it without a signed file. productVersion is the setup's fixed product version
        // ("169.0.0.0"); tag and running are WholeVersion.Parse results.
        public static bool InstallerMatchesRelease(string productName, string productVersion, int[] tag, int[] running, out string reason) {
            reason = "";
            if (productName != InstallerProduct) { reason = "its version info doesn't name StarMaster (an installer from before v169?)"; return false; }
            int[] v = WholeVersion.Parse(productVersion);
            if (v.Length == 0 || WholeVersion.Compare(v, new int[0]) == 0) { reason = "it carries no version number"; return false; }
            string vs = v[0].ToString();
            if (tag == null || tag.Length == 0 || WholeVersion.Compare(v, tag) != 0) { reason = "it is version " + vs + ", not the release's"; return false; }
            if (WholeVersion.Compare(v, new[] { MinInstallerVersion }) < 0) { reason = "it is version " + vs + ", older than v" + MinInstallerVersion; return false; }
            if (running == null || WholeVersion.Compare(v, running) <= 0) { reason = "it is version " + vs + ", not newer than this copy"; return false; }
            return true;
        }
        // The installer's own version info (read only after VerifyOwnerSigned passed, so it is the signed bytes').
        // definite is false only when the version info couldn't be read (a locked or vanished file): retry next check.
        public static bool VerifyInstallerVersion(string path, int[] tag, int[] running, out string reason, out bool definite) {
            definite = true;
            try {
                // Windows answers "no version info" for a file it can't open, so open it first: that throws, and the handle
                // keeps everyone else from changing or locking the file until we have read it
                FileVersionInfo fv;
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) fv = FileVersionInfo.GetVersionInfo(path);
                string pv = fv.ProductMajorPart + "." + fv.ProductMinorPart + "." + fv.ProductBuildPart + "." + fv.ProductPrivatePart;
                // Inno Setup pads its version strings with spaces to a fixed width ("StarMaster" + 50 spaces)
                string name = fv.ProductName == null ? null : fv.ProductName.TrimEnd(' ', '\0');
                return InstallerMatchesRelease(name, pv, tag, running, out reason);
            } catch (Exception ex) { reason = "couldn't read its version (" + ex.Message + ")"; definite = false; return false; }
        }

        // definite = the file itself is bad (wrong signer, tampered, unsigned, revoked): don't retry this release.
        // Otherwise (network, chain building, a vanished file) it's worth retrying at the next check.
        // May block on the network (revocation lookups): never call it on the UI thread.
        public static bool VerifyOwnerSigned(string path, out string reason, out bool definite) {
            reason = ""; definite = false;
            if (!File.Exists(path)) { reason = "the file is missing"; return false; }
            int rc = VerifyTrust(path, true);
            if (rc == CryptERevocationOffline || rc == CryptENoRevocationCheck || rc == CertERevocationFailure) {
                rc = VerifyTrust(path, false);   // see "Accepted risk" above
                if (rc == 0) reason = "revocation check skipped (server unreachable)";
            }
            if (rc != 0) {
                reason = "Windows rejected its signature (0x" + rc.ToString("X8") + ")";
                definite = Array.IndexOf(DefiniteFailures, rc) >= 0;
                return false;
            }
            try {
                X509Certificate2 c = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
                string dn = c.SubjectName.Format(true);
                if (IsOwnerCert(UniqueRdn(dn, "CN"), UniqueRdn(dn, "O"), UniqueRdn(dn, "L"), UniqueRdn(dn, "S"), UniqueRdn(dn, "C"),
                                c.GetNameInfo(X509NameType.SimpleName, true))) return true;
                reason = "it is signed by \"" + c.GetNameInfo(X509NameType.SimpleName, false) + "\", not StarMaster's publisher";
                definite = true; return false;
            } catch (Exception ex) { reason = "couldn't read its signer (" + ex.Message + ")"; return false; }
        }

        static readonly Guid WintrustActionGenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        const uint WTD_UI_NONE = 2, WTD_REVOKE_NONE = 0, WTD_REVOKE_WHOLECHAIN = 1, WTD_CHOICE_FILE = 1, WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x80;
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class WinTrustFileInfo {
            public uint cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo));
            public string pcwszFilePath;
            public IntPtr hFile = IntPtr.Zero, pgKnownSubject = IntPtr.Zero;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class WinTrustData {
            public uint cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustData));
            public IntPtr pPolicyCallbackData = IntPtr.Zero, pSIPClientData = IntPtr.Zero;
            public uint dwUIChoice = WTD_UI_NONE, fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN, dwUnionChoice = WTD_CHOICE_FILE;
            public IntPtr pFile;
            public uint dwStateAction = 0;
            public IntPtr hWVTStateData = IntPtr.Zero;
            public string pwszURLReference = null;
            public uint dwProvFlags = WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT, dwUIContext = 0;
            public IntPtr pSignatureSettings = IntPtr.Zero;
        }
        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, WinTrustData pWVTData);
        static int VerifyTrust(string path, bool revocation) {
            WinTrustFileInfo fi = new WinTrustFileInfo(); fi.pcwszFilePath = path;
            IntPtr pFi = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
            bool marshalled = false;
            try {
                Marshal.StructureToPtr(fi, pFi, false); marshalled = true;
                WinTrustData d = new WinTrustData(); d.pFile = pFi;
                if (!revocation) { d.fdwRevocationChecks = WTD_REVOKE_NONE; d.dwProvFlags = 0; }
                return WinVerifyTrust(IntPtr.Zero, WintrustActionGenericVerifyV2, d);
            } catch (Exception) { return -1; }
            finally { if (marshalled) Marshal.DestroyStructure(pFi, typeof(WinTrustFileInfo)); Marshal.FreeHGlobal(pFi); }
        }
    }

    // ===== Admin rights without a UAC prompt on every start (v93) =====
    // CPU temperature (LibreHardwareMonitor -> the PawnIO driver) and FPS (PresentMon's ETW capture) both need
    // an elevated process. A one-time setup (one UAC prompt) installs PawnIO and registers a scheduled task that
    // runs StarMaster "with highest privileges". The task has NO trigger - it is only ever started on demand:
    // a normal launch of the installed exe (Start menu, the HKCU Run key, the updater's relaunch) runs the task
    // and exits, and the task starts the real, elevated instance. Windows lets the task's owner run it without
    // a prompt; creating it is the part that needs admin.
    //
    // UI-free on purpose (like WholeVersion.cs) so Tests.cs can cover the task XML.
    public static class Elevate {
        public const string TaskName = "StarMaster (admin)";
        public const string ViaTaskArg = "--via-task";
        public const string SetupArg = "--elevated-setup";
        // pinned, hash-checked PawnIO installer (official signed release; downloaded on demand, not redistributed)
        public const string PawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
        public const string PawnIoSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
        // helper exit codes (bit flags)
        public const int OkPawnIo = 1, OkTask = 2, ErrPawnIo = 4, ErrTask = 8, ErrOtherUser = 16;

        // Seams for TestsSecurity.cs only, so no test starts a process, touches %LOCALAPPDATA%\StarMaster or depends on what
        // this PC has installed. Internal: nothing outside this program's own code can set them.
        internal static Func<ProcessStartInfo, Process> StartProcess = Process.Start;
        internal static Func<bool> PawnIoCheck = PawnIoRegistered;
        internal static string AdminRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "StarMaster");
        internal static SecurityIdentifier AdminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        internal static int SchtasksMs = 15000;
        internal static string AppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarMaster");

        // a process's elevation never changes, so ask Windows once (the UI asks every second)
        static int isAdmin = -1;
        public static bool IsAdmin() {
            if (isAdmin < 0) { try { isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator) ? 1 : 0; } catch { isAdmin = 0; } }
            return isAdmin == 1;
        }

        // PawnIO registers an uninstall key (LibreHardwareMonitor checks the same one) and a kernel service.
        public static bool PawnIoInstalled() { return PawnIoCheck(); }
        static bool PawnIoRegistered() {
            try {
                object v = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO", "DisplayVersion", null);
                if (v != null) return true;
            } catch { }
            try { return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\PawnIO", "ImagePath", null) != null; } catch { return false; }
        }

        // Its exit code, or -1 if it couldn't run or took longer than SchtasksMs: every normal launch waits for this. Its output
        // goes to a window nobody sees: nothing here reads it, and reading it would wait for as long as schtasks does.
        static int Schtasks(string args) {
            try {
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args);
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                using (Process p = StartProcess(psi)) {
                    if (p.WaitForExit(SchtasksMs)) return p.ExitCode;
                    try { p.Kill(); p.WaitForExit(1000); } catch { }
                    return -1;
                }
            } catch { return -1; }
        }
        public static bool RunTask() { return Schtasks("/run /tn \"" + TaskName + "\"") == 0; }

        // The task definition. No <Triggers> (on demand only). Priority 4 = normal: the scheduler's default (7)
        // is BELOW normal and the 1 s monitor tick would be starved under game load. ExecutionTimeLimit PT0S =
        // never kill it (the default kills a task after 72 hours, and StarMaster lives in the tray for days).
        // Parallel instances: the running elevated copy IS a task instance, so IgnoreNew would swallow the
        // "bring the window forward" relaunch.
        public static string TaskXml(string userSid, string exePath) {
            string dir = Path.GetDirectoryName(exePath);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Author>StarMaster</Author><Description>Starts StarMaster with admin rights (CPU temperature and FPS sensors) without a UAC prompt. Created by StarMaster's one-time sensor setup.</Description></RegistrationInfo>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(userSid) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority><IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape("\"" + exePath + "\"") + "</Command><Arguments>" + ViaTaskArg + "</Arguments><WorkingDirectory>" + SecurityElement.Escape(dir) + "</WorkingDirectory></Exec></Actions>\r\n" +
                "</Task>\r\n";
        }

        // A new folder with an unpredictable name that only administrators and SYSTEM can open or change, with that access from
        // the moment it exists. What the elevated setup reads or runs goes through one of these. Throws if it can't be made
        // exactly like that (e.g. not elevated): the caller must then stop.
        internal static string NewAdminFolder() {
            if (!Path.IsPathRooted(AdminRoot)) throw new IOException("no Program Files folder");
            Directory.CreateDirectory(AdminRoot);
            string d = Path.Combine(AdminRoot, "setup-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(d) || File.Exists(d)) throw new IOException("the folder already exists");
            const InheritanceFlags All = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            DirectorySecurity s = new DirectorySecurity();
            s.SetAccessRuleProtection(true, false);   // nothing taken over from the parent
            s.SetOwner(AdminSid);
            s.AddAccessRule(new FileSystemAccessRule(AdminSid, FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
            s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
            // S-1-3-4 = OWNER RIGHTS: owning a file in here gives no right to change its access
            s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-3-4"), FileSystemRights.ReadPermissions, All, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(d, s);
            return d;
        }
        internal static void DropFolder(string d) { try { if (d != null) Directory.Delete(d, true); } catch { } }

        // must run elevated
        public static bool CreateTask(string userSid, string exePath) {
            string dir = null;
            try {
                dir = NewAdminFolder(); string xml = Path.Combine(dir, "task.xml");
                File.WriteAllText(xml, TaskXml(userSid, exePath), Encoding.Unicode);   // schtasks wants UTF-16
                return Schtasks("/create /tn \"" + TaskName + "\" /xml \"" + xml + "\" /f") == 0;
            } catch { return false; } finally { DropFolder(dir); }
        }

        // ---- the PawnIO installer: downloaded on demand (non-elevated, before the UAC step), hash-checked ----
        public static string PawnIoSetupPath() { return Path.Combine(Path.GetTempPath(), "StarMaster-PawnIO_setup.exe"); }
        public static string LastError = "";
        public static string DownloadPawnIo() {
            string p = PawnIoSetupPath();
            try {
                if (File.Exists(p) && HashOk(p)) return p;
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (WebClient wc = new WebClient()) { wc.Headers.Add("User-Agent", "StarMaster"); wc.DownloadFile(PawnIoUrl, p); }
                if (HashOk(p)) return p;
                LastError = "the PawnIO download didn't match its checksum"; try { File.Delete(p); } catch { }
            } catch (Exception ex) { LastError = "couldn't download PawnIO (" + ex.Message + ")"; }
            return null;
        }
        public static bool HashOk(string path) { return Sha256Matches(path, PawnIoSha256); }
        // True only if the file exists and its SHA-256 equals the pinned hex value (case-insensitive). Shared by every
        // download StarMaster runs with its own (elevated) rights: PawnIO and PresentMon.
        public static bool Sha256Matches(string path, string expectedHex) {
            if (string.IsNullOrEmpty(expectedHex)) return false;
            try {
                using (SHA256 h = SHA256.Create()) using (FileStream fs = File.OpenRead(path)) {
                    string s = BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "");
                    return string.Equals(s, expectedHex, StringComparison.OrdinalIgnoreCase);
                }
            } catch { return false; }
        }

        // Runs a downloaded installer with our (elevated) rights, only if it is the pinned one: it is copied into an admin-only
        // folder first, and that copy is what is checked and run. False = it was not run.
        internal static bool RunVerified(string file, string sha256, string args) {
            string dir = null;
            try {
                dir = NewAdminFolder();
                string copy = Path.Combine(dir, "setup.exe");
                using (FileStream from = File.OpenRead(file)) using (FileStream to = new FileStream(copy, FileMode.CreateNew)) from.CopyTo(to);   // the content only, no attributes
                if (!Sha256Matches(copy, sha256)) return false;
                ProcessStartInfo psi = new ProcessStartInfo(copy, args);
                psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.WorkingDirectory = dir;
                using (Process p = StartProcess(psi)) p.WaitForExit(120000);
                return true;
            } catch { return false; } finally { DropFolder(dir); }
        }

        // ---- the elevated half of the one-time setup ----
        // Non-elevated side: StarMaster.exe --elevated-setup <user SID> [<PawnIO setup path>] via runas (one UAC).
        // Also callable in-process when we're already elevated.
        public static int RunSetup(string userSid, string pawnSetup, string exePath) {
            int r = 0;
            string me = "";
            try { me = WindowsIdentity.GetCurrent().User.Value; } catch { }
            // a standard user typing an admin's password would elevate as THAT admin: the task would belong to
            // the wrong account and "highest privileges" for the real user is still a limited token - refuse
            if (!string.IsNullOrEmpty(userSid) && !string.Equals(me, userSid, StringComparison.OrdinalIgnoreCase)) return ErrOtherUser;
            if (!PawnIoInstalled()) {
                if (!string.IsNullOrEmpty(pawnSetup)) RunVerified(pawnSetup, PawnIoSha256, "-install -silent");
                r |= PawnIoInstalled() ? OkPawnIo : ErrPawnIo;
            } else r |= OkPawnIo;
            r |= CreateTask(string.IsNullOrEmpty(userSid) ? me : userSid, exePath) ? OkTask : ErrTask;
            return r;
        }

        // Launch the elevated helper (one UAC prompt). Returns its exit code, or -1 if the prompt was declined.
        public static int RunSetupElevated(string exePath, string pawnSetup) {
            try {
                string sid = WindowsIdentity.GetCurrent().User.Value;
                ProcessStartInfo psi = new ProcessStartInfo(exePath, SetupArg + " " + sid + (pawnSetup != null ? " \"" + pawnSetup + "\"" : ""));
                psi.UseShellExecute = true; psi.Verb = "runas"; psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = StartProcess(psi)) { p.WaitForExit(); return p.ExitCode; }
            } catch { return -1; }
        }

        // ---- the hop: arguments for the elevated instance ride along in a small file (schtasks /run takes none) ----
        static string HopFile(string exeDir) { return Path.Combine(exeDir, "hop.txt"); }
        public static void WriteHop(string exeDir, string args) { try { File.WriteAllText(HopFile(exeDir), DateTime.UtcNow.Ticks + "\n" + args); } catch { } }
        // read + delete; only trusted while fresh (a stale file from a hop whose task never started is ignored)
        public static string ReadHop(string exeDir) {
            string f = HopFile(exeDir);
            try {
                if (!File.Exists(f)) return "";
                string[] t = File.ReadAllText(f).Split(new char[] { '\n' }, 2);
                File.Delete(f);
                long ticks; if (t.Length < 2 || !long.TryParse(t[0].Trim(), out ticks)) return "";
                return ParseHopAge(ticks, DateTime.UtcNow.Ticks) ? t[1].Trim() : "";
            } catch { return ""; }
        }
        public static bool ParseHopAge(long written, long now) { long age = now - written; return age >= 0 && age < TimeSpan.FromSeconds(60).Ticks; }

        // Open a URL / document. An elevated app must not start the browser elevated, so hand it to Explorer
        // (the shell runs at the user's normal integrity) instead of ShellExecute-ing it ourselves.
        // A page in its own window (Edge or Chrome without tabs), else a normal browser tab. It gets a browser profile of its own:
        // in the player's, Chrome puts their account picture on the taskbar icon. When we are elevated the browser
        // must not be: explorer opens a shortcut as the user, but takes no arguments itself, hence the .lnk.
        public static string AppArgs(string url, string dir) { return "--user-data-dir=\"" + Path.Combine(dir, "browser") + "\" --no-first-run --no-default-browser-check --start-maximized --app=" + url; }
        public static void OpenApp(string url) {
            try {
                string args = AppArgs(url, AppData);
                string exe = null;
                foreach (string v in new string[] { "ProgramFiles(x86)", "ProgramFiles", "LocalAppData" })
                    foreach (string p in new string[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" }) {
                        string root = Environment.GetEnvironmentVariable(v), f = string.IsNullOrEmpty(root) ? null : Path.Combine(root, p);
                        if (exe == null && f != null && File.Exists(f)) exe = f;
                    }
                if (exe == null) { OpenUrl(url); return; }
                RunAsUser(exe, args, "StarMaster bindings.lnk");
            } catch { OpenUrl(url); }
        }
        // Starts a program with arguments, never as admin (see above for the shortcut)
        public static void RunAsUser(string exe, string args, string shortcut) {
            if (!IsAdmin()) { StartProcess(new ProcessStartInfo(exe, args)); return; }
            string lnk = Path.Combine(AppData, shortcut);
            Directory.CreateDirectory(AppData); WriteShortcut(lnk, exe, args); OpenUrl(lnk);
        }
        public static void WriteShortcut(string lnk, string exe, string args) {
            const System.Reflection.BindingFlags Call = System.Reflection.BindingFlags.InvokeMethod, Set = System.Reflection.BindingFlags.SetProperty;
            Type t = Type.GetTypeFromProgID("WScript.Shell"); object sh = Activator.CreateInstance(t), l = t.InvokeMember("CreateShortcut", Call, null, sh, new object[] { lnk });
            l.GetType().InvokeMember("TargetPath", Set, null, l, new object[] { exe }); l.GetType().InvokeMember("Arguments", Set, null, l, new object[] { args }); l.GetType().InvokeMember("Save", Call, null, l, null);
        }
        public static void OpenUrl(string url) {
            try {
                if (IsAdmin()) StartProcess(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + url + "\""));
                else StartProcess(new ProcessStartInfo(url));
            } catch { }
        }
    }
}
