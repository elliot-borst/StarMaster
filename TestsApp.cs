// Tests for the app itself: StarMaster.cs, GameSettingsUi.cs, VoiceAlertsUi.cs and Sensors.cs. Run with tests\app.ps1.
// Built from all of the app's sources plus this file. The window is built and laid out but never shown: Seam.Headless keeps it
// away from the keyboard, the network, the tray, other programs and the player's real files. Everything lives in a temp folder.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;

namespace StarMaster {
    static class AppTests {
        static int failed, passed;
        static string root;      // everything these tests write
        static string runKey;    // a throwaway key instead of Windows' Run key

        [STAThread]
        static int Main() {
            Console.OutputEncoding = Encoding.UTF8;
            string lib = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\lib");
            AppDomain.CurrentDomain.AssemblyResolve += delegate (object s, ResolveEventArgs e) {
                string p = Path.Combine(lib, new AssemblyName(e.Name).Name + ".dll"); return File.Exists(p) ? Assembly.LoadFrom(p) : null;
            };
            Seam.Headless = true;   // before anything else
            ThreadPool.SetMinThreads(16, 16);
            root = Path.Combine(Path.GetTempPath(), "StarMasterAppTests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root);
            runKey = @"Software\StarMasterTest-" + Guid.NewGuid().ToString("N");
            try {
                foreach (MethodInfo m in typeof(AppTests).GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Where(x => x.Name.StartsWith("Test"))) {
                    try { NoWindows(); m.Invoke(null, null); }
                    catch (Exception ex) { Exception i = ex.InnerException ?? ex; Check(m.Name + " threw " + i, false); }
                }
            } finally {
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(runKey, false); } catch { }
                for (int i = 0; i < 10; i++) try { if (Directory.Exists(root)) Directory.Delete(root, true); break; } catch { Thread.Sleep(100); }
            }
            Check("the temp folder is cleaned up", !Directory.Exists(root));
            if (failed == 0) Console.WriteLine("OK  " + passed + " tests passed"); else Console.WriteLine("FAILED  " + failed + " of " + (failed + passed));
            Environment.Exit(failed == 0 ? 0 : 1); return 0;
        }

        // Windows locks a style's colours the first time it is used, and ApplyTheme recolours the shared ones in place
        static void TestStylesLeaveThemeColoursFree() {
            Ui.ToolTipStyle().Seal(); Ui.FocusRing(4);
            foreach (Theme t in Ui.Themes) { string err = null; try { Ui.ApplyTheme(t); } catch (Exception e) { err = e.Message; } Eq("theme " + t.Name + " still applies after a tooltip", err, null); }
            Ui.ApplyTheme(Ui.Themes[0]);
        }

        // ---------- helpers ----------
        static void Check(string what, bool ok) { if (ok) passed++; else { failed++; Console.WriteLine("FAIL  " + what); } }
        static void Eq(string what, object got, object want) { if (Equals(got, want)) passed++; else { failed++; Console.WriteLine("FAIL  " + what + ": got <" + got + ">, want <" + want + ">"); } }
        static void Has(string what, string got, string part) { Check(what + ": <" + got + "> has <" + part + ">", got != null && got.Contains(part)); }

        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static FieldInfo Fi(object o, string name) {
            Type t = o as Type ?? o.GetType(); for (; t != null; t = t.BaseType) { FieldInfo f = t.GetField(name, All); if (f != null) return f; }
            throw new Exception("no field " + name);
        }
        static object F(object o, string name) { return Fi(o, name).GetValue(o is Type ? null : o); }
        static T F<T>(object o, string name) { return (T)F(o, name); }
        static void Set(object o, string name, object v) { Fi(o, name).SetValue(o is Type ? null : o, v); }
        static object Call(object o, string name, params object[] a) {
            Type t = o as Type ?? o.GetType(); MethodInfo m = null;
            for (; t != null && m == null; t = t.BaseType) m = t.GetMethods(All | BindingFlags.DeclaredOnly).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == a.Length);
            if (m == null) throw new Exception("no method " + name + "/" + a.Length);
            try { return m.Invoke(o is Type ? null : o, a); } catch (TargetInvocationException e) { throw new Exception(name + ": " + e.InnerException, e.InnerException); }
        }
        static string Txt(object o, string field) { return F<TextBlock>(o, field).Text; }

