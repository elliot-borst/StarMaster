// Tests for signing, elevation, setup. Part of StarMaster.Tests.exe (see build-installer.ps1), not of the app.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace StarMaster {
    // Nothing here shows a UAC prompt, starts an elevated process or touches the task scheduler: Elevate.StartProcess is
    // replaced for the whole run, and the stand-in only ever runs a harmless cmd or ping of this PC. Every file is in one temp folder.
    static class SecurityTests {
        static Action<bool, string> Check;
        static string dir;

        public static void Run(Action<bool, string> check) {
            Check = check;
            dir = Path.Combine(Path.GetTempPath(), "sm sec & test-" + Guid.NewGuid().ToString("N"));   // a space and an & on purpose
            Directory.CreateDirectory(dir);
            Func<ProcessStartInfo, Process> start = Elevate.StartProcess; string appData = Elevate.AppData, root = Elevate.AdminRoot; SecurityIdentifier sid = Elevate.AdminSid;
            try {
                Check(root == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "StarMaster") && sid.Value == "S-1-5-32-544", "admin folder: in Program Files, for Administrators");
                // the tests may not be running as admin, so here "only administrators" means "only whoever runs the tests"
                Elevate.AdminRoot = InDir("admin only"); Elevate.AdminSid = WindowsIdentity.GetCurrent().User;
                Elevate.StartProcess = Fake; Elevate.AppData = Path.Combine(dir, "app data");
                Signatures(); Versions(); Hashes(); Hop(); AdminFolder(); Tasks(); Helper(); Launch();
            } finally {
                Elevate.StartProcess = start; Elevate.AppData = appData; Elevate.AdminRoot = root; Elevate.AdminSid = sid; SetAdmin(-1);
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // ---- the stand-in for Process.Start ----
        static readonly List<ProcessStartInfo> started = new List<ProcessStartInfo>();
        static Func<ProcessStartInfo, int> onStart;   // exit code for this start; may throw like Windows does
        static Process Fake(ProcessStartInfo p) {
            started.Add(p);
            int exit = onStart == null ? 0 : onStart(p);
            return Real(p, "cmd.exe", "/d /c exit " + exit);
        }
        static Process Real(ProcessStartInfo p, string exe, string args) {   // a harmless Windows program, started the way p asks for
            ProcessStartInfo c = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args);
            c.UseShellExecute = false; c.CreateNoWindow = true; c.RedirectStandardOutput = p.RedirectStandardOutput; c.RedirectStandardError = p.RedirectStandardError;
            return Process.Start(c);
        }
        static void Expect(Func<ProcessStartInfo, int> f) { started.Clear(); onStart = f; }
        static void SetAdmin(int v) { typeof(Elevate).GetField("isAdmin", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, v); }
        static string InDir(string name) { return Path.Combine(dir, name); }
        static string Write(string name, byte[] b) { string f = InDir(name); File.WriteAllBytes(f, b); return f; }

        // ---- signatures ----
        static bool Embedded(string f) { try { X509Certificate.CreateFromSignedFile(f); return true; } catch { return false; } }
        // where a PE file's security directory entry (offset, size of the signature) is
        static int SecDir(byte[] b) {
            int opt = BitConverter.ToInt32(b, 0x3C) + 24;
            return opt + (BitConverter.ToUInt16(b, opt) == 0x20B ? 112 : 96) + 4 * 8;
        }
        static void Rejected(string file, string code, bool definite, string name) {
            string why; bool def; bool ok = Signing.VerifyOwnerSigned(file, out why, out def);
            Check(!ok && why.Contains(code) && def == definite, "signing: " + name + (ok || !why.Contains(code) || def != definite ? " [" + ok + ", " + why + ", definite " + def + "]" : ""));
        }
        static void Signatures() {
            // forged-owner.bin: an exe that does nothing, signed by a throwaway certificate with the owner's exact name, issued by
            // a home-made "Certum Code Signing 2021 CA". Every name the pin looks at is right; only Windows' trust check is not.
            byte[] forged = File.ReadAllBytes(Path.Combine("tests", "security", "forged-owner.bin"));
            string f = Write("forged owner.exe", forged);
            X509Certificate2 c = new X509Certificate2(X509Certificate.CreateFromSignedFile(f));
            string dn = c.SubjectName.Format(true);
            Check(Signing.IsOwnerCert(Signing.UniqueRdn(dn, "CN"), Signing.UniqueRdn(dn, "O"), Signing.UniqueRdn(dn, "L"), Signing.UniqueRdn(dn, "S"), Signing.UniqueRdn(dn, "C"), c.GetNameInfo(X509NameType.SimpleName, true)),
                "signing: the forged certificate copies every pinned name (and a real certificate's name reads back right)");
            Rejected(f, "0x800B010A", false, "owner's names on an untrusted certificate rejected");   // CERT_E_CHAINING: no trusted root

            int sec = SecDir(forged), sigAt = BitConverter.ToInt32(forged, sec);
            byte[] b = (byte[])forged.Clone(); b[0x200] ^= 1;
            Rejected(Write("tampered.exe", b), "0x80096010", true, "a file changed after signing is rejected for good");
            b = (byte[])forged.Clone(); Array.Clear(b, sec, 8); Array.Resize(ref b, sigAt);
            Rejected(Write("stripped.exe", b), "0x800B0100", true, "a file with its signature removed is rejected for good");
            b = (byte[])forged.Clone(); Array.Resize(ref b, sigAt + 100);
            Refused(Write("cut short.exe", b), "a download cut short in the signature is rejected");

            // someone else's valid signature
            string ms = null, bare = null;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), sys = Environment.SystemDirectory;
            foreach (string p in new string[] { Path.Combine(sys, "svchost.exe"), Path.Combine(sys, "kernel32.dll"), Path.Combine(win, "explorer.exe"), Path.Combine(win, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe") })
                if (ms == null && File.Exists(p) && Embedded(p)) ms = p;
            Check(ms != null, "signing: found a Microsoft-signed file to test with");
            if (ms != null) {
                Rejected(ms, "it is signed by \"Microsoft", true, "a valid Microsoft signature is not the owner's");
                b = File.ReadAllBytes(ms); b[b.Length / 4] ^= 1;
                Rejected(Write("ms tampered.exe", b), "0x80096010", true, "a tampered Microsoft file is rejected as tampered");
            }
            // most of System32 is signed through a catalog, not in the file itself: that must not count
            foreach (string n in new string[] { "cmd.exe", "where.exe", "hostname.exe", "notepad.exe" })
                if (bare == null && File.Exists(Path.Combine(sys, n)) && !Embedded(Path.Combine(sys, n))) bare = Path.Combine(sys, n);
            if (bare != null) Rejected(bare, "0x800B0100", true, "a catalog-signed Windows file has no signature of its own");

            Rejected(dir, "missing", false, "a folder is not an installer");
            Refused(Write("empty.exe", new byte[0]), "an empty download is rejected");
            Refused(Write("page.exe", Encoding.ASCII.GetBytes("<html>Sign in to the hotel Wi-Fi</html>")), "a web page saved as the installer is rejected");
            using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
                Rejected(f, "Windows rejected", false, "a file another program holds is rejected, but retried");
            Check(Signing.UniqueRdn(null, "CN") == null, "signing: no name at all is null");
            Check(Signing.UniqueRdn("OCN=x\r\ncn=y\r\n", "CN") == null, "signing: only the exact attribute name counts");
            Check(Signing.UniqueRdn("  CN=x\n", "CN") == "x", "signing: indented lines are read");
            Check(!Signing.IsOwnerCert("open source developer elliot borst", Signing.OwnerO, Signing.OwnerL, Signing.OwnerS, Signing.OwnerC, "Certum CA"), "signing: the name's upper / lower case must match");
            Check(!Signing.IsOwnerCert(Signing.OwnerCN, Signing.OwnerO, Signing.OwnerL, Signing.OwnerS, Signing.OwnerC, "Certumish CA") && !Signing.IsOwnerCert(Signing.OwnerCN, Signing.OwnerO, Signing.OwnerL, Signing.OwnerS, Signing.OwnerC, null), "signing: an issuer that only looks like Certum rejected");
        }
        // no fixed Windows error code for these, so only that they are rejected, with a reason
        static void Refused(string file, string name) { string why; bool def; Check(!Signing.VerifyOwnerSigned(file, out why, out def) && why.StartsWith("Windows rejected its signature"), "signing: " + name); }

        // ---- the installer's own version ----
        static void Versions() {
            string f = InDir("forged owner.exe"), why; bool def;   // its product name is padded with spaces, like Inno Setup's; version 999
            int[] v999 = WholeVersion.Parse("v999"), run = WholeVersion.Parse("226");
            Check(Signing.VerifyInstallerVersion(f, v999, run, out why, out def) && why == "", "update: version read from the file, padded product name accepted");
            Check(!Signing.VerifyInstallerVersion(f, WholeVersion.Parse("v998"), run, out why, out def) && def && why.Contains("999"), "update: file's version isn't the release's -> blocked");
            Check(!Signing.VerifyInstallerVersion(f, v999, v999, out why, out def) && def, "update: file no newer than this copy -> blocked");
            Check(!Signing.VerifyInstallerVersion(f, v999, WholeVersion.Parse("1000"), out why, out def) && def, "update: file older than this copy -> blocked");
            Check(!Signing.VerifyInstallerVersion(Path.Combine(Environment.SystemDirectory, "kernel32.dll"), v999, run, out why, out def) && def, "update: another product's file -> blocked");
            Check(!Signing.VerifyInstallerVersion(Write("plain.exe", new byte[] { 0x4D, 0x5A }), v999, run, out why, out def) && def, "update: a file with no version info -> blocked");
            Check(!Signing.VerifyInstallerVersion(InDir("gone.exe"), v999, run, out why, out def) && !def && why.Length > 0, "update: a vanished file is retried");
            using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(!Signing.VerifyInstallerVersion(f, v999, run, out why, out def) && !def && why.StartsWith("couldn't read its version"), "update: a file another program holds is retried");
            using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                Check(!Signing.VerifyInstallerVersion(f, v999, run, out why, out def) && !def, "update: a file another program is writing to is retried");
            using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(Signing.VerifyInstallerVersion(f, v999, run, out why, out def), "update: a file another program only reads is fine");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "0.0.0.0", v999, run, out why) && why.Contains("no version"), "update: version 0 is no version");
            Check(!Signing.InstallerMatchesRelease("StarMaster", null, v999, run, out why), "update: missing version rejected");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "999.0.0.0", null, run, out why) && !Signing.InstallerMatchesRelease("StarMaster", "999.0.0.0", v999, null, out why), "update: unknown tag or running version rejected");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "168.0.0.0", WholeVersion.Parse("v168"), WholeVersion.Parse("1"), out why) && why.Contains("older than v169"), "update: below the minimum, the reason says so");
        }

        static void Hashes() {
            string f = Write("abc.bin", Encoding.ASCII.GetBytes("abc"));
            const string Abc = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
            Check(!Elevate.Sha256Matches(f, null), "sha256: no expected hash rejected");
            Check(!Elevate.Sha256Matches(f, Abc.Substring(0, 62)) && !Elevate.Sha256Matches(f, Abc + "00") && !Elevate.Sha256Matches(f, " " + Abc), "sha256: part of the hash, or more than it, rejected");
            File.AppendAllText(f, "d");
            Check(!Elevate.Sha256Matches(f, Abc), "sha256: one more byte rejected");
            Check(!Elevate.Sha256Matches(f, Elevate.PawnIoSha256), "sha256: not the pinned PawnIO setup");
            File.WriteAllText(f, "abc");
            using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)) Check(!Elevate.Sha256Matches(f, Abc), "sha256: a file that can't be read is rejected");
            Check(Elevate.Sha256Matches(f, Abc), "sha256: and accepted once it can");
        }

        // ---- the hop file ----
        static string HopWith(string text) { File.WriteAllText(InDir("hop.txt"), text); return Elevate.ReadHop(dir); }
        static void Hop() {
            long now = DateTime.UtcNow.Ticks;
            Check(HopWith(now + "\nhandover --minimized\r\n") == "handover --minimized", "hop: a fresh file is read, line ends trimmed");
            Check(HopWith((now - TimeSpan.FromSeconds(61).Ticks) + "\nhandover") == "" && !File.Exists(InDir("hop.txt")), "hop: a stale file is ignored and deleted");
            Check(HopWith((now + TimeSpan.FromHours(1).Ticks) + "\nhandover") == "", "hop: a file from the future is ignored");
            foreach (string bad in new string[] { "", "\n", "handover", "handover --minimized\nhandover", now.ToString(), "99999999999999999999999\nhandover", "-1\nhandover", "\nhandover", now + ".5\nhandover" })
                Check(HopWith(bad) == "" && !File.Exists(InDir("hop.txt")), "hop: malformed file ignored and deleted (" + bad.Replace("\n", "|") + ")");
            Elevate.WriteHop(dir, "a \"b c\" & d");
            Check(Elevate.ReadHop(dir) == "a \"b c\" & d", "hop: quotes and spaces survive");
            Elevate.WriteHop(dir, ""); Check(File.Exists(InDir("hop.txt")) && Elevate.ReadHop(dir) == "", "hop: no arguments");
            File.WriteAllText(InDir("hop.txt"), now + "\nhandover");
            using (new FileStream(InDir("hop.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(Elevate.ReadHop(dir) == "", "hop: a file that can't be deleted (so could be used twice) is ignored");
            File.Delete(InDir("hop.txt"));
            Elevate.WriteHop(InDir("no such folder"), "x");
            Check(Elevate.ReadHop(InDir("no such folder")) == "", "hop: a folder that isn't there is no error");
            long s60 = TimeSpan.FromSeconds(60).Ticks;
            Check(Elevate.ParseHopAge(now, now) && Elevate.ParseHopAge(now - s60 + 1, now) && !Elevate.ParseHopAge(now - s60, now), "hop: trusted for just under 60 s");
            Check(!Elevate.ParseHopAge(long.MinValue, now) && !Elevate.ParseHopAge(long.MaxValue, now) && !Elevate.ParseHopAge(0, now), "hop: absurd times ignored");
        }

        // ---- the admin task ----
        // "" when this folder is new, straight under AdminRoot, and only SYSTEM and AdminSid can get in, whoever owns a file in it
        static string NotAdminOnly(string folder) {
            if (Path.GetDirectoryName(folder) != Elevate.AdminRoot) return "it is " + folder;
            DirectorySecurity s = Directory.GetAccessControl(folder);
            if (!s.AreAccessRulesProtected) return "it takes over its parent's access";
            if (!s.GetOwner(typeof(SecurityIdentifier)).Equals(Elevate.AdminSid)) return "its owner is " + s.GetOwner(typeof(SecurityIdentifier));
            int full = 0;
            foreach (FileSystemAccessRule r in s.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
                bool inherits = r.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit) && r.PropagationFlags == PropagationFlags.None;
                if (r.AccessControlType != AccessControlType.Allow || !inherits) return "an unexpected rule for " + r.IdentityReference;
                if (r.IdentityReference.Value == "S-1-3-4") { if ((r.FileSystemRights & ~(FileSystemRights.ReadPermissions | FileSystemRights.Synchronize)) != 0) return "its owner can do too much"; }
                else if (r.FileSystemRights == FileSystemRights.FullControl && (r.IdentityReference.Value == "S-1-5-18" || r.IdentityReference.Equals(Elevate.AdminSid))) full++;
                else return r.IdentityReference + " has " + r.FileSystemRights;
            }
            return full == 2 ? "" : full + " full-access rules";
        }
        static int AdminFolders() { return Directory.Exists(Elevate.AdminRoot) ? Directory.GetFileSystemEntries(Elevate.AdminRoot).Length : 0; }
        static void AdminFolder() {
            string a = Elevate.NewAdminFolder(), b = Elevate.NewAdminFolder(), bad = NotAdminOnly(a);
            Check(bad == "", "admin folder: only SYSTEM and administrators can get in" + (bad == "" ? "" : " [" + bad + "]"));
            Check(a != b && Path.GetFileName(a).Length >= 32, "admin folder: a new name nobody can guess each time");
            string f = Path.Combine(a, "x"); File.WriteAllText(f, "x"); bool open = false;
            foreach (FileSystemAccessRule r in File.GetAccessControl(f).GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (r.IdentityReference.Value != "S-1-5-18" && r.IdentityReference.Value != "S-1-3-4" && !r.IdentityReference.Equals(Elevate.AdminSid)) open = true;
            Check(!open, "admin folder: a file in it is just as closed");
            Elevate.DropFolder(a); Elevate.DropFolder(b); Elevate.DropFolder(a); Elevate.DropFolder(null);
            Check(AdminFolders() == 0, "admin folder: removed with what's in it");

            // the real rule, for real Administrators: made as asked when we are admin, refused (not made some other way) when we aren't
            SecurityIdentifier me = Elevate.AdminSid; string made = null;
            try {
                Elevate.AdminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                try { made = Elevate.NewAdminFolder(); } catch (Exception) { }
                SetAdmin(-1); bool admin = Elevate.IsAdmin(); bad = made == null ? "" : NotAdminOnly(made);
                Check((made != null) == admin && bad == "" && (admin || AdminFolders() == 0), "admin folder: only an administrator can make one" + (bad == "" ? "" : " [" + bad + "]"));
                Elevate.DropFolder(made);
            } finally { Elevate.AdminSid = me; }
            foreach (string r in new string[] { "", "StarMaster", Path.Combine(InDir("abc.bin"), "x") }) {   // Windows didn't say where Program Files is; a file is in the way
                string old = Elevate.AdminRoot; bool threw = false; Elevate.AdminRoot = r;
                try { Elevate.NewAdminFolder(); } catch (Exception) { threw = true; } finally { Elevate.AdminRoot = old; }
                Check(threw, "admin folder: nowhere to put it is an error (" + Path.GetFileName(r) + ")");
            }
        }
        // what a started program gets: only what Windows itself needs, nothing the user can set
        internal static void CleanEnvironment(ProcessStartInfo p, string name) {
            string sys = Environment.SystemDirectory; System.Collections.Specialized.StringDictionary e = p.EnvironmentVariables; string bad = "";
            foreach (string k in e.Keys) if (Array.IndexOf(new string[] { "systemroot", "windir", "systemdrive", "os", "comspec", "pathext", "path", "psmodulepath", "temp", "tmp", "programfiles", "programw6432", "programfiles(x86)", "commonprogramfiles", "commonprogramw6432", "programdata", "allusersprofile", "processor_architecture", "number_of_processors" }, k.ToLowerInvariant()) < 0) bad += " " + k;
            Check(bad == "" && e["PSModulePath"] == Path.Combine(sys, @"WindowsPowerShell\v1.0\Modules") && e["PATH"].StartsWith(sys + ";") && e["PATH"].IndexOf("Users", StringComparison.OrdinalIgnoreCase) < 0, name + ": started without anything of the user's environment" + (bad == "" ? "" : " [" + bad + "]"));
        }
        static void Tasks() {
            Expect(null); Check(Elevate.RunTask() && started[0].Arguments == "/run /tn \"StarMaster (admin)\"", "task: started by name");
            Check(started[0].FileName == Path.Combine(Environment.SystemDirectory, "schtasks.exe") && !started[0].UseShellExecute && started[0].CreateNoWindow && started[0].Verb == "", "task: schtasks is run by its full path, no window, no prompt of its own");
            CleanEnvironment(started[0], "task");
            Func<bool> check = Elevate.TaskCheck; bool there = true; Elevate.TaskCheck = delegate { return there; };
            try {
                Expect(delegate { there = false; return 0; });
                Check(Elevate.DeleteTask() && started.Count == 1 && started[0].Arguments == "/delete /tn \"StarMaster (admin)\" /f", "task: deleted by name, without a question");
                Expect(null); Check(Elevate.DeleteTask() && started.Count == 0, "task: nothing to delete is fine");
                there = true; Expect(null); Check(!Elevate.DeleteTask(), "task: only gone when Windows says it is gone");
            } finally { Elevate.TaskCheck = check; }
            Expect(delegate { return 1; }); Check(!Elevate.RunTask(), "task: missing task -> false, so the normal copy carries on");
            Expect(delegate { throw new System.ComponentModel.Win32Exception(2); }); Check(!Elevate.RunTask(), "task: schtasks missing -> false");

            Func<ProcessStartInfo, Process> fake = Elevate.StartProcess; Process hung = null; int ms = Elevate.SchtasksMs;
            try {
                Check(ms == 15000, "task: schtasks gets 15 s");
                Elevate.SchtasksMs = 300;
                Elevate.StartProcess = delegate (ProcessStartInfo p) { Process r = Real(p, "ping.exe", "-n 9 127.0.0.1"); hung = Process.GetProcessById(r.Id); return r; };   // says little, takes 8 s
                Stopwatch w = Stopwatch.StartNew(); bool ok = Elevate.RunTask();
                Check(!ok && w.ElapsedMilliseconds < 5000, "task: a hung schtasks is given up on" + (w.ElapsedMilliseconds < 5000 ? "" : " [" + w.ElapsedMilliseconds + " ms]"));
                Check(hung.WaitForExit(2000), "task: and ended");
                Elevate.SchtasksMs = 15000;
                Elevate.StartProcess = delegate (ProcessStartInfo p) { return Real(p, "cmd.exe", "/d /c for /l %i in (1,1,1500) do @echo " + new string('x', 100) + " 1>&2"); };   // 150 KB, more than a pipe holds
                w.Restart(); Check(Elevate.RunTask() && w.ElapsedMilliseconds < 14000, "task: a lot of output doesn't stall it");
            } finally { Elevate.StartProcess = fake; Elevate.SchtasksMs = ms; }
        }

        // ---- the normal half: ask for the elevated helper ----
        static void Helper() {
            Expect(delegate { return 5; });
            Check(Elevate.RunElevated(@"C:\a b\StarMaster.exe", "--x y") == 5, "helper: its exit code comes back");
            ProcessStartInfo p = started[0];
            Check(p.FileName == @"C:\a b\StarMaster.exe" && p.Verb == "runas" && p.UseShellExecute && p.Arguments == "--x y", "helper: this copy, through the UAC prompt");
            Check(Elevate.SetupArgs() == "--elevated-setup " + WindowsIdentity.GetCurrent().User.Value, "helper: told who asked");
            Expect(delegate { throw new System.ComponentModel.Win32Exception(1223); });
            Check(Elevate.RunElevated("x.exe", "") == -1, "helper: prompt declined -> -1");
        }

        // ---- opening pages and programs, never as admin ----
        static void Launch() {
            const string Url = "http://localhost:8420/editor/?a=1&b=2";
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            SetAdmin(0); Expect(null); Elevate.OpenUrl(Url);
            Check(started.Count == 1 && started[0].FileName == Url && started[0].Arguments == "" && started[0].UseShellExecute, "open: a normal copy opens the address itself");
            SetAdmin(1); Expect(null); Elevate.OpenUrl(Url);
            Check(started.Count == 1 && started[0].FileName == explorer && started[0].Arguments == "\"" + Url + "\"", "open: an elevated copy hands the address to Explorer");
            Expect(delegate { throw new System.ComponentModel.Win32Exception(1155); }); Elevate.OpenUrl(Url);
            Check(started.Count == 1, "open: no browser is no crash");

            string[] vars = { "ProgramFiles(x86)", "ProgramFiles", "LocalAppData" }; string[] old = new string[3];
            for (int i = 0; i < 3; i++) { old[i] = Environment.GetEnvironmentVariable(vars[i]); }
            try {
                for (int i = 0; i < 3; i++) Environment.SetEnvironmentVariable(vars[i], i == 0 ? null : InDir("pf" + i));
                SetAdmin(0); Expect(null); Elevate.OpenApp(Url);
                Check(started.Count == 1 && started[0].FileName == Url, "app window: no Edge or Chrome -> a normal tab");
                string chrome = InDir(@"pf1\Google\Chrome\Application\chrome.exe"), edge = InDir(@"pf2\Microsoft\Edge\Application\msedge.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(edge)); File.WriteAllText(edge, "");
                Expect(null); Elevate.OpenApp(Url);
                Check(started.Count == 1 && started[0].FileName == edge && started[0].Arguments == Elevate.AppArgs(Url, Elevate.AppData), "app window: a normal copy starts the browser itself");
                Directory.CreateDirectory(Path.GetDirectoryName(chrome)); File.WriteAllText(chrome, "");
                Expect(null); Elevate.OpenApp(Url);
                Check(started[0].FileName == chrome, "app window: one installed for everybody comes first");
                Expect(delegate (ProcessStartInfo p) { if (p.FileName == chrome) throw new System.ComponentModel.Win32Exception(5); return 0; }); Elevate.OpenApp(Url);
                Check(started.Count == 2 && started[1].FileName == Url, "app window: the browser won't start -> a normal tab");
                SetAdmin(1); Expect(null); Elevate.OpenApp(Url);
                string lnk = Path.Combine(Elevate.AppData, "StarMaster bindings.lnk");
                Check(started.Count == 1 && started[0].FileName == explorer && started[0].Arguments == "\"" + lnk + "\"" && File.Exists(lnk), "app window: an elevated copy never starts the browser, Explorer opens a shortcut");
            } finally { for (int i = 0; i < 3; i++) Environment.SetEnvironmentVariable(vars[i], old[i]); }

            SetAdmin(-1); bool a = Elevate.IsAdmin();
            Check(a == new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator) && a == Elevate.IsAdmin(), "admin: Windows is asked once, the answer kept");
        }
    }
}
