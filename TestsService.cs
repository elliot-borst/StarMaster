using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace StarMaster {
    // The sensor service's own parts and the app's end of the pipe, over real pipes with throwaway names. No service, driver or
    // PresentMon is started.
    static class ServiceTests {
        static Action<bool, string> Check;
        static string PipeName() { return "StarMaster.Test." + Guid.NewGuid().ToString("N"); }
        static bool Until(Func<bool> ok, int ms = 8000) { Stopwatch w = Stopwatch.StartNew(); while (!ok()) { if (w.ElapsedMilliseconds > ms) return false; Thread.Sleep(10); } return true; }

        public static void Run(Action<bool, string> check) {
            Check = check;
            Table(); Feed(); Rights(); RoundTrip(); Squatting(); StuckListener(); Capture();
        }

        // ---------- PresentMon's output ----------
        const string Head = "Application,ProcessID,SwapChainAddress,Runtime,msBetweenPresents,AllowsTearing\r\n";
        static void Put(FpsTable t, string s, int now) { char[] c = s.ToCharArray(); t.Feed(c, c.Length, now); }
        static string Row(string app, int pid, string chain, string ms) { return app + "," + pid + "," + chain + ",DXGI," + ms + ",0\r\n"; }
        static string Show(FpsTable t, int now) { return string.Join(" ", t.Apps(now).Select(a => a.Name + ":" + a.Pid + ":" + a.Fps)); }
        static void Table() {
            const int T = int.MaxValue - 1000;   // the tick counter wraps during this test
            FpsTable t = new FpsTable(); StringBuilder b = new StringBuilder("warning: something first\r\n" + Head);
            for (int i = 0; i < 300; i++) b.Append(Row("StarCitizen.exe", 11, "0x1", "10.0")).Append(Row("game.exe", 12, "0x2", "5.0")).Append(Row("game.exe", 12, "0x3", "20.0"));
            string all = b.ToString(); for (int i = 0; i < all.Length; i += 7) Put(t, all.Substring(i, Math.Min(7, all.Length - i)), T);   // rows arrive in pieces
            Check(Show(t, T) == "game.exe:12:200 StarCitizen.exe:11:100", "fps table: frames in the last second, a program's busiest swap chain");
            for (int i = 0; i < 20; i++) Put(t, Row("StarCitizen.exe", 11, "0x1", "50"), T);
            Check(t.Apps(T).Single(a => a.Pid == 11).Fps == 20, "fps table: a slower game shows within a second");
            Put(t, "junk\r\n\r\n" + Row("x.exe", 13, "0x1", "NA") + Row("x.exe", 13, "0x1", "NaN") + Row("x.exe", 13, "0x1", "Infinity") + Row("x.exe", 13, "0x1", "0") + Row("x.exe", 13, "0x1", "-5") + Row("x.exe", 0, "0x1", "5") + Row("a,999,0x1.exe", 13, "0x1", "5"), T);
            Check(t.Count == 3, "fps table: broken rows, and a comma in a program's name, are left out");
            Check(Show(t, unchecked(T + 3000)) != "" && Show(t, unchecked(T + 3001)) == "" && t.Count == 3, "fps table: gone after 3 seconds"); t.Apps(unchecked(T + 30001)); Check(t.Count == 0, "fps table: forgotten after 30");

            t = new FpsTable(); Put(t, Head, 0); for (int i = 1; i <= 2000; i++) Put(t, Row("p.exe", i, "0x1", "10"), i);
            Check(t.Count == FpsTable.MaxChains && t.Apps(2000).Count == SensorWire.MaxApps, "fps table: never more than " + FpsTable.MaxChains + " swap chains, " + SensorWire.MaxApps + " sent"); Check(t.Apps(2000).All(a => a.Pid > 2000 - FpsTable.MaxChains), "fps table: the ones that stopped longest ago go first");
            t = new FpsTable(); Put(t, Head, 0); Put(t, new string('x', 100000), 0); Put(t, "," + "\r\n" + Row("ok.exe", 5, "0x1", "10"), 0); Check(Show(t, 0) == "ok.exe:5:100", "fps table: an endless line is skipped, the next one counts");
            object part = typeof(FpsTable).GetField("part", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(t); Check(((StringBuilder)part).Capacity <= FpsTable.MaxLine * 4, "fps table: and not kept in memory");
        }

        // ---------- the pipe's lines, as the app reads them ----------
        static List<SensorReading> Read(string s, out string error) {
            List<SensorReading> got = new List<SensorReading>(); SensorFeed f = new SensorFeed { Block = got.Add }; error = null; byte[] b = Encoding.UTF8.GetBytes(s);
            try { for (int i = 0; i < b.Length; i += 5) f.Feed(b.Skip(i).Take(5).ToArray(), Math.Min(5, b.Length - i)); } catch (InvalidDataException e) { error = e.Message + (f.OtherVersion ? "!" : ""); }
            return got;
        }
        static void Feed() {
            string err; List<SensorReading> r = Read("v 1\ncpu 61 88\nstate ok\nfps ok \nnew thing\napp 7 120 Star Citizen é.exe\nend\ncpu -1 -1\nstate nodriver The driver isn't there\nfps failed No\tfile\nend\ncpu 5", out err);
            Check(err == null && r.Count == 2 && r[0].TempC == 61 && r[0].Watts == 88 && r[0].State == "ok" && r[0].StateText == "" && r[0].FpsState == "ok", "sensor feed: a block"); Check(r[0].Apps.Count == 1 && r[0].Apps[0].Pid == 7 && r[0].Apps[0].Fps == 120 && r[0].Apps[0].Name == "Star Citizen é.exe", "sensor feed: a program, with spaces in its name");
            Check(r[1].TempC == -1 && r[1].Watts == -1 && r[1].State == "nodriver" && r[1].StateText == "The driver isn't there" && r[1].FpsText == "No file" && r[1].Apps.Count == 0, "sensor feed: nothing is left over from the block before");
            r = Read("v 1\ncpu 9999 99999\napp -4 5 a\napp 4 -5 a\napp 4 100000 a\napp x y a\napp 4 5\ncpu 1\nstate\nend\n", out err); Check(err == null && r.Count == 1 && r[0].TempC == -1 && r[0].Watts == -1 && r[0].Apps.Count == 0, "sensor feed: nonsense numbers are left out");
            StringBuilder many = new StringBuilder("v 1\n"); for (int i = 1; i < 100; i++) many.Append("app " + i + " 60 " + new string('n', 300) + "\n"); r = Read(many + "end\n", out err); Check(r.Count == 1 && r[0].Apps.Count == SensorWire.MaxApps && r[0].Apps[0].Name.Length == SensorWire.MaxName, "sensor feed: no more programs, and no longer names, than agreed");
            Read("v 1\n" + new string('x', 5000), out err); Check(err == "line too long", "sensor feed: an endless line hangs up"); Read("v 1\n" + string.Concat(Enumerable.Repeat("x\n", 500)), out err); Check(err == "too many lines", "sensor feed: an endless block hangs up");
            Read("v 2\n", out err); Check(err == "another version!", "sensor feed: another version is told apart"); Read("cpu 50 50\nend\n", out err); Check(err == "not the sensor service", "sensor feed: it must say which version it is");
            Check(SensorWire.Clean("a\nb\u2028c\0", 9) == "a b c" && SensorWire.Clean(null, 5) == "" && SensorWire.Clean("abcdef", 3) == "abc", "sensor text: one line, limited");
        }

        // ---------- who may do what with the pipe ----------
        static void Rights() {
            SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null); string name = PipeName();
            PipeSecurity made = SensorServer.Access(system);
            using (NamedPipeServerStream p = SensorServer.Create(name, made, true)) {
                // what Windows really put on the pipe
                List<string> rules = new List<string>(); PipeSecurity s = p.GetAccessControl();
                foreach (PipeAccessRule r in s.GetAccessRules(true, true, typeof(SecurityIdentifier))) rules.Add((r.AccessControlType == AccessControlType.Deny ? "-" : "+") + r.IdentityReference.Value + ":" + ((int)r.PipeAccessRights).ToString("x"));
                rules.Sort(StringComparer.Ordinal); Check(string.Join(" ", rules) == "+S-1-5-18:1f019f +S-1-5-32-544:1f019f +S-1-5-4:100081 -S-1-5-2:1f019f", "sensor pipe: SYSTEM and administrators everything, a player at the PC reading, the network nothing (" + string.Join(" ", rules) + ")");
                Check(s.AreAccessRulesProtected, "sensor pipe: nothing inherited");
                p.BeginWaitForConnection(null, null);
                if (!Elevate.IsAdmin()) {   // an administrator may do all of this
                    foreach (PipeAccessRights bad in new[] { PipeAccessRights.WriteData, PipeAccessRights.TakeOwnership }) {
                        bool refused = false; try { using (NamedPipeClientStream c = Client(name, PipeAccessRights.ReadData | bad)) c.Connect(500); } catch (UnauthorizedAccessException) { refused = true; }
                        Check(refused, "sensor pipe: a player's program can't get " + bad);
                    }
                    bool no = false; try { SensorServer.Create(name, made, false).Dispose(); } catch (System.ComponentModel.Win32Exception e) { no = e.NativeErrorCode == 5; } Check(no, "sensor pipe: nor serve on it beside the service");
                }
                using (NamedPipeClientStream c = Client(name, SensorServer.ListenerRights)) { c.Connect(2000); Check(c.IsConnected && c.CanRead && !c.CanWrite, "sensor pipe: reading is allowed"); }
            }
        }
        static NamedPipeClientStream Client(string name, PipeAccessRights r) { return new NamedPipeClientStream(".", name, r, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None); }

        // ---------- both ends together ----------
        class Rig : IDisposable {
            public readonly string Name; public int Starts, Stops; public volatile string Block = "cpu 50 60\nstate ok\nfps ok\napp 7 90 StarCitizen.exe\nend\n"; readonly SensorServer server; readonly Thread thread;
            public Rig(string name) {
                Name = name; server = new SensorServer(name, delegate { Interlocked.Increment(ref Starts); }, delegate { Interlocked.Increment(ref Stops); }, delegate { return Block; });
                thread = new Thread(server.Run) { IsBackground = true }; thread.Start();
            }
            public bool Ended;
            public void Dispose() { server.Quit(); Ended = thread.Join(5000); }
        }
        static bool Exists(string name) { return Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith("\\" + name)); }
        static void RoundTrip() {
            int me = Process.GetCurrentProcess().Id; Rig rig = new Rig(PipeName());
            try {
                Check(Until(delegate { return Exists(rig.Name); }), "sensor link: the pipe is there"); Thread.Sleep(300); Check(rig.Starts == 0, "sensor link: no sensors run while nobody listens");
                SensorClient a = new SensorClient(rig.Name, delegate { return me; }), wrong = new SensorClient(rig.Name, delegate { return me + 1; }), none = new SensorClient(rig.Name, delegate { return 0; });
                Check(a.Latest == null && a.WaitingMs == 0, "sensor link: nothing asked, nothing known"); a.Want(true); a.Want(true); wrong.Want(true); none.Want(true);
                Check(Until(delegate { return a.Latest != null; }) && a.Latest.TempC == 50 && a.Latest.Watts == 60 && a.Latest.Apps.Single().Fps == 90 && a.WaitingMs == 0 && rig.Starts == 1, "sensor link: readings arrive");
                rig.Block = rig.Block.Replace("cpu 50", "cpu 51"); Check(Until(delegate { return a.Latest != null && a.Latest.TempC == 51; }), "sensor link: and go on");
                Check(wrong.Latest == null && none.Latest == null && wrong.WaitingMs > 0, "sensor link: a pipe that isn't our service's is not believed"); wrong.Want(false); none.Want(false);
                SensorClient b = new SensorClient(rig.Name, delegate { return me; }), c = new SensorClient(rig.Name, delegate { return me; }), d = new SensorClient(rig.Name, delegate { return me; }); b.Want(true); c.Want(true);
                Check(Until(delegate { return b.Latest != null && c.Latest != null; }), "sensor link: a few listeners at once"); d.Want(true); Thread.Sleep(1500); Check(d.Latest == null && a.Latest != null && rig.Starts == 1, "sensor link: one too many waits, the others go on");
                b.Want(false); Check(Until(delegate { return d.Latest != null; }, 12000), "sensor link: and gets its turn"); Check(b.Latest == null, "sensor link: off is off");
                a.Want(false); c.Want(false); d.Want(false); Check(rig.Stops == 0 && Until(delegate { return rig.Stops == 1; }, 12000), "sensor link: the sensors stop a few seconds after the last one leaves");
                rig.Block = "x\n"; a.Want(true); Check(Until(delegate { return rig.Starts == 2; }), "sensor link: and start again"); rig.Block = "cpu 40 41\nstate ok\nend\n"; Check(Until(delegate { return a.Latest != null && a.Latest.TempC == 40; }), "sensor link: a second time too"); a.Want(false);
            } finally { rig.Dispose(); }
            Check(rig.Ended && rig.Stops == 2 && !Exists(rig.Name), "sensor link: the server ends cleanly");
            // a service of another version
            string name = PipeName();
            using (NamedPipeServerStream p = SensorServer.Create(name, SensorServer.Access(WindowsIdentity.GetCurrent().User), true)) {
                SensorClient a = new SensorClient(name, delegate { return me; }); a.Want(true); p.WaitForConnection(); p.Write(Encoding.ASCII.GetBytes("v 2\n"), 0, 4); Check(Until(delegate { return a.OtherVersion; }) && a.Latest == null, "sensor link: another version is reported"); a.Want(false);
            }
        }
        static void Squatting() {
            string name = PipeName(); PipeSecurity mine = SensorServer.Access(WindowsIdentity.GetCurrent().User); Rig rig;
            using (NamedPipeServerStream squat = SensorServer.Create(name, mine, true)) { rig = new Rig(name); Thread.Sleep(500); using (NamedPipeClientStream c = Client(name, SensorServer.ListenerRights)) { c.Connect(1000); Thread.Sleep(300); Check(rig.Starts == 0, "sensor pipe: the server never shares a name somebody else made first"); } }
            Check(Until(delegate { return Exists(name); }, 9000), "sensor pipe: it takes the name once it is free");
            bool refused = false; try { SensorServer.Create(name, mine, true).Dispose(); } catch (System.ComponentModel.Win32Exception) { refused = true; } Check(refused, "sensor pipe: and nobody can take it over"); rig.Dispose();
        }
        static void StuckListener() {
            int me = Process.GetCurrentProcess().Id; Rig rig = new Rig(PipeName()); rig.Block = "cpu 50 60\n" + new string(' ', 200) + "\n" + "state ok\n" + string.Concat(Enumerable.Repeat(new string('z', 1000) + "\n", 100)) + "end\n";   // more than the pipe holds
            try {
                Until(delegate { return Exists(rig.Name); });
                using (NamedPipeClientStream stuck = Client(rig.Name, SensorServer.ListenerRights)) {
                    stuck.Connect(2000); SensorClient a = new SensorClient(rig.Name, delegate { return me; }); a.Want(true); Check(Until(delegate { return a.Latest != null; }), "sensor pipe: one listener that doesn't read doesn't hold up the others");
                    Thread.Sleep(7500); Check(a.Latest != null, "sensor pipe: for as long as it takes"); byte[] b = new byte[4096]; int n = 0, got = 0; bool ended = false;
                    Thread t = new Thread(delegate () { try { while ((n = stuck.Read(b, 0, b.Length)) > 0) got += n; } catch (IOException) { } ended = true; }) { IsBackground = true }; t.Start(); t.Join(3000); Check(ended && got < 100000, "sensor pipe: it is cut off after a few seconds"); a.Want(false);
                }
            } finally { rig.Dispose(); }
        }

        // ---------- which PresentMon is run ----------
        static void Capture() {
            string dir = Path.Combine(Path.GetTempPath(), "StarMasterSvc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); string ran = Path.Combine(dir, "ran.txt");
            try {
                FpsCapture c = new FpsCapture(dir, "StarMasterFPSUnit"); Check(c.State == "starting", "capture: not started"); c.Start(); Check(c.State == "failed" && c.Text == "PresentMon isn't installed" && c.Apps(0).Count == 0, "capture: no PresentMon, and it says so"); c.Stop(); Check(c.State == "starting", "capture: stopped");
                File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), Path.Combine(dir, PresentMonFile.Exe)); c.Start(); Check(c.State == "failed" && c.Text.Contains("isn't the file"), "capture: a file that isn't the pinned PresentMon is never run"); c.Stop();
            } finally { try { Directory.Delete(dir, true); } catch { } }
            Check(PresentMonFile.Sha256.Length == 64 && PresentMonFile.Url.EndsWith("/v2.4.1/PresentMon-2.4.1-x64.exe"), "capture: the pin");
        }
    }
}