        // run what the window queued, until cond holds
        static void Pump() {
            DispatcherFrame f = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { f.Continue = false; }));
            Dispatcher.PushFrame(f);
        }
        static bool Wait(Func<bool> cond, int ms = 8000) {
            int t = Environment.TickCount;
            while (true) { Pump(); if (cond()) return true; if (unchecked(Environment.TickCount - t) > ms) return false; Thread.Sleep(5); }
        }
        static void Until(string what, Func<bool> cond) { Check(what, Wait(cond)); }
        static void NoWindows() {   // a visible window would mean the safety switch leaks
            foreach (PresentationSource s in PresentationSource.CurrentSources) Check("no real window was made", false);
        }

        static IEnumerable<DependencyObject> Tree(DependencyObject o) {
            yield return o;
            ScrollViewer sv = o as ScrollViewer;
            if (sv != null) { DependencyObject c = sv.Content as DependencyObject; if (c != null) foreach (DependencyObject d in Tree(c)) yield return d; yield break; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) foreach (DependencyObject d in Tree(VisualTreeHelper.GetChild(o, i))) yield return d;
        }
        static void Up(UIElement e) {
            // a click on a list opens a real window, so that is never sent
            for (DependencyObject d = e; d != null; d = VisualTreeHelper.GetParent(d)) if (d is Dropdown && F<StackPanel>(d, "list").Children.Count > 0) throw new Exception("that would open a list");
            e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });   // WPF turns this into MouseLeftButtonUp on each element above, as with a real mouse
        }
        static void Hover(UIElement e) {
            e.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
            e.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
        }
        static TextBlock Label(DependencyObject o, string text) {
            TextBlock t = Tree(o).OfType<TextBlock>().FirstOrDefault(x => x.Text == text) ?? Tree(o).OfType<TextBlock>().FirstOrDefault(x => x.Text.Trim() == text);
            if (t == null) throw new Exception("no text '" + text + "'"); return t;
        }
        // a click on that text goes to whatever listens above it, as with a real mouse
        static void Click(DependencyObject o, string text) {
            Border btn = Tree(o).OfType<Border>().FirstOrDefault(b => !(b is Dropdown) && b.Child is TextBlock && ((TextBlock)b.Child).Text == text);
            Up(btn != null ? (UIElement)btn : Label(o, text));
        }
        static bool IsToggle(DependencyObject d) {
            Border b = d as Border; return b != null && b.Uid == "switch" && b.Tag is bool[];
        }
        static Border Switch(DependencyObject o, string label) {   // the switch in the same row as this label
            DependencyObject d = Label(o, label);
            while (true) { Border t = Tree(d).FirstOrDefault(IsToggle) as Border; if (t != null) return t; d = VisualTreeHelper.GetParent(d); if (d == null) throw new Exception("no switch beside " + label); }
        }
        static bool On(Border toggle) { return ((bool[])toggle.Tag)[0]; }
        static void Choose(Dropdown d, string item) {
            foreach (Border b in F<StackPanel>(d, "list").Children) if (((TextBlock)b.Child).Text == item) { Hover(b); Up(b); return; }
            throw new Exception("no choice '" + item + "'");
        }
        static string[] Items(Dropdown d) { return F<StackPanel>(d, "list").Children.Cast<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray(); }
        static void Slide(MonSlider s, int pct) { Call(s, "Apply", pct, true); }
        // reads a file the window may be writing right now, without getting in its way
        static string Read(string p) { for (int i = 0; ; i++) try { using (StreamReader r = new StreamReader(new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) return r.ReadToEnd(); } catch (IOException) { if (i > 50) throw; Thread.Sleep(10); } }
        static void Write(string p, string text, Encoding e = null) { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, text, e ?? new UTF8Encoding(false)); }

        const string Maps = "<ActionMaps>\r\n <ActionProfiles version=\"1\" profileName=\"default\">\r\n  <actionmap name=\"spaceship_movement\">\r\n   <action name=\"v_toggle_landing_system\"><rebind input=\"kb1_g\"/></action>\r\n  </actionmap>\r\n </ActionProfiles>\r\n</ActionMaps>\r\n";
        const string Attrs = "<Attributes Version=\"40\">\r\n <Attr name=\"Width\" value=\"3840\"/>\r\n <Attr name=\"Height\" value=\"2160\"/>\r\n <Attr name=\"SysSpec_Fog\" value=\"2\"/>\r\n <Attr name=\"FOV\" value=\"60\"/>\r\n <Attr name=\"Other\" value=\"keep me\"/>\r\n</Attributes>\r\n";
        const string Ini = "a=1\r\nvehicle_NameAEGS_Gladius=Aegis Gladius\r\nvehicle_NameAEGS_Gladius_short=Gladius\r\nvehicle_NameRSI_Aurora,P=RSI Aurora\r\nitem_NameGUN_S3=Big Gun\r\nitem_NameGUN_S3_short=Gun\r\n";

        // a fake PC: config, Star Citizen folder, shader cache, backups. Keep it inside `using`.
        class World : IDisposable {
            static int n;
            public readonly string Dir, Sc, Cache, Backups;
            public readonly List<string> Opened = new List<string>(), Pressed = new List<string>(), Asked = new List<string>();
            public MainWindow W; public int Starts; public readonly List<ScreenNets.Net> Nets = new List<ScreenNets.Net>();
            public World(string config = "", bool game = true) {
                Dir = Path.Combine(root, "w" + ++n); Sc = Path.Combine(Dir, "sc"); Cache = Path.Combine(Dir, "cache"); Backups = Path.Combine(Dir, "bindbackups");
                Directory.CreateDirectory(Dir);
                Seam.Headless = true; Seam.Dir = Dir; Seam.Title = ""; Seam.Process = ""; Seam.Folder = null; Seam.GameRunning = false; Seam.Installed = false; Seam.TelemetryEnv = false; Seam.Stream = false; Seam.Overlay = false;
                Seam.RunKey = runKey;
                Seam.Get = delegate (string u) { lock (Asked) Asked.Add(u); throw new WebException("offline", WebExceptionStatus.NameResolutionFailure); };
                Seam.Download = delegate (string u, string f) { lock (Asked) Asked.Add(u); throw new WebException("offline", WebExceptionStatus.ConnectFailure); };
                Seam.Open = delegate (string u) { Opened.Add(u); };
                Seam.Press = delegate (byte[] m, byte k) { lock (Pressed) Pressed.Add(string.Join("+", m.Select(b => b.ToString("X2")).Concat(new[] { k.ToString("X2") }))); };
                Renderer.Root = Cache; BindsServer.HomeRoot = delegate { return Path.Combine(Dir, "Bindings"); }; BindsServer.ICloudRoot = delegate { return Path.Combine(Dir, "icloud"); };
                BindBackups.Root = null;   // the window sets its own
                BackupOps.Root = Path.Combine(Dir, "Backups"); BindsEdit.GameRunning = delegate { return Seam.GameRunning; };
                Updater.BlockedTag = null; Updater.LastError = ""; Updater.LastDownloadError = ""; Updater.LastDownloadDefinite = false; LiveState.Connected = false;
                ScreenNets.Reset(); ScreenNets.Adapters = delegate { return Nets.ToList(); }; ScreenNets.Identify = delegate { }; MainWindow.ScreenStart = delegate { Starts++; };   // never this PC's networks or the real port
                if (game) {
                    Write(P("LIVE", Keybinds.Rel), Maps); Write(P("LIVE", GameSettings.Rel), Attrs); Write(P("LIVE", @"data\Localization\english\global.ini"), Ini, new UTF8Encoding(true));
                    Write(P("LIVE", "user.cfg"), "r_foo = 1\r\n"); Write(P("LIVE", "build_manifest.id"), "{ \"Data\": { \"Branch\": \"sc-alpha-5.0\" } }"); Directory.CreateDirectory(P("HOTFIX", "user"));
                }
                if (config != null) File.WriteAllText(Cfg, "starstrings_root=" + Sc + "\r\nbind_backups=" + Backups + "\r\nmon_fps=0\r\nmon_overlay=0\r\nmigr_hotkey_right=1\r\nspawn_done=\r\n" + config);
            }
            public string Cfg { get { return Path.Combine(Dir, "config.txt"); } }
            public string P(string channel, string rel) { return Path.Combine(Sc, channel, rel); }
            public World Open() { W = new MainWindow(); return this; }
            public MainWindow Reopen() { return W = new MainWindow(); }
            public DependencyObject Card { get { return F<Border>(W, "overlayCard").Child; } }
            public bool Dialog { get { return F<Grid>(W, "overlayHost").Visibility == Visibility.Visible; } }
            public string DialogText { get { return string.Join("\n", Tree(Card).OfType<TextBlock>().Select(t => t.Text)); } }
            public string Conf(string key) { return File.ReadAllLines(Cfg).Where(l => l.StartsWith(key + "=")).Select(l => l.Substring(key.Length + 1)).FirstOrDefault(); }
            public void Dispose() {
                if (W != null) { F<DispatcherTimer>(W, "timer").Stop(); F<DispatcherTimer>(W, "gsTimer").Stop(); }
                Pump(); Seam.GameRunning = false; LiveState.Connected = false; Ui.ApplyTheme(Ui.Themes[0]);
            }
        }

        // ---------- updater ----------
        static string Release(string tag, params string[] assets) {
            return "{\"html_url\": \"https://example.test/r/" + tag + "\", \"tag_name\": \"" + tag + "\", \"assets\": [" + string.Join(",", assets.Select(a => "{\"browser_download_url\": \"https://example.test/" + a + "\"}")) + "]}";
        }
        static WebException Http(int status) {
            HttpWebResponse r = (HttpWebResponse)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(HttpWebResponse)); Set(r, "m_StatusCode", (HttpStatusCode)status);
            return new WebException("http " + status, null, WebExceptionStatus.ProtocolError, r);
        }
        static void TestUpdaterPicksTheRelease() {
            using (World w = new World()) {
                string asked = null; Seam.Get = delegate (string u) { asked = u; return Release("v300", "StarMaster.exe", "notes-setup.txt", "StarMaster-Setup.exe", "Other-Setup.exe"); };
                Updater.Info i = Updater.CheckLatest();
                Eq("updater: asks GitHub for the latest release", asked, "https://api.github.com/repos/elliot-borst/StarMaster/releases/latest");
                Eq("updater: tag", i.Tag, "v300"); Eq("updater: version", WholeVersion.Compare(i.Version, WholeVersion.Parse("300")), 0);
                Eq("updater: takes the first setup .exe", i.SetupUrl, "https://example.test/StarMaster-Setup.exe"); Eq("updater: page", i.PageUrl, "https://example.test/r/v300"); Eq("updater: no error", Updater.LastError, "");
                Seam.Get = delegate { return Release("v300", "StarMaster.exe", "setup.zip"); };
                Check("updater: no setup file means no address", Updater.CheckLatest().SetupUrl == null);
                Seam.Get = delegate { return "{\"tag_name\":\"v9\"}"; };
                Eq("updater: no page falls back to Releases", Updater.CheckLatest().PageUrl, Updater.ReleasesPage);
                foreach (string bad in new[] { "", "{}", "<html>", "{\"tag_name\": 5}" }) { string b = bad; Seam.Get = delegate { return b; }; Check("updater: bad answer <" + bad + "> gives nothing", Updater.CheckLatest() == null); Eq("updater: bad answer says so", Updater.LastError, "Check failed"); }
            }
        }
        static void TestUpdaterExplainsErrors() {
            using (World w = new World()) {
                foreach (object[] c in new[] {
                    new object[] { Http(403), "Rate-limited - try later" }, new object[] { Http(429), "Rate-limited - try later" }, new object[] { Http(500), "Check failed" }, new object[] { new Exception("x"), "Check failed" },
                    new object[] { new WebException("", WebExceptionStatus.NameResolutionFailure), "No connection" }, new object[] { new WebException("", WebExceptionStatus.ConnectFailure), "No connection" },
                    new object[] { new WebException("", WebExceptionStatus.Timeout), "No connection" }, new object[] { new WebException("", WebExceptionStatus.SendFailure), "No connection" }, new object[] { new WebException("", WebExceptionStatus.TrustFailure), "Check failed" } }) {
                    Exception e = (Exception)c[0]; Seam.Get = delegate { throw e; };
                    Check("updater: an error gives nothing", Updater.CheckLatest() == null); Eq("updater: reason for " + e.Message, Updater.LastError, c[1]);
                }
            }
        }
        static readonly string Self = Assembly.GetExecutingAssembly().Location;   // an unsigned exe
        static void TestUpdaterDownload() {
            using (World w = new World()) {
                int[] cur = WholeVersion.Parse("1"); Updater.Info i = new Updater.Info { Tag = "v300", Version = WholeVersion.Parse("300"), SetupUrl = "https://example.test/s.exe" };
                Check("download: offline gives nothing", Updater.DownloadInstaller(i, cur) == null); Eq("download: offline isn't a signature problem", Updater.LastDownloadError, ""); Check("download: offline isn't definite", !Updater.LastDownloadDefinite);
                string got = null; Seam.Download = delegate (string u, string f) { got = f; File.Copy(Self, f); };
                Check("download: an unsigned installer is refused", Updater.DownloadInstaller(i, cur) == null);
                Check("download: says why", Updater.LastDownloadError.Length > 0); Check("download: unsigned is definite", Updater.LastDownloadDefinite);
                Check("download: the refused file is deleted", got != null && !File.Exists(got)); Eq("download: into the update folder", Path.GetDirectoryName(Path.GetDirectoryName(got)), Path.Combine(w.Dir, "updates"));
                string first = Path.GetDirectoryName(got); Updater.DownloadInstaller(i, cur); Check("download: a new folder with a name nobody can guess each time", Path.GetDirectoryName(got) != first && Path.GetFileName(first).Length == 32);
                bool swapped = true; Updater.Ready.Checking = delegate { try { using (new FileStream(got, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { } } catch (IOException) { swapped = false; } };
                try { Check("download: the checks can read a held file", Updater.DownloadInstaller(i, cur) == null && Updater.LastDownloadDefinite); } finally { Updater.Ready.Checking = delegate { }; }
                Check("download: can't be changed from the checks on", !swapped);
                Seam.Download = delegate (string u, string f) { File.WriteAllText(f, "not a program"); };
                Check("download: junk is refused", Updater.DownloadInstaller(i, cur) == null && Updater.LastDownloadError.Length > 0);
                Seam.Download = delegate { };
                Check("download: a vanished file is refused", Updater.DownloadInstaller(i, cur) == null && Updater.LastDownloadError.Length > 0); Check("download: a vanished file may be retried", !Updater.LastDownloadDefinite);
                Eq("download: nothing left behind", Directory.GetFileSystemEntries(Updater.UpdateDir()).Length, 0);
                string left = Path.Combine(Updater.UpdateDir(), "abc"), busy = Path.Combine(Updater.UpdateDir(), "busy"); Write(Path.Combine(left, "StarMaster-Setup.exe"), "x"); Write(Path.Combine(busy, "StarMaster-Setup.exe"), "x");
                using (new FileStream(Path.Combine(busy, "StarMaster-Setup.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) Updater.Sweep(); Check("sweep: old installers go, one still running stays", !Directory.Exists(left) && File.Exists(Path.Combine(busy, "StarMaster-Setup.exe")));
                Updater.Sweep(); Check("sweep: and goes the next time", !Directory.Exists(busy));
            }
        }
        // ---------- the start of the app: rights ----------
        static void TestStartWithRights() {
            string dir = Path.Combine(root, "start"), exe = Path.Combine(dir, "StarMaster.exe"), hop = Path.Combine(dir, "hop.txt"); Directory.CreateDirectory(dir);
            Func<bool> take = Elevated.Take, running = Elevated.Running, can = Elevate.CanDropNow; Action free = Elevated.Free; Func<string, string, int> install = Elevated.Install; Func<string, string, bool> shell = Elevate.ShellStart;
            Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process> start = Elevate.StartProcess; int ms = Elevated.TaskMs, up = Elevate.UpWaitMs, wait = Elevate.ShellWaitMs, poll = Elevate.PollMs, tryMs = Elevate.ShellTryMs;
            List<string> did = new List<string>(); bool other = false, next = false, explorer = true, taskOk = true, picksUp = true;
            try {
                Elevated.TaskMs = 300; Elevate.UpWaitMs = 300; Elevate.ShellWaitMs = 400; Elevate.PollMs = 20; Elevate.ShellTryMs = 100;
                Elevated.Take = delegate { did.Add("take"); return !other; }; Elevated.Free = delegate { did.Add("free"); }; Elevated.Running = delegate { return other || next; };
                Elevated.Install = delegate (string sid, string d) { did.Add("install " + (sid ?? "me") + " " + (d == dir)); return 0; }; Elevate.CanDropNow = delegate { return true; };
                Elevate.ShellStart = delegate (string e, string a) { if (!explorer) return false; did.Add("explorer " + (e == exe) + " " + a); next = picksUp; return true; };
                Elevate.StartProcess = delegate (System.Diagnostics.ProcessStartInfo p) {
                    did.Add(p.Arguments + " hop=" + File.ReadAllText(hop).Split('\n')[1]); if (taskOk && picksUp) File.Delete(hop);
                    return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit " + (taskOk ? 0 : 1)) { UseShellExecute = false, CreateNoWindow = true });
                };
                Func<Elevate.Start, bool, string> go = delegate (Elevate.Start s, bool min) { did.Clear(); next = false; bool on = Elevated.Continue(s, exe, min); return string.Join(", ", did) + (on ? " -> app" : " -> quit"); };
                const string Task = "/run /tn \"StarMaster (admin)\" hop=";
                Eq("start: nothing to do", go(Elevate.Start.Run, false), " -> app");
                Eq("start: the old task takes over", go(Elevate.Start.AskTask, true), Task + "--minimized -> quit"); Eq("start: not minimised", go(Elevate.Start.AskTask, false), Task + " -> quit");
                taskOk = false; Eq("start: the task won't run, so carry on", go(Elevate.Start.AskTask, true), Task + "--minimized -> app"); Check("start: hop file cleared", !File.Exists(hop));
                taskOk = true; picksUp = false; Eq("start: the task's copy never came, so carry on", go(Elevate.Start.AskTask, true), Task + "--minimized -> app"); Check("start: hop file cleared again", !File.Exists(hop)); picksUp = true;
                Eq("move: set up, then normal rights", go(Elevate.Start.Move, true), "take, install me True, free, explorer True --moved --minimized -> quit"); Eq("move: not minimised", go(Elevate.Start.Move, false), "take, install me True, free, explorer True --moved -> quit");
                Eq("drop: no set up", go(Elevate.Start.Drop, true), "take, free, explorer True --moved --minimized -> quit");
                explorer = false; Eq("move: no Explorer, so this copy stays", go(Elevate.Start.Move, true), "take, install me True, free -> app");
                explorer = true; picksUp = false; Eq("move: the new copy never came, so this one stays", go(Elevate.Start.Move, true), "take, install me True, free, explorer True --moved --minimized -> app"); picksUp = true;
                int tries = 0; Elevate.ShellWaitMs = 5000; Elevate.ShellStart = delegate { if (++tries < 3) return false; if (tries == 3) Thread.Sleep(400); if (tries == 4) throw new Exception("not ready"); next = tries == 5; return true; };
                Eq("move: a slow, hung or failing Explorer is asked again", go(Elevate.Start.Move, false) + " " + tries, "take, install me True, free -> quit 5");
                Elevate.CanDropNow = delegate { return false; }; Eq("move: one set of rights only -> set up and stay", go(Elevate.Start.Move, false), "take, install me True, free -> app"); Elevate.CanDropNow = delegate { return true; };
                other = true; foreach (Elevate.Start s in new[] { Elevate.Start.AskTask, Elevate.Start.Move, Elevate.Start.Drop }) Eq("start: running already, so nothing is started or set up (" + s + ")", go(s, false), " -> app");
            } finally { Elevated.Take = take; Elevated.Running = running; Elevated.Free = free; Elevated.Install = install; Elevate.CanDropNow = can; Elevate.ShellStart = shell; Elevate.StartProcess = start; Elevated.TaskMs = ms; Elevate.UpWaitMs = up; Elevate.ShellWaitMs = wait; Elevate.PollMs = poll; Elevate.ShellTryMs = tryMs; }
        }
        static void TestPageFileHelper() {
            Func<string, bool> disk = PageFileSetup.Fixed; Action<string[]> write = PageFileSetup.Write; Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process> start = Elevate.StartProcess;
            try {
                string got = null; PageFileSetup.Write = delegate (string[] l) { got = string.Join("|", l); }; PageFileSetup.Fixed = delegate (string d) { return d != "E:"; };
                Check("page file helper: a fixed size", PageFileSetup.Run("D", "32") == 0 && got == "D:\\pagefile.sys 32768 32768"); Check("page file helper: Windows managed", PageFileSetup.Run("C", "0") == 0 && got == "?:\\pagefile.sys");
                got = null; foreach (string[] a in new[] { new[] { "C:", "32" }, new[] { "c", "32" }, new[] { "", "32" }, new[] { "\\", "32" }, new[] { "C", "33" }, new[] { "C", "-1" }, new[] { "C", "032" }, new[] { "C", " 32" }, new[] { "C", "+32" }, new[] { "C", "" }, new[] { "C", "4294967328" }, new[] { "C", "32 1" }, new[] { "E", "32" } })
                    Check("page file helper: <" + a[0] + "> <" + a[1] + "> is refused", PageFileSetup.Run(a[0], a[1]) == 2 && got == null);
                PageFileSetup.Write = delegate { throw new UnauthorizedAccessException(); }; Eq("page file helper: Windows says no", PageFileSetup.Run("C", "8"), 3);
                System.Diagnostics.ProcessStartInfo asked = null; Elevate.StartProcess = delegate (System.Diagnostics.ProcessStartInfo p) { asked = p; throw new System.ComponentModel.Win32Exception(1223); };
                Eq("page file: prompt declined", PageFileSetup.Ask("x.exe", "d:", 16), -1); Eq("page file: what is asked for", asked.Verb + " " + asked.FileName + " " + asked.Arguments, "runas x.exe --elevated-pagefile D 16");
            } finally { PageFileSetup.Fixed = disk; PageFileSetup.Write = write; Elevate.StartProcess = start; }
        }
        static void TestUpdateCheckInTheWindow() {
            using (World w = new World().Open()) {
                Func<string> btn = delegate { return Txt(w.W, "updBtnLbl"); }; int asked = 0; string json = Release("v" + MainWindow.Version, "StarMaster-Setup.exe");
                Seam.Get = delegate { Interlocked.Increment(ref asked); return json; };
                Click(F<DependencyObject>(w.W, "setView"), "\uE72C  Check for updates"); Eq("check: says it's checking", btn(), "\uE72C  Checking...");
                Until("check: same version = up to date", delegate { return btn() == "\uE73E  Up to date"; });
                Check("check: time saved", long.Parse(w.Conf("lastcheck")) > 0);
                Call(w.W, "CheckUpdate", true); Pump(); Eq("check: automatic checks wait 5 minutes", asked, 1);
                Call(w.W, "RevertUpdBtnAfter", 0); Until("check: the button goes back", delegate { return btn() == "\uE72C  Check for updates"; });
                json = Release("v1", "StarMaster-Setup.exe"); Call(w.W, "CheckUpdate", false); Until("check: an older release is no update", delegate { return btn() == "\uE73E  Up to date"; });
                Set(w.W, "lastUpdateCheck", DateTime.Now.AddMinutes(-6)); json = "{}"; Call(w.W, "CheckUpdate", true);
                Until("check: a bad answer is shown", delegate { return btn() == "\uE7BA  Check failed"; }); Eq("check: an automatic check runs after 5 minutes", asked, 3);
                Set(w.W, "lastUpdateCheck", DateTime.Now.AddDays(400)); Call(w.W, "CheckUpdate", true); Until("check: a last check in the future doesn't count", delegate { return asked == 4 && F<DateTime>(w.W, "lastUpdateCheck") <= DateTime.Now && btn() == "\uE7BA  Check failed"; });
                Seam.Get = delegate { throw Http(403); }; Call(w.W, "CheckUpdate", false); Until("check: rate limit is shown", delegate { return btn() == "\uE7BA  Rate-limited - try later"; });
                Seam.Get = delegate { throw new WebException("", WebExceptionStatus.Timeout); }; Call(w.W, "CheckUpdate", false); Until("check: offline is shown", delegate { return btn() == "\uE7BA  No connection"; });
                Eq("check: no banner without an update", F<StackPanel>(w.W, "updateNotice").Visibility, Visibility.Collapsed);
            }
        }
        static void TestLooseCopyNeverInstalls() {
            using (World w = new World().Open()) {
                bool dl = false; Seam.Download = delegate { dl = true; }; Seam.Get = delegate { return Release("v9999", "StarMaster-Setup.exe"); };
                Call(w.W, "CheckUpdate", false); Until("loose copy: offers the page", delegate { return Txt(w.W, "updBtnLbl") == "\uE74A  v9999 available - open Releases"; });
                Eq("loose copy: banner", Txt(w.W, "updateNoticeText"), "v9999 available - open Releases"); Check("loose copy: never downloads", !dl && !F<bool>(w.W, "updating"));
                Up(F<Border>(w.W, "updBtn")); Up(F<StackPanel>(w.W, "updateNotice")); Eq("loose copy: both open the release page", string.Join(" ", w.Opened), "https://example.test/r/v9999 https://example.test/r/v9999");
            }
            using (World w = new World()) {   // installed, but the release has no installer
                Seam.Installed = true; w.Open(); bool dl = false; Seam.Download = delegate { dl = true; }; Seam.Get = delegate { return Release("v9999", "StarMaster.exe"); };
                Call(w.W, "CheckUpdate", false); Until("no installer: offers the page", delegate { return Txt(w.W, "updateNoticeText") == "v9999 available - open Releases"; }); Check("no installer: no download", !dl);
            }
        }
        static void TestInstalledCopyBlocksBadUpdates() {
            using (World w = new World()) {
                Seam.Installed = true; w.Open(); int dl = 0; Func<string> note = delegate { return Txt(w.W, "updateNoticeText"); };
                Seam.Get = delegate { return Release("v9999", "StarMaster-Setup.exe"); };
                Seam.Download = delegate (string u, string f) { dl++; File.Copy(Self, f); };
                Call(w.W, "CheckUpdate", false); Until("unsigned update: blocked", delegate { return note().StartsWith("Update v9999 blocked: "); });
                Check("unsigned update: not updating any more", !F<bool>(w.W, "updating") && !F<bool>(w.W, "exiting")); Eq("unsigned update: no page opened", w.Opened.Count, 0); Eq("unsigned update: release remembered", Updater.BlockedTag, "v9999");
                Call(w.W, "CheckUpdate", false); Until("unsigned update: still blocked", delegate { return note() == "Update v9999 blocked: not a genuine StarMaster release"; }); Eq("unsigned update: not downloaded twice", dl, 1);
                Seam.Get = delegate { return Release("v10000", "StarMaster-Setup.exe"); }; Seam.Download = delegate { };
                Call(w.W, "CheckUpdate", false); Until("lost download: tries again later", delegate { return note().StartsWith("Update v10000 not installed yet: ") && note().EndsWith(" - retrying at the next check"); }); Eq("lost download: not blocked", Updater.BlockedTag, "v9999");
                ManualResetEvent go = new ManualResetEvent(false); Seam.Download = delegate { go.WaitOne(5000); throw new WebException("x"); }; int asked = 0; Seam.Get = delegate { asked++; return Release("v10000", "StarMaster-Setup.exe"); };
                Call(w.W, "CheckUpdate", false); Until("download: says it's downloading", delegate { return note() == "Updating to v10000 - downloading..."; });
                Call(w.W, "CheckUpdate", false); Pump(); Eq("download: no second check meanwhile", asked, 1); go.Set();
                Until("failed download: opens the page", delegate { return note() == "Update download failed - opening the Releases page"; }); Eq("failed download: the release's page", string.Join(" ", w.Opened), "https://example.test/r/v10000");
                Check("a check can run again", !F<bool>(w.W, "updating"));
            }
        }
        static void TestWebClientTimeout() {
            WebRequest r = (WebRequest)Call(new TimedWebClient(1234), "GetWebRequest", new Uri("http://example.test/")); Eq("web client: own timeout", r.Timeout, 1234);
            Eq("web client: 30 s by default", ((WebRequest)Call(new TimedWebClient(), "GetWebRequest", new Uri("http://example.test/"))).Timeout, 30000);
        }

        // ---------- StarStrings ----------
        static void Zip(string file, params string[] nameText) {
            using (FileStream fs = File.Create(file)) using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Create))
                for (int i = 0; i < nameText.Length; i += 2) using (StreamWriter sw = new StreamWriter(z.CreateEntry(nameText[i]).Open())) sw.Write(nameText[i + 1]);
        }
        const string StringsJson = "{\"name\": \"SC LIVE Build (release-2026-10-09-292e6be)\", \"published_at\": \"2026-10-09\", \"assets\": [{\"browser_download_url\": \"https://example.test/src.tar.gz\"},{\"browser_download_url\": \"https://example.test/S.ZIP\"}]}";
        static void TestStarStringsLatest() {
            using (World w = new World()) {
                Seam.Get = delegate { return StringsJson; }; StarStrings.Info i = StarStrings.CheckLatest();
                Eq("strings: build", i.Build, "SC LIVE Build (release-2026-10-09-292e6be)"); Eq("strings: the zip", i.ZipUrl, "https://example.test/S.ZIP");
                Seam.Get = delegate { return "{\"published_at\":\"2026-01-02\",\"browser_download_url\":\"a.zip\"}"; }; Eq("strings: no name = the date", StarStrings.CheckLatest().Build, "2026-01-02");
                Seam.Get = delegate { return "{\"browser_download_url\":\"a.zip\"}"; }; Eq("strings: neither = latest", StarStrings.CheckLatest().Build, "latest");
                Seam.Get = delegate { return "{\"name\":\"x\"}"; }; Check("strings: no zip = nothing", StarStrings.CheckLatest() == null);
                Seam.Get = delegate { throw new WebException("x"); }; Check("strings: offline = nothing", StarStrings.CheckLatest() == null);
            }
        }
        static int StringsTemp() { return Directory.GetFileSystemEntries(Path.GetTempPath(), "StarStrings-*").Length; }
        static void TestStarStringsInstall() {
            using (World w = new World()) {
                string live = Path.Combine(w.Sc, "LIVE"), msg; int before = StringsTemp();
                Check("install: missing channel", !StarStrings.Install("u", Path.Combine(w.Sc, "PTU"), out msg)); Has("install: missing channel", msg, "channel folder not found: ");
                Check("install: offline", !StarStrings.Install("u", live, out msg)); Has("install: offline", msg, "install failed: ");
                Seam.Download = delegate (string u, string f) { Zip(f, "readme.txt", "x"); };
                Check("install: no Data folder", !StarStrings.Install("u", live, out msg)); Eq("install: no Data folder", msg, "no Data folder in the downloaded zip");
                Seam.Download = delegate (string u, string f) { File.WriteAllText(f, "junk"); }; Check("install: not a zip", !StarStrings.Install("u", live, out msg));
                Seam.Download = delegate (string u, string f) { Zip(f, "top/Data/Localization/english/global.ini", "new", "top/Data/x.txt", "1", "top/user.cfg", "evil = 1"); };
                Check("install: works from a subfolder", StarStrings.Install("u", live, out msg)); Eq("install: counts the files", msg, "installed 2 file(s) into " + live);
                Eq("install: replaces global.ini", File.ReadAllText(w.P("LIVE", @"data\Localization\english\global.ini")), "new"); Eq("install: other file", File.ReadAllText(w.P("LIVE", @"data\x.txt")), "1");
                Eq("install: user.cfg only gains the language", File.ReadAllText(w.P("LIVE", "user.cfg")), "r_foo = 1\r\ng_language = english\r\n");
                StarStrings.Install("u", live, out msg); Eq("install: the language is added once", File.ReadAllText(w.P("LIVE", "user.cfg")), "r_foo = 1\r\ng_language = english\r\n");
                File.WriteAllText(w.P("LIVE", "user.cfg"), "G_Language = german\r\nx = 1"); StarStrings.Install("u", live, out msg); Eq("install: another language is kept", File.ReadAllText(w.P("LIVE", "user.cfg")), "G_Language = german\r\nx = 1");
                File.WriteAllText(w.P("LIVE", "user.cfg"), "x = 1"); StarStrings.Install("u", live, out msg); Eq("install: a file without a last line end", File.ReadAllText(w.P("LIVE", "user.cfg")), "x = 1\r\ng_language = english\r\n");
                foreach (string no in new[] { "; g_language = english\r\n", "-- g_language = german\r\n", "#g_language=english\r\n", "g_languageAudio = english\r\n", "g_language =\r\n" }) { File.WriteAllText(w.P("LIVE", "user.cfg"), no); StarStrings.Install("u", live, out msg); Eq("install: the language is added after " + no.Trim(), File.ReadAllText(w.P("LIVE", "user.cfg")), no + "g_language = english\r\n"); }
                File.WriteAllText(w.P("LIVE", "user.cfg"), "; g_language = english\r\n  g_language=\"french\"\r\n"); StarStrings.Install("u", live, out msg); Eq("install: another language below a comment is kept", File.ReadAllText(w.P("LIVE", "user.cfg")), "; g_language = english\r\n  g_language=\"french\"\r\n");
                File.Delete(w.P("LIVE", "user.cfg")); StarStrings.Install("u", live, out msg); Eq("install: makes user.cfg", File.ReadAllText(w.P("LIVE", "user.cfg")), "g_language = english\r\n");
                foreach (string evil in new[] { "../../evil.txt", "Data/../../evil.txt", "Data/../../../../../evil.txt" }) {
                    string e = evil; File.WriteAllText(w.P("LIVE", @"data\x.txt"), "old"); Seam.Download = delegate (string u, string f) { Zip(f, "Data/x.txt", "new", e, "bad"); };
                    Check("install: a path leaving the folder is refused: " + evil, !StarStrings.Install("u", live, out msg)); Has("install: refused", msg, "install failed: "); Eq("install: refused before copying", File.ReadAllText(w.P("LIVE", @"data\x.txt")), "old");
                    Check("install: nothing written outside", !File.Exists(Path.Combine(Path.GetTempPath(), "evil.txt")) && Directory.GetFiles(w.Dir, "evil.txt", SearchOption.AllDirectories).Length == 0);
                }
                Eq("install: temp files cleaned up", StringsTemp(), before);
            }
        }
        static void TestStarStringsCard() {
            using (World w = new World("starstrings_build=old\r\n").Open()) {
                Func<string> st = delegate { return Txt(w.W, "ssStatus"); }; DependencyObject dash = F<DependencyObject>(w.W, "dashView");
                Eq("strings card: installed build", Txt(w.W, "ssInstalled"), "old"); Click(dash, "\uE72C Check"); Until("strings card: offline", delegate { return st() == "offline" && Txt(w.W, "ssLatest") == "(offline)"; });
                Up(F<Border>(w.W, "ssUpdateBtn")); Until("strings card: without an answer the button checks again", delegate { return w.Asked.Count == 2 && st() == "offline"; });
                Seam.Get = delegate { return StringsJson; }; Click(dash, "\uE72C Check"); Until("strings card: update", delegate { return st() == "Update available"; });
                Eq("strings card: update button", Txt(w.W, "ssUpdateLbl"), "\uE896 Update"); Eq("strings card: short build", Txt(w.W, "ssLatest"), "2026-10-09 · 292e6be");
                Seam.GameRunning = true; Up(F<Border>(w.W, "ssUpdateBtn")); Eq("strings card: not while the game runs", st(), "close Star Citizen first"); Check("strings card: no dialog", !w.Dialog); Seam.GameRunning = false;
                Up(F<Border>(w.W, "ssUpdateBtn")); Has("strings card: asks first", w.DialogText, Path.Combine(w.Sc, "LIVE")); Click(w.Card, "Install");
                Until("strings card: failure is shown", delegate { return st().StartsWith("failed: install failed: "); });
                Seam.Download = delegate (string u, string f) { Zip(f, "Data/Localization/english/global.ini", Ini); };
                Up(F<Border>(w.W, "ssUpdateBtn")); Click(w.Card, "Install"); Until("strings card: installed", delegate { return st() == "Installed - restart SC"; });
                Eq("strings card: remembered", w.Conf("starstrings_build"), "SC LIVE Build (release-2026-10-09-292e6be)"); Call(w.W, "SSCheck", false); Until("strings card: up to date", delegate { return st() == "Up to date"; }); Eq("strings card: re-install", Txt(w.W, "ssUpdateLbl"), "\uE73E Re-install");
                Set(w.W, "ssInstalledBuild", ""); Call(w.W, "SSCheck", false); Until("strings card: not installed", delegate { return st() == "Not installed" && Txt(w.W, "ssUpdateLbl") == "\uE896 Install"; });
            }
        }

        // ---------- config ----------
        static void TestConfigRoundTrip() {
            string row = "My key|1|1|0|F5|30|1";
            string all = "autostart=0\r\nfocusguard=0\r\nauto_run=1\r\nstarstrings_build=b1\r\nstarstrings_channel=HOTFIX\r\nlastcheck=638000000000000000\r\nmon_lock=1\r\nmon_activeonly=1\r\nmon_ovx=123\r\nmon_ovy=45\r\nmon_ovalpha=40\r\nmon_ovcolor=141a2b\r\nmon_colors=0\r\nmon_nameovr=1\r\nmon_cpuname=My CPU\r\nmon_gpuname=My GPU\r\nmon_cpunamecol=ff4040\r\nmon_gpunamecol=2fe06a\r\nmon_textalpha=70\r\nmon_hotkey_on=0\r\nmon_hotkey=F9\r\ntheme=Dusk\r\nvoice_master=60\r\nvoice_vol=missile:40\r\nvoice_mute=launch_noise\r\nspawn_chat_off=1\r\nspawn_hud_off=1\r\nvisor_auto=LIVE\r\ndoors_auto=LIVE,HOTFIX\r\nahud_auto=LIVE\r\nmfd_auto=HOTFIX\r\ntel_pass=abcdef123456\r\novr=Ships\tvehicle_NameA\tLong | Name\tShort\tShort\r\n" + row + "\r\n";
            using (World w = new World(all).Open()) {
                MainWindow a = w.W;
                Eq("config: focus guard", F(a, "focusGuard"), false); Check("config: auto run", AutoRun.On && AutoRun.Always); Eq("config: channel", F<Dropdown>(a, "ssChannel").Value, "HOTFIX"); Eq("config: theme", Ui.Current.Name, "Dusk");
                Eq("config: opacity", F(a, "monOvAlpha"), 40); Eq("config: hotkey", F(a, "monHotkey"), "F9"); Eq("config: hotkey off", F(a, "monHotkeyOn"), false); Eq("config: overlay place", F(a, "monOvX"), 123.0); Eq("config: last check", F<DateTime>(a, "lastUpdateCheck").Ticks, 638000000000000000L);
                List<LocOverride> ov = F<List<LocOverride>>(a, "overrides"); Eq("config: overrides", ov.Count, 1); Eq("config: a name may have a |", ov[0].Original, "Long | Name");
                List<Cmd> c = F<List<Cmd>>(a, "commands"); Eq("config: own key kept, two built-in ones added", string.Join(",", c.Select(x => x.Label)), "My key,Wipe Visor,Auto Accept");
                Check("config: own key read", c[0].Shift && c[0].Ctrl && !c[0].Alt && c[0].Key == "F5" && c[0].Interval == 30 && c[0].Enabled && !c[0].Locked);
                Call(a, "SaveConfig"); string first = File.ReadAllText(w.Cfg); foreach (string line in all.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries)) Check("config: saved again: " + line, first.Contains(line + "\r\n"));
                w.Reopen(); Call(w.W, "SaveConfig"); Eq("config: the same after another round", File.ReadAllText(w.Cfg), first);
            }
        }
        static void TestConfigOldAndBroken() {
            using (World w = new World("wipe visor|0|1|0|Z|99999|0\r\nShort|1\r\nOld|0|0|0|A|0|1\r\n").Open()) {
                List<Cmd> c = F<List<Cmd>>(w.W, "commands"); Eq("old config: built-in keys put back once", string.Join(",", c.Select(x => x.Label)), "wipe visor,Old,Auto Accept");
                Check("old config: a changed built-in keeps its changes and is locked", c[0].Locked && c[0].Ctrl && !c[0].Alt && c[0].Key == "Z" && !c[0].Enabled); Eq("old config: seconds capped", c[0].Interval, 3600); Eq("old config: at least a second", c[1].Interval, 1);
                Check("old config: the other built-in is back, off", c[2].Locked && !c[2].Enabled && c[2].Key == "[");
            }
            using (World w = new World("=\r\n===\r\n|\r\n||||||||\r\nmon_ovx=abc\r\nmon_ovalpha=lots\r\nlastcheck=never\r\nlastcheck=99999999999999999999\r\nmon_ovcolor=nope\r\ntheme=Nope\r\nmon_hotkey=Banana\r\novr=broken\r\nvoice_vol=a:b,:,x\r\nvoice_master=loud\r\nnonsense\r\nautostart=yes\r\nautostart\r\n\0\u0001\r\n").Open()) {
                Eq("broken config: default theme", Ui.Current.Name, "Orchid"); Eq("broken config: not started", F(w.W, "running"), false); Eq("broken config: no override", F<List<LocOverride>>(w.W, "overrides").Count, 0);
                Check("broken config: built-ins there", F<List<Cmd>>(w.W, "commands").Count(c => c.Locked) == 2); Call(w.W, "SaveConfig"); w.Reopen(); Eq("broken config: still opens after a save", F<List<Cmd>>(w.W, "commands").Count(c => c.Locked), 2);
            }
            using (World w = new World()) { File.Delete(w.Cfg); w.Open(); Eq("no config: the default keys", string.Join(",", F<List<Cmd>>(w.W, "commands").Select(c => c.Label + c.Enabled)), "Wipe VisorTrue,Auto AcceptFalse"); Check("no config: overlay hotkey on Right", F<bool>(w.W, "monHotkeyOn") && F<string>(w.W, "monHotkey") == "Right"); Check("a loose copy doesn't add itself to Windows' start-up", !(bool)Call(typeof(MainWindow), "StartWithWindowsOn")); }
            using (World w = new World("mon_hotkey=F9\r\nmon_hotkey_on=0\r\n")) { File.WriteAllText(w.Cfg, File.ReadAllText(w.Cfg).Replace("migr_hotkey_right=1\r\n", "")); w.Open(); Check("v102: the hotkey moves to Right once", F<bool>(w.W, "monHotkeyOn") && F<string>(w.W, "monHotkey") == "Right"); }
            using (World w = new World("autostart=1\r\nstarstrings_root=\r\n").Open()) { Eq("autostart: running", Txt(w.W, "statusText"), "Running"); Eq("blank folder: the default one", F<TextBox>(w.W, "scRoot").Text, Path.Combine(w.Dir, "sc")); }
        }
        // whatever the player types comes back after a restart, and an older StarMaster can still read the file
        static readonly string[] Odd = { "a|b", "#1", "ovr=Ships", "x=1", "a=b=c", "100%", "%007C", " outer ", "line\r\nbreak", "one\ntwo", "a|1|0|0|X|5|1", "enc.a", "|", "tab\tin", "\u00fcml\u00e4ut", "" };
        static void TestOddValues() {
            foreach (string odd in Odd) using (World w = new World().Open()) {
                string name = odd.Replace("\r", "\\r").Replace("\n", "\\n"); int cmds = F<List<Cmd>>(w.W, "commands").Count;
                F<TextBox>(w.W, "monCpuNameBox").Text = odd; F<TextBox>(w.W, "monGpuNameBox").Text = odd; Set(w.W, "ssInstalledBuild", odd); Set(w.W, "telPass", odd); Set(w.W, "bindBackupDir", odd);
                Call(w.W, "SaveConfig"); string first = File.ReadAllText(w.Cfg);
                foreach (string line in File.ReadAllLines(w.Cfg)) if (!line.StartsWith("#")) Check("odd value <" + name + ">: an older version sees no key in " + line, line.IndexOf('=') > 0 && (line.IndexOf('|') < 0 || line.StartsWith("ovr=")) || line.Split('|').Length == 7);
                w.Reopen(); foreach (string f in new[] { "monCpuName", "monGpuName", "ssInstalledBuild", "telPass", "bindBackupDir" }) Eq("odd value <" + name + "> in " + f, F<string>(w.W, f) ?? "", odd);
                Eq("odd value <" + name + ">: no key appears", F<List<Cmd>>(w.W, "commands").Count, cmds);
                Call(w.W, "SaveConfig"); Eq("odd value <" + name + ">: the same after another round", File.ReadAllText(w.Cfg), first);
            }
        }
        static void TestOddColoursAndNumbers() {
            foreach (string bad in new[] { "red", "12", "#", "zzzzzz", "ff40", "-1-1-1" }) using (World w = new World("mon_nameovr=1\r\nmon_cpuname=Mine\r\nmon_gpuname=Mine\r\nmon_cpunamecol=" + bad + "\r\nmon_gpunamecol=" + bad + "\r\nmon_ovcolor=" + bad + "\r\n").Open()) {
                MonWindow m = new MonWindow(); string white = Ui.B("e6ecfb").Color.ToString();
                try {
                    m.Update(new SysMon.Sample { CpuName = "Mine", GpuName = "Mine", GpuOk = true, CpuNameColor = F<string>(w.W, "monCpuNameCol"), GpuNameColor = F<string>(w.W, "monGpuNameCol") });
                    Eq("colour '" + bad + "': the CPU's name gets the default", F<TextBlock[]>(m, "cpuC")[0].Foreground.ToString(), white); Eq("colour '" + bad + "': the GPU's too", F<TextBlock[]>(m, "gpuC")[0].Foreground.ToString(), white);
                } catch (Exception e) { Check("colour '" + bad + "' broke the overlay: " + e.Message, false); }
                m.SetStyle(100, F<string>(w.W, "monOvColor"), 40); Eq("colour '" + bad + "': the box gets the default", ((SolidColorBrush)F<Border>(m, "box").Background).Color.ToString(), "#FF000000"); Eq("colour '" + bad + "': the text's opacity is still set", F<StackPanel>(m, "content").Opacity, 0.4);
            }
            foreach (string n in new[] { "2147483647", "-2147483648", "99999999999", "1e9", "" }) using (World w = new World("mon_ovx=" + n + "\r\nmon_ovy=" + n + "\r\nmon_ovalpha=" + n + "\r\nmon_textalpha=" + n + "\r\nvoice_master=" + n + "\r\nvoice_vol=missile:" + n + "\r\nlastcheck=" + n + "\r\n").Open()) {
                MonWindow m = new MonWindow { Left = F<double>(w.W, "monOvX"), Top = F<double>(w.W, "monOvY") }; m.SetStyle(F<int>(w.W, "monOvAlpha"), F<string>(w.W, "monOvColor"), F<int>(w.W, "monTextAlpha"));
                Eq("number '" + n + "': master volume", F<int>(w.W, "voiceMaster"), n == "2147483647" ? 200 : n == "-2147483648" ? 0 : 100); Call(w.W, "SaveConfig"); w.Reopen();
            }
        }
        static void TestIntervals() {
            string[] s = { "x", "", "10 min", "0", "-5", "1", " 30 ", "3600", "3601", "99999999999", "-99999999999", "12.5" }; int[] want = { 600, 600, 600, 1, 1, 1, 30, 3600, 3600, 3600, 1, 600 };
            using (World w = new World(string.Concat(s.Select((x, i) => "k" + i + "|0|0|0|A|" + x + "|1\r\n"))).Open()) { List<Cmd> c = F<List<Cmd>>(w.W, "commands"); for (int i = 0; i < s.Length; i++) Eq("interval '" + s[i] + "'", c[i].Interval, want[i]); }
        }
        static void TestOddLabels() {
            using (World w = new World().Open()) {
                List<Cmd> c = F<List<Cmd>>(w.W, "commands"); foreach (string odd in Odd) c.Insert(0, new Cmd { Label = odd, Ctrl = true, Key = "F5", Interval = 30, Enabled = true });
                string want = string.Join("\u0001", c.Select(x => x.Label)); Call(w.W, "SaveConfig"); string first = File.ReadAllText(w.Cfg);
                string[] rows = File.ReadAllLines(w.Cfg).SkipWhile(l => !l.StartsWith("# commands")).Skip(1).ToArray(); Eq("odd labels: a row each", rows.Length, c.Count);
                foreach (string r in rows.Take(Odd.Length)) { string[] f = r.Trim().Split('|'); Check("odd labels: an older version reads " + r, f.Length >= 7 && !r.Trim().StartsWith("#") && !r.StartsWith("ovr=") && string.Join("|", f.Skip(1).Take(6)) == "0|1|0|F5|30|1"); }
                Has("odd labels: with a name close to it", first, "\r\na/b|0|1|0|F5|30|1|"); Has("odd labels: a plain one is written as always", first, "\r\nx=1|0|1|0|F5|30|1\r\n");
                w.Reopen(); c = F<List<Cmd>>(w.W, "commands"); Eq("odd labels: all back", string.Join("\u0001", c.Select(x => x.Label)), want); Check("odd labels: with their keys", c.Take(Odd.Length).All(x => x.Ctrl && x.Key == "F5" && x.Interval == 30 && x.Enabled && !x.Locked));
                Call(w.W, "SaveConfig"); Eq("odd labels: the same after another round", File.ReadAllText(w.Cfg), first);
            }
            // a file from an older version: read as it always was
            using (World w = new World("mon_cpuname=50%007C\r\nwintitle=a=b\r\n100%0041|0|0|0|A|5|1\r\nab|0|0|0|B|5|1|extra|more\r\n").Open()) {
                Eq("older file: % is just a character", F<string>(w.W, "monCpuName"), "50%007C"); Eq("older file: labels", string.Join(",", F<List<Cmd>>(w.W, "commands").Take(2).Select(x => x.Label + x.Key)), "100%0041A,abB");
            }
        }
        static void TestFirstRunInstalled() {
            using (World w = new World()) {
                File.Delete(w.Cfg); Seam.Installed = true;
                try { w.Open(); Check("first run: everything on", F<bool>(w.W, "startMinimized") && F<bool>(w.W, "telAuto")); Eq("first run: but the window shows", w.W.Visibility == Visibility.Hidden, false);
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey)) Eq("first run: starts with Windows", k.GetValue("StarMaster"), "\"" + Self + "\" --minimized");
                    Border sw = Switch(F<DependencyObject>(w.W, "setView"), "Start with Windows"); Check("first run: the switch is on", On(sw)); Up(sw); Check("start with Windows: off removes it", !(bool)Call(typeof(MainWindow), "StartWithWindowsOn")); Up(sw); Check("start with Windows: on again", (bool)Call(typeof(MainWindow), "StartWithWindowsOn")); Up(sw);
                    Call(w.W, "VisorAutoBind"); Check("first run: telemetry on for the game", Telemetry.CfgOn(File.ReadAllText(w.P("LIVE", "user.cfg"))) && Seam.TelemetryEnv && !F<bool>(w.W, "telAuto"));
                } finally { Call(typeof(MainWindow), "SetStartWithWindows", false); }
            }
        }

        // ---------- keep-alive ----------
        static void TestKeyMap() {
            string[] names = { "A", "z", "0", "9", "F1", "f12", "Space", "Enter", "Tab", "Esc", "[", "]", "Right", "Left", "Up", "Down", "Insert", "Delete", "Home", "End", "PageUp", "PageDown", "ScrollLock", "Pause" };
            byte[] vk = { 0x41, 0x5A, 0x30, 0x39, 0x70, 0x7B, 0x20, 0x0D, 0x09, 0x1B, 0xDB, 0xDD, 0x27, 0x25, 0x26, 0x28, 0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x91, 0x13 };
            for (int i = 0; i < names.Length; i++) Eq("key " + names[i], Vk.Map(names[i]), vk[i]);
            foreach (string k in new[] { "", " ", "Banana", "F13", "F0", "AB", ";" }) Eq("key <" + k + "> isn't one", Vk.Map(k), (byte)0);
            foreach (string k in F<string[]>(typeof(MainWindow), "HotkeyKeys")) { Check("hotkey " + k + " is a key", Vk.Map(k) != 0); Eq("hotkey name there and back", Call(typeof(MainWindow), "HkKey", Call(typeof(MainWindow), "HkLabel", k)), k); }
            Eq("an unknown hotkey name stays", Call(typeof(MainWindow), "HkLabel", "Banana"), "Banana");
        }
        static void TestFocusGuard() {
            using (World w = new World("Mine|1|1|1|F5|5|1\r\nBad|0|0|0|Banana|5|1\r\n").Open()) {
                List<Cmd> c = F<List<Cmd>>(w.W, "commands"); Action due = delegate { foreach (Cmd x in c) x.LastFire = DateTime.Now.AddHours(-1); };
                Func<int> tick = delegate { lock (w.Pressed) w.Pressed.Clear(); due(); Call(w.W, "Tick", null, null); Thread.Sleep(60); Pump(); lock (w.Pressed) return w.Pressed.Count; };
                foreach (string[] s in new[] { new[] { "", "" }, new[] { "", "Star Citizen " }, new[] { "WindowsTerminal", "Star Citizen " }, new[] { "StarCitizen_Launcher", "Star Citizen " } }) {
                    Seam.Process = s[0]; Seam.Title = s[1]; Eq("guard: sends nothing to <" + s[0] + "> / <" + s[1] + ">", tick(), 0); Check("guard: still due", c[0].LastFire < DateTime.Now.AddMinutes(-1)); }
                Seam.Process = "StarCitizen"; Seam.Title = "Star Citizen ";
                due(); Call(w.W, "Tick", null, null);
                Until("in the game: both keys that are on are sent, with their modifiers", delegate { lock (w.Pressed) return string.Join(" ", w.Pressed.OrderBy(x => x.Length)) == "A4+58 A0+A2+A4+74"; });
                lock (w.Pressed) w.Pressed.Clear(); Call(w.W, "Tick", null, null); Thread.Sleep(60); Eq("not sent again before its time", w.Pressed.Count, 0);
                Seam.Process = "Notepad"; Seam.Title = "x"; Border g = Switch(F<DependencyObject>(w.W, "dashView"), "Only while Star Citizen is in front"); Check("guard: on", On(g) && !AutoRun.Always); Up(g); Check("guard off: said, and auto run too", AutoRun.Always && Txt(w.W, "guardLine").StartsWith("Off: macros work in every window")); Eq("guard off: any window gets them", tick(), 2);
            }
        }
        static void TestAutoRun() {
            using (World w = new World().Open()) {
                List<string> sent = new List<string>(); Queue<Action> later = new Queue<Action>(); bool game = true; int now = int.MaxValue - 500;   // the clock wraps around during the test
                Action<bool> send = AutoRun.Send; Func<bool> inGame = AutoRun.InGame; Action<Action> wait = AutoRun.Later;
                AutoRun.Send = delegate (bool d) { sent.Add(d ? "down" : "up"); }; AutoRun.InGame = delegate { return game; }; AutoRun.Later = delegate (Action a) { later.Enqueue(a); };
                try {
                    Action run = delegate { while (later.Count > 0) later.Dequeue()(); }; Func<string> got = delegate { run(); string s = string.Join(" ", sent); sent.Clear(); return s; };
                    Action<int, int, int> tap = delegate (int n, int hold, int gap) { for (int i = 0; i < n; i++) { AutoRun.Key(0x57, true, true, now); AutoRun.Key(0x57, true, true, now + 1); now = unchecked(now + hold); AutoRun.Key(0x57, false, true, now); run(); now = unchecked(now + gap); } };
                    Action rest = delegate { now = unchecked(now + 2000); };
                    Check("auto run: off for everyone at first", !AutoRun.On && w.Conf("auto_run") != "1"); tap(3, 60, 100); Eq("auto run: off does nothing", got(), "");
                    Border sw = Switch(F<DependencyObject>(w.W, "dashView"), "Auto run"); Up(sw); Check("auto run: switch on, saved", AutoRun.On && w.Conf("auto_run") == "1"); rest();
                    tap(2, 60, 100); rest(); tap(1, 60, 100); Eq("auto run: two taps and a late one", got(), ""); rest();
                    tap(3, 60, 500); Eq("auto run: slow taps", got(), ""); rest(); tap(2, 60, 100); tap(1, 900, 100); Eq("auto run: a third press that is held is walking", got(), ""); rest();
                    for (int i = 0; i < 3; i++) { AutoRun.Key(0x57, true, false, now); AutoRun.Key(0x57, false, false, now + 50); now = unchecked(now + 150); } Eq("auto run: not with Alt or Windows", got(), ""); rest();
                    tap(3, 60, 100); Eq("auto run: three taps hold W", got(), "down"); Pump(); Check("auto run: the card says so", AutoRun.Holding && Txt(w.W, "autoRunLine").StartsWith("running")); rest();
                    tap(1, 60, 100); Eq("auto run: one tap doesn't end it, W is held again", got(), "down"); rest(); tap(1, 900, 100); Eq("auto run: nor does holding W", got(), "down"); rest();
                    tap(3, 60, 100); Eq("auto run: three taps end it", got(), "down down up"); Check("auto run: stopped", !AutoRun.Holding); tap(2, 60, 100); Eq("auto run: taps after it count from zero", got(), ""); rest();
                    tap(3, 60, 100); got(); AutoRun.Key(0x53, true, true, now); AutoRun.Key(0x53, false, true, now); Check("auto run: S doesn't end it", got() == "" && AutoRun.Holding); AutoRun.Stop(); got(); rest();
                    tap(3, 60, 100); got(); AutoRun.Key(0x57, true, true, now); AutoRun.Stop(); Eq("auto run: W is the player's while they press it", got(), ""); AutoRun.Key(0x57, false, true, now); Eq("auto run: and they let go of it", got(), ""); rest();
                    tap(3, 60, 100); got(); Check("auto run: watched", AutoRun.Watch()); game = false; Check("auto run: another window in front ends it", AutoRun.Watch() && !AutoRun.Holding); Eq("auto run: W let go", got(), "up"); AutoRun.Watch(); Eq("auto run: nothing more until the game is back", got(), "");
                    game = true; Check("auto run: back in the game", !AutoRun.Watch()); Eq("auto run: W let go once more, Windows may have dropped the first", got(), "up"); AutoRun.Watch(); Eq("auto run: only once", got(), ""); game = false; rest();
                    tap(3, 60, 100); Eq("auto run: only in the game", got(), ""); Check("auto run: not running", !AutoRun.Holding); rest();
                    AutoRun.Always = true; tap(3, 60, 100); Eq("auto run: safety off, any window", got(), "down"); Check("auto run: and it stays", AutoRun.Watch()); AutoRun.Always = false; AutoRun.Watch(); Eq("auto run: safety back on ends it", got(), "up"); rest();
                    game = true; tap(3, 60, 100); got(); Up(sw); Eq("auto run: switching it off lets go", got(), "up"); Check("auto run: off, saved", !AutoRun.On && w.Conf("auto_run") == "0"); Pump(); Check("auto run: the card says so", Txt(w.W, "autoRunLine").StartsWith("tap W"));
                } finally { AutoRun.Set(false); AutoRun.Send = send; AutoRun.InGame = inGame; AutoRun.Later = wait; }
            }
        }
        static void TestKeepAliveCard() {
            using (World w = new World().Open()) {
                DependencyObject dash = F<DependencyObject>(w.W, "dashView"); List<Cmd> c = F<List<Cmd>>(w.W, "commands"); StackPanel rows = F<StackPanel>(w.W, "cmdPanel");
                Up(F<Border>(w.W, "startBtn")); Check("start: running", F<bool>(w.W, "running") && Txt(w.W, "startLbl") == "\uE71A  Stop timed keys" && c.All(x => (DateTime.Now - x.LastFire).TotalMinutes < 1)); Up(F<Border>(w.W, "startBtn")); Check("stop: stopped", !F<bool>(w.W, "running") && Txt(w.W, "statusText") == "Stopped" && !F<DispatcherTimer>(w.W, "timer").IsEnabled);
                Border t = Switch(rows, "Auto Accept"); Up(t); Check("key switch: on", c[1].Enabled && On(t)); Up(t); Check("key switch: off", !c[1].Enabled);
                Border au = Switch(dash, "Start timed keys on launch"); Up(au); Check("auto-start switch", F<bool>(w.W, "autostart"));
                Check("built-in keys can't be deleted", !Tree(rows).OfType<TextBlock>().Any(x => x.Text == "\uE711"));
                Call(w.W, "AddKey"); TextBox[] tb = Tree(w.Card).OfType<TextBox>().ToArray(); tb[1].Text = "Banana"; Click(w.Card, "Save"); Has("add: a bad key is explained", w.DialogText, "Key 'Banana' not recognized"); Eq("add: nothing added", c.Count, 2);
                Click(w.Card, "Shift"); Click(w.Card, "Ctrl"); Click(w.Card, "Alt"); Click(w.Card, "Alt"); tb[1].Text = " q "; tb[2].Text = "often"; Click(w.Card, "Save"); Check("add: closes", !w.Dialog);
                Check("add: added", c.Count == 3 && c[2].Label == "Command" && c[2].Shift && c[2].Ctrl && !c[2].Alt && c[2].Key == "q" && c[2].Interval == 600 && c[2].Enabled); Label(rows, "Shift+Ctrl+q · every 600s");
                Click(rows, "Command"); tb = Tree(w.Card).OfType<TextBox>().ToArray(); Eq("edit: filled in", tb[0].Text + tb[1].Text + tb[2].Text, "Commandq600"); tb[0].Text = "Wave"; tb[2].Text = "0"; Click(w.Card, "Save"); Check("edit: changed", c[2].Label == "Wave" && c[2].Interval == 1);
                Click(rows, "Wave"); Tree(w.Card).OfType<TextBox>().Last().Text = "99999"; Click(w.Card, "Save"); Eq("edit: an hour at most", c[2].Interval, 3600);
                Click(rows, "Wipe Visor"); tb = Tree(w.Card).OfType<TextBox>().ToArray(); Check("edit: a built-in's name is fixed", tb[0].IsReadOnly); tb[0].Text = "Mine"; tb[1].Text = "Y"; Click(w.Card, "Save"); Check("edit: built-in key changed, name kept", c[0].Label == "Wipe Visor" && c[0].Key == "Y" && c[0].Locked);
                Click(rows, "Wave"); Click(w.Card, "Cancel"); Check("edit: cancel", !w.Dialog && c[2].Label == "Wave"); Click(rows, "\uE711"); Eq("delete: gone", c.Count, 2);
                Call(w.W, "SaveConfig"); w.Reopen(); Check("a changed built-in is kept", F<List<Cmd>>(w.W, "commands")[0].Key == "Y" && F<bool>(w.W, "autostart"));
            }
        }

        // ---------- shader cache and user.cfg ----------
        static void TestShaderCache() {
            using (World w = new World().Open()) {
                DependencyObject dash = F<DependencyObject>(w.W, "dashView"); Border btn = F<Border>(w.W, "shaderClrBtn"); Func<string> st = delegate { return Txt(w.W, "shaderStatus"); };
                Up(btn); Eq("cache: none there", st(), "no shader cache found at " + w.Cache); Check("cache: no question", !w.Dialog);
                string v = Path.Combine(w.Cache, "starcitizen_(sc-alpha-5.0)_x"); Write(Path.Combine(v, @"GraphicsSettings\GraphicsSettings.json"), "{\"GraphicsRenderer\": 1}"); Write(Path.Combine(v, @"shaders\a.bin"), new string('x', 3000)); Write(Path.Combine(v, "b.bin"), "x"); Write(Path.Combine(w.Cache, @"old\c.bin"), "x"); Write(Path.Combine(w.Cache, "d.bin"), "x");
                Write(Path.Combine(w.Dir, @"Star Citizen Other\keep.bin"), "x");
                Call(w.W, "RefreshShaderSize"); Until("cache: size", delegate { return Txt(w.W, "shaderSizeTxt") == "Cache size: 3 KB"; });
                Seam.GameRunning = true; Call(w.W, "ClearShaderCache"); Eq("cache: not while the game runs", st(), "close Star Citizen first - it's holding the cache open"); Check("cache: no question while it runs", !w.Dialog);
                Call(w.W, "UpdateShaderCard"); Eq("cache: button greyed", btn.Opacity, 0.4); Eq("cache: note", F<TextBlock>(w.W, "shaderRunNote").Visibility, Visibility.Visible); Eq("cache: StarStrings greyed too", F<Border>(w.W, "ssUpdateBtn").Opacity, 0.4); Up(btn); Up(F<Border>(w.W, "cvApplyBtn")); Up(F<Border>(w.W, "ssUpdateBtn")); Check("cache: greyed buttons do nothing", !w.Dialog);
                Seam.GameRunning = false; Call(w.W, "UpdateShaderCard"); Eq("cache: button back", btn.Opacity, 1.0);
                Up(btn); Has("cache: shows the folder", w.DialogText, w.Cache); Click(w.Card, "Cancel"); Check("cache: cancel keeps it", File.Exists(Path.Combine(w.Cache, "d.bin")));
                Up(btn); Click(w.Card, "Clear cache"); Until("cache: cleared", delegate { return st() == "shader cache cleared - it rebuilds on next launch"; });
                Eq("cache: only the renderer choice is left", string.Join(",", Directory.GetFiles(w.Cache, "*", SearchOption.AllDirectories).Select(Path.GetFileName)), "GraphicsSettings.json"); Check("cache: its neighbours are left alone", File.Exists(Path.Combine(w.Dir, @"Star Citizen Other\keep.bin")) && File.Exists(w.P("LIVE", Keybinds.Rel)));
                Write(Path.Combine(w.Cache, "locked.bin"), "x"); using (File.Open(Path.Combine(w.Cache, "locked.bin"), FileMode.Open, FileAccess.Read, FileShare.None)) { Up(btn); Click(w.Card, "Clear cache"); Until("cache: a locked file is reported", delegate { return st().StartsWith("could not fully clear"); }); }
                long[] sizes = { 5, 2048, 3 << 20, 5L << 30 }; string[] text = { "5 B", "2 KB", "3" + 0.0.ToString(".0") + " MB", "5" + 0.0.ToString(".00") + " GB" }; for (int i = 0; i < 4; i++) Eq("size " + sizes[i], Call(typeof(MainWindow), "FmtSize", sizes[i]), text[i]);
            }
        }
        static void TestVfxTweaks() {
            using (World w = new World().Open()) {
                Func<string> st = delegate { return Txt(w.W, "shaderStatus"); }, cur = delegate { return Txt(w.W, "cvCurrent"); }; Border apply = F<Border>(w.W, "cvApplyBtn"); Dropdown mips = F<Dropdown>(w.W, "cvMips"); string cfg = w.P("LIVE", "user.cfg");
                Eq("vfx: not set", cur(), "not set (game defaults)"); Eq("vfx: the default is picked", mips.Value, "2 - Quarter resolution"); Choose(mips, "0 - Full resolution"); Check("vfx: unsaved", F<bool>(w.W, "cvDirty"));
                Call(w.W, "RefreshChannels"); Eq("vfx: a refresh keeps the choice", mips.Value, "0 - Full resolution"); Up(apply); Has("vfx: shows the lines", w.DialogText, "r_texturesStreamingVFXDesiredMips = 0\ne_ParticleTexturePreLoading = 0"); Click(w.Card, "Apply");
                Eq("vfx: written", st(), "VFX tweaks written to LIVE user.cfg"); Has("vfx: read back", cur(), "\uE73E mips 0 · pre off"); Has("vfx: the rest is kept", File.ReadAllText(cfg), "r_foo = 1"); Check("vfx: saved", !F<bool>(w.W, "cvDirty"));
                Up(apply); Seam.GameRunning = true; Click(w.Card, "Apply"); Eq("vfx: game started meanwhile", st(), "close Star Citizen first - user.cfg is only read at launch"); Call(w.W, "CvApply"); Check("vfx: no question while it runs", !w.Dialog); Seam.GameRunning = false;
                using (File.Open(cfg, FileMode.Open, FileAccess.Read, FileShare.None)) { Call(w.W, "CvRefresh"); Eq("vfx: locked file", cur(), "can't read user.cfg"); Up(apply); Click(w.Card, "Apply"); Has("vfx: a failed write is shown", st(), "user.cfg write failed: "); }
                File.WriteAllText(cfg, "e_ParticleTexturePreLoading = 1\r\n"); Call(w.W, "CvRefresh"); Eq("vfx: half set", cur(), "mips unset · pre on"); Choose(F<Dropdown>(w.W, "cvChannel"), "HOTFIX"); Eq("vfx: other version", cur(), "not set (game defaults)");
                TextBox r = F<TextBox>(w.W, "scRoot"); r.Text = Path.Combine(w.Dir, "gone"); Call(w.W, "CvApply"); Has("vfx: no such version", st(), "channel not found: "); r.Text = "\"C:\\x\""; Call(w.W, "CvApply"); Has("vfx: invalid folder", st(), "SC folder path is invalid");
            }
        }

        // ---------- backups and the game's folder ----------
        static void TestBackupCard() {
            using (World w = new World().Open()) {
                DependencyObject dash = F<DependencyObject>(w.W, "dashView"); Func<string> st = delegate { return Txt(w.W, "bkStatus"); }; string bk = Path.Combine(w.Dir, "Backups");
                Eq("backup: versions found", string.Join(",", Items(F<Dropdown>(w.W, "bkChannel"))), "HOTFIX,LIVE"); Choose(F<Dropdown>(w.W, "bkChannel"), "LIVE"); Click(dash, "Back up now"); Until("backup: done", delegate { return Items(F<Dropdown>(w.W, "cpFrom")).Any(x => x.StartsWith("LIVE-")); });
                string snap = Path.GetFileName(Directory.GetDirectories(bk).Single()); Check("backup: listed", Items(F<Dropdown>(w.W, "cpFrom")).Contains(snap)); Check("backup: the files", File.Exists(Path.Combine(bk, snap, "user.cfg")) && File.Exists(Path.Combine(bk, snap, Keybinds.Rel)));
                Choose(F<Dropdown>(w.W, "cpFrom"), "LIVE (current)"); Choose(F<Dropdown>(w.W, "cpTo"), "LIVE"); Click(dash, "Copy / Restore"); Check("copy: no question", !w.Dialog);
                Choose(F<Dropdown>(w.W, "cpTo"), "HOTFIX"); Choose(F<Dropdown>(w.W, "cpFrom"), snap); Click(dash, "Copy / Restore"); Has("copy: asks", w.DialogText, "HOTFIX channel"); Check("copy: nothing before the answer", !File.Exists(w.P("HOTFIX", "user.cfg"))); Click(w.Card, "Copy / Restore");
                Until("copy: the files", delegate { return File.Exists(w.P("HOTFIX", "user.cfg")) && Read(w.P("HOTFIX", "user.cfg")) == "r_foo = 1\r\n"; }); Check("copy: the source stays", File.Exists(Path.Combine(bk, snap, "user.cfg"))); Until("copy: finished", delegate { return st().Contains("HOTFIX"); });
                Choose(F<Dropdown>(w.W, "cpFrom"), snap); Directory.Delete(Path.Combine(bk, snap), true); Click(dash, "Copy / Restore"); Check("copy: source gone, no question", !w.Dialog);
                foreach (string box in new[] { "User settings & bindings (user\\)", "StarStrings text mod (data\\Localization\\)", "Game settings (user.cfg - whole file)" }) Up(Switch(dash, box));
                string was = st(); Click(dash, "Back up now"); Until("backup: nothing ticked is said", delegate { return st() != was && !st().EndsWith("..."); }); Eq("backup: nothing ticked, nothing copied", Directory.Exists(bk) ? Directory.GetFiles(bk, "*", SearchOption.AllDirectories).Length : 0, 0);
                Directory.Delete(w.P("LIVE", ""), true); was = st(); Click(dash, "Back up now"); Check("backup: a missing version is said", st() != was);
            }
        }
        static void TestPickFolder() {
            using (World w = new World().Open()) {
                DependencyObject set = F<DependencyObject>(w.W, "setView"); TextBox box = F<TextBox>(w.W, "scRoot"); Click(set, "Browse..."); Eq("folder: cancelled", box.Text, w.Sc);
                string other = Path.Combine(w.Dir, "sc2"); Directory.CreateDirectory(Path.Combine(other, @"PTU\user")); Seam.Folder = Path.Combine(other, "PTU"); Click(set, "Browse..."); Eq("folder: a version's own folder means the one above", box.Text, other); Eq("folder: saved", w.Conf("starstrings_root"), other); Eq("folder: its versions", string.Join(",", Items(F<Dropdown>(w.W, "ssChannel"))), "PTU");
                Eq("folder: the servers see it", BindsServer.ScRoot(), other);
                string empty = Path.Combine(w.Dir, "empty"); Directory.CreateDirectory(empty); Seam.Folder = empty; Click(set, "Browse..."); Has("folder: no game there", w.DialogText, "No Star Citizen channels found"); Eq("folder: asks first", box.Text, other); Click(w.Card, "Use anyway"); Eq("folder: used anyway", box.Text, empty); Eq("folder: the usual versions", string.Join(",", Items(F<Dropdown>(w.W, "bkChannel"))), "LIVE,HOTFIX");
            }
        }

        // ---------- name overrides ----------
        static void KeyDown(UIElement e, Key k) { KeyEventArgs a = new KeyEventArgs(Keyboard.PrimaryDevice, new NoSource(), 0, k) { RoutedEvent = UIElement.KeyDownEvent }; e.RaiseEvent(a); }
        class NoSource : PresentationSource { protected override CompositionTarget GetCompositionTargetCore() { return null; } public override bool IsDisposed { get { return false; } } public override Visual RootVisual { get { return null; } set { } } }
        static void TestOverrides() {
            using (World w = new World().Open()) {
                DependencyObject dash = F<DependencyObject>(w.W, "dashView"); string ini = w.P("LIVE", @"data\Localization\english\global.ini"); Func<string> st = delegate { return Txt(w.W, "ovrStatus"); }; List<LocOverride> ov = F<List<LocOverride>>(w.W, "overrides");
                Call(w.W, "ShowOverrideGroups"); Click(w.Card, "Ships"); Until("names: the list opens", delegate { return w.DialogText.Contains("Aegis Gladius"); }); Label(w.Card, "2 ships"); Check("names: short names aren't listed", !w.DialogText.Contains("_short"));
                TextBox q = Tree(w.Card).OfType<TextBox>().First(); q.Text = "aur rsi"; Label(w.Card, "1 of 2"); q.Text = ""; Click(w.Card, "‹ Back"); Label(w.Card, "What do you want to rename?"); Click(w.Card, "Ships"); Until("names: again", delegate { return w.DialogText.Contains("Aegis Gladius"); });
                Click(w.Card, "Aegis Gladius"); TextBox tb = Tree(w.Card).OfType<TextBox>().First(); Eq("names: starts as the original", tb.Text, "Aegis Gladius"); tb.Text = "Glad"; Label(w.Card, "4 characters  ·  original 13  (9 shorter)"); Click(w.Card, "Reset to original"); Eq("names: reset", tb.Text, "Aegis Gladius"); tb.Text = "Glad"; KeyDown(tb, Key.Enter);
                Until("names: applied", delegate { return st() == "\uE73E applied to LIVE - restart Star Citizen to see it"; }); byte[] b = File.ReadAllBytes(ini); Check("names: the file's mark is kept", b[0] == 0xEF && b[1] == 0xBB); Eq("names: only that line changed", Read(ini), Ini.Replace("=Aegis Gladius", "=Glad")); Eq("names: saved", w.Conf("ovr"), "Ships\tvehicle_NameAEGS_Gladius\tAegis Gladius\tGlad\tGlad"); Eq("names: count", Txt(w.W, "ovrCount"), "· 1");
                Call(w.W, "RunOverrides", new object[] { null }); Until("names: nothing to do", delegate { return st() == "\uE73E all applied (LIVE)"; });
                Click(dash, "Glad"); tb = Tree(w.Card).OfType<TextBox>().First(); Eq("names: edit starts as the override", tb.Text, "Glad"); tb.Text = "G2"; Click(w.Card, "Save"); Until("names: changed again", delegate { return Read(ini).Contains("Gladius=G2"); }); Until("names: settled", delegate { return ov[0].Applied == "G2"; }); Eq("names: the true original is remembered", ov[0].Original, "Aegis Gladius");
                Click(dash, "G2"); KeyDown(Tree(w.Card).OfType<TextBox>().First(), Key.Escape); Check("names: Esc closes", !w.Dialog);
                Call(w.W, "ShowOverrideGroups"); Click(w.Card, "Ships"); Until("names: the list shows the rename", delegate { return w.DialogText.Contains("→ G2") && w.DialogText.Contains("Aegis Gladius"); }); Click(w.Card, "Cancel");
                File.WriteAllText(ini, Ini.Replace("Aegis Gladius", "Aegis Gladius II")); Call(w.W, "RunOverrides", new object[] { null }); Until("names: StarStrings changed the original", delegate { return ov[0].Original == "Aegis Gladius II"; }); Has("names: and ours is put back", Read(ini), "=G2");
                ov.Add(new LocOverride { Group = "Ships", Key = "vehicle_NameGONE", Original = "x", Name = "y" }); Call(w.W, "RunOverrides", new object[] { null }); Until("names: a ship that's gone", delegate { return st() == "1 name(s) not found in LIVE"; }); ov.RemoveAt(1);
                Call(w.W, "RefreshOverrides"); Click(dash, "\uE711"); Until("names: removing puts the original back", delegate { return Read(ini).Contains("=Aegis Gladius II"); }); Eq("names: none left", ov.Count, 0); Until("names: says so", delegate { return st().StartsWith("\uE73E"); });
                Call(w.W, "ShowRenameForm", "Ships", "vehicle_NameRSI_Aurora,P", "RSI Aurora", null); Click(w.Card, "Save"); Eq("names: the same name is no override", ov.Count, 0);
                Call(w.W, "ShowRenameForm", "Ships", "vehicle_NameRSI_Aurora,P", "RSI Aurora", null); Tree(w.Card).OfType<TextBox>().First().Text = "Aur"; Click(w.Card, "Save"); Until("names: a key with ,P", delegate { return Read(ini).Contains("vehicle_NameRSI_Aurora,P=Aur\r\n"); }); Pump();
                Click(dash, "Aur"); Tree(w.Card).OfType<TextBox>().First().Text = " "; Click(w.Card, "Save"); Until("names: blank removes it", delegate { return ov.Count == 0 && Read(ini).Contains("=RSI Aurora"); }); Pump();
                ov.Add(new LocOverride { Group = "Ships", Key = "k", Original = "x", Name = "y" }); Choose(F<Dropdown>(w.W, "ssChannel"), "HOTFIX"); Eq("names: no file for that version", st(), "no global.ini in HOTFIX - install StarStrings first"); Call(w.W, "ShowOverrideGroups"); Click(w.Card, "Ships"); Has("names: explains", w.DialogText, "StarStrings not installed"); Click(w.Card, "OK"); Check("names: OK closes", !w.Dialog);
            }
        }

        // ---------- graphics ----------
        static void TestGraphicsSettings() {
            using (World w = new World()) {
                string v = Path.Combine(w.Cache, "starcitizen_(sc-alpha-5.0)_x", @"GraphicsSettings\GraphicsSettings.json"); Write(v, "{ \"GraphicsRenderer\": 1, \"b\": 2 }"); w.Open(); string file = w.P("LIVE", GameSettings.Rel);
                Call(w.W, "ShowScreen", "Graphics"); DependencyObject gs = F<DependencyObject>(w.W, "gsView"); Dictionary<string, FrameworkElement> tabs = F<Dictionary<string, FrameworkElement>>(w.W, "gsPanels"); Func<string, string> cur = delegate (string k) { return (string)Call(w.W, "Cur", k); };
                Eq("graphics: file line", Txt(w.W, "gsFileLine"), "LIVE · attributes.xml · 5 settings"); Eq("graphics: game line", Txt(w.W, "gsGameLine"), "Star Citizen is closed - safe to edit"); Eq("graphics: nothing changed", Txt(w.W, "gsCount"), "no changes");
                Up(F<Dictionary<string, Border>>(w.W, "gsSubBtn")["Quality"]); Eq("graphics: tab", tabs["Quality"].Visibility, Visibility.Visible); Eq("graphics: other tab hidden", tabs["Display"].Visibility, Visibility.Collapsed);
                Func<string, DependencyObject> row = delegate (string label) { DependencyObject d = F<Dictionary<string, TextBlock>>(w.W, "gsLabels")[label]; return VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(d)); };
                Click(row("SysSpec_Fog"), "Ultra"); Eq("graphics: one change", Txt(w.W, "gsCount"), "1 setting"); Has("graphics: shown in the game's words", string.Concat(((TextBlock)F<StackPanel>(w.W, "gsDiff").Children[0]).Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)), "Fog  Medium  →  Ultra"); Eq("graphics: badge", F<Dictionary<string, TextBlock>>(w.W, "gsSubBadge")["Quality"].Text, "1"); Eq("graphics: marked", F<Dictionary<string, TextBlock>>(w.W, "gsLabels")["SysSpec_Fog"].Text, "Fog  •");
                Click(row("SysSpec_TextureGround"), "Medium"); Eq("graphics: a level the game lacks can't be picked", Txt(w.W, "gsCount"), "1 setting");
                Click(row("GraphicsRenderer"), "Direct3D 11"); Border vs = Tree(row("VSync")).First(IsToggle) as Border; Check("graphics: VSync's default is on", On(vs)); Up(vs); Eq("graphics: VSync off", cur("VSync"), "0"); Up(vs); Eq("graphics: back to where it was is no change", Txt(w.W, "gsCount"), "2 settings"); Up(Tree(row("MotionBlur")).First(IsToggle) as Border);
                Dropdown res = Tree(row("Resolution")).OfType<Dropdown>().Single(); Eq("graphics: resolution", res.Value, "3840 × 2160"); Choose(res, "2560 × 1440"); Eq("graphics: both numbers", cur("Width") + cur("Height"), "25601440"); Slide(Tree(row("FOV")).OfType<MonSlider>().Single(), 100); Eq("graphics: field of view is stored the other way up", Math.Round(GameSettings.FovHorizontal(GameSettings.ParseNum(cur("FOV"), 0), 16.0 / 9)), 116.0); Slide(Tree(row("Sharpening")).OfType<MonSlider>().Single(), 50);
                Click(row("UpscalingTechnique"), "NVidia DLSS/DLAA"); Eq("graphics: the DLSS model shows with DLSS", ((UIElement)row("UpscalingModel")).Visibility, Visibility.Visible); Click(row("UpscalingTechnique"), "AMD FSR"); Eq("graphics: and hides without", ((UIElement)row("UpscalingModel")).Visibility, Visibility.Collapsed);
                Seam.GameRunning = true; Up(F<Border>(w.W, "gsSave")); Has("graphics: not while the game runs", w.DialogText, "Close Star Citizen first"); Click(w.Card, "OK"); Call(w.W, "GsStatus"); Eq("graphics: running line", Txt(w.W, "gsGameLine"), "Star Citizen is running - close it to save"); Seam.GameRunning = false; Call(w.W, "GsStatus"); Eq("graphics: file untouched so far", File.ReadAllText(file), Attrs);
                Up(F<Border>(w.W, "gsSave")); Has("graphics: saved", Txt(w.W, "gsToast"), "\uE73E Saved 8 settings to LIVE. Backups: attributes.LIVE."); string now = File.ReadAllText(file); foreach (string part in new[] { "\"SysSpec_Fog\" value=\"5\"", "\"Width\" value=\"2560\"", "\"MotionBlur\" value=\"", "\"Other\" value=\"keep me\"" }) Has("graphics: in the file", now, part);
                Eq("graphics: renderer saved, the rest of its file kept", File.ReadAllText(v), "{ \"GraphicsRenderer\": 0, \"b\": 2 }"); Eq("graphics: backup is the old file", File.ReadAllText(Directory.GetFiles(w.Backups, "attributes.LIVE.*").Single()), Attrs);
                Click(row("SysSpec_Fog"), "Low"); File.WriteAllText(file, now.Replace("keep me", "new")); File.SetLastWriteTime(file, DateTime.Now.AddMinutes(1)); Call(w.W, "GsStatus"); Has("graphics: the game rewrote it, edits kept", Txt(w.W, "gsToast"), "The game changed these settings. Revert"); Eq("graphics: edit still there", cur("SysSpec_Fog"), "1"); Up(F<Border>(w.W, "gsRevert")); Eq("graphics: revert reads the file", cur("SysSpec_Fog") + cur("Other"), "5new"); Up(F<Border>(w.W, "gsSave"));
                for (int i = 0; i < 20; i++) F<Dictionary<string, string>>(w.W, "gsCur")["extra" + i] = "1"; Click(tabs["Quality"], "Ultra"); Has("graphics: long list is cut short", ((TextBlock)F<StackPanel>(w.W, "gsDiff").Children.Cast<UIElement>().Last()).Text, "more, all saved together"); Eq("graphics: a preset stops at what the game has", cur("SysSpec_Shading") + cur("SysSpec_TextureGround"), "43"); Click(tabs["Quality"], "Medium"); Eq("graphics: missing level = the one below", cur("SysSpec_TextureGround") + cur("SysSpec_Fog"), "12");
                Choose(F<Dropdown>(w.W, "gsChannel"), "HOTFIX"); Eq("graphics: switching drops the edits and says so", Txt(w.W, "gsToast"), "Unsaved changes were discarded when switching to HOTFIX."); Eq("graphics: no file there", Txt(w.W, "gsFileLine"), "No attributes.xml for HOTFIX yet - start the game once"); Check("graphics: no renderer to change there", !((UIElement)row("GraphicsRenderer")).IsEnabled); Click(row("SysSpec_Fog"), "Low"); Up(F<Border>(w.W, "gsSave")); Check("graphics: nothing is made there", !File.Exists(w.P("HOTFIX", GameSettings.Rel)));
                Eq("graphics: words for unknown values", (string)Call(w.W, "Shown", "SysSpec_Fog", "9") + Call(w.W, "Shown", "nope", "x") + Call(w.W, "Shown", "VSync", "0") + Call(w.W, "Shown", "VSync", "1") + Call(w.W, "Shown", "x", "") + Call(w.W, "Shown", "Sharpening", "0.5"), "value 9xNoYes(none)50");
            }
            using (World w = new World().Open()) {   // the backup can't be made: the settings must stay as they are
                Call(w.W, "ShowScreen", "Graphics"); File.WriteAllText(w.Backups, "a file in the way"); F<Dictionary<string, string>>(w.W, "gsCur")["SysSpec_Fog"] = "5"; Call(w.W, "GsSaveClick"); Has("graphics: no backup, no save", Txt(w.W, "gsToast"), "Couldn't save: "); Eq("graphics: file untouched", File.ReadAllText(w.P("LIVE", GameSettings.Rel)), Attrs);
                using (File.Open(w.P("LIVE", GameSettings.Rel), FileMode.Open, FileAccess.Read, FileShare.None)) Call(w.W, "GsLoad"); Has("graphics: a locked file", Txt(w.W, "gsFileLine"), "Can't read attributes.xml: ");
            }
        }

        static void TestGraphicsSaveOrder() {
            const string Old = "{ \"GraphicsRenderer\": 1, \"b\": 2 }", New = "{ \"GraphicsRenderer\": 0, \"b\": 2 }";
            foreach (string c in new[] { "no backup", "settings locked", "renderer locked", "only the renderer", "only the renderer, locked", "renderer gone", "all fine" }) using (World w = new World()) {
                string v = Path.Combine(w.Cache, "starcitizen_(sc-alpha-5.0)_x", @"GraphicsSettings\GraphicsSettings.json"), file = w.P("LIVE", GameSettings.Rel); Write(v, Old); w.Open(); Call(w.W, "ShowScreen", "Graphics");
                Dictionary<string, string> cur = F<Dictionary<string, string>>(w.W, "gsCur"); if (!c.StartsWith("only")) cur["SysSpec_Fog"] = "5"; cur[Renderer.Key] = "0"; if (c == "no backup") File.WriteAllText(w.Backups, "in the way"); if (c == "renderer gone") File.WriteAllText(v, "{}");
                using (c.EndsWith("locked") ? File.Open(c == "settings locked" ? file : v, FileMode.Open, FileAccess.Read, FileShare.Read) : null) Call(w.W, "GsSaveClick");
                string said = Txt(w.W, "gsToast"); bool set = c == "renderer locked" || c == "all fine", rend = c == "only the renderer" || c == "all fine";
                Eq("save, " + c + ": the settings", File.ReadAllText(file) != Attrs, set); Eq("save, " + c + ": the renderer", File.ReadAllText(v), rend ? New : c == "renderer gone" ? "{}" : Old);
                Check("save, " + c + ": says so: " + said, c == "renderer locked" ? said.StartsWith("Saved 1 setting to LIVE, but not the renderer: ") : rend ? said.StartsWith("\uE73E Saved " + (set ? "2 settings" : "1 setting") + " to LIVE. Backup") : said.StartsWith("Couldn't save: "));
                Eq("save, " + c + ": what isn't saved is still marked", ((List<string>)Call(w.W, "GsChangedKeys")).Count, rend ? 0 : c == "renderer locked" || c.StartsWith("only") ? 1 : 2); if (c == "renderer locked") Eq("save, " + c + ": and shown", Txt(w.W, "gsCount"), "1 setting");
                if (!rend) continue;
                string bak = Directory.GetFiles(w.Backups, "GraphicsSettings.LIVE.*.json").FirstOrDefault(); Eq("save, " + c + ": the renderer's old file is kept", bak == null ? null : File.ReadAllText(bak), Old); if (bak != null) Has("save, " + c + ": named", said, Path.GetFileName(bak)); if (set) Whole(w, "Graphics, after a save", 1340, 940); Eq("save, " + c + ": the other backup", Directory.GetFiles(w.Backups, "attributes.LIVE.*.xml").Length, set ? 1 : 0);
                Eq("save, " + c + ": the restore list holds what it can restore", BindBackups.List().Count, set ? 1 : 0); for (int i = 0; i < BindBackups.Keep; i++) BindBackups.Add(v, "GraphicsSettings", "LIVE"); Eq("save, " + c + ": many saves in a day don't push out the first", Directory.GetFiles(w.Backups, "GraphicsSettings.LIVE.*.json").Length, BindBackups.Keep + 1); Check("save, " + c + ": it is still there", bak != null && File.Exists(bak));
                int moved, had = Directory.GetFiles(w.Backups).Length; string to = Path.Combine(w.Dir, "moved"); Eq("save, " + c + ": all move along", BindBackups.MoveTo(w.Backups, to, out moved), 0); Eq("save, " + c + ": and arrive", Directory.GetFiles(to).Length, had);
            }
        }

        // ---------- bindings ----------
        static void TestBindingsTab() {
            using (World w = new World().Open()) {
                Call(w.W, "ShowScreen", "Bindings"); DependencyObject kb = F<DependencyObject>(w.W, "kbPanel"); string f = w.P("LIVE", Keybinds.Rel); Func<string> get = delegate { return Keybinds.GetKb(File.ReadAllText(f), Keybinds.VisorMap, Keybinds.VisorAction); }; Border sw = Switch(kb, "Visor HUD"); Func<string> st = delegate { return Txt(w.W, "kbStatus"); };
                Check("binds: off at first", !On(sw)); Up(sw); Eq("binds: on = Left Arrow", get(), "left"); Eq("binds: says so", st(), "\uE73E Set to Left Arrow in LIVE"); Check("binds: switch on", On(sw)); Eq("binds: backed up first", File.ReadAllText(Directory.GetFiles(w.Backups, "actionmaps.LIVE.*").Single()), Maps);
                Choose(F<Dropdown>(w.W, "kbKey"), "Home"); Eq("binds: other key", get(), "home"); Eq("binds: other binds kept", Keybinds.GetKb(File.ReadAllText(f), "spaceship_movement", "v_toggle_landing_system"), "g");
                Choose(F<Dropdown>(w.W, "hkKbDrop"), "Home"); Eq("binds: a clash with the overlay key is shown", F<TextBlock>(w.W, "kbClash").Visibility, Visibility.Visible); Eq("binds: both hotkey lists agree", F<Dropdown>(w.W, "monHotkeyDrop").Value, "Home"); Up(Switch(kb, "Stats overlay")); Eq("binds: no clash with the hotkey off", F<TextBlock>(w.W, "kbClash").Visibility, Visibility.Collapsed); Eq("binds: hotkey off saved", w.Conf("mon_hotkey_on"), "0");
                Seam.GameRunning = true; Up(sw); Has("binds: not while the game runs", st(), "Close Star Citizen first"); Eq("binds: unchanged", get(), "home"); Check("binds: switch goes back", On(sw)); Seam.GameRunning = false; Up(sw); Eq("binds: off removes it", get(), null); Eq("binds: says removed", st(), "\uE73E Key removed in LIVE");
                File.WriteAllText(f, Keybinds.SetKb(File.ReadAllText(f), Keybinds.VisorMap, Keybinds.VisorAction, "f3")); Call(w.W, "KbRefresh"); Eq("binds: a key from the game's menu", F<Dropdown>(w.W, "kbKey").Value, "f3");
                File.WriteAllText(f, "<broken"); Up(sw); Has("binds: a broken file isn't written", st(), "Couldn't save: "); Eq("binds: still as it was", File.ReadAllText(f), "<broken"); Choose(F<Dropdown>(w.W, "gsChannel"), "HOTFIX"); Has("binds: no file there", Txt(w.W, "kbCurrent"), "No keybinds file for HOTFIX yet"); Up(sw); Check("binds: none is made", !File.Exists(w.P("HOTFIX", Keybinds.Rel)));
                int opened = w.Opened.Count; Click(kb, "Open the editor"); Check("binds: no editor without the web page", w.Opened.Count == opened); Has("binds: and it says where to switch it on", w.DialogText, "Telemetry tab"); Click(w.Card, "OK"); Click(kb, "Open the folder"); Eq("binds: its folder", w.Opened.Last(), BindsServer.Home());
                Has("binds: no profile", Txt(w.W, "kbEditorStatus"), "the binds in the game itself"); Write(Path.Combine(BindsServer.Home(), BindsServer.ProfileName), "x"); Call(w.W, "KbEditorStatus"); Has("binds: ready", Txt(w.W, "kbEditorStatus"), "Works on your profile, ");
                TextBlock t = new TextBlock(); string all = ""; foreach (ClaudeLink.State s in Enum.GetValues(typeof(ClaudeLink.State))) { Call(typeof(MainWindow), "ClaudeShow", t, s); all += t.Text; } foreach (string p in new[] { "Added, but switched off in Claude", "Couldn't check", "Not added" }) Has("claude: states", all, p);
            }
        }
        static void TestBindBackupFolder() {
            using (World w = new World().Open()) {
                DependencyObject kb = F<DependencyObject>(w.W, "kbPanel"); Func<string> st = delegate { return Txt(w.W, "bbStatus"); }; string f = w.P("LIVE", Keybinds.Rel);
                Eq("backups: the chosen folder is shown after a start", Txt(w.W, "bbPath"), w.Backups);
                Click(kb, "Change log"); Has("backups: no log yet", st(), "Nothing is logged yet"); Click(kb, "Restore..."); Has("backups: none yet", w.DialogText, "No backups yet"); Click(w.Card, "OK");
                Call(w.W, "KbWrite", "left"); Write(BindLog.PathOf(), "x"); Click(kb, "Change log"); Eq("backups: the log opens", w.Opened.Last(), BindLog.PathOf()); Click(kb, "Open"); Eq("backups: the folder opens", w.Opened.Last(), w.Backups);
                BindBackups.Add(w.P("LIVE", GameSettings.Rel), BindBackups.Settings, "LIVE"); File.WriteAllText(Path.Combine(w.Backups, "layout_ShadowHound.20260101-010101.xml"), Maps); File.WriteAllText(Path.Combine(w.Backups, "layout_ShadowHound.LIVE.20260101-010102.xml"), Maps);
                Click(kb, "Restore..."); foreach (string s in new[] { "Game settings  ·  LIVE", "Your profile", "Your profile  ·  the copy in LIVE" }) Label(w.Card, s); Border row = (Border)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(Label(w.Card, "Binds in the game  ·  LIVE"))); Hover(row); Up(row);
                Has("backups: asks", w.DialogText, "Restore this backup?"); Seam.GameRunning = true; Click(w.Card, "Restore"); Has("backups: not while the game runs", st(), "Close Star Citizen first"); Seam.GameRunning = false; Check("backups: bind still there", File.ReadAllText(f).Contains("kb1_left"));
                Click(kb, "Restore..."); Up((UIElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(Label(w.Card, "Binds in the game  ·  LIVE")))); Click(w.Card, "Restore"); Has("backups: restored", st(), "Restored: Binds in the game"); Eq("backups: the old binds are back", File.ReadAllText(f), Maps);
                Click(kb, "Change..."); Check("backups: cancelled", !w.Dialog); Seam.Folder = w.P("LIVE", "user"); Click(kb, "Change..."); Has("backups: not inside the game", w.DialogText, "Can't use that folder"); Click(w.Card, "OK"); Seam.Folder = w.Backups; Click(kb, "Change..."); Check("backups: the same folder", !w.Dialog);
                string to = Path.Combine(w.Dir, "new backups"); int n = Directory.GetFiles(w.Backups).Length; Seam.Folder = to; Click(kb, "Change..."); Click(w.Card, "Use this folder"); Until("backups: moved", delegate { return st() == "Done. " + n + " backups moved here."; }); Eq("backups: there", Directory.GetFiles(to).Length, n); Eq("backups: saved", w.Conf("bind_backups"), to); BindBackups.Root = null; w.Reopen(); Eq("backups: the new folder is shown after a restart", Txt(w.W, "bbPath"), to); Eq("backups: and used", BindBackups.Dir(), to);
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(f), "actionmaps.starmaster-20260101-010101.xml"), Maps); Call(w.W, "BbCollect"); Until("backups: old ones are gathered", delegate { return st() == "Moved 1 older backups here."; });
            }
        }
        static void TestAutoBind() {
            using (World w = new World().Open()) {
                string f = w.P("LIVE", Keybinds.Rel); Func<string, string, string> get = delegate (string m, string a) { return Keybinds.GetKb(File.ReadAllText(f), m, a); };
                Seam.GameRunning = true; Call(w.W, "VisorAutoBind"); Eq("auto keys: not while the game runs", File.ReadAllText(f), Maps); Seam.GameRunning = false; File.WriteAllText(f, Keybinds.SetKb(Maps, "spaceship_general", "v_toggle_all_doors", "o")); Call(w.W, "VisorAutoBind");
                Eq("auto keys: visor", get(Keybinds.VisorMap, Keybinds.VisorAction), "left"); Eq("auto keys: the player's own key is kept", get("spaceship_general", "v_toggle_all_doors"), "o"); Eq("auto keys: doors on the ground", get("vehicle_general", "v_toggle_all_doors"), "insert"); Eq("auto keys: advanced HUD", get("spaceship_movement", "v_flight_advanced_hud_toggle"), "delete"); Eq("auto keys: MFD", get("vehicle_mfd", "v_mfd_soft_select_mfd_1_short"), "rctrl+f5");
                foreach (string k in new[] { "visor_auto", "doors_auto", "ahud_auto", "mfd_auto" }) Eq("auto keys: remembered, only where there is a file: " + k, w.Conf(k), "LIVE"); File.WriteAllText(f, Maps); Call(w.W, "VisorAutoBind"); Eq("auto keys: once only", File.ReadAllText(f), Maps); Thread.Sleep(50);
            }
            foreach (string[] c in new[] { new[] { "Left", "visor_auto" }, new[] { "Insert", "doors_auto" }, new[] { "Delete", "ahud_auto" } }) using (World w = new World("mon_hotkey=" + c[0] + "\r\n").Open()) { Call(w.W, "VisorAutoBind"); Eq("auto keys: not the overlay's own key " + c[0], w.Conf(c[1]), ""); Thread.Sleep(50); }
        }

        static void TestMfdKeys() {
            const string Prof = "<ActionMaps version=\"1\" profileName=\"ShadowHound\">\n</ActionMaps>\n";
            using (World w = new World("screen_on=0\r\n").Open()) {
                DependencyObject kb = F<DependencyObject>(w.W, "kbPanel"); Func<string> said = delegate { return Txt(w.W, "mfdSaid"); }; Func<Visibility> add = delegate { return F<Border>(w.W, "mfdAdd").Visibility; };
                string f = w.P("LIVE", Keybinds.Rel), p = BindsServer.ProfilePath(); File.WriteAllText(f, Maps); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, Prof);
                Func<string, int> gone = delegate (string x) { return Keybinds.Missing(File.ReadAllText(x), Keybinds.MfdBinds).Count; };
                Call(w.W, "ShowScreen", "Bindings"); Has("mfd keys: missing in the game", said(), "12 in LIVE"); Has("mfd keys: missing in the profile", said(), "12 in your profile"); Eq("mfd keys: offers to add", add(), Visibility.Visible);
                Seam.GameRunning = true; Click(kb, "Add the keys"); Has("mfd keys: not while the game runs", said(), "Close Star Citizen first"); Eq("mfd keys: nothing written", File.ReadAllText(f) + File.ReadAllText(p), Maps + Prof); Seam.GameRunning = false;
                Click(kb, "Add the keys"); Has("mfd keys: added", said(), "Added"); Eq("mfd keys: all there", gone(f) + gone(p), 0); Eq("mfd keys: no button any more", add(), Visibility.Collapsed); Eq("mfd keys: says so", Txt(w.W, "mfdState"), "\u2713 All set");
                Check("mfd keys: both files are backed up", BindBackups.List().Exists(delegate (BindBackups.Item i) { return i.Kind == BindBackups.Binds; }) && BindBackups.List().Exists(delegate (BindBackups.Item i) { return i.Kind == BindBackups.Profile; }));
                File.WriteAllText(p, Prof); Call(w.W, "VisorAutoBind"); Eq("mfd keys: go into the profile by themselves", gone(p), 0); Has("mfd keys: remembered", w.Conf("mfd_auto"), "PROFILE");
                File.WriteAllText(p, Prof); Call(w.W, "VisorAutoBind"); Eq("mfd keys: once only", File.ReadAllText(p), Prof); Call(w.W, "MfdRefresh"); Eq("mfd keys: then the row says what is missing", said(), "Missing: 12 in your profile."); 
                File.WriteAllText(f, Maps.Replace("</ActionProfiles>", "<actionmap name=\"other\"><action name=\"x\"><rebind input=\"kb1_rctrl+f5\"/></action></actionmap></ActionProfiles>")); Call(w.W, "MfdRefresh"); Click(kb, "Add the keys"); Has("mfd keys: a key in use is left alone", said(), "1 is still missing"); Eq("mfd keys: the others are there", gone(f), 1); Thread.Sleep(50);
            }
        }

        // ---------- hotkey ----------
        static void TestHotkey() {
            using (World w = new World("mon_overlay=1\r\n").Open()) {
                Call(w.W, "ApplyHotkey"); Eq("hotkey: Right by default", F(w.W, "hookVk"), 0x27); object[] a = { IntPtr.Zero, 0x312, (IntPtr)0xB001, IntPtr.Zero, false }; MethodInfo m = typeof(MainWindow).GetMethod("HotkeyHook", All); m.Invoke(w.W, a); Check("hotkey: hides the overlay", (bool)a[4] && !F<bool>(w.W, "monOverlayOn")); Eq("hotkey: saved", w.Conf("mon_overlay"), "0"); a[4] = false; a[2] = (IntPtr)5; m.Invoke(w.W, a); Check("hotkey: someone else's is left alone", !(bool)a[4] && !F<bool>(w.W, "monOverlayOn"));
                IntPtr p = Marshal.AllocHGlobal(32); try {
                    Marshal.WriteInt32(p, 0x27); Marshal.WriteInt32(p, 8, 0x10); Eq("hotkey: our own key presses don't count", Call(w.W, "LowLevelKeyboard", 0, (IntPtr)0x100, p), IntPtr.Zero); Check("hotkey: not held", !F<bool>(w.W, "hookDown"));
                    Set(w.W, "hookDown", true); Marshal.WriteInt32(p, 8, 0); Eq("hotkey: letting go is kept from other apps", Call(w.W, "LowLevelKeyboard", 0, (IntPtr)0x101, p), (IntPtr)1); Check("hotkey: released", !F<bool>(w.W, "hookDown")); Marshal.WriteInt32(p, 0x41); Eq("hotkey: other keys pass", Call(w.W, "LowLevelKeyboard", 0, (IntPtr)0x101, p), IntPtr.Zero);
                } finally { Marshal.FreeHGlobal(p); }
                Set(w.W, "monHotkeyOn", false); Call(w.W, "ApplyHotkey"); Eq("hotkey: off", F(w.W, "hookVk"), 0);
            }
        }

        // ---------- overlay ----------
        static void TestOverlayTab() {
            using (World w = new World("mon_overlay=1\r\n").Open()) {
                Call(w.W, "ShowScreen", "Overlay"); DependencyObject ov = F<DependencyObject>(w.W, "ovView");
                Call(w.W, "ApplyOverlay"); Check("overlay: not on the desktop from the tray", !Seam.Overlay); Seam.GameRunning = true; Call(w.W, "ApplyOverlay"); Check("overlay: there with the game", Seam.Overlay);
                Up(Switch(ov, "Only show over Star Citizen")); Check("overlay: only over the game", !Seam.Overlay); Seam.Process = "starcitizen"; Call(w.W, "ApplyOverlay"); Check("overlay: the game is in front", Seam.Overlay); Up(Switch(ov, "Show Overlay")); Check("overlay: off", !Seam.Overlay); Up(Switch(ov, "Show Overlay"));
                MonWindow mw = new MonWindow(); Set(w.W, "monWin", mw); mw.Left = 11; mw.Top = 22; foreach (string s in new[] { "Lock Position", "Show Colours", "Use custom names", "Show FPS" }.Where(x => Tree(ov).OfType<TextBlock>().Any(t => t.Text.Trim() == x))) Up(Switch(ov, s));
                Check("overlay: locked", F<bool>(mw, "locked") && F<bool>(w.W, "monLocked")); Check("overlay: colours off", !F<bool>(mw, "colors")); Check("overlay: FPS on", F<bool>(w.W, "monFpsOn")); Up(Switch(ov, "Show FPS")); Check("overlay: FPS off", !F<bool>(w.W, "monFpsOn"));
                Up(Tree(ov).OfType<Border>().Where(IsToggle).ElementAt(5)); Check("overlay: own names", F<bool>(w.W, "monNameOvr") && F<TextBox>(w.W, "monCpuNameBox").IsEnabled); F<TextBox>(w.W, "monCpuNameBox").Text = "My CPU"; F<TextBox>(w.W, "monGpuNameBox").Text = "My GPU"; Dropdown[] dd = Tree(ov).OfType<Dropdown>().Where(d => Items(d).Contains("Vivid blue")).ToArray(); Choose(dd[0], "Vivid blue"); Choose(dd[1], "Red");
                MonSlider[] sl = Tree(ov).OfType<MonSlider>().ToArray(); Slide(sl[0], 42); Slide(sl[1], 200); Eq("overlay: opacity in tens", F(w.W, "monOvAlpha"), 40); Eq("overlay: 100 at most", F(w.W, "monTextAlpha"), 100); Slide(sl[1], 50); Eq("overlay: text opacity shows", F<StackPanel>(mw, "content").Opacity, 0.5);
                Up((UIElement)VisualTreeHelper.GetParent(Label(ov, "Slate"))); Eq("overlay: box colour", ((SolidColorBrush)F<Border>(mw, "box").Background).Color.ToString(), "#66141A2B"); Call(w.W, "SaveConfig");
                foreach (string s in new[] { "mon_ovx=11", "mon_ovy=22", "mon_lock=1", "mon_colors=0", "mon_cpuname=My CPU", "mon_gpunamecol=ff6b7d", "mon_cpunamecol=3b82ff", "mon_ovcolor=141a2b", "mon_textalpha=50", "mon_ovalpha=40" }) Check("overlay: saved " + s, File.ReadAllLines(w.Cfg).Contains(s));
            }
        }
        static void TestMonWindow() {
            MonWindow m = new MonWindow(); TextBlock[] c = F<TextBlock[]>(m, "cpuC"), g = F<TextBlock[]>(m, "gpuC"); Func<TextBlock[], string> line = delegate (TextBlock[] t) { return string.Join("|", t.Select(x => x.Text)); };
            SysMon.Sample s = new SysMon.Sample { Fps = 90, CpuName = "AMD Ryzen 7 9800X3D 8-Core Processor", CpuTotal = 85.4, CpuTempC = 88, RamUsedGB = 38.4, RamTotalGB = 64, RamPct = 95, CpuPowerW = 50, GpuOk = true, GpuName = "NVIDIA GeForce RTX 5090", GpuPct = 10, GpuTempC = 40, VramUsedGB = 8, VramTotalGB = 32, VramPct = 90, GpuPowerW = 400 };
            m.Update(s); Eq("overlay line 1", line(c), "AMD Ryzen 7 9800X3D|85%|88°C|38GB|50W"); Eq("overlay line 2", line(g), "NVIDIA RTX 5090|10%|40°C|8GB|400W"); Eq("overlay FPS", F<TextBlock>(m, "fpsCell").Text, "90");
            Check("overlay colours by load", c[1].Foreground == Ui.Warn && c[2].Foreground == Ui.HotO && c[3].Foreground == Ui.Crit && g[1].Foreground == Ui.White && g[3].Foreground == Ui.HotO); Eq("AMD is red", c[0].Foreground.ToString(), "#FFFF4040"); Eq("NVIDIA is green", g[0].Foreground.ToString(), "#FF2FE06A");
            s.CpuName = "Mine"; s.CpuBrand = "Intel(R) Core(TM) i9 CPU"; m.Update(s); Eq("own name, Intel's blue", c[0].Text + c[0].Foreground, "Mine#FF3B82FF"); s.CpuNameColor = "76e0a1"; m.Update(s); Eq("own colour", c[0].Foreground.ToString(), "#FF76E0A1"); m.SetColors(false); m.Update(s); Check("no colours", c[0].Foreground == Ui.White && c[1].Foreground == Ui.White && c[2].Foreground == Ui.White);
            s.GpuOk = false; s.Fps = 0; s.CpuTempC = s.CpuPowerW = -1; s.GpuName = null; s.GpuBrand = null; m.SetColors(true); m.Update(s); Eq("no NVIDIA card", line(g), "|n/a|||"); Eq("no frames", F<TextBlock>(m, "fpsCell").Text, "—"); Eq("no temperature or watts", c[2].Text + c[4].Text, ""); s.Fps = -1; m.Update(s); Eq("FPS off", F<TextBlock>(m, "fpsCell").Visibility, Visibility.Collapsed); s.GpuBrand = "Something"; m.Update(s); Check("an unknown brand is white", g[0].Foreground == Ui.White);
            m.SetStyle(-5, "#102030", 200); Eq("0 % is still there to drag", ((SolidColorBrush)F<Border>(m, "box").Background).Color.ToString(), "#01102030"); m.SetStyle(500, null, -5); Eq("solid", ((SolidColorBrush)F<Border>(m, "box").Background).Color.ToString(), "#FF000000"); m.SetStyle(50, "zz", 50); m.SetLocked(true); Check("locked", F<bool>(m, "locked"));
            MonBar b = new MonBar(10); b.Set(150); Eq("bar: full", F<ColumnDefinition>(b, "fillCol").Width.Value, 100.0); b.Set(-1); Eq("bar: empty", F<ColumnDefinition>(b, "fillCol").Width.Value, 0.0);
            foreach (object[] t in new[] { new object[] { 84.0, Ui.White }, new object[] { 85.0, Ui.Warn }, new object[] { 90.0, Ui.HotO }, new object[] { 95.0, Ui.Crit } }) Check("load colour " + t[0], Ui.Load((double)t[0]) == t[1]); foreach (object[] t in new[] { new object[] { 79.0, Ui.White }, new object[] { 80.0, Ui.Warn }, new object[] { 88.0, Ui.HotO }, new object[] { 95.0, Ui.Crit } }) Check("heat colour " + t[0], Ui.LoadT((double)t[0]) == t[1]);
        }
        static void TestStatTiles() {
            using (World w = new World().Open()) {
                MainWindow.StatTile[] t = F<MainWindow.StatTile[]>(w.W, "statTiles"); SysMon.Sample s = new SysMon.Sample { CpuTotal = 12.6, CpuTempC = 55, RamUsedGB = 20, RamTotalGB = 64, GpuOk = true, GpuPct = 7, GpuTempC = 44, GpuPowerW = 90, VramUsedGB = 2, VramTotalGB = 24 };
                Call(w.W, "UpdateStats", s, 61); string dot = 0.0.ToString(".0"); Eq("tiles", string.Join("|", t.Select(x => x.Val.Text)), "off|13%|7%|55°C|44°C|20" + dot + "/64GB|2" + dot + "/24GB|61W|90W"); s.CpuPowerW = 70; Call(w.W, "UpdateStats", s, -1); Eq("tiles: Windows' watts", t[7].Val.Text + t[7].Src.Text, "70WWindows");
                Seam.Installed = true; Set(w.W, "monFpsOn", true); SysMon.Sample none = new SysMon.Sample { CpuTotal = -1 }; Call(w.W, "UpdateStats", none, -1); Eq("tiles: nothing reads", string.Join("|", t.Select(x => x.Val.Text)), "—|—|n/a|—|n/a|—|n/a|—|n/a"); Check("tiles: red with a reason", t[1].Dot.Background == Ui.Crit && t[1].Root.ToolTip != null); Up(t[3].Root);
                Set(w.W, "sensorSetupBusy", true); Call(w.W, "UpdateStats", none, -1); Eq("tiles: setting up", t[3].Src.Text, "setting up..."); Set(w.W, "sensorSetupBusy", false); Set(w.W, "lastSmp", s); Call(w.W, "RefreshStats"); Eq("tiles: refreshed", t[1].Val.Text, "13%");
                SecondScreen.Error = SecondScreen.Why(new System.Net.HttpListenerException(5)); Set(w.W, "screenOn", true); SysMon.Sample warm = new SysMon.Sample { CpuTempC = 55 }; Func<int> version = SensorLink.InstalledVersion; SensorReading fine = new SensorReading { State = "ok", FpsState = "ok" }; SensorLink.TestReading = fine; Call(w.W, "UpdateStats", warm, 60); Eq("tiles: the second screen has no right yet", t[3].Val.Text + t[3].Src.Text + t[3].Setup, "55°Cscreen setup - clickTrue"); Set(w.W, "screenOn", false); SecondScreen.Error = null; Call(w.W, "UpdateStats", warm, 60); Eq("tiles: and has it", t[3].Src.Text + t[3].Setup, "LibreHardwareMonitorFalse"); SensorLink.InstalledVersion = delegate { return ServiceInfo.MinVersion - 1; }; SensorLink.LookAgain(); Call(w.W, "UpdateStats", warm, 60); Eq("tiles: an old service", t[3].Val.Text + t[3].Src.Text + t[3].Setup, "55°Cupdate - clickTrue"); SensorLink.InstalledVersion = version; SensorLink.LookAgain(); SensorLink.TestReading = null;
                // each state of the sensor service
                object[] a = new object[4]; MethodInfo cpu = typeof(MainWindow).GetMethod("SensorStatus", All), fps = typeof(MainWindow).GetMethod("FpsStatus", All);
                Func<MethodInfo, string> say = delegate (MethodInfo m) { m.Invoke(w.W, a); return a[0] + " " + a[1] + ((bool)a[3] ? " +setup" : ""); };
                Func<bool> installed = SensorLink.InstalledCheck;
                try {
                    SensorLink.InstalledCheck = delegate { return false; };
                    foreach (MethodInfo m in new[] { cpu, fps }) { Seam.Installed = false; Eq(m.Name + ": a loose copy, no service", say(m), "0 needs setup"); Seam.Installed = true; Eq(m.Name + ": the installed copy offers setup", say(m), "0 needs setup - click +setup"); }
                    SensorLink.InstalledCheck = delegate { return true; }; Eq("sensors: the service is there, nothing yet", say(cpu), "2 starting..."); Eq("fps: the service is there, nothing yet", say(fps), "2 starting...");
                    SensorReading r = new SensorReading { State = "nodriver", FpsState = "failed", FpsText = "PresentMon isn't installed" }; SensorLink.TestReading = r;
                    Eq("sensors: no driver", say(cpu), "0 PawnIO missing - click +setup"); Eq("fps: failed", say(fps), "0 failed - click +setup"); Eq("fps: the reason", a[2], r.FpsText);
                    r.State = "starting"; Eq("sensors: starting", say(cpu), "2 starting..."); r.State = "failed"; r.StateText = "boom"; Eq("sensors: failed", say(cpu), "0 library failed - click +setup"); Has("sensors: the reason", (string)a[2], "boom");
                    r.State = "ok"; Eq("sensors: fine", say(cpu), "1 LibreHardwareMonitor"); Call(w.W, "UpdateStats", none, -1); Eq("tiles: no sensor found", t[3].Src.Text + t[7].Src.Text, "no sensor foundno sensor found");
                    r.FpsState = "ok"; Eq("fps: ready", say(fps), "1 PresentMon"); Has("fps: ready", (string)a[2], "Ready"); Seam.GameRunning = true; Eq("fps: waiting", say(fps), "2 waiting for frames");
                    r.TempC = 61; r.Watts = 88; r.Tick = Environment.TickCount; r.Apps.Add(new SensorApp { Pid = 999999, Fps = 120, Name = "StarCitizen.exe" }); FpsMon.Start(); FpsMon.Pick(r, 0); Eq("fps: reading", say(fps), "1 PresentMon"); Eq("fps: of the game", a[2], "FPS of StarCitizen.exe");
                    Set(w.W, "monOverlayOn", false); w.W.Visibility = Visibility.Hidden; Call(w.W, "MonTick", null, null);   // off screen: does nothing, and must not throw
                } finally { SensorLink.InstalledCheck = installed; SensorLink.TestReading = null; FpsMon.Stop(); }
            }
        }

        // ---------- hardware ----------
        static void TestSysMon() {
            SysMon.Init(); SysMon.Read(); Thread.Sleep(120); SysMon.Sample s = SysMon.Read(); Check("cpu load 0-100", s.CpuTotal >= 0 && s.CpuTotal <= 100); Check("cpu name", !string.IsNullOrEmpty(s.CpuName)); Check("ram", s.RamTotalGB > 0.5 && s.RamUsedGB > 0 && s.RamUsedGB <= s.RamTotalGB && s.RamPct <= 100); if (s.GpuOk) Check("gpu", s.GpuPct >= 0 && s.GpuPct <= 100 && s.VramTotalGB > 0);
            long total, used; string drives; if (SysMon.PageFile(out total, out used, out drives)) Check("page file", total >= 0 && used >= 0 && used <= total);
            Dictionary<string, object> p = (Dictionary<string, object>)Call(typeof(MainWindow), "PerfDict", new SysMon.Sample { Fps = 5 }); Check("perf without a card", Equals(p["fps"], 5) && !p.ContainsKey("gpu")); Check("perf with a card", ((Dictionary<string, object>)Call(typeof(MainWindow), "PerfDict", new SysMon.Sample { GpuOk = true, GpuPct = 9 }))["gpu"].Equals(9));
        }
        static void TestPageFileCard() {
            using (World w = new World().Open()) {
                Call(w.W, "UpdatePageFile"); Check("page file: a reading", Txt(w.W, "pageFileTxt").Length > 0); Has("page file: a drive", (string)Call(typeof(MainWindow), "PageFileDrive"), ":");
                Up(F<Border>(w.W, "pfSetBtn")); Has("page file: asks first", w.DialogText, "Windows applies it after a restart"); Has("page file: says a Windows prompt follows", w.DialogText, "Windows asks for permission first"); Call(w.W, "HideOverlay");
            }
        }
        static void TestFpsPick() {
            int me = System.Diagnostics.Process.GetCurrentProcess().Id; Func<int, int, string, SensorApp> app = delegate (int pid, int fps, string name) { return new SensorApp { Pid = pid, Fps = fps, Name = name }; };
            Func<int, SensorApp[], string> pick = delegate (int front, SensorApp[] apps) { SensorReading r = new SensorReading { Tick = Environment.TickCount }; r.Apps.AddRange(apps); FpsMon.Pick(r, front); return FpsMon.Fps + " " + FpsMon.TargetName; };
            SensorApp sc = app(7, 100, "StarCitizen.exe"), other = app(8, 200, "game.exe"), mine = app(me, 60, "StarMaster.exe");
            try {
                FpsMon.Stop(); FpsMon.Pick(new SensorReading { Tick = Environment.TickCount, Apps = { sc } }, 7); Check("fps: off means off", !FpsMon.Running && FpsMon.Fps == 0 && !FpsMon.GotFrames);
                FpsMon.Start(); Eq("fps: the program in front", pick(8, new[] { sc, other, mine }), "200 game.exe"); Eq("fps: else the last one while it presents", pick(5, new[] { other, mine }), "200 game.exe"); Eq("fps: Star Citizen goes before the last one", pick(5, new[] { other, sc }), "100 StarCitizen.exe");
                Eq("fps: never our own window", pick(me, new[] { mine, sc }), "100 StarCitizen.exe"); Eq("fps: nothing presents any more", pick(5, new[] { mine }), "0 StarCitizen.exe"); Check("fps: no frames", !FpsMon.GotFrames);
                SensorReading old = new SensorReading { Tick = unchecked(Environment.TickCount - 5000) }; old.Apps.Add(sc); FpsMon.Pick(old, 7); Check("fps: an old number isn't shown", FpsMon.Fps == 0 && !FpsMon.GotFrames);
                pick(7, new[] { sc }); FpsMon.Pick(null, 7); Eq("fps: a missed second doesn't blank it", FpsMon.Fps, 100); FpsMon.Stop(); Check("fps: stopped", FpsMon.Fps == 0);
            } finally { FpsMon.Stop(); }
            string t = Path.Combine(root, "left-temp"), d = Path.Combine(root, "left-app"); Directory.CreateDirectory(t); Directory.CreateDirectory(d);
            string csv = Path.Combine(t, "StarMaster-fps-1a2b3c4d.csv"), keep = Path.Combine(t, "other.csv"), pm = Path.Combine(d, "PresentMon.exe"), cfg = Path.Combine(d, "config.txt");
            foreach (string f in new[] { csv, keep, pm, cfg }) File.WriteAllText(f, "x"); FpsMon.DropLeftovers(t, d); Check("fps: only our own leftovers go", !File.Exists(csv) && !File.Exists(pm) && File.Exists(keep) && File.Exists(cfg)); FpsMon.DropLeftovers(Path.Combine(t, "gone"), Path.Combine(d, "gone"));
        }
        static void TestSystemDlls() {
            DefaultDllImportSearchPathsAttribute p = typeof(MainWindow).Assembly.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();
            Check("Windows DLLs come from System32 only", p != null && p.Paths == DllImportSearchPath.System32);
            foreach (Type c in typeof(MainWindow).Assembly.GetTypes()) foreach (MethodInfo m in c.GetMethods(All | BindingFlags.DeclaredOnly)) {
                DllImportAttribute i = m.GetCustomAttribute<DllImportAttribute>(); if (i == null) continue; DefaultDllImportSearchPathsAttribute own = m.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();
                Check("no import of its own looks elsewhere: " + i.Value, i.Value.IndexOf('\\') < 0 && (own == null || own.Paths == DllImportSearchPath.System32));
            }
        }
        // LibreHardwareMonitor's own objects need a driver and admin rights, so these stand in for them
        class Fake : System.Runtime.Remoting.Proxies.RealProxy {
            readonly Func<string, object> get; public Fake(Type t, Func<string, object> get) : base(t) { this.get = get; }
            public override System.Runtime.Remoting.Messaging.IMessage Invoke(System.Runtime.Remoting.Messaging.IMessage msg) { System.Runtime.Remoting.Messaging.IMethodCallMessage c = (System.Runtime.Remoting.Messaging.IMethodCallMessage)msg; return new System.Runtime.Remoting.Messaging.ReturnMessage(get(c.MethodName), null, 0, c.LogicalCallContext, c); }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ISensor Sensor(string name, SensorType type, float? v) { return (ISensor)new Fake(typeof(ISensor), delegate (string m) { return m == "get_Name" ? name : m == "get_SensorType" ? (object)type : m == "get_Value" ? (object)v : null; }).GetTransparentProxy(); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static string ReadCpu(params ISensor[] s) {
            Set(typeof(CpuSensors), "cpu", new Fake(typeof(IHardware), delegate (string m) { if (m == "get_Sensors") { if (s == null) throw new Exception("boom"); return s; } return null; }).GetTransparentProxy()); int t, w; CpuSensors.Read(out t, out w); return t + "/" + w;
        }
        static void TestCpuSensors() { CpuSensorCases(); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CpuSensorCases() {
            try {
                SensorState.Ready = false; Eq("cpu: not ready", ReadCpu(Sensor("CPU Package", SensorType.Temperature, 50)), "-1/-1"); SensorState.Ready = true;
                Eq("cpu: AMD", ReadCpu(Sensor("CCD1", SensorType.Temperature, 90), Sensor("Core (Tctl/Tdie)", SensorType.Temperature, 61.6f), Sensor("Package", SensorType.Power, 88.4f), Sensor("Core", SensorType.Power, 5)), "62/88"); Eq("cpu: Intel", ReadCpu(Sensor("CPU Package", SensorType.Temperature, 50), Sensor("Core #1", SensorType.Temperature, 60)), "50/-1");
                Eq("cpu: else the hottest", ReadCpu(Sensor("Core #1", SensorType.Temperature, 40), Sensor("Core #2", SensorType.Temperature, 45), Sensor("CPU Package", SensorType.Temperature, null)), "45/-1"); Eq("cpu: 0 means no driver", ReadCpu(Sensor("CPU Package", SensorType.Temperature, 0), Sensor("Package", SensorType.Power, 0)), "-1/-1"); Eq("cpu: nonsense is dropped", ReadCpu(Sensor("CPU Package", SensorType.Temperature, 500), Sensor("Package", SensorType.Power, 5000)), "-1/-1"); Eq("cpu: no sensors", ReadCpu(), "-1/-1"); Eq("cpu: an error is no reading", ReadCpu(null), "-1/-1");
                Set(typeof(CpuSensors), "cpu", null); int t, w; CpuSensors.Read(out t, out w); Eq("cpu: none", t, -1); CpuSensors.Close(); Check("cpu: closed", !SensorState.Ready);
            } finally { SensorState.Ready = false; Set(typeof(CpuSensors), "cpu", null); }
        }

        // ---------- telemetry, second screen ----------
        static void TestTelemetryTab() {
            using (World w = new World().Open()) {
                Call(w.W, "ShowScreen", "Telemetry"); DependencyObject tel = F<DependencyObject>(w.W, "telPanel"), set = F<DependencyObject>(w.W, "setView"); Border sw = Switch(tel, "Telemetry"), sw2 = Switch(set, "Game telemetry"); string live = w.P("LIVE", "user.cfg"), hot = w.P("HOTFIX", "user.cfg");
                Eq("telemetry: off", Txt(w.W, "telCfgLine"), "user.cfg: off  ·  off for LIVE, HOTFIX".Contains(Txt(w.W, "telCfgLine")) ? Txt(w.W, "telCfgLine") : "user.cfg: off"); Up(sw); Eq("telemetry: on", Txt(w.W, "telStatus"), "\uE73E Telemetry on for 2 channels. Now fully quit and restart the RSI Launcher."); Check("telemetry: both switches", On(sw) && On(sw2) && Seam.TelemetryEnv); string t = File.ReadAllText(live), pass = Telemetry.ReadPass(t);
                Check("telemetry: in the file", Telemetry.CfgOn(t) && t.Contains("r_foo = 1") && t.Contains(Telemetry.TrigVar + " = 1") && Telemetry.CfgOn(File.ReadAllText(hot))); Check("telemetry: a passphrase, kept in the config", Telemetry.ValidPass(pass) && w.Conf("tel_pass") == pass); Eq("telemetry: the same one for the game", Call(w.W, "TelPassForGame"), pass);
                File.WriteAllText(hot, ""); Call(w.W, "TelRefresh"); Has("telemetry: half on", Txt(w.W, "telCfgLine"), "on for LIVE"); Check("telemetry: half on isn't on", !On(sw)); Seam.GameRunning = true; Up(sw2); Has("telemetry: not while the game runs", w.DialogText, "Close Star Citizen first"); Click(w.Card, "OK"); Eq("telemetry: untouched", File.ReadAllText(hot), ""); Seam.GameRunning = false;
                Up(sw2); Has("telemetry: done, from Settings", w.DialogText, "Done for 2 channels"); Click(w.Card, "OK"); Up(sw2); Check("telemetry: off again", !Telemetry.CfgOn(File.ReadAllText(live)) && !Seam.TelemetryEnv && !On(sw));
                File.WriteAllText(live, Telemetry.SetCfg("r_foo = 1\r\n", true)); File.SetAttributes(hot, FileAttributes.ReadOnly); try { Call(w.W, "TelPassMigrate"); Check("telemetry: older settings gain the passphrase", Telemetry.ReadPass(File.ReadAllText(live)) == pass); Up(sw); Has("telemetry: a read-only file", Txt(w.W, "telStatus"), "Couldn't change everything - HOTFIX: "); } finally { File.SetAttributes(hot, FileAttributes.Normal); }
                Click(tel, "Open here"); Eq("screen: opens here", w.Opened.Last(), "http://localhost:8420/"); Border web = Switch(tel, "Web page"); SecondScreen.Error = SecondScreen.Why(new HttpListenerException(5)); Up(web); Eq("screen: saved", w.Conf("screen_on"), "1"); Eq("screen: started without admin rights", w.Starts, 1); Has("screen: needs setup", Txt(w.W, "scrLine"), "Not running: needs StarMaster's one-time setup (Overlay tab > CPU temp tile)"); Check("screen: no server in a test", !SecondScreen.Running); Up(web); Eq("screen: off", Txt(w.W, "scrLine"), "Off"); Eq("screen: game data off", Txt(w.W, "scrGameLine"), "Game data: off");
                Call(w.W, "ScreenInit"); Has("screen: the page is there", SecondScreen.Page, "<html"); Has("screen: the editor too", SecondScreen.EditorPage, "<svg"); SecondScreen.Error = null;
            }
            using (World w = new World(game: false).Open()) { Call(w.W, "TelRefresh"); Eq("telemetry: no game", Txt(w.W, "telCfgLine"), "user.cfg: no channels found"); Eq("telemetry: no passphrase", Call(w.W, "TelPassForGame"), null); }
        }
        // which networks the second screen answers on, and starting it once the setup is done
        static void TestScreenNetworks() {
            Func<string, ScreenNets.Net> net = delegate (string id) { return new ScreenNets.Net { Adapter = "lan", Name = "Net | " + id, Id = id, Subnet = "192.168.86.0/24", Gateway = "192.168.86.1", Own = new List<IPAddress> { IPAddress.Parse("192.168.86.148") } }; };
            Func<bool> tablet = delegate { return ScreenNets.May(IPAddress.Parse("192.168.86.20"), IPAddress.Parse("192.168.86.148")); }; Action<World> look = delegate (World w) { ScreenNets.Identify = delegate (List<ScreenNets.Net> l) { foreach (ScreenNets.Net n in l) n.Id = w.Nets[0].Id; }; ScreenNets.Run(); Pump(); };
            using (World w = new World("screen_on=1\r\n")) {   // from a version without the list
                w.Nets.Add(net("home")); w.Open(); Call(w.W, "ScreenInit"); Eq("nets: starts at launch", w.Starts, 1); Eq("nets: nothing known yet", w.Conf("screen_nets"), null); look(w); Check("nets: the network of the update is allowed", tablet()); Until("nets: and saved", delegate { return w.Conf("screen_nets") == "net:home=Net _ home"; });
                FrameworkElement row = F<FrameworkElement>(w.W, "scrNetRow"); Call(w.W, "ScreenRefresh"); Eq("nets: nothing to ask", row.Visibility, Visibility.Collapsed);
                w.Nets[0] = net("hotel"); look(w); Check("nets: another network isn't", !tablet()); Call(w.W, "ScreenRefresh"); Eq("nets: the question shows", row.Visibility, Visibility.Visible); Eq("nets: with its name", Txt(w.W, "scrNetLine"), "The network \"Net | hotel\" isn't allowed yet: devices on it can't open the page.");
                Click(row, "Allow this network"); Pump(); Check("nets: allowed", tablet()); Until("nets: allowed and saved", delegate { return w.Conf("screen_nets") == "net:home=Net _ home;net:hotel=Net _ hotel"; }); Eq("nets: the question is gone", row.Visibility, Visibility.Collapsed);
                { string both = ScreenNets.Text; Call(w.W, "ScreenRefresh"); Border forget = (Border)typeof(MainWindow).GetField("scrForget", All).GetValue(w.W); Eq("nets: others can be forgotten", forget.Visibility, Visibility.Visible); Click((FrameworkElement)forget.Parent, "Forget other networks"); Pump(); Eq("nets: only this one is left", ScreenNets.Text, "net:hotel=Net _ hotel"); Call(w.W, "ScreenRefresh"); Eq("nets: nothing more to forget", forget.Visibility, Visibility.Collapsed); ScreenNets.Text = both; Call(w.W, "SaveConfig"); }
                ScreenNets.Reset(); w.Reopen(); Check("nets: read back", ScreenNets.Text == "net:home=Net _ home;net:hotel=Net _ hotel"); w.Nets[0] = net("cafe"); look(w); Check("nets: only the first time by itself", !tablet());
            }
            using (World w = new World().Open()) {   // never used the second screen
                w.Nets.Add(net("home")); Call(w.W, "ScreenInit"); look(w); Check("nets: off: nothing is allowed by itself", !tablet()); Eq("nets: off: not started", w.Starts, 0);
                Up(Switch(F<DependencyObject>(w.W, "telPanel"), "Web page")); Until("nets: switched on: this network is allowed", delegate { Pump(); return tablet() && w.Conf("screen_nets") == "net:home=Net _ home"; });
                // refused by Windows until the setup is done: tried again now and then, without a restart
                Eq("retry: tried once", w.Starts, 1); for (int i = 0; i < 4; i++) Call(w.W, "ScreenRetry"); Eq("retry: every other time", w.Starts, 3); Check("retry: no game data for a page nobody can open", !Seam.Stream);
                int port = SecondScreen.Port; string host = SecondScreen.Host; SecondScreen.tsAt = Environment.TickCount | 1; Random rnd = new Random();
                try { MainWindow.ScreenStart = delegate { SecondScreen.Host = "localhost"; SecondScreen.Port = rnd.Next(20000, 45000); SecondScreen.Start(); }; for (int i = 0; i < 20 && !SecondScreen.Running; i++) Call(w.W, "ScreenRetry"); Check("retry: runs as soon as it may", SecondScreen.Running && Seam.Stream); Click(F<DependencyObject>(w.W, "kbPanel"), "Open the editor"); Eq("binds: the editor's address", w.Opened.LastOrDefault(), "http://localhost:" + SecondScreen.Port + "/editor/"); Has("retry: and says so", Txt(w.W, "scrLine"), "Running on port "); }
                finally { Up(Switch(F<DependencyObject>(w.W, "telPanel"), "Web page")); SecondScreen.Port = port; SecondScreen.Host = host; SecondScreen.tsAt = 0; }
                Check("retry: off", !SecondScreen.Running && !Seam.Stream); int n = w.Starts; Call(w.W, "ScreenRetry"); Call(w.W, "ScreenRetry"); Eq("retry: not while it's off", w.Starts, n); SecondScreen.Error = null;
            }
            ScreenNets.Reset();
        }
        static void TestScreenButtons() {
            using (World w = new World().Open()) {
                Func<string, object> press = delegate (string id) { return Call(w.W, "ScreenPress", id); }; Eq("button: unknown", press("nope"), "Unknown button"); Eq("button: the game isn't in front", press("gear"), "Star Citizen isn't the active window"); Eq("button: nothing sent", w.Pressed.Count, 0);
                Seam.Process = "StarCitizen"; Eq("button: works", press("gear"), null); Eq("button: the player's own key", w.Pressed.Single(), "47"); Eq("button: with a modifier", press("lamp"), null); Eq("button: right Alt + L", w.Pressed.Last(), "A5+4C"); Has("button: no key", (string)press("doors"), "Doors has no key in the game"); File.WriteAllText(w.P("LIVE", Keybinds.Rel), Keybinds.SetKb(Maps, "lights_controller", "v_lights", "mwheel")); Has("button: a key we can't press", (string)press("lights"), "is bound to mwheel");
                string k = (string)Call(w.W, "ScreenKeys"); Check("keys: JSON", JsonCheck.IsObject(k)); Has("keys: gear", k, "\"gear\":{\"k\":\"G\",\"ok\":true}"); Has("keys: doors", k, "\"doors\":{\"k\":\"\",\"ok\":false}");
                object again = Call(w.W, "ScreenKeys"); Check("keys: the file is read once", ReferenceEquals(again, Call(w.W, "ScreenKeys"))); string binds = w.P("LIVE", Keybinds.Rel); File.WriteAllText(binds, Keybinds.SetKb(File.ReadAllText(binds), "seat_general", "v_toggle_landing_system", "f9")); File.SetLastWriteTimeUtc(binds, DateTime.UtcNow.AddMinutes(1)); Check("keys: and again when it changed", !ReferenceEquals(again, Call(w.W, "ScreenKeys"))); File.Delete(binds); Check("keys: no file, the defaults", JsonCheck.IsObject((string)Call(w.W, "ScreenKeys")));
                Eq("names", Call(w.W, "ScreenNames", "GUN_S3_123456789,nope"), "{\"GUN_S3\":{\"n\":\"Big Gun\",\"s\":\"Gun\"}}"); File.Delete(w.P("LIVE", @"data\Localization\english\global.ini")); Eq("names: no file", Call(w.W, "ScreenNames", "GUN_S3"), "{}");
            }
        }
        static void TestSpawnHide() {
            using (World w = new World().Open()) {
                Call(w.W, "ShowScreen", "Bindings"); DependencyObject kb = F<DependencyObject>(w.W, "kbPanel"); Up(Switch(kb, "Hide chat when you spawn in")); Check("spawn: asks for game data", Seam.Stream); Eq("spawn: saved", w.Conf("spawn_chat_off"), "1"); Up(Switch(kb, "Hide visor HUD when you spawn in")); Call(w.W, "KbWrite", "home"); Action tick = delegate { Call(w.W, "MonTick", null, null); Pump(); }; Dictionary<string, object> actor = new Dictionary<string, object> { { "actor", new Dictionary<string, object>() } };
                tick(); Seam.GameRunning = true; Seam.Process = "StarCitizen"; tick(); Eq("spawn: not in the menu", F(w.W, "spawnSeen"), 0); LiveState.Connected = true; LiveState.OnMessage(actor); tick(); Check("spawn: the player appeared", F<int>(w.W, "spawnSeen") != 0); tick(); Eq("spawn: waits a little", w.Pressed.Count, 0);
                Set(w.W, "spawnSeen", unchecked(Environment.TickCount - 9000)); Seam.Process = "chrome"; LiveState.OnMessage(actor); tick(); Eq("spawn: waits for the game's window", w.Pressed.Count, 0); Seam.Process = "StarCitizen"; tick(); Until("spawn: done", delegate { return Txt(w.W, "spawnStatus").StartsWith("Hid chat and visor HUD at "); }); Eq("spawn: chat, then visor", string.Join(" ", w.Pressed), "7B 24"); LiveState.OnMessage(actor); tick(); Eq("spawn: once per start of the game", w.Pressed.Count, 2); Eq("spawn: remembered", w.Conf("spawn_done"), "1:1");
                Up(Switch(kb, "Hide chat when you spawn in")); Up(Switch(kb, "Hide visor HUD when you spawn in")); Check("spawn: game data no longer needed", !Seam.Stream);
            }
            using (World w = new World("spawn_chat_off=1\r\n")) { File.WriteAllText(w.Cfg, File.ReadAllText(w.Cfg).Replace("spawn_done=\r\n", "")); w.Open(); Seam.GameRunning = true; Call(w.W, "SpawnTick"); Eq("spawn: a game already running is left alone", w.Conf("spawn_done"), "1:1"); }
        }

        // ---------- voice alerts ----------
        // what stands in the same grid row as this text, left to right
        class Cells { public UIElement[] Children; public Cells(TextBlock t) { Children = ((Grid)VisualTreeHelper.GetParent(t)).Children.Cast<UIElement>().Where(c => Grid.GetRow(c) == Grid.GetRow(t) && Grid.GetColumnSpan(c) == 1).OrderBy(c => Grid.GetColumn(c)).ToArray(); } }
        static void Label(Cells c, string text) { Check("a row shows " + text, c.Children.OfType<TextBlock>().Any(t => t.Text == text)); }
        static void TestVoiceTab() {
            using (World w = new World("voice_master=64\r\nvoice_vol=missile:44\r\nvoice_mute=chaff\r\n").Open()) {
                Call(w.W, "ShowScreen", "Voice Alerts"); DependencyObject v = F<DependencyObject>(w.W, "voicePanel"); Dictionary<string, int> vol = F<Dictionary<string, int>>(w.W, "voiceVols"); HashSet<string> mute = F<HashSet<string>>(w.W, "voiceMutes"); Func<string, Cells> row = delegate (string name) { return new Cells(Tree(v).OfType<TextBlock>().First(t => t.Text == VoiceRules.All.First(a => a.Id == name).Label)); };
                Eq("voice: steps of ten", F(w.W, "voiceMaster"), 60); Eq("voice: volume", vol["missile"], 40); Has("voice: not loaded yet", Txt(w.W, "voiceLine"), "Voice alerts couldn't start: "); Eq("voice: every callout has a row", F<Dictionary<string, Action>>(w.W, "voiceRowSync").Count, VoiceRules.All.Length);
                Slide(row("missile").Children.OfType<MonSlider>().Single(), 75); Eq("voice: volume saved", w.Conf("voice_vol"), "missile:150"); Label(row("missile"), "150%"); Up(row("launch_noise").Children[0]); Eq("voice: switched on", w.Conf("voice_mute"), ""); Check("voice: its switch says so", On((Border)row("launch_noise").Children[0])); Up(row("hit").Children[0]); Eq("voice: switched off", w.Conf("voice_mute"), "hit"); Check("voice: that switch too", !On((Border)row("hit").Children[0])); Slide(F<MonSlider>(w.W, "voiceMasterSlider"), 100); Eq("voice: master", F(w.W, "voiceMaster"), 200); Eq("voice: shown", Txt(w.W, "voiceMasterPct"), "200 %");
                Border sw = Switch(v, "Voice alerts"); Eq("voice: telemetry is off", Txt(w.W, "voiceTelLine"), "Game telemetry: off"); Check("voice: greyed out", sw.Opacity < 1); Up(sw); Check("voice: not without telemetry", !On(sw) && !Seam.Stream && w.Conf("voice_on") != "1" && sw.Opacity < 1);
                Seam.GameRunning = true; Click(v, "Switch it on"); Has("voice: telemetry waits for the game to close", w.DialogText, "Close Star Citizen first"); Click(w.Card, "OK"); Seam.GameRunning = false; Click(v, "Switch it on"); Click(w.Card, "OK"); Eq("voice: telemetry on from here", Txt(w.W, "voiceTelLine"), "Game telemetry: on"); Eq("voice: no button then", F<Border>(w.W, "voiceTelBtn").Visibility, Visibility.Collapsed); Check("voice: still off, but it may be switched on", !On(sw) && sw.Opacity == 1);
                Up(sw); Check("voice: runs", On(sw) && Seam.Stream); Write(w.P("HOTFIX", "user.cfg"), ""); Call(w.W, "TelRefresh"); Eq("voice: one version is enough", Txt(w.W, "voiceTelLine"), "Game telemetry: on for LIVE, off for HOTFIX"); Check("voice: and it keeps running", On(sw) && Seam.Stream);
                Call(w.W, "TelWrite", false, false); Check("voice: stops with telemetry, the choice is kept", !On(sw) && !Seam.Stream && F<bool>(w.W, "voiceOn")); Call(w.W, "TelWrite", true, false); Check("voice: and comes back with it", On(sw) && Seam.Stream); Up(sw);
                Up(sw); Check("voice: on", On(sw) && Seam.Stream && w.Conf("voice_on") == "1"); Up(sw); Check("voice: off", !Seam.Stream); Click(v, "Reset audio"); Check("voice: reset", vol.Count == 0 && mute.Count == 0 && F<int>(w.W, "voiceMaster") == 100); Label(row("missile"), "100%");
                Dropdown pick = F<Dropdown>(w.W, "voicePick"); Eq("voice: a new player gets the British woman", w.Conf("voice_name"), "gb_f"); pick.OnChange("Robot 2"); Eq("voice: another voice", w.Conf("voice_name"), "robot2"); Border radio = Switch(v, "Radio effect"); Check("voice: radio on", On(radio)); Up(radio); Eq("voice: radio off", w.Conf("voice_radio"), "0"); w.Reopen(); Eq("voice: kept", F<string>(w.W, "voiceName") + F<bool>(w.W, "voiceRadio"), "robot2False"); Call(w.W, "TelRefresh"); v = F<DependencyObject>(w.W, "voicePanel"); vol = F<Dictionary<string, int>>(w.W, "voiceVols"); mute = F<HashSet<string>>(w.W, "voiceMutes"); foreach (int[] r in new[] { new[] { -5, 0 }, new[] { 999, 200 }, new[] { 94, 90 }, new[] { 95, 100 } }) Eq("voice: round " + r[0], Call(typeof(MainWindow), "Round10", r[0]), r[1]);
                vol["missile"] = 50; mute.Add("launch_noise"); Call(w.W, "VoiceInit"); Check("voice: start-up", VoiceHost.Audio != null && !VoiceHost.On && VoiceHost.Audio.Master == 1 && VoiceHost.Audio.Voice == "robot2" && !VoiceHost.Audio.Radio); Call(w.W, "VoiceReset");
                string sounds = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\voice"); VoiceHost.LastError = null; VoiceHost.Init(sounds);
                try {
                    Call(w.W, "VoiceRefresh"); Eq("voice: ready, off", Txt(w.W, "voiceLine") + Txt(w.W, "voiceLine2"), "OffSwitch on to hear the callouts in game"); Set(w.W, "voiceOn", true); LiveState.Status = "test"; Call(w.W, "VoiceRefresh"); Eq("voice: no game", Txt(w.W, "voiceLine"), "Listening - waiting for game data (test)"); LiveState.Connected = true; Call(w.W, "VoiceRefresh"); Eq("voice: no ship", Txt(w.W, "voiceLine") + Txt(w.W, "voiceLine2"), "Listening - game data live, not in a shipNo alerts right now");
                    Up(row("launch_noise").Children[0]); Slide(row("launch_noise").Children.OfType<MonSlider>().Single(), 20); Slide(F<MonSlider>(w.W, "voiceMasterSlider"), 20); Eq("voice: the player follows", VoiceHost.Audio.Master, 0.4); Call(w.W, "VoiceReset"); Eq("voice: and resets", VoiceHost.Audio.Master, 1.0); VoiceHost.LastError = "bad"; Call(w.W, "VoiceRefresh"); Eq("voice: an error shows", Txt(w.W, "voiceLine2"), "bad");
                } finally { VoiceHost.Audio = null; VoiceHost.LastError = null; LiveState.Status = "Not connected"; }
            }
        }

        // ---------- themes, icons, dialogs ----------
        static void TestThemes() {
            using (World w = new World().Open()) {
                Dropdown d = Tree(F<DependencyObject>(w.W, "setView")).OfType<Dropdown>().Single(); Eq("themes: all offered", string.Join(",", Items(d)), string.Join(",", Ui.Themes.Select(t => t.Name)));
                foreach (Theme t in Ui.Themes) {
                    Choose(d, t.Name); Eq("theme: " + t.Name, Ui.Current.Name, t.Name); Eq("theme: saved", w.Conf("theme"), t.Name); Eq("theme: text", Ui.Text.Color, Ui.C(t.Text)); Eq("theme: accent", Ui.Accent.Color, Ui.C(t.Accent)); Eq("theme: card", ((SolidColorBrush)((Border)F<Border>(w.W, "overlayCard")).Background).IsFrozen, false); Check("theme: JSON", JsonCheck.IsObject(t.Json()) && t.Json().Contains("\"accent\":\"" + t.Accent + "\"")); Check("theme: logo", t.LogoA != null && t.LogoB != null);
                    // readable: text on its own background (WCAG contrast)
                    Check("theme: text can be read in " + t.Name, Contrast(t.Text, t.Card) >= 7 && Contrast(t.Dim, t.Card) >= 4.5 && Contrast(t.Ink, t.Accent) >= 4.5); Lay(w, t.Name, 1580, 1000);
                }
                Eq("theme: an unknown name is the first", Ui.FindTheme("x").Name, "Orchid"); Eq("theme: any case", Ui.FindTheme("dusk").Name, "Dusk");
            }
        }
        static double Contrast(string a, string b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
        static double Lum(string hex) { Color c = Ui.C(hex); double[] v = new[] { c.R, c.G, c.B }.Select(b => { double s = b / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }).ToArray(); return 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2]; }
        static void TestIcons() {
            using (World w = new World().Open()) {
                Check("icon: the window has one", w.W.Icon != null); foreach (bool ed in new[] { false, true }) {
                    IntPtr h = (IntPtr)Call(typeof(MainWindow), "HIcon", ed, 32); Check("icon: made", h != IntPtr.Zero);
                    using (System.Drawing.Icon i = System.Drawing.Icon.FromHandle(h)) using (System.Drawing.Bitmap b = i.ToBitmap()) IconLooks(ed ? "icon: the editor's" : "icon: the tray's", b); Call(typeof(MainWindow), "DestroyIcon", h);
                }
                System.Windows.Media.Imaging.BitmapFrame f = (System.Windows.Media.Imaging.BitmapFrame)w.W.Icon; Eq("icon: the window's is a real .ico", f.Decoder.Frames.Count, 10);
                foreach (System.Windows.Media.Imaging.BitmapFrame one in f.Decoder.Frames) { byte[] p = new byte[one.PixelWidth * one.PixelHeight * 4]; new System.Windows.Media.Imaging.FormatConvertedBitmap(one, PixelFormats.Bgra32, null, 0).CopyPixels(p, one.PixelWidth * 4, 0); Check("icon: the window's " + one.PixelWidth + " is not empty", p.Where((v, n) => n % 4 == 3 && v > 200).Count() > p.Length / 4 * 0.7); } Check("scale", (double)Call(typeof(MainWindow), "MonitorScale", false) >= 1); Check("scale at the mouse", (double)Call(typeof(MainWindow), "MonitorScale", true) >= 1);
            }
        }
        // not empty (#209): a coloured tile with see-through corners and dark ink on it
        static void IconLooks(string what, System.Drawing.Bitmap b) {
            int seen = 0, ink = 0; for (int x = 0; x < b.Width; x++) for (int y = 0; y < b.Height; y++) { System.Drawing.Color c = b.GetPixel(x, y); if (c.A > 200) { seen++; if (c.R + c.G + c.B < 150) ink++; } }
            int all = b.Width * b.Height; Check(what + " tile is there", seen > all * 0.7 && seen < all); Check(what + " mark is on it", ink > all * 0.08 && ink < all * 0.6); Eq(what + " corner", (int)b.GetPixel(0, 0).A < 60, true);
        }
        static void TestClosing() {
            using (World w = new World("mon_overlay=1\r\n").Open()) {
                Call(w.W, "ApplyHotkey"); F<List<Cmd>>(w.W, "commands")[1].Enabled = true; System.ComponentModel.CancelEventArgs e = new System.ComponentModel.CancelEventArgs(); Call(w.W, "OnClosing", w.W, e);
                Check("closing: without a tray icon it really closes", !e.Cancel); Check("closing: saved", File.ReadAllText(w.Cfg).Contains("Auto Accept|0|0|0|[|1|1")); Eq("closing: the hotkey is let go", F(w.W, "hookVk"), 0);
            }
        }
        static void TestSwitchesInSettings() { using (World w = new World().Open()) { Border b = Switch(F<DependencyObject>(w.W, "setView"), "Start hidden"); Up(b); Eq("settings: start minimised", w.Conf("startminimized"), "1"); Up(b); Eq("settings: and back", w.Conf("startminimized"), "0"); } }

        // ---------- layout ----------
        static readonly string[] Screens = { "Dashboard", "Graphics", "Bindings", "Overlay", "Telemetry", "Voice Alerts", "Settings" };
        static FrameworkElement Lay(World w, string what, double width, double height) {
            FrameworkElement c = (FrameworkElement)w.W.Content; Size s = new Size(width, height); c.Measure(s); c.Arrange(new Rect(s)); c.UpdateLayout();
            Eq("layout: " + what + " fills " + width + " x " + height, c.RenderSize, s); return c;
        }
        // walks what is visible and reports text that is cut off or outside the window (2 units of slack: fonts and scaling differ)
        static List<string> CutOff(FrameworkElement top) {
            List<string> bad = new List<string>(); Cut(top, top, new Rect(top.RenderSize), bad); return bad;
        }
        static void Cut(FrameworkElement top, DependencyObject o, Rect seen, List<string> bad) {
            FrameworkElement e = o as FrameworkElement; if (e == null || e.Visibility != Visibility.Visible) return;
            GeneralTransform t = e.TransformToAncestor(top); TextBlock tb = e as TextBlock;
            if (tb != null) {
                if (tb.Text.Length > 2 && tb.Text[1] == ':' && tb.Text[2] == '\\') return;   // folders differ per PC and may be shortened
                string text = tb.Text.Length > 0 ? tb.Text : new System.Windows.Documents.TextRange(tb.ContentStart, tb.ContentEnd).Text; if (text.Trim().Length == 0) return;
                TextBlock free = new TextBlock { Text = text, FontFamily = tb.FontFamily, FontSize = tb.FontSize, FontWeight = tb.FontWeight, TextWrapping = tb.TextWrapping, LineHeight = tb.LineHeight, LineStackingStrategy = tb.LineStackingStrategy }; TextOptions.SetTextFormattingMode(free, TextFormattingMode.Display);
                // text in several sizes: add up the pieces
                double pieces = tb.TextWrapping == TextWrapping.NoWrap && tb.Inlines.Count > 1 ? tb.Inlines.OfType<System.Windows.Documents.Run>().Sum(q => { TextBlock x = new TextBlock { Text = q.Text, FontFamily = q.FontFamily, FontSize = q.FontSize, FontWeight = q.FontWeight }; TextOptions.SetTextFormattingMode(x, TextFormattingMode.Display); x.Measure(new Size(double.PositiveInfinity, 100)); return x.DesiredSize.Width; }) : -1;
                double wide = tb.ActualWidth - tb.Padding.Left - tb.Padding.Right; free.Measure(new Size(tb.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : wide, double.PositiveInfinity));
                double need = pieces >= 0 ? pieces : free.DesiredSize.Width; Rect r = t.TransformBounds(new Rect(0, 0, Math.Min(need, 5000), free.DesiredSize.Height)); Rect mine = t.TransformBounds(new Rect(tb.RenderSize));
                if (need > wide + 2) bad.Add("'" + Short(text) + "' needs " + (int)need + ", has " + (int)wide);
                else if (mine.Left < seen.Left - 2 || mine.Top < seen.Top - 2 || mine.Right > seen.Right + 2 && r.Width + mine.Left > seen.Right + 2 || mine.Top + r.Height > seen.Bottom + 2) bad.Add("'" + Short(text) + "' at " + Round(mine) + " outside " + Round(seen));
                return;
            }
            if (e is ScrollViewer || e is TextBoxBase) return;
            Geometry clip = LayoutInformation.GetLayoutClip(e); if (clip != null) seen.Intersect(t.TransformBounds(clip.Bounds)); if (e.ClipToBounds) seen.Intersect(t.TransformBounds(new Rect(e.RenderSize))); if (seen.IsEmpty) { bad.Add("a " + e.GetType().Name + " is out of sight"); return; }
            Border b = e as Border; if (b != null && (IsToggle(b) || b is Dropdown)) { Rect r = t.TransformBounds(new Rect(b.RenderSize)); if (r.Left < seen.Left - 2 || r.Top < seen.Top - 2 || r.Right > seen.Right + 2 || r.Bottom > seen.Bottom + 2) bad.Add("a control at " + Round(r) + " outside " + Round(seen)); }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Cut(top, VisualTreeHelper.GetChild(o, i), seen, bad);
        }
        static string Short(string s) { return s.Length > 60 ? s.Substring(0, 60) + "..." : s; }
        static string Round(Rect r) { return (int)r.X + "," + (int)r.Y + " " + (int)r.Width + "x" + (int)r.Height; }
        static void Whole(World w, string what, double width, double height) { foreach (string s in CutOff(Lay(w, what, width, height))) Check(what + " at " + width + " x " + height + ": " + s, false); passed++; }
        static readonly double[][] Sizes = { new double[] { 1580, 1000 }, new double[] { 1340, 940 }, new double[] { 1920, 1032 } };
        static void TestShortcuts() {   // #252: Ctrl+1-6 for the tabs, Ctrl+comma for Settings, sliders by keyboard
            using (World w = new World().Open()) {
                Func<string, bool> on = delegate (string n) { return F<Dictionary<string, Border>>(w.W, "scrTabs")[n].Background is LinearGradientBrush; };
                Check("keys: Ctrl+2 is Graphics", (bool)Call(w.W, "Shortcut", Key.D2, ModifierKeys.Control) && on("Graphics"));
                Check("keys: Ctrl+6 is Voice Alerts", (bool)Call(w.W, "Shortcut", Key.NumPad6, ModifierKeys.Control) && on("Voice Alerts"));
                Check("keys: Ctrl+comma is Settings", (bool)Call(w.W, "Shortcut", Key.OemComma, ModifierKeys.Control) && on("Settings"));
                Check("keys: Ctrl+1 is Dashboard", (bool)Call(w.W, "Shortcut", Key.D1, ModifierKeys.Control) && on("Dashboard"));
                Check("keys: Ctrl+7 is nothing", !(bool)Call(w.W, "Shortcut", Key.D7, ModifierKeys.Control));
                Check("keys: 2 alone is typing", !(bool)Call(w.W, "Shortcut", Key.D2, ModifierKeys.None) && on("Dashboard"));
                Check("keys: Ctrl+Shift+2 is not it", !(bool)Call(w.W, "Shortcut", Key.D2, ModifierKeys.Control | ModifierKeys.Shift));
                Call(w.W, "ShowAlert", "Hi", "There."); Check("keys: not while a dialog is open", !(bool)Call(w.W, "Shortcut", Key.D2, ModifierKeys.Control) && on("Dashboard")); Call(w.W, "HideOverlay");
                Has("keys: the tooltip says so", (string)F<Dictionary<string, Border>>(w.W, "scrTabs")["Graphics"].ToolTip, "Ctrl+2");
                Lay(w, "header", 1580, 1000); Border set = F<Dictionary<string, Border>>(w.W, "scrTabs")["Settings"]; Check("header: Settings shows its icon and word", set.ActualWidth > 60 && ((TextBlock)set.Child).Text.EndsWith("Settings"));
            }
            int got = -1; MonSlider s = new MonSlider(50, 10, delegate (int v) { got = v; });
            Check("slider: Tab reaches it", s.Focusable && s.FocusVisualStyle != null);
            KeyDown(s, Key.Right); Eq("slider: right is a step up", got, 60); KeyDown(s, Key.Down); Eq("slider: down is a step down", got, 50);
            KeyDown(s, Key.End); Eq("slider: End", got, 100); got = -1; KeyDown(s, Key.Up); Eq("slider: not past the end", got, -1);
            KeyDown(s, Key.Home); Eq("slider: Home", got, 0); KeyDown(s, Key.Left); Eq("slider: still 0", s.Val, 0);
            MonSlider fov = new MonSlider(0, 1, delegate (int v) { got = v; }) { KeyStep = 4 }; KeyDown(fov, Key.Right); Eq("slider: its own key step", got, 4);
        }
        static void TestDialogs() {   // #251: dialogs as the design guide has them
            using (World w = new World().Open()) {
                Grid host = F<Grid>(w.W, "overlayHost"); Border card = F<Border>(w.W, "overlayCard");
                Eq("dialog: the page behind is black at 50 %", ((SolidColorBrush)host.Background).Color, Color.FromArgb(0x80, 0, 0, 0));
                Check("dialog: raised, with the menu shadow", card.Background == Ui.Card2 && card.Effect != null); Eq("dialog: radius 15", card.CornerRadius.TopLeft, 15.0); Eq("dialog: padding 24", card.Padding, new Thickness(24)); Eq("dialog: at most 420 wide", card.MaxWidth, 420.0);
                bool done = false; Call(w.W, "ShowConfirm", "Clear it", "Gone for good.", "Clear", (Action)delegate { done = true; }, true);
                TextBlock title = Tree(card).OfType<TextBlock>().First(); Eq("dialog: title 20", title.FontSize, 20.0); Eq("dialog: semibold", title.FontWeight, FontWeights.SemiBold);
                Grid btns = Tree(card).OfType<Grid>().Last(); Border go = (Border)btns.Children[0], cancel = (Border)btns.Children[1];
                Eq("dialog: the action on the left", ((TextBlock)go.Child).Text, "Clear"); Eq("dialog: Cancel on the right", ((TextBlock)cancel.Child).Text, "Cancel"); Eq("dialog: equally wide", btns.ColumnDefinitions[0].Width, btns.ColumnDefinitions[1].Width);
                Check("dialog: destroy is solid red", go.Background == Ui.SolidRed && ((TextBlock)go.Child).Foreground == Ui.OnSolidRed);
                Check("dialog: the tab stays inside", KeyboardNavigation.GetTabNavigation(card) == KeyboardNavigationMode.Cycle);
                KeyDown(cancel, Key.Escape); Check("dialog: Esc closes it", !w.Dialog); Check("dialog: Esc is Cancel", !done);
                Call(w.W, "ShowConfirm", "Apply", "Fine.", "Apply", null); go = (Border)Tree(card).OfType<Grid>().Last().Children[0]; Check("dialog: an ordinary action has the gradient", go.Background is LinearGradientBrush);
                KeyDown(card, Key.Escape); Check("dialog: Esc closes a confirm", !w.Dialog);
                Call(w.W, "ShowAlert", "Done", "All good."); KeyDown(card, Key.Escape); Check("dialog: Esc closes a message", !w.Dialog);
            }
        }
        static void TestPager() {   // #219: long lists show as many rows as fit, then Newer and Older - no scrolling inside a card
            Pager pg = new Pager(); List<UIElement> all = new List<UIElement>();
            for (int i = 0; i < 25; i++) all.Add(new Border { Height = 30, Child = new TextBlock { Text = "row " + i } });
            pg.Set(all); Size sz = new Size(300, 200); pg.Measure(sz); pg.Arrange(new Rect(sz)); pg.UpdateLayout(); Pump();
            int first = pg.Shown.Count; Check("pager: only what fits", first > 0 && first <= 6); Check("pager: Older on the first page", pg.HasOlder && !pg.HasNewer);
            List<List<UIElement>> pages = new List<List<UIElement>> { pg.Shown };
            for (int guard = 0; pg.HasOlder && guard < 30; guard++) { pg.Go(1); pg.UpdateLayout(); pages.Add(pg.Shown); }
            List<UIElement> seen = pages.SelectMany(x => x).ToList();
            Check("pager: every row once, in order", seen.SequenceEqual(all)); Check("pager: Newer on the last page", pages.Count > 1 && pg.HasNewer && !pg.HasOlder);
            pg.Go(-1); Check("pager: Newer goes back a page", pg.Shown.SequenceEqual(pages[pages.Count - 2]));
            pg.Set(all.GetRange(0, 3)); pg.UpdateLayout(); Eq("pager: a short list shows all", pg.Shown.Count, 3); Check("pager: and no buttons", !pg.HasOlder && !pg.HasNewer);
            using (World w = new World().Open()) {   // the name overrides on the StarStrings card page too
                List<LocOverride> ov = F<List<LocOverride>>(w.W, "overrides");
                for (int i = 0; i < 40; i++) ov.Add(new LocOverride { Group = "Ships", Key = "vehicle_Name" + i, Original = "Ship " + i.ToString("00"), Name = "S" + i });
                Call(w.W, "RefreshOverrides"); Lay(w, "40 overrides", 1580, 1000); Pump();
                Pager op = F<Pager>(w.W, "ovrPager"); Eq("pager: all overrides are in it", op.Count, 40); Check("pager: the card shows a page of them", op.Shown.Count > 0 && op.Shown.Count < 40 && op.HasOlder);
                op.Go(1); ov.RemoveAt(39); Call(w.W, "RefreshOverrides"); Pump();
                Check("pager: removing one keeps the page", op.HasNewer);
                ov.Clear(); Call(w.W, "RefreshOverrides");
            }
        }
        static void TestHighContrast() {   // #219: Windows' high contrast colours replace the theme, the chosen theme is kept
            using (World w = new World("theme=Dusk\r\n").Open()) {
                Eq("high contrast: off, the theme", Ui.Text.Color, Ui.C(Ui.FindTheme("Dusk").Text));
                Ui.HighContrastOn = delegate { return true; };
                try {
                    Ui.ApplyTheme(Ui.Current);
                    Eq("high contrast: the system's text", Ui.Text.Color, SystemColors.WindowTextColor); Eq("high contrast: the system's window", Ui.Bg.Color, SystemColors.WindowColor);
                    Eq("high contrast: the gradient is the highlight", Ui.AccentGrad().GradientStops[0].Color, SystemColors.HighlightColor); Eq("high contrast: text on it", Ui.Ink.Color, SystemColors.HighlightTextColor); Eq("high contrast: the switch knob shows on the off track", Ui.Knob.Color, SystemColors.WindowColor);
                    Eq("high contrast: the chosen theme is kept", Ui.Current.Name, "Dusk"); Call(w.W, "SaveConfig"); Eq("high contrast: and saved", w.Conf("theme"), "Dusk");
                } finally { Ui.HighContrastOn = delegate { return SystemParameters.HighContrast; }; Ui.ApplyTheme(Ui.Themes[0]); }
            }
        }
        static void TestHeaderState() {   // #219: the header says what StarMaster is connected to
            using (World w = new World().Open()) {
                Call(w.W, "HeaderState"); Eq("header: game closed", F<TextBlock>(w.W, "hdrText").Text, "Star Citizen closed");
                Seam.GameRunning = true; Call(w.W, "HeaderState"); Eq("header: game running", F<TextBlock>(w.W, "hdrText").Text, "Star Citizen running");
                LiveState.Connected = true; Call(w.W, "HeaderState"); Eq("header: live data", F<TextBlock>(w.W, "hdrText").Text, "Star Citizen \u00b7 live data");
                Seam.GameRunning = false; Call(w.W, "HeaderState"); Eq("header: closed again, whatever the stream says", F<TextBlock>(w.W, "hdrText").Text, "Star Citizen closed");
            }
        }
        static void TestLayout() {
            using (World w = new World().Open()) {
                foreach (string s in Screens) {
                    Up(F<Dictionary<string, Border>>(w.W, "scrTabs")[s]);
                    foreach (string v in new[] { "dashView", "setView", "ovView", "gsView" }) Eq("screen " + s + ": " + v, F<FrameworkElement>(w.W, v).Visibility == Visibility.Visible, v == (s == "Dashboard" ? "dashView" : s == "Settings" ? "setView" : s == "Overlay" ? "ovView" : "gsView"));
                    foreach (double[] z in Sizes) if (s == "Graphics") foreach (string t in GameSettings.Tabs) { Call(w.W, "SelectTab", t); Whole(w, s + " > " + t, z[0], z[1]); } else Whole(w, s, z[0], z[1]);
                }
            }
        }
        static void TestVoiceSliders() {   // the smallest window takes room from the sliders, not from the names
            using (World w = new World().Open()) {
                Call(w.W, "ShowScreen", "Voice Alerts"); DependencyObject v = F<DependencyObject>(w.W, "voicePanel"); MonSlider master = F<MonSlider>(w.W, "voiceMasterSlider");
                foreach (double[] z in Sizes.Concat(new[] { Sizes[0] })) {   // and back again
                    FrameworkElement top = Lay(w, "Voice Alerts", z[0], z[1]); MonSlider[] all = Tree(v).OfType<MonSlider>().Where(s => s != master).ToArray(); Eq("voice sliders: one each", all.Length, VoiceRules.All.Length);
                    double[] wide = all.Select(s => Math.Round(s.ActualWidth)).Distinct().ToArray(); string at = "voice sliders at " + z[0] + ": " + string.Join(" ", wide); if (z[0] > 1340) Eq(at, wide.Length == 1 && wide[0] == 96, true); else Check(at, wide.All(x => x >= 48 && x <= 96));
                    foreach (MonSlider s in all) {
                        Border knob = F<Border>(s, "knob"), fill = F<Border>(s, "fill"); Check(at + ", half way", Math.Abs(Canvas.GetLeft(knob) + knob.Width / 2 - s.ActualWidth / 2) < 1 && Math.Abs(fill.Width - s.ActualWidth / 2) < 1 && Math.Abs(((FrameworkElement)s.Children[0]).ActualWidth - s.ActualWidth) < 1);
                        Rect r = s.TransformToAncestor(top).TransformBounds(new Rect(s.RenderSize)); TextBlock l = Tree(VisualTreeHelper.GetParent(s)).OfType<TextBlock>().Where(t => Grid.GetRow(t) == Grid.GetRow(s) && Grid.GetColumn(t) == 1).First(); Check(at + ", clear of " + l.Text, l.TransformToAncestor(top).Transform(new Point(l.ActualWidth, 0)).X <= r.Left + 0.5);
                    }
                }
                MonSlider one = Tree(v).OfType<MonSlider>().First(s => s != master); Lay(w, "Voice Alerts", 1340, 940); Call(one, "ApplyX", one.ActualWidth); Eq("voice sliders: the far end is 100 %", one.Val, 100); Call(one, "ApplyX", one.ActualWidth / 4); Eq("voice sliders: a quarter", one.Val, 25);
            }
        }
        static void TestLayoutDialogs() {
            using (World w = new World().Open()) {
                Dictionary<string, Action> d = new Dictionary<string, Action> {
                    { "add key", delegate { Call(w.W, "AddKey"); } }, { "groups", delegate { Call(w.W, "ShowOverrideGroups"); } }, { "rename", delegate { Call(w.W, "ShowRenameForm", "Ships", "vehicle_NameX", "RSI Constellation Mk V Centaurus", null); } }, { "clear cache", delegate { Directory.CreateDirectory(w.Cache); Call(w.W, "ClearShaderCache"); } }, { "vfx", delegate { Call(w.W, "CvApply"); } } };
                foreach (KeyValuePair<string, Action> kv in d) { kv.Value(); foreach (double[] z in Sizes) Whole(w, "dialog " + kv.Key, z[0], z[1]); Check("dialog " + kv.Key + " is open", w.Dialog); Click(w.Card, "Cancel"); Check("dialog " + kv.Key + " closes", !w.Dialog); }
            }
        }
        static void TestSegPanel() {
            Func<double, double[]> widths = delegate (double have) { SegPanel p = new SegPanel(); foreach (double x in new double[] { 30, 60, 30 }) p.Children.Add(new Border { Width = x, Height = 10 }); p.Measure(new Size(have, 50)); p.Arrange(new Rect(0, 0, have, 10)); return p.Children.Cast<UIElement>().Select(c => LayoutInformation.GetLayoutSlot((FrameworkElement)c).Width).ToArray(); };
            Eq("levels: equal with room", string.Join(",", widths(300)), "100,100,100"); Eq("levels: by need when tight", string.Join(",", widths(150)), "40,70,40"); Eq("levels: shrink together", string.Join(",", widths(60)), "15,30,15");
        }
        static void TestSlider() { int got = -1; MonSlider s = new MonSlider(37, 10, delegate (int v) { got = v; }); Eq("slider: rounds", s.Val, 40); Call(s, "ApplyX", 85.0); Eq("slider: from the mouse", got, 50); got = -1; s.SetVal(200); Eq("slider: 100 at most", s.Val, 100); Eq("slider: set quietly", got, -1); s.SetVal(-9); Eq("slider: 0 at least", s.Val, 0); }
        static void TestDropdown() { string got = null; Dropdown d = new Dropdown(new[] { "a", "b" }, "x", 10) { OnChange = delegate (string v) { got = v; } }; Eq("list: unknown = the first", d.Value, "a"); Choose(d, "b"); Eq("list: picked", d.Value + got, "bb"); d.SetItems(new string[0], "b"); Eq("list: empty", d.Value, ""); Up(d); Check("list: empty doesn't open", !F<Popup>(d, "popup").IsOpen); }
    }
}
