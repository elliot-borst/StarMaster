using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace StarMaster {
    // ===== Authenticode: only ever run an installer the owner signed (v101, SecurityStack #41) =====
    // Releases are signed with the owner's Certum open-source certificate (v96). The self-updater downloads
    // Setup.exe from GitHub and runs it silently, and the setup installs the sensor service from the same files, so a release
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

        // VerifyOwnerSigned also believes root certificates the player's own account trusts, and any program of theirs can add one. For
        // what will run as Windows itself, the certificate must lead to a root this PC trusts: only administrators change those.
        // Dates and revocation are VerifyOwnerSigned's work (a timestamped signature outlives its certificate).
        public static bool MachineTrusts(string path) {
            try {
                X509Certificate2 signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)); X509Certificate2Collection inFile = new X509Certificate2Collection(); inFile.Import(path);
                X509Chain c = new X509Chain(true); c.ChainPolicy.ExtraStore.AddRange(inFile); c.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; c.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
                return c.Build(signer);
            } catch { return false; }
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
        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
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

    // ===== Admin rights: only for a moment, and never for the app itself (v229) =====
    // StarMaster runs with the player's normal rights. What needs more is a small Windows service (ServiceInfo.cs), which one
    // elevated run of StarMaster.exe sets up (ServiceSetup.cs, one Windows prompt).
    // Until v228 the whole app ran elevated through a scheduled task, "StarMaster (admin)". That task starts an exe in the
    // player's own folder, which any of their programs can replace, so it must go. The first v229 start on such a PC uses it one
    // last time to do the setup without a prompt (which also deletes the task), then starts StarMaster again with normal rights.
    //
    // UI-free on purpose (like WholeVersion.cs): it is also part of the service and of the tests.
    public static class Elevate {
        public const string TaskName = "StarMaster (admin)";
        public const string ViaTaskArg = "--via-task";
        public const string SetupArg = "--elevated-setup";   // + the SID of the user who asked
        // pinned, hash-checked PawnIO installer (official signed release; downloaded on demand, not redistributed)
        public const string PawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
        public const string PawnIoSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
        public const string PageFileArg = "--elevated-pagefile";
        public const string MovedArg = "--moved";   // this copy was started again with normal rights: don't try that once more

        // Seams for TestsSecurity.cs only, so no test starts a process, touches %LOCALAPPDATA%\StarMaster or depends on what
        // this PC has installed. Internal: nothing outside this program's own code can set them.
        internal static Func<ProcessStartInfo, Process> StartProcess = Process.Start;
        internal static Func<bool> PawnIoCheck = PawnIoRegistered;
        internal static string AdminRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "StarMaster");
        internal static SecurityIdentifier AdminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        internal static int SchtasksMs = 15000;
        internal static Func<bool> TaskCheck = TaskRegistered;
        internal static Action<string, string> Fetch = Download;   // address, file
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

        // Runs a program that came with Windows, by its full path and without anything of the user's: not their environment (which
        // could load their DLL into a .NET program, or their module into PowerShell), PATH or current folder. Its exit code, or -1
        // if it couldn't run or took longer than ms. Nothing reads its output, so that can't stall it.
        internal static int SysRun(string exe, string args, int ms, string temp) {
            try {
                using (Process p = StartProcess(Clean(Path.Combine(Environment.SystemDirectory, exe), args, temp))) {
                    if (p.WaitForExit(ms)) return p.ExitCode;
                    try { p.Kill(); p.WaitForExit(1000); } catch { }
                    return -1;
                }
            } catch { return -1; }
        }
        internal static ProcessStartInfo Clean(string file, string args, string temp) {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.WorkingDirectory = temp ?? Environment.SystemDirectory;
            string sys = Environment.SystemDirectory, win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            System.Collections.Specialized.StringDictionary e = psi.EnvironmentVariables;
            e.Clear();
            e["SystemRoot"] = win; e["windir"] = win; e["SystemDrive"] = Path.GetPathRoot(win).TrimEnd('\\'); e["OS"] = "Windows_NT";
            e["ComSpec"] = Path.Combine(sys, "cmd.exe"); e["PATHEXT"] = ".COM;.EXE;.BAT;.CMD";
            e["PATH"] = sys + ";" + win + ";" + Path.Combine(sys, "Wbem");
            e["PSModulePath"] = Path.Combine(sys, @"WindowsPowerShell\v1.0\Modules");
            e["TEMP"] = e["TMP"] = temp ?? Path.Combine(win, "Temp");
            e["ProgramFiles"] = e["ProgramW6432"] = pf; e["ProgramFiles(x86)"] = pf86;
            e["CommonProgramFiles"] = e["CommonProgramW6432"] = Path.Combine(pf, "Common Files");
            e["ProgramData"] = data; e["ALLUSERSPROFILE"] = data;
            e["PROCESSOR_ARCHITECTURE"] = "AMD64"; e["NUMBER_OF_PROCESSORS"] = Environment.ProcessorCount.ToString();
            return psi;
        }

        // ---- the scheduled task of v93-v228 ----
        public static bool TaskExists() { return TaskCheck(); }
        static bool TaskRegistered() {
            try {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\" + TaskName)) return k != null;
            } catch { return true; }   // it is there, but we may not look inside
        }
        public static bool RunTask() { return SysRun("schtasks.exe", "/run /tn \"" + TaskName + "\"", SchtasksMs, null) == 0; }
        // must run elevated; true when the task is gone
        public static bool DeleteTask() {
            if (!TaskExists()) return true;
            SysRun("schtasks.exe", "/delete /tn \"" + TaskName + "\" /f", SchtasksMs, null);
            return !TaskExists();
        }

        // ---- the start of the app: which rights is it running with, and is there still something to move? ----
        internal enum Start {
            Run,       // show the app
            AskTask,   // let the old task start us elevated for the move, and quit
            Move,      // do the setup (which deletes the old task), then start again with normal rights
            Drop       // elevated for no reason ("Run as administrator", an elevated installer): start again with normal rights
        }
        // canDrop: Windows gave this user two sets of rights and we have the higher one. False when there is only one (UAC off,
        // the built-in Administrator): starting again would change nothing.
        internal static Start Decide(bool elevated, bool canDrop, bool installed, bool task, bool viaTask, bool moved) {
            if (!installed || moved) return Start.Run;
            if (!elevated) return task && !viaTask ? Start.AskTask : Start.Run;   // viaTask but not elevated: the user is no administrator any more
            if (task) return Start.Move;
            return canDrop ? Start.Drop : Start.Run;
        }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int what, out int value, int size, out int needed);
        internal static Func<bool> CanDropNow = CanDrop;   // seam
        public static bool CanDrop() {
            try {
                int type, n; using (WindowsIdentity me = WindowsIdentity.GetCurrent())
                    return GetTokenInformation(me.Token, 18, out type, 4, out n) && type == 2;   // TokenElevationType = TokenElevationTypeFull
            } catch { return false; }
        }

        // Starts a program with the player's normal rights from an elevated one: Explorer, which has those rights, is asked to
        // start it. At logon Explorer may not be there yet, so this keeps trying. up() says whether the program is running.
        // Nothing goes through a file: an elevated program shouldn't write to the player's folders.
        internal static Func<string, string, bool> ShellStart = Desktop.Start;
        internal static int ShellTryMs = 20000, ShellWaitMs = 120000, UpWaitMs = 60000, PollMs = 500;
        internal static bool StartNormal(string exe, string args, Func<bool> up) {
            for (Stopwatch w = Stopwatch.StartNew(); w.ElapsedMilliseconds < ShellWaitMs; System.Threading.Thread.Sleep(PollMs)) {
                bool ok = false;
                System.Threading.Thread t = new System.Threading.Thread(delegate () { try { ok = ShellStart(exe, args); } catch { } });   // its own thread: a hung Explorer would hold us forever
                t.SetApartmentState(System.Threading.ApartmentState.STA); t.IsBackground = true; t.Start();
                if (!t.Join(ShellTryMs) || !ok) continue;
                return WaitFor(up, UpWaitMs);
            }
            return false;
        }
        internal static bool WaitFor(Func<bool> what, int ms) {
            for (Stopwatch w = Stopwatch.StartNew(); ; System.Threading.Thread.Sleep(PollMs)) {
                if (what()) return true;
                if (w.ElapsedMilliseconds >= ms) return false;
            }
        }

        // Runs this program again as administrator (one Windows prompt) and waits. Its exit code, or -1 if the prompt was declined.
        // Accepted: the exe the player says Yes to is in their own folder, like any per-user program that asks for admin rights.
        // So a program of theirs could change what runs then (the exe, a StarMaster.exe.config beside it, a .NET setting in their
        // environment). That is one run they agree to; nothing elevated stays behind that starts from there.
        public static int RunElevated(string exePath, string args) {
            try {
                ProcessStartInfo psi = new ProcessStartInfo(exePath, args);
                psi.UseShellExecute = true; psi.Verb = "runas"; psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = StartProcess(psi)) { p.WaitForExit(); return p.ExitCode; }
            } catch { return -1; }
        }
        public static string SetupArgs() { return SetupArg + " " + WindowsIdentity.GetCurrent().User.Value; }

        // Who can do what in a folder of ours: administrators and SYSTEM everything, everyone else nothing, or read and run.
        internal static DirectorySecurity AdminAcl(bool usersRead) {
            const InheritanceFlags All = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            DirectorySecurity s = new DirectorySecurity();
            s.SetAccessRuleProtection(true, false);   // nothing taken over from the parent
            s.SetOwner(AdminSid);
            s.AddAccessRule(new FileSystemAccessRule(AdminSid, FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
            s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
            // S-1-3-4 = OWNER RIGHTS: owning a file in here gives no right to change its access
            s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-3-4"), FileSystemRights.ReadPermissions, All, PropagationFlags.None, AccessControlType.Allow));
            if (usersRead) s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, All, PropagationFlags.None, AccessControlType.Allow));
            return s;
        }
        // "" when only administrators and Windows itself can change this folder, else what is wrong with it
        internal static string FolderTrouble(string path) {
            try {
                FileAttributes a = File.GetAttributes(path);
                if ((a & FileAttributes.Directory) == 0) return "it is a file";
                if ((a & FileAttributes.ReparsePoint) != 0) return "it is a link";
                DirectorySecurity s = Directory.GetAccessControl(path);
                if (!Trusted(s.GetOwner(typeof(SecurityIdentifier)))) return "it is owned by " + s.GetOwner(typeof(SecurityIdentifier));
                foreach (FileSystemAccessRule r in s.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
                    if (r.AccessControlType != AccessControlType.Allow || Trusted(r.IdentityReference)) continue;
                    if (r.IdentityReference.Value == "S-1-3-4" && (r.FileSystemRights & (FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) == 0) continue;
                    if (r.IdentityReference.Value == "S-1-3-0" && (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;   // CREATOR OWNER, as in every folder of Program Files: whoever may create something here
                    // read, run and synchronize; or the same as generic rights
                    if (((uint)r.FileSystemRights & ~(0x1200A9u | 0x80000000u | 0x20000000u)) != 0) return r.IdentityReference + " can change it";
                }
                return "";
            } catch (Exception ex) { return ex.Message; }
        }
        static bool Trusted(IdentityReference who) {
            return who.Equals(AdminSid) || who.Value == "S-1-5-18" || who.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";   // SYSTEM, TrustedInstaller
        }
        internal static bool There(string path) { return Directory.Exists(path) || File.Exists(path); }
        // Out of the way, without looking inside: what someone else could put in there is not worth following or deleting as admin.
        internal static void SetAside(string path) {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { if (Directory.Exists(path)) Directory.Delete(path, false); else File.Delete(path); }
            else Directory.Move(path, path + ".old-" + Guid.NewGuid().ToString("N"));
        }
        // %ProgramFiles%\StarMaster itself. Throws if only administrators being able to change it can't be made true.
        internal static void AdminRootReady() {
            if (!Path.IsPathRooted(AdminRoot)) throw new IOException("no Program Files folder");
            if (There(AdminRoot) && FolderTrouble(AdminRoot) != "") SetAside(AdminRoot);
            if (!There(AdminRoot)) Directory.CreateDirectory(AdminRoot, AdminAcl(true));
            string bad = FolderTrouble(AdminRoot); if (bad != "") throw new IOException(AdminRoot + ": " + bad);
        }
        // A new folder with an unpredictable name that only administrators and SYSTEM can open or change, with that access from
        // the moment it exists. What the elevated setup reads or runs goes through one of these. Throws if it can't be made
        // exactly like that (e.g. not elevated): the caller must then stop.
        internal static string NewAdminFolder() {
            AdminRootReady();
            string d = Path.Combine(AdminRoot, "setup-" + Guid.NewGuid().ToString("N"));
            if (There(d)) throw new IOException("the folder already exists");
            Directory.CreateDirectory(d, AdminAcl(false));
            return d;
        }
        internal static void DropFolder(string d) { try { if (d != null) Directory.Delete(d, true); } catch { } }

        class Web : WebClient {
            protected override WebRequest GetWebRequest(Uri u) { WebRequest r = base.GetWebRequest(u); r.Timeout = 30000; HttpWebRequest h = r as HttpWebRequest; if (h != null) h.ReadWriteTimeout = 30000; return r; }
        }
        static void Download(string url, string file) {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (WebClient wc = new Web()) { wc.Headers.Add("User-Agent", "StarMaster"); wc.DownloadFile(url, file); }
        }
        // True only if the file exists and its SHA-256 equals the pinned hex value (case-insensitive). Shared by every
        // download the setup and the service run with their own (elevated) rights: PawnIO and PresentMon.
        public static bool Sha256Matches(string path, string expectedHex) {
            if (string.IsNullOrEmpty(expectedHex)) return false;
            try {
                using (SHA256 h = SHA256.Create()) using (FileStream fs = File.OpenRead(path)) {
                    string s = BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "");
                    return string.Equals(s, expectedHex, StringComparison.OrdinalIgnoreCase);
                }
            } catch { return false; }
        }

        // ---- the hop: "--minimized" for the old task's instance rides along in a small file (schtasks /run takes no arguments).
        // Any program of the player's can write that file, so nothing more than that is ever taken from it. ----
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
        // true once the task's instance has picked the file up
        public static bool HopTaken(string exeDir, int ms) { return WaitFor(delegate { return !File.Exists(HopFile(exeDir)); }, ms); }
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

    // Explorer's own "ShellExecute", reached through the desktop window: what it starts gets Explorer's rights, not ours.
    static class Desktop {
        [ComImport, Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")] class ShellWindows { }
        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IServiceProvider { [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService([MarshalAs(UnmanagedType.LPStruct)] Guid service, [MarshalAs(UnmanagedType.LPStruct)] Guid iid); }
        // only the methods we call matter; the others keep their place in the list
        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellBrowser { void a0(); void a1(); void a2(); void a3(); void a4(); void a5(); void a6(); void a7(); void a8(); void a9(); void a10(); void a11(); IShellView QueryActiveShellView(); }
        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellView { void a0(); void a1(); void a2(); void a3(); void a4(); void a5(); void a6(); void a7(); void a8(); void a9(); void a10(); void a11(); [return: MarshalAs(UnmanagedType.IDispatch)] object GetItemObject(uint item, [MarshalAs(UnmanagedType.LPStruct)] Guid iid); }
        // false while there is no desktop yet
        public static bool Start(string exe, string args) {
            const System.Reflection.BindingFlags Call = System.Reflection.BindingFlags.InvokeMethod;
            object windows = new ShellWindows();
            object[] find = { 0, null, 8, 0, 1 };   // CSIDL_DESKTOP, -, SWC_DESKTOP, the window, SWFO_NEEDDISPATCH
            System.Reflection.ParameterModifier refs = new System.Reflection.ParameterModifier(5); refs[0] = refs[1] = refs[3] = true;
            object desktop = windows.GetType().InvokeMember("FindWindowSW", Call, null, windows, find, new[] { refs }, null, null);
            if (desktop == null) return false;
            IShellBrowser browser = (IShellBrowser)((IServiceProvider)desktop).QueryService(new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), typeof(IShellBrowser).GUID);
            object folder = browser.QueryActiveShellView().GetItemObject(0, new Guid("00020400-0000-0000-C000-000000000046"));
            object shell = folder.GetType().InvokeMember("Application", System.Reflection.BindingFlags.GetProperty, null, folder, null);
            shell.GetType().InvokeMember("ShellExecute", Call, null, shell, new object[] { exe, args, Path.GetDirectoryName(exe), "", 1 });
            return true;
        }
    }
}
