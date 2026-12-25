// Tests for the one-time setup and the uninstall (ServiceSetup.cs, Elevate.cs). Part of StarMaster.Tests.exe, not of the app.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace StarMaster {
    // Nothing here elevates or changes this PC: programs, Windows' services, downloads and Program Files are all stand-ins, and "only
    // administrators" means "only whoever runs the tests".
    static class SetupTests {
        static Action<bool, string> Check;
        static string dir, app, me;
        static readonly List<string> log = new List<string>();
        static readonly List<ProcessStartInfo> started = new List<ProcessStartInfo>();
        static Func<ProcessStartInfo, int> onStart;
        static bool task, pawn; static string online;   // online: what the "internet" serves as; null = offline

        class FakeServices : WinServices {
            public string Exe; public bool Running, Deleted; public string Fail = "";
            void Do(string what) { log.Add(what); if (Fail == what) throw new Exception(what); }
            public override bool Exists(string name) { return Exe != null; }
            public override void Stop(string name) { Do("stop"); Running = false; }
            public override void Start(string name) { Do("start"); if (!File.Exists(Exe)) throw new FileNotFoundException(); Running = true; }
            public override void Delete(string name) { Do("delete"); Exe = null; Running = false; Deleted = true; }
            public override void Configure(string name, string display, string about, string exe) { Exe = exe; Do("configure"); }
        }
        static FakeServices sv;

        public static void Run(Action<bool, string> check) {
            Check = check; me = WindowsIdentity.GetCurrent().User.Value;
            dir = Path.Combine(Path.GetTempPath(), "sm setup & test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            Func<ProcessStartInfo, Process> start = Elevate.StartProcess; Func<bool> pc = Elevate.PawnIoCheck, tc = Elevate.TaskCheck; string root = Elevate.AdminRoot; SecurityIdentifier sid = Elevate.AdminSid;
            Action<string, string> fetch = Elevate.Fetch; WinServices ws = ServiceSetup.Services; ServiceSetup.CheckFile cf = ServiceSetup.CheckExe; int rm = ServiceSetup.RetryMs; Action<string> ar = ServiceSetup.AtReboot;
            string cwd = Environment.CurrentDirectory;
            try {
                Check(ServiceSetup.Folder == ServiceInfo.Folder && ServiceSetup.Port == SecondScreen.Port, "setup: the folder and port the rest of StarMaster uses");
                Pins(); RealWindows(); Decisions(); Messages();
                Elevate.AdminSid = WindowsIdentity.GetCurrent().User; Elevate.StartProcess = Fake; ServiceSetup.RetryMs = 300;
                Elevate.PawnIoCheck = delegate { return pawn; }; Elevate.TaskCheck = delegate { return task; };
                Elevate.Fetch = delegate (string url, string file) { log.Add("get " + Path.GetFileName(new Uri(url).LocalPath)); if (online == null) throw new WebException("offline"); File.WriteAllText(file, online); };
                ServiceSetup.CheckExe = delegate (string f, int v) { log.Add("check exe"); checkedAt = f; return File.ReadAllText(f) == "service"; };
                ServiceSetup.AtReboot = delegate (string p) { log.Add("reboot " + Path.GetFileName(p)); };
                Folders(); First(); Refused(); CopyThenCheck(); Update(); Broken(); Old(); PawnIo(); Remove();
            } finally {
                Environment.CurrentDirectory = cwd;
                Elevate.StartProcess = start; Elevate.PawnIoCheck = pc; Elevate.TaskCheck = tc; Elevate.AdminRoot = root; Elevate.AdminSid = sid; Elevate.Fetch = fetch; SetAdmin(-1);
                ServiceSetup.Services = ws; ServiceSetup.CheckExe = cf; ServiceSetup.RetryMs = rm; ServiceSetup.AtReboot = ar;
                try { Directory.Delete(dir, true); } catch { }
            }
        }
        static string checkedAt;
        static void SetAdmin(int v) { typeof(Elevate).GetField("isAdmin", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, v); }
        static Process Fake(ProcessStartInfo p) {
            started.Add(p); log.Add(Path.GetFileNameWithoutExtension(p.FileName));
            int exit = onStart == null ? 0 : onStart(p);
            if (p.Arguments.StartsWith("/delete /tn") && exit == 0) task = false;
            return Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit " + exit) { UseShellExecute = false, CreateNoWindow = true });
        }
        static int worlds;
        // a new PC: nothing set up, an install folder with the right files (the DLLs are the real ones)
        static void World() {
            string w = Path.Combine(dir, "pc" + ++worlds); app = Path.Combine(w, "app"); Elevate.AdminRoot = Path.Combine(w, "admin only");
            Directory.CreateDirectory(Path.Combine(app, "lib")); File.WriteAllText(Path.Combine(app, ServiceInfo.Exe), "service");
            for (int i = 0; i < ServiceSetup.Dlls.Length; i += 2) File.Copy(Path.Combine("lib", ServiceSetup.Dlls[i]), Path.Combine(app, "lib", ServiceSetup.Dlls[i]));
            ServiceSetup.Services = sv = new FakeServices(); task = false; pawn = true; online = null; onStart = null; SetAdmin(1); Reset();
        }
        static void Reset() { log.Clear(); started.Clear(); }
        static string Log() { return string.Join(", ", log.ToArray()); }
        static string In(params string[] p) { string r = Elevate.AdminRoot; foreach (string x in p) r = Path.Combine(r, x); return r; }
        static string Left() { List<string> l = new List<string>(); if (Directory.Exists(Elevate.AdminRoot)) foreach (string f in Directory.GetFileSystemEntries(Elevate.AdminRoot)) l.Add(Path.GetFileName(f)); return string.Join(" ", l.ToArray()); }
        static int Rem() { string cwd = Environment.CurrentDirectory; try { return ServiceSetup.RunRemove(); } finally { Environment.CurrentDirectory = cwd; } }
        static string Installed() { try { return File.ReadAllText(In("service", ServiceInfo.Exe)); } catch { return null; } }
        const int Ok = ServiceSetup.Ran, NoFps = ServiceSetup.Ran | ServiceSetup.ErrPresentMon;   // no test has the real PresentMon
        static void Is(int got, int want, string name) { Check(got == want, name + (got == want ? "" : " [" + got + ", want " + want + ": " + Log() + "]")); }

        // ---- what is pinned ----
        static void Pins() {
            string[] files = Directory.GetFiles("lib", "*.dll");
            Check(files.Length * 2 == ServiceSetup.Dlls.Length, "pins: every DLL in lib\\ has one");
            for (int i = 0; i < ServiceSetup.Dlls.Length; i += 2) Check(Elevate.Sha256Matches(Path.Combine("lib", ServiceSetup.Dlls[i]), ServiceSetup.Dlls[i + 1]), "pins: " + ServiceSetup.Dlls[i] + " is the file in lib\\");
            Check(ServiceSetup.PresentMonSha256.Length == 64 && ServiceSetup.PresentMonUrl.StartsWith("https://github.com/GameTechDev/PresentMon/releases/download/"), "pins: PresentMon, the official file");
            Check(ServiceSetup.IsService("StarMaster", "StarMasterService.exe", 229, 229), "service exe: this version's is accepted");
            Check(!ServiceSetup.IsService("StarMaster", "StarMasterService.exe", 228, 229) && !ServiceSetup.IsService("StarMaster", "StarMasterService.exe", 230, 229) && !ServiceSetup.IsService("StarMaster", "StarMasterService.exe", 0, 0), "service exe: another version is refused");
            Check(!ServiceSetup.IsService("StarMaster", "StarMaster.exe", 229, 229) && !ServiceSetup.IsService("StarMaster", null, 229, 229) && !ServiceSetup.IsService("Other", "StarMasterService.exe", 229, 229) && !ServiceSetup.IsService(null, "StarMasterService.exe", 229, 229), "service exe: another program of ours, or of anyone, is refused");
            Check(!ServiceSetup.GenuineService(Path.Combine("tests", "security", "forged-owner.bin"), 999), "service exe: a forged signature is refused");
            string built = Path.Combine("dist", ServiceInfo.Exe);
            if (File.Exists(built)) {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(built); int now = int.Parse(System.Text.RegularExpressions.Regex.Match(File.ReadAllText("StarMaster.cs"), "const string Version = \"(\\d+)\"").Groups[1].Value);
                Check(ServiceSetup.IsService(v.ProductName, v.OriginalFilename, v.ProductMajorPart, now), "service exe: the one we build has the name and version the setup wants");
            }
        }
        // read-only questions to the real Windows
        static void RealWindows() {
            WinServices w = new WinServices();
            Check(Elevate.FolderTrouble(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) == "", "folder: Windows' own Program Files is fine");
            Check(w.Exists("EventLog") && !w.Exists("StarMaster no such service"), "services: Windows is asked whether one exists");
            w.Delete("StarMaster no such service"); Check(true, "services: deleting one that isn't there is fine");
            RawSecurityDescriptor d = new RawSecurityDescriptor(WinServices.Access); int full = 0; string bad = "";
            foreach (CommonAce a in d.DiscretionaryAcl) {
                if (a.SecurityIdentifier.Value == "S-1-5-18" || a.SecurityIdentifier.Value == "S-1-5-32-544") full++;
                else if ((a.AccessMask & ~(0x1 | 0x4 | 0x8 | 0x80 | 0x20000)) != 0) bad += a.SecurityIdentifier + " " + a.AccessMask.ToString("X");   // query config + status, dependents, interrogate, read access
            }
            Check(full == 2 && bad == "", "services: only administrators and Windows can start, stop or change ours" + bad);
            Check(Elevate.SysRun("schtasks.exe", "/query /tn \"StarMaster no such task\"", 15000, null) == 1, "windows: its programs run without the user's environment");
            Check(Elevate.SysRun("no such program.exe", "", 1000, null) == -1, "windows: a program that isn't there is -1");
        }

        // ---- who does what at the start (App.Main) ----
        static void Decisions() {
            // elevated, can drop, installed copy, old task, started by it, started again already
            object[][] t = {
                new object[] { "0-1--- normal start", Elevate.Start.Run }, new object[] { "0-11-- the old task is still there", Elevate.Start.AskTask },
                new object[] { "0-111- started by the task without rights", Elevate.Start.Run }, new object[] { "0-11-1 the task couldn't be deleted", Elevate.Start.Run },
                new object[] { "0--1-- loose copy", Elevate.Start.Run }, new object[] { "11-1-- loose copy, elevated", Elevate.Start.Run }, new object[] { "11---- loose copy, elevated, no task", Elevate.Start.Run },
                new object[] { "111111 started again and still elevated", Elevate.Start.Run }, new object[] { "101--1 started again, UAC off", Elevate.Start.Run },
                new object[] { "11111- started by the task", Elevate.Start.Move }, new object[] { "1111-- started by v228's installer", Elevate.Start.Move }, new object[] { "1011-- UAC off, old task", Elevate.Start.Move },
                new object[] { "111--- run as administrator, moved already", Elevate.Start.Drop }, new object[] { "111-1- a task start after it was deleted", Elevate.Start.Drop }, new object[] { "101--- UAC off, moved already", Elevate.Start.Run },
            };
            foreach (object[] c in t) {
                string s = (string)c[0]; Elevate.Start got = Elevate.Decide(s[0] == '1', s[1] == '1', s[2] == '1', s[3] == '1', s[4] == '1', s[5] == '1');
                Check(got == (Elevate.Start)c[1], "start: " + s.Substring(7) + " -> " + c[1] + (got == (Elevate.Start)c[1] ? "" : " [" + got + "]"));
            }
        }
        static void Messages() {
            Check(ServiceSetup.Explain(ServiceSetup.Ran) == null, "messages: nothing to say when all went well");
            Check(ServiceSetup.Explain(-1)[1].Contains("declined"), "messages: prompt declined");
            foreach (int crash in new int[] { 0, unchecked((int)0xE0434352), 2 }) Check(ServiceSetup.Explain(crash)[1].Contains("stopped before it was done"), "messages: a crash (" + crash + ")");
            Dictionary<string, bool> seen = new Dictionary<string, bool>();
            for (int f = ServiceSetup.ErrRights; f <= ServiceSetup.ErrTask; f *= 2) { string[] m = ServiceSetup.Explain(ServiceSetup.Ran | f); Check(m[0].Length > 0 && m[1].Length > 20 && !seen.ContainsKey(m[1]), "messages: failure " + f + " has its own"); seen[m[1]] = true; }
            string[] two = ServiceSetup.Explain(ServiceSetup.Ran | ServiceSetup.ErrUrl | ServiceSetup.ErrPresentMon); Check(two[0] == "Setup partly done" && two[1].Contains("port 8420") && two[1].Contains("PresentMon"), "messages: two failures are both named");
        }

        // ---- the admin-only folder ----
        static void Open(string path) { DirectorySecurity s = Directory.GetAccessControl(path); s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-1-0"), FileSystemRights.CreateFiles, AccessControlType.Allow)); Directory.SetAccessControl(path, s); }
        static bool Junction(string link, string to) {
            using (Process p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c mklink /j \"" + link + "\" \"" + to + "\" >nul") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit();
            return Directory.Exists(link);
        }
        static void Folders() {
            World(); Elevate.AdminRootReady(); string root = Elevate.AdminRoot;
            Check(Elevate.FolderTrouble(root) == "", "folder: made so that only administrators can change it");
            bool read = false; foreach (FileSystemAccessRule r in Directory.GetAccessControl(root).GetAccessRules(true, true, typeof(SecurityIdentifier))) if (r.IdentityReference.Value == "S-1-5-32-545" && r.FileSystemRights == (FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)) read = true;
            Check(read && Directory.GetAccessControl(root).AreAccessRulesProtected, "folder: others may read and run, whatever the parent says");
            File.WriteAllText(In("keep"), "x"); Elevate.AdminRootReady(); Check(File.Exists(In("keep")), "folder: a good one is left alone");
            Open(root); Check(Elevate.FolderTrouble(root).Contains("S-1-1-0"), "folder: one that everybody can write to is noticed");
            Elevate.AdminRootReady(); Check(Elevate.FolderTrouble(root) == "" && !File.Exists(In("keep")) && Directory.GetDirectories(Path.GetDirectoryName(root), "admin only.old-*").Length == 1, "folder: and put aside for a new one, nothing in it used");
            string target = Path.Combine(Path.GetDirectoryName(root), "target"); Directory.CreateDirectory(target); File.WriteAllText(Path.Combine(target, "mine"), "x");
            Directory.Delete(root, true);
            if (Junction(root, target)) {
                Check(Elevate.FolderTrouble(root) == "it is a link", "folder: a link in its place is noticed");
                Elevate.AdminRootReady(); Check(Elevate.FolderTrouble(root) == "" && File.Exists(Path.Combine(target, "mine")) && Directory.GetFileSystemEntries(target).Length == 1, "folder: the link goes, what it points to is not touched");
            } else Check(false, "folder: couldn't make a junction to test with");
            Directory.Delete(root, true); File.WriteAllText(root, "x"); Elevate.AdminRootReady(); Check(Elevate.FolderTrouble(root) == "", "folder: a file in its place is put aside");
            SecurityIdentifier sid = Elevate.AdminSid;
            try { Elevate.AdminSid = new SecurityIdentifier("S-1-5-32-546"); Check(Elevate.FolderTrouble(root).StartsWith("it is owned by"), "folder: one that somebody else owns is noticed"); } finally { Elevate.AdminSid = sid; }
            Check(Elevate.FolderTrouble(Path.Combine(root, "gone")) != "", "folder: one that can't be looked at is not fine");
        }

        // ---- install ----
        static void First() {
            World(); online = "not PresentMon"; task = true;
            Is(ServiceSetup.RunInstall(me, app), NoFps, "install: a first setup; a PresentMon with the wrong hash is left out");
            Check(Installed() == "service" && sv.Exe == In("service", ServiceInfo.Exe) && sv.Running, "install: the service is there and running");
            Check(!File.Exists(In("service", "PresentMon.exe")) && Directory.GetFiles(In("service", "lib")).Length == ServiceSetup.Dlls.Length / 2, "install: its DLLs are there, the wrong PresentMon isn't");
            Check(Elevate.FolderTrouble(In("service")) == "" && Left() == "service", "install: only administrators can change it, nothing else left");
            Check(Log() == "check exe, get PresentMon-2.4.1-x64.exe, configure, start, netsh, netsh, powershell, schtasks", "install: in this order [" + Log() + "]");
            Check(!task, "install: the old task is gone");
            string sys = Environment.SystemDirectory;
            Check(started[0].FileName == Path.Combine(sys, "netsh.exe") && started[0].Arguments == "http delete urlacl url=http://+:8420/", "install: an older reservation goes first");
            Check(started[1].Arguments == "http add urlacl url=http://+:8420/ sddl=D:(A;;GX;;;" + me + ")", "install: the address is for this user only");
            Check(started[2].FileName == Path.Combine(sys, @"WindowsPowerShell\v1.0\powershell.exe") && started[2].Arguments.StartsWith("-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand "), "install: PowerShell by its full path, no profile");
            Check(started[3].FileName == Path.Combine(sys, "schtasks.exe") && started[3].Arguments == "/delete /tn \"StarMaster (admin)\" /f", "install: the task is deleted by name");
            Check(Path.GetDirectoryName(started[2].WorkingDirectory) == Elevate.AdminRoot && started[2].EnvironmentVariables["TEMP"] == started[2].WorkingDirectory && !Directory.Exists(started[2].WorkingDirectory), "install: PowerShell's temp folder is an admin-only one, gone afterwards");
            foreach (ProcessStartInfo p in started) { SecurityTests.CleanEnvironment(p, "install, " + Path.GetFileName(p.FileName)); Check(!p.UseShellExecute && p.CreateNoWindow && p.WorkingDirectory.IndexOf(app, StringComparison.OrdinalIgnoreCase) < 0, "install: " + Path.GetFileName(p.FileName) + " is started directly, not from the player's folder"); }
            string ps = Encoding.Unicode.GetString(Convert.FromBase64String(started[2].Arguments.Substring(started[2].Arguments.LastIndexOf(' ') + 1)));
            Check(ps == ServiceSetup.FirewallScript(true, Path.Combine(app, "StarMaster.exe")), "install: the firewall script, for this copy");
            Check(ps.Contains("-DisplayName 'StarMaster Second Screen'") && ps.Contains("-Direction Inbound -Action Allow -Protocol TCP -LocalPort 8420 -RemoteAddress 'LocalSubnet','100.64.0.0/10','fd7a:115c:a1e0::/48' -Profile Any"), "firewall: this port, from the home network and Tailscale only");
            foreach (string line in ps.Split('\n')) foreach (string c in new string[] { "Import-Module", "Get-NetFirewallRule", "Get-NetFirewallApplicationFilter", "New-NetFirewallRule", "Remove-NetFirewallRule", "Where-Object" })
                for (int i = line.IndexOf(c); i >= 0; i = line.IndexOf(c, i + 1)) Check(i > 0 && line[i - 1] == '\\', "firewall: " + c + " is named with its module");
            Check(ps.Contains("$env:PSModulePath='" + sys) && ps.IndexOf("$env:PSModulePath='" + sys) < ps.IndexOf("Import-Module '" + sys) && ps.IndexOf("New-Net") < ps.IndexOf("Remove-Net"), "firewall: modules from System32 only; the new rule is there before the old ones go");
            string evil = ServiceSetup.FirewallScript(true, "C:\\a'; calc; '\u2019; calc; \u2018\\x.exe");
            Check(evil.Contains("$exe='C:\\a''; calc; ''\u2019\u2019; calc; \u2018\u2018\\x.exe'\n"), "firewall: quotes in the path can't end the text");

            Reset(); Is(ServiceSetup.RunInstall(me, app), NoFps, "install: doing it again is fine");
            Check(Log().StartsWith("check exe, get PresentMon-2.4.1-x64.exe, stop, configure, start") && Installed() == "service" && sv.Running && Left() == "service", "install: again: stopped only once the new files are good [" + Log() + "]");
        }
        static void Refused() {
            World(); task = true;
            Is(ServiceSetup.RunInstall("S-1-5-21-1-2-3-1001", app), ServiceSetup.Ran | ServiceSetup.ErrOtherUser, "refused: elevated as another account");
            Is(ServiceSetup.RunInstall("S-1-1-0)(A;;GA;;;WD", app), ServiceSetup.Ran | ServiceSetup.ErrOtherUser, "refused: something that is no user");
            Check(log.Count == 0 && !Directory.Exists(Elevate.AdminRoot) && task, "refused: and nothing was touched");
            SetAdmin(0); Is(ServiceSetup.RunInstall(me, app), ServiceSetup.Ran | ServiceSetup.ErrRights, "refused: not administrator"); Is(Rem(), ServiceSetup.Ran | ServiceSetup.ErrRights, "refused: removing, not administrator");
            Check(log.Count == 0 && task, "refused: and nothing was touched again");
            SetAdmin(1); Is(ServiceSetup.RunInstall(null, app), NoFps, "install: no user given = whoever runs it (the move)"); Check(started[1].Arguments.Contains(me), "install: and the address is theirs");

            foreach (string f in new string[] { ServiceInfo.Exe, @"lib\System.Memory.dll", @"lib\LibreHardwareMonitorLib.dll" }) {
                World(); task = true; File.AppendAllText(Path.Combine(app, f), "x");
                Is(ServiceSetup.RunInstall(me, app), ServiceSetup.Ran | ServiceSetup.ErrRefused, "refused: a changed " + f);
                Check(sv.Exe == null && Installed() == null && !log.Contains("configure") && Left() == "", "refused: no service, nothing left behind (" + f + ")"); Check(!task, "refused: the old task goes all the same (" + f + ")");
                World(); File.Delete(Path.Combine(app, f)); Is(ServiceSetup.RunInstall(me, app), ServiceSetup.Ran | ServiceSetup.ErrFiles, "refused: a missing " + f); Check(sv.Exe == null && Left() == "", "refused: nothing left behind (missing " + f + ")");
            }
            World(); ServiceSetup.RunInstall(me, app); File.WriteAllText(Path.Combine(app, ServiceInfo.Exe), "evil"); Reset();
            Is(ServiceSetup.RunInstall(me, app), ServiceSetup.Ran | ServiceSetup.ErrRefused, "refused: a changed file on a PC that has the service"); Check(Installed() == "service" && sv.Running && !log.Contains("stop"), "refused: the old one runs on");
            World(); File.WriteAllText(Path.Combine(app, "lib", "version.dll"), "x"); File.WriteAllText(Path.Combine(app, ServiceInfo.Exe + ".config"), "x"); ServiceSetup.RunInstall(me, app);
            Check(!File.Exists(In("service", "lib", "version.dll")) && !File.Exists(In("service", ServiceInfo.Exe + ".config")), "install: only the files we know are taken over");
            World(); string root = Elevate.AdminRoot; Elevate.AdminRoot = Path.Combine(app, ServiceInfo.Exe, "x"); int r = ServiceSetup.RunInstall(me, app); Elevate.AdminRoot = root;
            Is(r, ServiceSetup.Ran | ServiceSetup.ErrFiles | ServiceSetup.ErrFirewall, "refused: no admin-only folder -> no service"); Check(sv.Exe == null && !log.Contains("powershell"), "refused: and nothing that needs one is run");
        }
        // the player's folder changes under us: what is checked must be the copy, and the copy is what gets installed
        static void CopyThenCheck() {
            World(); ServiceSetup.CheckFile check = ServiceSetup.CheckExe; string access = null;
            ServiceSetup.CheckExe = delegate (string f, int v) {
                bool ok = check(f, v); access = Elevate.FolderTrouble(Path.GetDirectoryName(f)) + Elevate.FolderTrouble(Path.GetDirectoryName(Path.GetDirectoryName(f)));
                File.WriteAllText(Path.Combine(app, ServiceInfo.Exe), "evil"); foreach (string d in Directory.GetFiles(Path.Combine(app, "lib"))) File.WriteAllText(d, "evil");   // too late
                return ok;
            };
            try {
                Is(ServiceSetup.RunInstall(me, app), NoFps, "copy then check: swapping the originals during the check changes nothing");
                Check(checkedAt.StartsWith(Elevate.AdminRoot) && access == "", "copy then check: what is checked is in a folder only administrators can change");
                Check(Installed() == "service" && Elevate.Sha256Matches(In("service", "lib", ServiceSetup.Dlls[0]), ServiceSetup.Dlls[1]), "copy then check: the checked files are the installed ones");
            } finally { ServiceSetup.CheckExe = check; }
        }
        static void Update() {
            World(); ServiceSetup.RunInstall(me, app); string pm = In("service", "PresentMon.exe");
            File.WriteAllText(pm, "tampered"); File.WriteAllText(In("service", "stray.dll"), "x"); Reset(); online = null;
            Is(ServiceSetup.RunInstall(me, app), NoFps, "update: a PresentMon with the wrong hash isn't taken over"); Check(!File.Exists(pm) && !File.Exists(In("service", "stray.dll")), "update: nothing of the old folder stays");
            // a service folder that isn't ours any more
            Open(In("service")); File.WriteAllText(In("service", "planted.dll"), "x"); Reset();
            Is(ServiceSetup.RunInstall(me, app), NoFps, "update: a service folder that others can write to"); Check(log[0] == "stop" && Elevate.FolderTrouble(In("service")) == "" && !File.Exists(In("service", "planted.dll")) && sv.Running, "update: is put aside and made again");
            string target = Path.Combine(dir, "elsewhere" + worlds); Directory.CreateDirectory(target); File.WriteAllText(Path.Combine(target, "mine"), "x"); Directory.Delete(In("service"), true);
            if (Junction(In("service"), target)) { Is(ServiceSetup.RunInstall(me, app), NoFps, "update: a link in its place"); Check(Elevate.FolderTrouble(In("service")) == "" && Directory.GetFileSystemEntries(target).Length == 1, "update: the link goes, what it points to is not touched"); }
        }
        static void Broken() {
            World(); sv.Fail = "configure";
            Is(ServiceSetup.RunInstall(me, app), NoFps | ServiceSetup.ErrService, "broken: Windows won't make the service"); Check(sv.Exe == null && Installed() == null && Left() == "", "broken: then there is none at all [" + Left() + "]");
            World(); sv.Fail = "start"; Is(ServiceSetup.RunInstall(me, app), NoFps | ServiceSetup.ErrService, "broken: it doesn't start");
            sv.Fail = ""; Is(ServiceSetup.RunInstall(me, app), NoFps, "broken: and the next setup puts it right"); Check(sv.Running, "broken: running then");
            foreach (string f in new string[] { "stop", "configure" }) {
                World(); ServiceSetup.RunInstall(me, app); File.WriteAllText(In("service", "old one"), "x"); sv.Fail = f; Reset();
                Is(ServiceSetup.RunInstall(me, app), NoFps | ServiceSetup.ErrService, "broken: an update fails at " + f); Check(File.Exists(In("service", "old one")) && Installed() == "service" && sv.Running && Left() == "service", "broken: the old service is back and running (" + f + ")");
            }
            World(); ServiceSetup.RunInstall(me, app); Reset();
            using (new FileStream(In("service", ServiceInfo.Exe), FileMode.Open, FileAccess.Read, FileShare.Read)) Is(ServiceSetup.RunInstall(me, app), NoFps | ServiceSetup.ErrService, "broken: the old files are in use"); Check(Installed() == "service" && sv.Running, "broken: the old service runs on");
            World(); ServiceSetup.RunInstall(me, app); Directory.Delete(In("service"), true); File.Delete(Path.Combine(app, ServiceInfo.Exe));
            Is(ServiceSetup.RunInstall(me, app), ServiceSetup.Ran | ServiceSetup.ErrFiles | ServiceSetup.ErrService, "broken: a service whose program is gone, and no new one"); Check(sv.Exe == null, "broken: is taken away");
            World(); onStart = delegate (ProcessStartInfo p) { return 1; }; task = true;
            Is(ServiceSetup.RunInstall(me, app), NoFps | ServiceSetup.ErrUrl | ServiceSetup.ErrFirewall | ServiceSetup.ErrTask, "broken: each of the other steps says so itself"); Check(sv.Running, "broken: the service runs all the same");
        }
        static void Old() {
            World(); Elevate.AdminRootReady(); File.WriteAllText(In("PresentMon.exe"), "old"); Directory.CreateDirectory(In("updates")); File.WriteAllText(In("updates", "StarMaster-Setup-1.exe"), "x");
            Directory.CreateDirectory(In("setup-1")); Directory.SetCreationTimeUtc(In("setup-1"), DateTime.UtcNow.AddDays(-1)); Directory.CreateDirectory(In("setup-2"));
            using (new FileStream(In("updates", "StarMaster-Setup-1.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) ServiceSetup.RunInstall(me, app);
            Check(!File.Exists(In("PresentMon.exe")) && !Directory.Exists(In("setup-1")) && Directory.Exists(In("setup-2")), "old: v228's PresentMon and a setup that was cut short are gone, a running one isn't");
            Check(Log().EndsWith("reboot StarMaster-Setup-1.exe, reboot updates"), "old: the installer that is still running goes at the next restart"); ServiceSetup.RunInstall(me, app); Check(!Directory.Exists(In("updates")), "old: or at the next setup");
        }
        static void PawnIo() {
            World(); pawn = false; online = "MZ swapped on the server";
            Is(ServiceSetup.RunInstall(me, app), NoFps | ServiceSetup.ErrPawnIo, "pawnio: a download with the wrong hash is an error"); Check(!log.Contains("PawnIO_setup") && log.Contains("get PawnIO_setup.exe") && Left() == "service", "pawnio: and never started, nothing left");
            Check(log.IndexOf("get PawnIO_setup.exe") < log.IndexOf("start"), "pawnio: the driver comes before the service starts");
            World(); pawn = false; online = null; Is(ServiceSetup.RunInstall(me, app), NoFps | ServiceSetup.ErrPawnIo, "pawnio: offline is an error"); Check(sv.Running, "pawnio: the service runs without it (FPS)");
            World(); ServiceSetup.RunInstall(me, app); Check(!log.Contains("get PawnIO_setup.exe"), "pawnio: there already -> not downloaded");
            World(); pawn = false; File.AppendAllText(Path.Combine(app, ServiceInfo.Exe), "x"); ServiceSetup.RunInstall(me, app); Check(!log.Contains("get PawnIO_setup.exe"), "pawnio: no service, no driver");
        }

        // ---- uninstall ----
        static void Remove() {
            World(); ServiceSetup.RunInstall(me, app); File.WriteAllText(In("PresentMon.exe"), "old"); task = true; Reset();
            Is(Rem(), Ok, "remove: all of it"); Check(Log() == "stop, delete, netsh, powershell, schtasks", "remove: in this order [" + Log() + "]");
            Check(sv.Exe == null && !task && !Directory.Exists(Elevate.AdminRoot), "remove: the service, the old task and the folder are gone");
            Check(started[0].Arguments == "http delete urlacl url=http://+:8420/", "remove: the web address"); foreach (ProcessStartInfo p in started) SecurityTests.CleanEnvironment(p, "remove, " + Path.GetFileName(p.FileName));
            string ps = Encoding.Unicode.GetString(Convert.FromBase64String(started[1].Arguments.Substring(started[1].Arguments.LastIndexOf(' ') + 1))); Check(ps == ServiceSetup.FirewallScript(false, null) && !ps.Contains("New-Net") && !ps.Contains("$exe") && ps.Contains("Remove-Net"), "remove: the firewall rule, no new one");
            Reset(); Is(Rem(), Ok, "remove: nothing there is fine"); Check(!log.Contains("stop"), "remove: no service to stop");

            // the exe is running, so Windows lets it be moved but not deleted: a real one, waiting for input
            World(); ServiceSetup.RunInstall(me, app); string exe = In("service", ServiceInfo.Exe); File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), exe, true);
            using (Process run = Process.Start(new ProcessStartInfo(exe, "/d /k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory })) {
                try {
                    Reset(); Is(Rem(), Ok, "remove: from the running service exe itself"); string left = Left();
                    Check(left.StartsWith("removed-") && left.EndsWith(".exe") && left.IndexOf(' ') < 0, "remove: only that exe is left, under a name nothing uses again [" + left + "]"); Check(Log().EndsWith("reboot " + left + ", reboot admin only"), "remove: and goes at the next restart");
                    Is(ServiceSetup.RunInstall(me, app), NoFps, "remove: a new install before that restart"); Check(sv.Running && Installed() == "service", "remove: isn't affected");
                } finally { try { run.Kill(); run.WaitForExit(); } catch { } }
            }
            World(); ServiceSetup.RunInstall(me, app); sv.Fail = "stop"; Reset(); Is(Rem(), ServiceSetup.Ran | ServiceSetup.ErrService, "remove: a service that won't stop"); Check(sv.Deleted && !task, "remove: is deleted all the same");
            World(); ServiceSetup.RunInstall(me, app); Open(In("service")); Reset(); Rem(); Check(Directory.Exists(In("service")), "remove: a folder others can change isn't deleted as administrator");
        }
    }
}
