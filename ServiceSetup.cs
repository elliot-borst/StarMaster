using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace StarMaster {
    // ===== Setting up the sensor service, and taking it away again (v229) =====
    // RunInstall runs elevated in StarMaster.exe (one Windows prompt, or the old admin task's last run). RunRemove runs elevated
    // in the installed StarMasterService.exe (its --remove, started by the uninstaller).
    // The rule for everything here: the player's own programs can change any file in the player's folders at any moment. So a file
    // is first copied (or downloaded) into a folder only administrators can change, then that copy is checked, then it is used.
    public static class ServiceSetup {
        public const int Port = 8420;                                 // = SecondScreen.Port
        public const string RuleName = "StarMaster Second Screen";    // the firewall rule's name since v106
        public const string ProductName = "StarMaster";
        // PresentMon (FPS), pinned: GitHub's digest of that exact official file. Moving to a newer one means changing both.
        public const string PresentMonExe = "PresentMon.exe";
        public const string PresentMonUrl = "https://github.com/GameTechDev/PresentMon/releases/download/v2.4.1/PresentMon-2.4.1-x64.exe";
        public const string PresentMonSha256 = "D74183E7AE630F72CD3690BE0373ECBFDC6CBB86578148AAB8FA2A7166068F34";
        // lib\: LibreHardwareMonitor and what it needs. A unit test compares these with the files in the repository.
        internal static readonly string[] Dlls = {
            "LibreHardwareMonitorLib.dll", "6EBC194316536BA61AF5BE24508AD9FCBB2ECC685E716C12E787C79530F66BF0",
            "System.Buffers.dll", "2D78D770C9CB997199154AE8C018B9F1D1EFBC86729F7264DDE6DBAD2A12CAC3",
            "System.Memory.dll", "D5E8E4866F9CFA66F7765660F84B210198893E55335487AFE5EBDA342C0E913D",
            "System.Numerics.Vectors.dll", "20C2FA81B8C70D651099D762954F285FD4F942E63B2D7217C145DAB8D4B2F4C9",
            "System.Runtime.CompilerServices.Unsafe.dll", "08CBD7278B66F1E68425A82D4B97181A4130D93E3DD91831407ABA7212CCDACF",
        };

        // exit code of the elevated run. Without Ran it ended some other way (a crash).
        public const int Ran = 1, ErrRights = 2, ErrOtherUser = 4, ErrFiles = 8, ErrRefused = 16, ErrService = 32, ErrPresentMon = 64,
            ErrPawnIo = 128, ErrUrl = 256, ErrFirewall = 512, ErrTask = 1024;

        // Seams for the tests: no test touches Windows' services, Program Files or the network, or needs a signed file.
        internal static WinServices Services = new WinServices();
        internal static CheckFile CheckExe = GenuineService;
        internal delegate bool CheckFile(string file, int version);
        internal static int RetryMs = 10000;
        internal static Action<string> AtReboot = delegate (string p) { MoveFileEx(p, null, 4); };   // MOVEFILE_DELAY_UNTIL_REBOOT; a folder only goes if it is empty then
        internal static string Folder { get { return Path.Combine(Elevate.AdminRoot, "service"); } }   // = ServiceInfo.Folder

        // ---- install or update ----
        public static int RunInstall(string userSid, string appDir) {
            string me;
            try { using (WindowsIdentity w = WindowsIdentity.GetCurrent()) me = w.User.Value; } catch { return Ran | ErrRights; }
            // a standard user typing an administrator's password runs this as THAT administrator: the web address would be
            // reserved for the wrong account
            if (!string.IsNullOrEmpty(userSid) && !string.Equals(me, userSid, StringComparison.OrdinalIgnoreCase)) return Ran | ErrOtherUser;
            if (!Elevate.IsAdmin()) return Ran | ErrRights;
            int r = Ran;
            try { r |= InstallService(appDir); } catch { r |= ErrService; }
            r |= ReserveUrl(me) ? 0 : ErrUrl;
            r |= SetFirewall(Path.Combine(appDir, "StarMaster.exe")) ? 0 : ErrFirewall;
            // whatever went wrong above: the old task lets any program of the player's become administrator, so it never stays
            r |= Elevate.DeleteTask() ? 0 : ErrTask;
            RemoveOldFiles();
            return r;
        }

        static int InstallService(string appDir) {
            int r = 0; string stage = null;
            bool had = Services.Exists(ServiceInfo.Name);
            try {
                if (had && (Elevate.FolderTrouble(Elevate.AdminRoot) != "" || Elevate.FolderTrouble(Folder) != "")) Services.Stop(ServiceInfo.Name);   // it is running from a folder we are about to put aside
                stage = Elevate.NewAdminFolder();
                string fresh = Path.Combine(stage, "service"); Directory.CreateDirectory(fresh, Elevate.AdminAcl(true));
                r = Fill(fresh, appDir);
                if (r == 0) {
                    if (!PutPresentMon(Path.Combine(fresh, PresentMonExe))) r |= ErrPresentMon;   // only the FPS is missing then
                    r |= Swap(stage, fresh, had);
                }
            } catch { r |= ErrFiles; } finally { Elevate.DropFolder(stage); }
            if (!Services.Exists(ServiceInfo.Name)) return r;
            if (!File.Exists(Path.Combine(Folder, ServiceInfo.Exe))) { Services.Delete(ServiceInfo.Name); return r | ErrService; }   // never a service without its program
            if (!InstallPawnIo()) r |= ErrPawnIo;
            try { Services.Start(ServiceInfo.Name); } catch { r |= ErrService; }
            return r;
        }

        // The service and its DLLs, from the player's install folder. Copied first, checked after: the originals could change in between.
        static int Fill(string to, string appDir) {
            try {
                string exe = Path.Combine(to, ServiceInfo.Exe); Directory.CreateDirectory(Path.Combine(to, "lib"));
                CopyContent(Path.Combine(appDir, ServiceInfo.Exe), exe);
                for (int i = 0; i < Dlls.Length; i += 2) CopyContent(Path.Combine(appDir, "lib", Dlls[i]), Path.Combine(to, "lib", Dlls[i]));
                if (!CheckExe(exe, AppVersion)) return ErrRefused;
                for (int i = 0; i < Dlls.Length; i += 2) if (!Elevate.Sha256Matches(Path.Combine(to, "lib", Dlls[i]), Dlls[i + 1])) return ErrRefused;
                return 0;
            } catch { return ErrFiles; }
        }
        static void CopyContent(string from, string to) {   // the content only: no attributes, no second name for the same file
            using (FileStream a = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read)) using (FileStream b = new FileStream(to, FileMode.CreateNew)) a.CopyTo(b);
        }
        internal static int AppVersion { get { return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.Major; } }

        // Signed by the owner, and it is the service of this very version: an older one, or another program of ours under its name, is refused.
        public static bool GenuineService(string file, int version) {
            string why; bool definite;
            if (!Signing.VerifyOwnerSigned(file, out why, out definite)) return false;
            try { FileVersionInfo v = FileVersionInfo.GetVersionInfo(file); return IsService(v.ProductName, v.OriginalFilename, v.ProductMajorPart, version); } catch { return false; }
        }
        internal static bool IsService(string product, string original, int fileVersion, int version) {
            return product == ProductName && string.Equals(original, ServiceInfo.Exe, StringComparison.OrdinalIgnoreCase) && version > 0 && fileVersion == version;
        }

        static bool PutPresentMon(string to) {
            foreach (string have in new string[] { Path.Combine(Folder, PresentMonExe), Path.Combine(Elevate.AdminRoot, PresentMonExe) })   // the service's, or v101-v228's
                try { if (File.Exists(have)) { CopyContent(have, to); if (Elevate.Sha256Matches(to, PresentMonSha256)) return true; File.Delete(to); } } catch { }
            try {
                if (File.Exists(to)) File.Delete(to);
                Elevate.Fetch(PresentMonUrl, to);
                if (Elevate.Sha256Matches(to, PresentMonSha256)) return true;
            } catch { }
            try { File.Delete(to); } catch { }
            return false;
        }

        // The new folder takes the old one's place. If anything fails, the old service is back as it was, or there is none at all.
        static int Swap(string stage, string fresh, bool had) {
            string old = Path.Combine(stage, "old"); bool kept = false, placed = false;
            try {
                if (had) Services.Stop(ServiceInfo.Name);
                if (Elevate.There(Folder)) {
                    if (Elevate.FolderTrouble(Folder) != "") Elevate.SetAside(Folder);
                    else { Move(Folder, old); kept = true; }
                }
                Move(fresh, Folder); placed = true;
                Services.Configure(ServiceInfo.Name, ServiceInfo.Display, "Reads the CPU temperature and the FPS for StarMaster.", Path.Combine(Folder, ServiceInfo.Exe));
                return 0;
            } catch {
                try { if (placed) Move(Folder, Path.Combine(stage, "failed")); } catch { }
                try { if (had && kept) Move(old, Folder); } catch { }
                if (!had || !File.Exists(Path.Combine(Folder, ServiceInfo.Exe))) try { Services.Delete(ServiceInfo.Name); } catch { }
                return ErrService;
            }
        }
        // a program that just ended, or a virus scanner, can hold a file for a moment
        static void Move(string from, string to) {
            for (Stopwatch w = Stopwatch.StartNew(); ; Thread.Sleep(250))
                try { Directory.Move(from, to); return; } catch (IOException) { if (w.ElapsedMilliseconds >= RetryMs || Elevate.There(to)) throw; }
        }

        // The official signed setup, downloaded straight into an admin-only folder and checked there. Its driver reads the CPU's sensors.
        static bool InstallPawnIo() {
            if (Elevate.PawnIoInstalled()) return true;
            string dir = null;
            try {
                dir = Elevate.NewAdminFolder(); string setup = Path.Combine(dir, "PawnIO_setup.exe");
                Elevate.Fetch(Elevate.PawnIoUrl, setup);
                if (!Elevate.Sha256Matches(setup, Elevate.PawnIoSha256)) return false;
                using (Process p = Elevate.StartProcess(Elevate.Clean(setup, "-install -silent", dir))) p.WaitForExit(120000);
                return Elevate.PawnIoInstalled();
            } catch { return false; } finally { Elevate.DropFolder(dir); }
        }

        // ---- the second screen's web address: this user may listen on it without being administrator ----
        internal static string UrlArg { get { return "url=http://+:" + Port + "/"; } }
        static bool ReserveUrl(string sid) {
            FreeUrl();   // an older one of ours, maybe another user's
            return Elevate.SysRun("netsh.exe", "http add urlacl " + UrlArg + " sddl=D:(A;;GX;;;" + sid + ")", 30000, null) == 0;
        }
        static void FreeUrl() { Elevate.SysRun("netsh.exe", "http delete urlacl " + UrlArg, 30000, null); }

        // ---- the firewall ----
        // PowerShell's own cmdlets: netsh's deletes never took effect here, and the COM API can't remove rules that share a name.
        // Its module is loaded by its full path, and modules are only looked for in System32: never the user's own folder.
        internal static string FirewallScript(bool add, string exe) {
            string mods = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
            StringBuilder s = new StringBuilder();
            s.Append("$ErrorActionPreference='Stop'\n$env:PSModulePath=" + Quote(mods) + "\n");
            s.Append("Microsoft.PowerShell.Core\\Import-Module " + Quote(Path.Combine(mods, @"NetSecurity\NetSecurity.psd1")) + "\n");
            s.Append("$old=@(NetSecurity\\Get-NetFirewallRule -DisplayName '" + RuleName + "' -ErrorAction SilentlyContinue)\n");
            // the "allow this app?" prompts of v106-v115 left rules that block our exe, and a block wins
            if (exe != null) s.Append("$exe=" + Quote(exe) + "\n$old+=@(NetSecurity\\Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Microsoft.PowerShell.Core\\Where-Object { $_.Program -eq $exe } | NetSecurity\\Get-NetFirewallRule -ErrorAction SilentlyContinue)\n");
            // any program: the listening socket belongs to Windows (http.sys). Home network and Tailscale only.
            if (add) s.Append("$null=NetSecurity\\New-NetFirewallRule -DisplayName '" + RuleName + "' -Description 'StarMaster second screen: this PC''s network and Tailscale only' -Direction Inbound -Action Allow -Protocol TCP -LocalPort " + Port + " -RemoteAddress 'LocalSubnet','100.64.0.0/10','fd7a:115c:a1e0::/48' -Profile Any\n");
            s.Append("foreach($r in $old){ $r | NetSecurity\\Remove-NetFirewallRule -ErrorAction SilentlyContinue }\nexit 0\n");
            return s.ToString();
        }
        static string Quote(string s) { return "'" + s.Replace("'", "''").Replace("\u2018", "\u2018\u2018").Replace("\u2019", "\u2019\u2019") + "'"; }   // PowerShell takes curly quotes for quotes too
        static bool SetFirewall(string exe) { return Firewall(FirewallScript(true, exe)); }
        static bool Firewall(string script) {
            string dir = null;
            try {
                dir = Elevate.NewAdminFolder();   // PowerShell writes to TEMP
                return Elevate.SysRun(@"WindowsPowerShell\v1.0\powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), 90000, dir) == 0;
            } catch { return false; } finally { Elevate.DropFolder(dir); }
        }

        // ---- what v101-v228 kept in the admin folder, and what a setup that was cut short left ----
        static void RemoveOldFiles() {
            string root = Elevate.AdminRoot;
            if (Elevate.FolderTrouble(root) != "") return;
            DeleteOrLater(Path.Combine(root, PresentMonExe));
            DeleteOrLater(Path.Combine(root, "updates"));   // may still hold the running installer that started us
            try { foreach (string d in Directory.GetDirectories(root, "setup-*")) if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddHours(-1)) Elevate.DropFolder(d); } catch { }
        }
        internal static void DeleteOrLater(string path) {
            for (Stopwatch w = Stopwatch.StartNew(); ; Thread.Sleep(250)) {
                try {
                    if (!Elevate.There(path)) return;
                    if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
                } catch { }
                if (!Elevate.There(path)) return;
                if (w.ElapsedMilliseconds >= RetryMs) break;
            }
            TreeAtReboot(path);
        }
        // only for names that are never used again: whatever has that name at the next restart goes
        static void TreeAtReboot(string path) {
            try { if (Directory.Exists(path)) { foreach (string f in Directory.GetFiles(path)) AtReboot(f); foreach (string d in Directory.GetDirectories(path)) TreeAtReboot(d); } } catch { }
            AtReboot(path);
        }

        // ---- uninstall ----
        // PawnIO stays: other hardware monitors use the same driver, and it has its own uninstaller.
        public static int RunRemove() {
            if (!Elevate.IsAdmin()) return Ran | ErrRights;
            int r = Ran;
            try { if (Services.Exists(ServiceInfo.Name)) { try { Services.Stop(ServiceInfo.Name); } finally { Services.Delete(ServiceInfo.Name); } } } catch { r |= ErrService; }
            FreeUrl();
            if (!Firewall(FirewallScript(false, null))) r |= ErrFirewall;
            if (!Elevate.DeleteTask()) r |= ErrTask;
            RemoveOldFiles();
            // We are running from the folder that has to go. Windows lets a running exe be moved, so it gets a name that nothing
            // will ever use again and goes at the next restart; a new install before that is not affected.
            string root = Elevate.AdminRoot;
            if (Elevate.FolderTrouble(root) != "" || !Elevate.There(Folder) || Elevate.FolderTrouble(Folder) != "") return r;
            string exe = Path.Combine(Folder, ServiceInfo.Exe), gone = Path.Combine(root, "removed-" + Guid.NewGuid().ToString("N"));
            try {
                Environment.CurrentDirectory = Environment.SystemDirectory;
                if (File.Exists(exe)) { File.Move(exe, gone + ".exe"); try { File.Delete(gone + ".exe"); } catch { AtReboot(gone + ".exe"); } }
                Move(Folder, gone); Elevate.DropFolder(gone); if (Directory.Exists(gone)) TreeAtReboot(gone);
            } catch { r |= ErrFiles; Elevate.DropFolder(Folder); }
            try { if (Directory.GetFileSystemEntries(root).Length == 0) Directory.Delete(root); else AtReboot(root); } catch { }
            return r;
        }

        // ---- what the setup's exit code means, for the app's message; null = all fine ----
        public static string[] Explain(int r) {
            if (r == Ran) return null;
            if (r == -1) return new string[] { "Setup not completed", "The Windows prompt was declined. Click Set up and choose Yes to try again." };
            if (r <= 0 || (r & Ran) == 0) return new string[] { "Setup not completed", "The setup stopped before it was done. Try Set up again." };
            if ((r & ErrOtherUser) != 0) return new string[] { "Needs an administrator account", "Windows elevated a different account, so the setup can't apply to yours. Sign in with an administrator account and run the setup there." };
            if ((r & ErrRights) != 0) return new string[] { "Setup not completed", "The setup didn't get administrator rights. Try Set up again." };
            List<string> t = new List<string>();
            if ((r & ErrRefused) != 0) t.Add("The sensor service wasn't installed: its files aren't the ones that belong to this version of StarMaster. Install StarMaster again, then try Set up again.");
            if ((r & ErrFiles) != 0) t.Add("The sensor service's files couldn't be copied. Install StarMaster again, then try Set up again.");
            if ((r & ErrService) != 0) t.Add("Windows couldn't install or start the sensor service. Try Set up again; if it keeps failing, restart Windows first.");
            if ((r & ErrPawnIo) != 0) t.Add("The PawnIO sensor driver didn't install, so there is no CPU temperature. Check your connection and try Set up again; if it keeps failing, install PawnIO from pawnio.eu.");
            if ((r & ErrPresentMon) != 0) t.Add("PresentMon couldn't be downloaded, so there is no FPS. Check your connection and try Set up again.");
            if ((r & ErrUrl) != 0) t.Add("Windows didn't let StarMaster use port " + Port + ", so the second screen and the binding editor can't start. Try Set up again.");
            if ((r & ErrFirewall) != 0) t.Add("The firewall rule couldn't be made, so other devices may not reach the second screen. Try Set up again.");
            if ((r & ErrTask) != 0) t.Add("The old \"" + Elevate.TaskName + "\" task couldn't be removed. Delete it in Windows' Task Scheduler.");
            return new string[] { (r & (ErrRefused | ErrFiles | ErrService)) != 0 ? "Setup not completed" : "Setup partly done", string.Join("\n\n", t.ToArray()) };
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileEx(string from, string to, int flags);
    }

    // The few things we ask of Windows' service manager. Everything throws when Windows says no.
    internal class WinServices {
        // Everybody may see it and its state; only administrators and Windows can start, stop or change it.
        internal const string Access = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLORC;;;IU)(A;;CCLCSWLORC;;;SU)";
        internal int WaitMs = 30000;

        public virtual bool Exists(string name) {
            IntPtr m = Manager(1), s = IntPtr.Zero;
            try {
                s = OpenService(m, name, Query);
                if (s == IntPtr.Zero && Marshal.GetLastWin32Error() != 1060) throw new Win32Exception();   // 1060: there is no such service
                return s != IntPtr.Zero;
            } finally { Close(s); Close(m); }
        }
        public virtual void Stop(string name) {
            With(name, 0x20 | Query, delegate (IntPtr s) {
                Status st = State(s);
                using (Process p = st.Pid > 0 ? Find(st.Pid) : null) {
                    for (Stopwatch w = Stopwatch.StartNew(); st.Current != 1; Thread.Sleep(200)) {
                        if (w.ElapsedMilliseconds > WaitMs) throw new TimeoutException("the service didn't stop");
                        Plain x; if (st.Current != 3) ControlService(s, 1, out x);   // again if it was still starting, and so couldn't stop yet
                        st = State(s);
                    }
                    try { if (p != null) p.WaitForExit(WaitMs); } catch { }   // "stopped" comes before its exe is free
                }
            });
        }
        static Process Find(int pid) { try { return Process.GetProcessById(pid); } catch { return null; } }
        public virtual void Start(string name) {
            With(name, 0x10 | Query, delegate (IntPtr s) {
                if (!StartService(s, 0, IntPtr.Zero) && Marshal.GetLastWin32Error() != 1056) throw new Win32Exception();   // 1056: it is running already
                Stopwatch w = Stopwatch.StartNew(); Status st;
                while ((st = State(s)).Current != 4) {
                    if (st.Current == 1 || w.ElapsedMilliseconds > WaitMs) throw new Exception("the service didn't start");
                    Thread.Sleep(200);
                }
            });
        }
        public virtual void Delete(string name) {
            if (!Exists(name)) return;
            With(name, 0x10000, delegate (IntPtr s) { if (!DeleteService(s) && Marshal.GetLastWin32Error() != 1072) throw new Win32Exception(); });   // 1072: already on its way out
        }
        // Makes the service, or sets every part of an existing one again, so nothing of what it was before stays.
        public virtual void Configure(string name, string display, string about, string exe) {
            const int Own = 0x10, Auto = 2, Normal = 1;
            string path = "\"" + exe + "\"";   // without the quotes "C:\Program.exe" would be tried first
            if (!Exists(name)) {
                IntPtr m = Manager(3), n = IntPtr.Zero;
                try { n = CreateService(m, name, display, All, Own, Auto, Normal, path, null, IntPtr.Zero, null, null, null); if (n == IntPtr.Zero) throw new Win32Exception(); }
                finally { Close(n); Close(m); }
            }
            With(name, All, delegate (IntPtr s) {
                Check(ChangeServiceConfig(s, Own, Auto, Normal, path, "", IntPtr.Zero, "", "LocalSystem", "", display));
                RawSecurityDescriptor d = new RawSecurityDescriptor(Access); byte[] b = new byte[d.BinaryLength]; d.GetBinaryForm(b, 0);
                Check(SetServiceObjectSecurity(s, 4, b));   // DACL_SECURITY_INFORMATION
                Text t = new Text(); t.Value = about; Check(ChangeServiceConfig2(s, 1, ref t));
                Flag late = new Flag(); late.Value = 1; Check(ChangeServiceConfig2(s, 3, ref late));   // a little after Windows has started
                int[] acts = { 1, 5000, 1, 30000, 1, 60000 };   // restart after 5 s, 30 s, then every 60 s; counted per day
                GCHandle h = GCHandle.Alloc(acts, GCHandleType.Pinned);
                try { Failure f = new Failure(); f.Reset = 86400; f.Reboot = ""; f.Command = ""; f.Count = 3; f.Actions = h.AddrOfPinnedObject(); Check(ChangeServiceConfig2(s, 2, ref f)); } finally { h.Free(); }
            });
        }

        const int Query = 4, All = 0xF01FF;   // SERVICE_QUERY_STATUS, SERVICE_ALL_ACCESS
        static void Check(bool ok) { if (!ok) throw new Win32Exception(); }
        static void Close(IntPtr h) { if (h != IntPtr.Zero) CloseServiceHandle(h); }
        static IntPtr Manager(int access) { IntPtr m = OpenSCManager(null, null, access); if (m == IntPtr.Zero) throw new Win32Exception(); return m; }
        static void With(string name, int access, Action<IntPtr> what) {
            IntPtr m = Manager(1), s = IntPtr.Zero;
            try { s = OpenService(m, name, access); if (s == IntPtr.Zero) throw new Win32Exception(); what(s); } finally { Close(s); Close(m); }
        }
        static Status State(IntPtr s) { Status st; int n; Check(QueryServiceStatusEx(s, 0, out st, Marshal.SizeOf(typeof(Status)), out n)); return st; }

        [StructLayout(LayoutKind.Sequential)] struct Plain { public int Type, Current, Accepted, Exit, Specific, CheckPoint, Hint; }
        [StructLayout(LayoutKind.Sequential)] struct Status { public int Type, Current, Accepted, Exit, Specific, CheckPoint, Hint, Pid, Flags; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Text { public string Value; }
        [StructLayout(LayoutKind.Sequential)] struct Flag { public int Value; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Failure { public int Reset; public string Reboot, Command; public int Count; public IntPtr Actions; }
        const string Api = "advapi32.dll";
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenSCManager(string machine, string database, int access);
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenService(IntPtr m, string name, int access);
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateService(IntPtr m, string name, string display, int access, int type, int start, int error, string path, string group, IntPtr tag, string needs, string account, string password);
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ChangeServiceConfig(IntPtr s, int type, int start, int error, string path, string group, IntPtr tag, string needs, string account, string password, string display);
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ChangeServiceConfig2(IntPtr s, int what, ref Text info);
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ChangeServiceConfig2(IntPtr s, int what, ref Flag info);
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ChangeServiceConfig2(IntPtr s, int what, ref Failure info);
        [DllImport(Api, SetLastError = true)] static extern bool SetServiceObjectSecurity(IntPtr s, int what, byte[] descriptor);
        [DllImport(Api, SetLastError = true)] static extern bool ControlService(IntPtr s, int control, out Plain status);
        [DllImport(Api, SetLastError = true)] static extern bool QueryServiceStatusEx(IntPtr s, int level, out Status status, int size, out int needed);
        [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)] static extern bool StartService(IntPtr s, int count, IntPtr args);
        [DllImport(Api, SetLastError = true)] static extern bool DeleteService(IntPtr s);
        [DllImport(Api, SetLastError = true)] static extern bool CloseServiceHandle(IntPtr h);
    }
}
