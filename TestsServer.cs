// Tests for telemetry client and the second screen server. Part of StarMaster.Tests.exe (see build-installer.ps1), not of the app.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace StarMaster {
    static class ServerTests {
        static Action<bool, string> check;
        static bool Until(Func<bool> f) { Stopwatch w = Stopwatch.StartNew(); while (w.ElapsedMilliseconds < 10000) { if (f()) return true; Thread.Sleep(10); } return f(); }
        static byte[] A(string s) { return Encoding.ASCII.GetBytes(s); }
        static byte[] Cat(params byte[][] parts) { MemoryStream m = new MemoryStream(); foreach (byte[] p in parts) m.Write(p, 0, p.Length); return m.ToArray(); }
        static byte[] VI(long v) { List<byte> b = new List<byte>(); ulong u = (ulong)v; while (u >= 0x80) { b.Add((byte)(u | 0x80)); u >>= 7; } b.Add((byte)u); return b.ToArray(); }
        // protobuf fields: a length-delimited one, a number, a float
        static byte[] LD(int num, params byte[][] parts) { byte[] b = Cat(parts); return Cat(VI(num << 3 | 2), VI(b.Length), b); }
        static byte[] N(int num, long v) { return Cat(VI(num << 3), VI(v)); }
        static byte[] F(int num, float v) { return Cat(VI(num << 3 | 5), BitConverter.GetBytes(v)); }
        static byte[] Msg(byte[] m) { return Cat(new byte[] { 0, (byte)(m.Length >> 24), (byte)(m.Length >> 16), (byte)(m.Length >> 8), (byte)m.Length }, m); }   // gRPC framing
        // below 49152: Windows hands the ports above it to any program that asks for "a" port, even one the web server is already using, and
        // connections then go to that program instead of us. Never a port StarMaster or the game uses (8420, 2942).
        static readonly Random random = new Random(Guid.NewGuid().GetHashCode());
        static int FreePort() { while (true) try { TcpListener l = new TcpListener(IPAddress.Loopback, random.Next(20000, 45000)); l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; } catch (SocketException) { } }

        public static void Run(Action<bool, string> Check) {
            check = Check;
            Func<List<ScreenNets.Net>> adapters = ScreenNets.Adapters; Action<List<ScreenNets.Net>> identify = ScreenNets.Identify; ScreenNets.Adapters = delegate { return new List<ScreenNets.Net>(); }; ScreenNets.Identify = delegate { }; ScreenNets.Reset();   // never this PC's real networks
            using (Process me = Process.GetCurrentProcess()) GrpcStream.GameProcess = me.ProcessName;   // the stand-in for the game runs in here
            string dir = Path.Combine(Path.GetTempPath(), "sm-server-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            int port = GrpcStream.Port, webPort = SecondScreen.Port; string host = SecondScreen.Host, page = SecondScreen.Page, ver = SecondScreen.Version, ed = SecondScreen.EditorPage;
            Func<string> home = BindsServer.HomeRoot, sc = BindsServer.ScRoot, ic = BindsServer.ICloudRoot, bk = BindBackups.Root;
            ProcPath.GameHook = delegate { return null; };   // never the real game
            try {
                Group("descriptors", delegate { Descriptors(dir); }); Group("schema", delegate { Schema(dir); }); Group("state", State); Group("client", Client); Group("actions", Actions); Group("port owner", PortOwner); Group("hosts", Hosts); Group("networks", Networks); Group("limits", Limits); Group("web", delegate { Web(dir); });
            }
            finally {
                GrpcStream.Stop(); SecondScreen.Stop(); GrpcStream.PassSource = null; GrpcStream.Port = port; GrpcStream.GameProcess = "StarCitizen"; ScreenNets.Adapters = adapters; ScreenNets.Identify = identify; ScreenNets.Reset(); GameActions.names = null;
                SecondScreen.Port = webPort; SecondScreen.Host = host; SecondScreen.Page = page; SecondScreen.Version = ver; SecondScreen.EditorPage = ed; SecondScreen.LayoutsPath = null;
                SecondScreen.Press = null; SecondScreen.Keys = null; SecondScreen.Names = null; SecondScreen.Theme = null; SecondScreen.UpdateRequested = null; SecondScreen.tsName = null; SecondScreen.tsAt = 0;
                BindsServer.HomeRoot = home; BindsServer.ScRoot = sc; BindsServer.ICloudRoot = ic; BindBackups.Root = bk;
                LiveState.Connected = false; LiveState.Status = "Not connected"; ContractLog.Reset(); TelemetrySchema.ResetBuiltIn(); ProcPath.GameHook = null;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // ---- the layouts embedded in the game's exe ----
        static byte[] Field(string name, int num, int kind, int label, string type) { return LD(2, LD(1, A(name)), N(3, num), N(4, label), N(5, kind), type == null ? new byte[0] : LD(6, A(type)), LD(8, N(1, 1)), Cat(VI(9 << 3 | 1), new byte[8]), F(10, 1)); }
        static byte[] EnumOf(int field, string name, params string[] values) { List<byte[]> p = new List<byte[]>(); p.Add(LD(1, A(name))); for (int i = 0; i < values.Length; i++) p.Add(LD(2, LD(1, A(values[i])), N(2, i), N(3, 1))); p.Add(N(3, 1)); return LD(field, p.ToArray()); }
        static void Descriptors(string dir) {
            string name; byte[] msg = LD(4, LD(1, A("Kinds")),
                Field("d", 1, 1, 1, null), Field("f", 2, 2, 1, null), Field("i", 3, 5, 1, null), Field("b", 4, 8, 1, null), Field("s", 5, 9, 1, null),
                Field("m", 6, 11, 3, ".sc.Inner"), Field("x", 7, 12, 1, null), Field("e", 8, 14, 1, ".sc.Mode"), Field("z", 9, 17, 1, null), Field("z2", 10, 18, 3, null), Field("bad:name", 11, 5, 1, null), Field("zero", 0, 5, 1, null),
                LD(3, LD(1, A("Inner")), Field("v", 1, 5, 1, null)), EnumOf(4, "Mode", "MODE_OFF", "MODE_ON"), N(9, 1));
            byte[] file = Cat(LD(1, A(ProtoDescriptors.Prefix + "v1/types.proto")), LD(2, A("sc")), N(10, 0), msg);
            Dictionary<string, string> d = ProtoDescriptors.ParseFile(file, file.Length, out name);
            check(d.ContainsKey("Kinds") && d["Kinds"] == "1:d:d,2:f:f,3:i:i,4:b:b,5:s:s,6:m:m*:Inner,7:x:x,8:e:e:Mode,9:z:z,10:z2:z*", "proto: every field kind, repeated and named types (" + (d.ContainsKey("Kinds") ? d["Kinds"] : "missing") + ")");
            check(d.ContainsKey("Inner") && d["Inner"] == "1:v:i" && d.ContainsKey("enum:Mode") && d["enum:Mode"] == "0=OFF,1=ON", "proto: nested messages and enums");

            byte[] two = Cat(file, EnumOf(5, "Mode", "RED", "BLUE"));
            check(ProtoDescriptors.ParseFile(two, two.Length, out name)["enum:Mode"] == "", "proto: two enums with one name give no words, never the wrong ones");
            // damaged descriptors: keep what came before, never throw
            foreach (byte[] bad in new[] {
                LD(4, N(9, 1)),                                              // a message without a name
                LD(4, new byte[] { 0x0A, 0x7F, 0x41 }), LD(4, new byte[] { 0x12, 0x7F }), LD(4, new byte[] { 0x22, 0x7F }), LD(4, new byte[] { 0x4A, 0x7F }), LD(4, new byte[] { 0x4B }), LD(4, new byte[] { 0x4D, 1 }),
                LD(5, new byte[] { 0x12, 0x7F }), LD(5, LD(1, A("NoValues"))),
                new byte[] { 0x22, 0x7F }, Cat(new byte[] { 0x22 }, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }), new byte[] { 0x80 } }) {
                byte[] b = Cat(file, bad); Dictionary<string, string> r = ProtoDescriptors.ParseFile(b, b.Length, out name);
                check(r.Count == 3 && r["Kinds"] == d["Kinds"], "proto: damage after a good message is dropped (" + BitConverter.ToString(bad) + ")");
            }

            byte[] deep = LD(1, A("Deep")); for (int i = 0; i < 100; i++) deep = Cat(LD(1, A("Deep" + i)), LD(3, deep)); byte[] nested = Cat(file, LD(4, deep));
            check(ProtoDescriptors.ParseFile(nested, nested.Length, out name).Count == 3, "proto: messages nested without end are dropped, what came before stays");

            // from the exe: adopted once per build, only when it holds the stream's root message
            string exe = Path.Combine(dir, "game.exe"); ProcPath.GameHook = delegate { return exe; };
            byte[] root = Cat(LD(1, A(ProtoDescriptors.Prefix + "v1/api.proto")), LD(4, LD(1, A("TelemetryStreamResponse")), Field("vehicle", 3, 11, 1, ".VehicleFrame"), Field("game", 9, 11, 1, ".Kinds")), LD(4, LD(1, A("VehicleState")), Field("callsign", 1, 9, 1, null)));
            TelemetrySchema.ResetBuiltIn(); TelemetrySchema.EnsureFromGame(); check(TelemetrySchema.Source == "built in", "schema: no exe yet keeps the built-in layouts");
            File.WriteAllBytes(exe, new byte[3000]); TelemetrySchema.EnsureFromGame();
            check(TelemetrySchema.Source == "built in (couldn't read the game's)" && TelemetrySchema.SpecOf("VehicleState").Contains("class_name"), "schema: an exe without layouts keeps the built-in ones and says so");
            File.WriteAllBytes(exe, Cat(new byte[3000], file, new byte[50], root, new byte[3000])); TelemetrySchema.EnsureFromGame();
            check(TelemetrySchema.Source.StartsWith("game (") && TelemetrySchema.Source.EndsWith(", 5 messages)") && TelemetrySchema.SpecOf("VehicleState") == "1:callsign:s" && TelemetrySchema.SpecOf("Nope") == null, "schema: a new build's own layouts are used (" + TelemetrySchema.Source + ")");
            byte[] live = LD(9, N(8, 1), N(9, 3), N(10, 4), LD(10, VI(1), VI(2)), LD(7, A("raw")), LD(6, N(1, 7)), LD(6, N(1, 8)), Cat(VI(1 << 3 | 1), BitConverter.GetBytes(2.5)));
            StringBuilder j = new StringBuilder(); TelemetrySchema.Json(j, TelemetrySchema.Decode(live, 0, live.Length, "TelemetryStreamResponse"));
            check(j.ToString() == "{\"game\":{\"e\":\"ON\",\"z\":-2,\"z2\":[2,-1,1],\"m\":[{\"v\":7},{\"v\":8}],\"d\":2.5}}", "schema: new fields arrive by name, enums as words, signed and repeated numbers (" + j + ")");
            TelemetrySchema.UseGame(null, "x"); check(TelemetrySchema.Source.StartsWith("game ("), "schema: nothing read changes nothing");
            TelemetrySchema.ResetBuiltIn(); ProcPath.GameHook = delegate { return null; };
            using (Process me = Process.GetCurrentProcess()) {
                string own = me.MainModule.FileName, found = ProcPath.Find(me.ProcessName);   // another copy of these tests may be running
                check(string.Equals(ProcPath.Of(me.Id), own, StringComparison.OrdinalIgnoreCase) && found != null && string.Equals(Path.GetFileName(found), Path.GetFileName(own), StringComparison.OrdinalIgnoreCase), "path: a running program's exe is found by name"); }
            check(ProcPath.Find("sm-no-such-program") == null && ProcPath.Of(-1) == null, "path: a program that isn't running has none");
        }

        static bool Throws(byte[] b) { try { TelemetrySchema.Decode(b, 0, b.Length, "TelemetryStreamResponse"); return false; } catch (InvalidDataException) { return true; } }
        static byte[] Nested(int n) { byte[] b = N(2, 1); for (int i = 0; i < n; i++) b = LD(1, b); return b; }
        static void Schema(string dir) {
            Dictionary<string, string> loop = new Dictionary<string, string>(); loop["TelemetryStreamResponse"] = "1:a:m:TelemetryStreamResponse,2:n:i"; loop["VehicleState"] = "";
            TelemetrySchema.UseGame(loop, "test"); bool ok20 = !Throws(Nested(20)), deep = Throws(Nested(100)); TelemetrySchema.ResetBuiltIn();
            check(ok20 && deep, "live: messages inside messages are read, but not without end");
            StringBuilder many = new StringBuilder(); for (int i = 1; i <= 20; i++) many.Append(i > 1 ? "," : "").Append(i + ":f" + i + ":m:TelemetryStreamResponse"); loop["TelemetryStreamResponse"] = many.ToString(); TelemetrySchema.UseGame(loop, "test");
            Thread walk = new Thread(delegate () { TelemetrySchema.EnumsJson(); }) { IsBackground = true }; walk.Start(); check(walk.Join(5000), "live: layouts that contain each other don't keep the word list busy forever"); TelemetrySchema.ResetBuiltIn();
            foreach (byte[] len in new[] { new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x07 }, new byte[] { 0xFA, 0xFF, 0xFF, 0xFF, 0x07 } }) check(Throws(Cat(new byte[] { 0x1A }, len, new byte[4])), "live: a length past the largest number is refused (" + BitConverter.ToString(len) + ")");
            check(Throws(new byte[] { 0x80 }) && Throws(new byte[] { 0x0D, 1 }) && Throws(new byte[] { 0x09, 1, 2 }) && Throws(new byte[] { 0x1A, 5, 1 }) && Throws(new byte[] { 0x0B }) && Throws(Cat(A("\u0008"), new byte[] { 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 1 })), "live: cut-off and broken messages are refused");
            Dictionary<string, string> g = new Dictionary<string, string>(); g["TelemetryStreamResponse"] = "1:d:d*,2:b:b*,3:f:f*"; g["VehicleState"] = "";
            TelemetrySchema.UseGame(g, "test"); StringBuilder sb = new StringBuilder();
            byte[] m = Cat(LD(1, BitConverter.GetBytes(1.5), BitConverter.GetBytes(-2.0), new byte[3]), LD(2, VI(1), VI(0)), LD(3, BitConverter.GetBytes(0.5f), new byte[1]));
            TelemetrySchema.Json(sb, TelemetrySchema.Decode(m, 0, m.Length, "TelemetryStreamResponse")); TelemetrySchema.ResetBuiltIn();
            check(sb.ToString() == "{\"d\":[1.5,-2],\"b\":[true,false],\"f\":[0.5]}", "live: packed doubles, flags and floats, a cut-off last one dropped (" + sb + ")");
            sb = new StringBuilder(); TelemetrySchema.Json(sb, new object[] { null, 1.5f, double.NaN, 1e31, 3, "a\"\\\n</script>&", new Version(1, 2), new List<object>() });
            check(sb.ToString() == "[null,1.5,null,null,3,\"a\\\"\\\\\\u000a\\u003c/script\\u003e\\u0026\",\"1.2\",[]]", "json: numbers the page can't read become null, text can't close a script tag (" + sb + ")");
        }

        // ---- the merged state the pages get ----
        static Dictionary<string, object> D(params object[] kv) { Dictionary<string, object> d = new Dictionary<string, object>(); for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; return d; }
        static void State() {
            LiveState.Connected = true; LiveState.Status = "Connected to the game"; ContractLog.Reset();
            ContractLog.Line("missionId [m1], contractDefinitionId[kk], x"); ContractLog.Line("Added notification \"New Objective: Clear the site: \" [1] MissionId: [m1], ObjectiveId: [o1]");
            ContractLog.Line("<ObjectiveUpserted> mission_id m1 - objective_id o2 - state MISSION_OBJECTIVE_STATE_INPROGRESS created 1 flags=ShowProgress| x"); ContractLog.Line("::UpdateActiveObjective> updated id=o2, [Text=Hostiles Remaining]");
            ContractLog.Line("::AddToPlayerDataBank> MissionObjectiveMarker_9[ objectiveId[o2]");
            Dictionary<string, object> actor = D("state", D("tracked_contract", D("details", D("contract_id", "kk", "title", "T", "current_objective", D("text", "Hostiles Remaining")))));
            List<object> evs = new List<object>(); for (int i = 0; i < 15; i++) evs.Add(D("type", (long)i));
            LiveState.OnMessage(D("vehicle", D("state", D("name", "Hornet")), "weapons", D("preset_index", 2L), "actor", actor, "turret", D("light_amplification", true), "force_feedback", D("noise", 1L), "game", D("state", "IN_GAME"), "events", D("events", evs)));
            LiveState.SetPerf(D("fps", 99L)); string j = LiveState.Json();
            check(JsonCheck.IsObject(j) && j.Contains("\"connected\":true") && j.Contains("\"name\":\"Hornet\"") && j.Contains("\"preset_index\":2") && j.Contains("\"light_amplification\":true") && j.Contains("\"fps\":99"), "state: every kind of frame and the performance numbers reach the page");
            check(j.Contains("\"game\":{\"state\":\"IN_GAME\"}") && !j.Contains("noise"), "state: a new kind of frame is passed on, force feedback is not");
            check(j.Contains("\"contract_main\":\"Clear the site\"") && j.Contains("\"contract_hostiles\":{\"down\":0,\"left\":1}"), "state: the contract's main objective and hostiles come with it");
            check(!j.Contains("\"type\":2,") && j.Contains("\"type\":3,") && j.Contains("\"type\":14,"), "state: only the last 12 events are kept");
            check(LiveState.ActorFresh(5000), "state: the player's data is fresh"); LiveState.Connected = false;
            check(!LiveState.ActorFresh(5000) && LiveState.Json().Contains("\"connected\":false"), "state: nothing counts as fresh once the game is gone");
            ContractLog.Reset();
        }

        // ---- a stand-in for the game's telemetry service ----
        class Conn {
            public NetworkStream S; public string Headers; public byte[] Body; public int Index;
            public void Exact(byte[] b) { int got = 0; while (got < b.Length) { int r = S.Read(b, got, b.Length - got); if (r <= 0) throw new IOException("closed"); got += r; } }
            public byte Type, Flags; public int Stream; public byte[] Data;
            public void Read() { byte[] h = new byte[9]; Exact(h); Type = h[3]; Flags = h[4]; Stream = h[5] << 24 | h[6] << 16 | h[7] << 8 | h[8]; Data = new byte[h[0] << 16 | h[1] << 8 | h[2]]; Exact(Data); }
            public void Send(int type, int flags, int stream, params byte[][] parts) { byte[] p = Cat(parts); byte[] b = Cat(new byte[] { (byte)(p.Length >> 16), (byte)(p.Length >> 8), (byte)p.Length, (byte)type, (byte)flags, 0, 0, 0, (byte)stream }, p); S.Write(b, 0, b.Length); }
            public void Request() { byte[] pre = new byte[24]; Exact(pre); if (Encoding.ASCII.GetString(pre) != "PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n") throw new IOException("preface"); do { Read(); if (Type == 1) Headers = Encoding.ASCII.GetString(Data); } while (Type != 0 || (Flags & 1) == 0); Body = Data; }
            public bool Next(Func<bool> want) { try { while (true) { Read(); if (want()) return true; } } catch (IOException) { return false; } }
        }
        class FakeGame : IDisposable {
            TcpListener l; volatile bool stop; public volatile int Count; public volatile string Error; public readonly List<Conn> Seen = new List<Conn>(); List<TcpClient> open = new List<TcpClient>();
            public FakeGame(Action<Conn> script) {
                l = new TcpListener(IPAddress.Loopback, 0); l.Start(); GrpcStream.Port = ((IPEndPoint)l.LocalEndpoint).Port;
                new Thread(delegate () {
                    while (!stop) try {
                        TcpClient tc = l.AcceptTcpClient(); lock (open) open.Add(tc); tc.NoDelay = true; tc.ReceiveTimeout = 10000; Conn c = new Conn { S = tc.GetStream(), Index = Count };
                        // half-close and read on until the client leaves: closing with unread data would reset the connection and lose the answer
                        ThreadPool.QueueUserWorkItem(delegate { try { c.Request(); lock (Seen) Seen.Add(c); Count++; script(c); tc.Client.Shutdown(SocketShutdown.Send); c.Next(delegate { return false; }); } catch (Exception e) { if (!stop) Error = e.Message; } finally { tc.Close(); } });
                    } catch { }
                }) { IsBackground = true }.Start();
            }
            public void Dispose() { stop = true; l.Stop(); lock (open) foreach (TcpClient c in open) c.Close(); }
        }
        static readonly byte[] Ok = { 0x88 };
        static byte[] Status(int n) { string v = n.ToString(); return Cat(new byte[] { 0x88, 0x00, 11 }, A("grpc-status"), new byte[] { (byte)v.Length }, A(v)); }
        static byte[] Actor(float heart) { return Msg(LD(6, LD(1, LD(1, F(1, 88), F(2, 100)), F(7, heart)))); }

        // one connection, one ending: what the status line then says
        static void Ends(string says, string what, string pass, Action<Conn> script) {
            GrpcStream.PassSource = delegate { if (pass == "throw") throw new Exception("x"); return pass; };
            using (FakeGame g = new FakeGame(script)) {
                LiveState.Status = ""; GrpcStream.Start(); bool ok = Until(delegate { return LiveState.Status.Contains(says); });
                check(ok, "client: " + what + " (" + LiveState.Status + ")"); check(Until(delegate { return !LiveState.Connected; }), "client: " + what + " counts as not connected"); GrpcStream.Stop();
            }
        }
        static void Client() {
            ManualResetEvent sent = new ManualResetEvent(false), go = new ManualResetEvent(false); bool acks = false, window = false; GrpcStream.PassSource = delegate { return new string('p', 300); };
            using (FakeGame g = new FakeGame(delegate (Conn c) {
                if (c.Index > 0) { c.Send(1, 4, 1, Ok); c.Send(0, 0, 1, Actor(77)); go.WaitOne(10000); return; }   // the second connection
                c.Send(4, 0, 0, new byte[] { 0, 3, 0, 0, 0, 100 }); c.Send(4, 1, 0); c.Send(6, 0, 0, A("pingpong")); c.Send(6, 1, 0, A("ignoreme")); c.Send(2, 0, 1, new byte[5]);
                bool set = false, ping = false; c.Next(delegate { if (c.Type == 4 && c.Flags == 1) set = true; if (c.Type == 6 && c.Flags == 1 && Encoding.ASCII.GetString(c.Data) == "pingpong") ping = true; return set && ping; }); acks = set && ping;
                c.Send(1, 4, 1, Ok);
                byte[] m = Actor(61); byte[] a = new byte[3], b = new byte[9], rest = new byte[m.Length - 12]; Array.Copy(m, 0, a, 0, 3); Array.Copy(m, 3, b, 0, 9); Array.Copy(m, 12, rest, 0, rest.Length);
                c.Send(0, 0, 3, Actor(1));                                                          // another stream: not ours
                c.Send(0, 0, 1, a); c.Send(0, 8, 1, new byte[] { 4 }, b, new byte[4]); c.Send(0, 0, 1);   // split inside the length, padded, empty
                byte[] zipped = Msg(new byte[] { 1, 2, 3 }); zipped[0] = 1;
                c.Send(0, 0, 1, rest, zipped, Msg(new byte[] { 0x32, 0x7F }), Msg(LD(3, LD(2, LD(1, A("Galaxy"))))));   // then a compressed one, a broken one and a good one together
                sent.Set(); go.WaitOne(10000);
                byte[] big = Msg(LD(100, new byte[1 << 20])); for (int i = 0; i < 9; i++) c.Send(0, 0, 1, big);
                bool w0 = false, w1 = false; c.Next(delegate { if (c.Type == 8) { int n = c.Data[0] << 24 | c.Data[1] << 16 | c.Data[2] << 8 | c.Data[3]; if (n > 8 << 20) { if (c.Stream == 0) w0 = true; else w1 = true; } } return w0 && w1; }); window = w0 && w1; go.Reset();
            })) {
                check(!GrpcStream.Running, "client: off until started"); GrpcStream.Start(); GrpcStream.Start(); sent.WaitOne(10000);
                check(Until(delegate { string j = LiveState.Json(); return j.Contains("\"connected\":true") && j.Contains("\"heart_rate\":61") && j.Contains("\"name\":\"Galaxy\""); }), "client: messages split over frames, padded and packed together all arrive; bad ones are skipped (" + g.Error + ")");
                check(acks, "client: answers the game's settings and pings"); check(LiveState.Status == "Connected to the game" && GrpcStream.Running, "client: says it is connected");
                check(g.Count == 1, "client: starting twice opens one connection");
                Conn q = g.Seen[0]; check(q.Headers.Contains("/sc.game.telemetry.v1.GameTelemetryService/TelemetryStream") && q.Headers.Contains("127.0.0.1:" + GrpcStream.Port) && q.Headers.Contains("application/grpc") && q.Body.Length == 5, "client: asks for the telemetry stream");
                int at = q.Headers.IndexOf("Bearer "); check(at > 0 && q.Headers.Substring(at) == "Bearer " + new string('p', 300), "client: sends the passphrase, also a long one");
                go.Set(); check(Until(delegate { return window; }), "client: makes room for more data after 8 MB");
                check(Until(delegate { return LiveState.Status == "Waiting for the game (connection closed)"; }) || g.Count > 1, "client: a dropped connection is noticed (" + LiveState.Status + ")");
                check(Until(delegate { return g.Count > 1 && LiveState.Json().Contains("\"heart_rate\":77"); }), "client: connects again on its own"); GrpcStream.Stop(); go.Set();
                check(Until(delegate { return LiveState.Status == "Off"; }) && !LiveState.Connected && !GrpcStream.Running, "client: stopped means off");
            }
            Ends("refused StarMaster's passphrase", "a wrong passphrase", "secret", delegate (Conn c) { c.Send(1, 5, 1, Status(16)); });
            Ends("wants a passphrase", "no passphrase", "throw", delegate (Conn c) { if (c.Headers.Contains("Bearer")) return; c.Send(1, 5, 1, Status(16)); });
            Ends("too many wrong passphrases", "too many tries", "secret", delegate (Conn c) { c.Send(1, 5, 1, Status(8)); });
            Ends("wants a passphrase", "a refusal without a readable reason", null, delegate (Conn c) { c.Send(1, 5, 1, new byte[] { 0x88, 0xFF }); });
            Ends("(gRPC status 12)", "another refusal", null, delegate (Conn c) { c.Send(1, 5, 1, Status(12)); });
            Ends("the game ended the stream)", "the end after data", null, delegate (Conn c) { c.Send(0, 0, 1, Actor(5)); c.Send(1, 5, 1, Status(16)); });
            Ends("the game ended the stream)", "a last data frame", null, delegate (Conn c) { c.Send(0, 1, 1, Actor(5)); });
            Ends("closed the connection", "goodbye", null, delegate (Conn c) { c.Send(7, 0, 0, new byte[8]); });
            Ends("reset the stream", "a reset", null, delegate (Conn c) { c.Send(3, 0, 1, new byte[4]); });
            Ends("can't read", "something that isn't HTTP/2", null, delegate (Conn c) { byte[] b = A("HTTP/1.1 400 Bad Request\r\n\r\n"); c.S.Write(b, 0, b.Length); });
            foreach (byte[] len in new[] { new byte[] { 0xFF, 0xFF, 0xFF, 0xFB }, new byte[] { 0x80, 0, 0, 0 }, new byte[] { 0x7F, 0xFF, 0xFF, 0xFF }, new byte[] { 0, 0x40, 0, 1 } }) { byte[] l = len;
                Ends("can't read", "an impossible message length (" + BitConverter.ToString(l) + ")", null, delegate (Conn c) { c.Send(0, 0, 1, Actor(5), new byte[1], l, new byte[2]); c.Next(delegate { return false; }); }); }
            Ends("can't read", "an impossible frame length", null, delegate (Conn c) { c.S.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 1 }, 0, 9); c.Next(delegate { return false; }); });
            GrpcStream.Port = FreePort(); LiveState.Status = ""; GrpcStream.Start();
            check(Until(delegate { return LiveState.Status.Contains("telemetry service not running"); }), "client: no game says so (" + LiveState.Status + ")"); GrpcStream.Stop();
        }

        // ---- game actions by name ----
        static byte[] Call(Action<Conn> script, int timeout) { using (new FakeGame(script)) return GrpcStream.Unary("X", new byte[0], null, timeout); }
        static void Actions() {
            int status = 1; string list = null, trig = null; byte[] body = null;
            using (FakeGame g = new FakeGame(delegate (Conn c) {
                c.Send(4, 0, 0); c.Send(4, 1, 0); c.Send(1, 4, 1, Ok);
                if (c.Headers.Contains("/ListTriggerableActions")) {
                    list = c.Headers; byte[] m = Msg(Cat(N(7, 300), F(8, 1), Cat(VI(9 << 3 | 1), new byte[8]), LD(1, LD(1, A("v_lights")), LD(2, A("Lights"))), LD(1, N(3, 1)), LD(1, LD(1, A("v_gear"))))), a = new byte[7], b = new byte[m.Length - 7]; Array.Copy(m, a, 7); Array.Copy(m, 7, b, 0, b.Length);
                    c.Send(0, 0, 1, a); c.Send(0, 8, 1, new byte[] { 2 }, b, new byte[2]); c.Send(1, 5, 1, Status(0)); c.Next(delegate { return false; });
                } else { trig = c.Headers; body = c.Body; c.Send(0, 1, 1, Msg(Cat(LD(2, A("why")), F(3, 1), Cat(VI(4 << 3 | 1), new byte[8]), N(5, 9), N(1, status)))); c.Next(delegate { return false; }); }   // like the game: the caller closes
            })) {
                GameActions.names = null; Func<string> pass = delegate { return "pw"; };
                check(GameActions.Trigger("v_lights", pass) == "" && trig != null && trig.Contains("/TriggerGameAction") && trig.Contains("Bearer pw") && list.Contains("Bearer pw"), "act: an action the game lists is triggered by name, with the passphrase (" + g.Error + ")");
                check(body != null && BitConverter.ToString(body) == BitConverter.ToString(Msg(LD(1, A("v_lights")))), "act: the request names the action");
                int n = g.Count; check(GameActions.Trigger("v_unknown", pass) == null && GameActions.Trigger("", pass) == null && GameActions.Trigger(null, null) == null && g.Count == n, "act: an action the game doesn't list is left to the key, without asking again");
                status = 3; check(GameActions.Trigger("v_gear", pass) == "not available in this seat", "act: refused in this seat"); status = 4; check(GameActions.Trigger("v_gear", pass) == "pressed too quickly", "act: too fast");
                status = 7; check(GameActions.Trigger("v_gear", delegate { throw new Exception("x"); }) == "the game is blocking it right now", "act: blocked, and a broken passphrase source doesn't matter"); status = 2; check(GameActions.Trigger("v_gear", null) == null, "act: failed falls back to the key");
            }
            check(GameActions.Trigger("v_gear", null) == null, "act: no game falls back to the key");
            check(GameActions.StatusOf(new byte[] { 0x0B, 1 }) == 0 && GameActions.Fields(new byte[] { 0x0B, 1 }, 1).Count == 0 && GameActions.Fields(new byte[] { 0x0A, 9, 1 }, 1).Count == 0, "act: a broken answer reads as nothing");
            // lengths that point backwards, past the end or overflow: reading stops, whatever came before counts
            foreach (byte[] len in new[] { new byte[] { 0xFA, 0xFF, 0xFF, 0xFF, 0x0F }, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x07 }, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 }, new byte[] { 0x80, 0x80, 0x80, 0x80, 0x10 }, new byte[] { 0x05 } }) {
                byte[] bad = Cat(new byte[] { 0x12 }, len, new byte[] { 0x08, 1 }), wanted = Cat(LD(1, A("a")), new byte[] { 0x0A }, len, new byte[] { 0x08, 1 }); int st = -1; List<byte[]> f = null; string err = null;
                Thread t = new Thread(delegate () { try { f = GameActions.Fields(wanted, 1); st = GameActions.StatusOf(bad); } catch (Exception ex) { err = ex.GetType().Name; } }) { IsBackground = true }; t.Start();
                check(t.Join(5000) && err == null && st == 0 && f.Count == 1, "act: a broken length ends reading (" + BitConverter.ToString(len) + (err == null ? ")" : ") " + err));
            }
            byte[] big = Call(delegate (Conn c) { c.Send(0, 1, 1, Msg(new byte[40000])); c.Next(delegate { return false; }); }, 3000); check(big != null && big.Length == 40000, "call: a frame bigger than the buffer");
            check(Call(delegate (Conn c) { c.Send(7, 0, 0, new byte[8]); }, 3000) == null && Call(delegate (Conn c) { c.Send(3, 0, 1, new byte[4]); }, 3000) == null && Call(delegate (Conn c) { }, 3000) == null, "call: goodbye, a reset and a dropped connection give nothing");
            check(Call(delegate (Conn c) { c.Send(1, 5, 1, Status(16)); }, 3000) == null, "call: a refusal gives nothing");
            byte[] zip = Msg(new byte[2]); zip[0] = 1; byte[] cut = Msg(new byte[2]); cut[4] = 9; byte[] neg = Msg(new byte[2]); neg[1] = 0xFF;
            foreach (byte[] b in new[] { zip, cut, neg }) check(Call(delegate (Conn c) { c.Send(0, 1, 1, b); }, 3000) == null, "call: a compressed or cut-off answer gives nothing (" + BitConverter.ToString(b) + ")");
            check(Call(delegate (Conn c) { c.Next(delegate { return false; }); }, 200) == null, "call: a game that never answers gives nothing");
        }

        // ---- the passphrase only goes to the game ----
        static void PortOwner() {
            Func<int, int, int> of = GrpcStream.OwnerOf; string game = GrpcStream.GameProcess; string seen = null; Func<string> pass = delegate { return "secret"; }; GrpcStream.PassSource = pass;
            Action<Conn> script = delegate (Conn c) { seen = c.Headers; c.Send(0, 1, 1, Msg(LD(1, LD(1, A("v_lights"))))); };
            try {
                GrpcStream.GameProcess = "sm-no-such-program";
                using (FakeGame g = new FakeGame(script)) {
                    LiveState.Status = ""; GrpcStream.Start(); check(Until(delegate { return LiveState.Status.Contains("another program is using the game's telemetry port"); }), "owner: another program on the game's port is named (" + LiveState.Status + ")"); GrpcStream.Stop();
                    check(GrpcStream.Unary("X", new byte[0], "secret", 1000) == null && g.Count == 0 && seen == null, "owner: and is told nothing");
                }
                GrpcStream.GameProcess = game; GrpcStream.OwnerOf = delegate { return 0; };
                using (FakeGame g = new FakeGame(script)) {
                    GrpcStream.Start(); check(Until(delegate { return seen != null; }) && !seen.Contains("Bearer") && !seen.Contains("secret"), "owner: not known, so no passphrase"); GrpcStream.Stop();
                    seen = null; check(GrpcStream.Unary("X", new byte[0], "secret", 3000) != null && seen != null && !seen.Contains("Bearer"), "owner: nor with a button");
                }
                GrpcStream.OwnerOf = delegate { throw new Exception("x"); }; seen = null; using (new FakeGame(script)) check(GrpcStream.Unary("X", new byte[0], "secret", 3000) != null && !seen.Contains("Bearer"), "owner: nor when Windows doesn't answer");
                GrpcStream.OwnerOf = of; seen = null; using (new FakeGame(script)) check(GrpcStream.Unary("X", new byte[0], "secret", 3000) != null && seen.Contains("Bearer secret"), "owner: the game gets it");
                check(of(FreePort(), 1) == 0, "owner: a port nobody uses has none");
            } finally { GrpcStream.Stop(); GrpcStream.OwnerOf = of; GrpcStream.GameProcess = game; GrpcStream.PassSource = null; }
        }

        // ---- which networks the second screen answers on ----
        static IPAddress Ip(string s) { return IPAddress.Parse(s); }
        static ScreenNets.Net Lan(string id, string router, string name = "Home", string ip = "192.168.86.148", string gateway = "192.168.86.1") { return new ScreenNets.Net { Adapter = "lan", Name = name, Id = id, Router = router, Subnet = "192.168.86.0/24", Gateway = gateway, Own = new List<IPAddress> { Ip(ip), Ip("fe80::5") } }; }
        static ScreenNets.Net Tail() { return new ScreenNets.Net { Adapter = "ts", Name = "Tailscale", Tailscale = true, Subnet = "100.75.142.31/32", Own = new List<IPAddress> { Ip("100.75.142.31"), Ip("fd7a:115c:a1e0::9") } }; }
        static void Networks() {
            List<ScreenNets.Net> pc = new List<ScreenNets.Net>(); int told = 0;
            // like the real thing: the adapters come without what Windows has to be asked for
            ScreenNets.Adapters = delegate { List<ScreenNets.Net> l = new List<ScreenNets.Net>(); foreach (ScreenNets.Net n in pc) l.Add(new ScreenNets.Net { Adapter = n.Adapter, Name = n.Name, Subnet = n.Subnet, Gateway = n.Gateway, Tailscale = n.Tailscale, Virtual = n.Virtual, Own = n.Own }); return l; };
            ScreenNets.Identify = delegate (List<ScreenNets.Net> l) { foreach (ScreenNets.Net n in l) foreach (ScreenNets.Net p in pc) if (p.Adapter == n.Adapter) { n.Id = p.Id; n.Router = p.Router; } };
            Action<ScreenNets.Net[]> on = delegate (ScreenNets.Net[] l) { pc = new List<ScreenNets.Net>(l); ScreenNets.Run(); }; Func<string, string, bool> may = delegate (string peer, string local) { return ScreenNets.May(Ip(peer), Ip(local)); };
            Action fresh = delegate { Until(delegate { return !ScreenNets.Looking; }); ScreenNets.Reset(); ScreenNets.Changed = delegate { told++; }; };
            Func<bool> tablet = delegate { return may("192.168.86.20", "192.168.86.148"); };
            try {
                fresh(); check(may("127.0.0.1", "127.0.0.1") && may("::1", "::1") && may("::ffff:127.0.0.1", "::1"), "net: this PC, always"); check(!tablet() && !may("100.97.213.52", "100.75.142.31"), "net: nothing else before the networks are known");
                // an update from a version without the list: the network this PC is on is allowed, once
                fresh(); { ScreenNets.Net vpn = Lan("vpn", null); vpn.Virtual = true; on(new[] { vpn }); check(ScreenNets.Text == null, "net: a VPN isn't taken as the first"); }
                fresh(); on(new[] { Tail() }); check(ScreenNets.Text == null && may("100.97.213.52", "100.75.142.31"), "net: no home network yet: Tailscale works, the first network is still to come");
                on(new[] { Tail(), Lan(null, null) }); check(ScreenNets.Text == null, "net: one that isn't identified yet isn't taken as the first"); on(new[] { Tail(), Lan("a1", null) });
                check(ScreenNets.Text == "net:a1=Home" && told == 1 && tablet() && ScreenNets.Blocked() == null, "net: the first network is allowed by itself (" + ScreenNets.Text + ")");
                on(new[] { Tail(), Lan("a1", "0011") }); check(ScreenNets.Text == "net:a1,router:0011=Home" && told == 2, "net: and its router is learned (" + ScreenNets.Text + ")");
                on(new[] { Lan("a9", "0011") }); check(tablet(), "net: Windows gave it a new id: the router still counts"); on(new[] { Lan("a1", null) }); check(tablet(), "net: the router doesn't answer: the id still counts"); on(new[] { Lan(null, "0011") }); check(tablet(), "net: Windows isn't sure yet: the router counts");
                // elsewhere, with the same addresses as at home
                string kept = ScreenNets.Text; on(new[] { Tail(), Lan("hotel", "9999", "Hotel \"x\"; y=z") }); check(!tablet() && !may("fe80::7", "fe80::5") && !may("10.0.0.1", "192.168.86.148") && ScreenNets.Text == kept, "net: another network with the same addresses isn't allowed");
                check(ScreenNets.Blocked() != null && ScreenNets.Blocked().Id == "hotel" && may("100.97.213.52", "100.75.142.31"), "net: it can be asked about, and Tailscale goes on"); check(may("192.168.86.148", "192.168.86.148"), "net: this PC under its own address");
                ScreenNets.Allow(ScreenNets.Blocked()); check(tablet() && ScreenNets.Blocked() == null && ScreenNets.Text.Split(';').Length == 2 && ScreenNets.Text.StartsWith(kept), "net: allowed by the player (" + ScreenNets.Text + ")");
                string all = ScreenNets.Text; ScreenNets.Text = all; check(ScreenNets.Text == all && tablet(), "net: the list survives the config file"); check(ScreenNets.Others == 1, "net: one other network is allowed"); ScreenNets.ForgetOthers(); check(ScreenNets.Others == 0 && tablet() && ScreenNets.Text.IndexOf("a1") < 0, "net: forgotten, this one stays"); ScreenNets.Text = all; on(new[] { Lan("a1", "0011") }); check(tablet(), "net: and home is still allowed");
                // Tailscale addresses only through Tailscale, and only those
                check(!may("100.97.213.52", "192.168.86.148") && !may("fd7a:115c:a1e0::5", "fe80::5"), "net: a Tailscale address on the home network is refused"); on(new[] { Tail(), Lan("a1", "0011") });
                check(may("fd7a:115c:a1e0::5", "fd7a:115c:a1e0::9") && !may("192.168.86.20", "100.75.142.31") && !may("fd00::5", "fd7a:115c:a1e0::9") && !may("100.128.0.1", "100.75.142.31"), "net: through Tailscale only its own addresses");
                check(!may("8.8.8.8", "192.168.86.148") && !may("2001:4860::8888", "fe80::5") && !may("192.168.86.20", "192.168.99.1"), "net: never from the internet, nor on an address this PC doesn't have");
                // moved: closed again until the new network is known
                on(new[] { Lan("a1", "0011") }); ManualResetEvent hold = new ManualResetEvent(false), asked = new ManualResetEvent(false); Action<List<ScreenNets.Net>> ident = ScreenNets.Identify; ScreenNets.Identify = delegate (List<ScreenNets.Net> l) { asked.Set(); hold.WaitOne(10000); ident(l); }; pc = new List<ScreenNets.Net> { Tail(), Lan("cafe", "7777", "Cafe", "10.1.1.5", "10.1.1.1") };
                Thread t = new Thread(delegate () { ScreenNets.Run(); }) { IsBackground = true }; t.Start(); asked.WaitOne(10000); Stopwatch w = Stopwatch.StartNew(); bool open = may("10.1.1.9", "10.1.1.5"), ts = may("100.97.213.52", "100.75.142.31"); long ms = w.ElapsedMilliseconds; hold.Set(); t.Join(10000); ScreenNets.Identify = ident;
                check(!open && ts && ms < 1000, "net: while Windows is asked, nobody waits: closed, Tailscale open (" + ms + " ms)");
                // moved while Windows was asked: its answers belong to the next network, so they don't count for this one
                fresh(); pc = new List<ScreenNets.Net> { Lan(null, null) }; bool once = true; ScreenNets.Identify = delegate (List<ScreenNets.Net> l) { if (once) { once = false; pc = new List<ScreenNets.Net> { Lan("cafe", "7777", "Cafe", "10.1.1.5", "") }; } ident(l); }; ScreenNets.Run(); ScreenNets.Identify = ident; check(!once && ScreenNets.Text == null, "net: an answer that came after moving is thrown away (" + ScreenNets.Text + ")");
                // Windows knows nothing at all: closed, but the player can allow the address range and gateway
                fresh(); ScreenNets.Text = ""; on(new[] { Lan(null, null) }); check(!tablet() && ScreenNets.Blocked() != null, "net: not identified: closed, with the question"); ScreenNets.Allow(ScreenNets.Blocked()); check(tablet() && ScreenNets.Text == "range:192.168.86.0/24@192.168.86.1=Home", "net: then by its addresses (" + ScreenNets.Text + ")");
                on(new[] { Lan("a1", "0011") }); check(!tablet(), "net: which says nothing about a network that is identified");
                // an adapter without a router (a virtual one) is only asked about when a device tried it
                ScreenNets.Net v = Lan("virt", null, "vEthernet", "172.20.0.1", ""); fresh(); ScreenNets.Text = ""; on(new[] { v }); check(ScreenNets.Blocked() == null, "net: a network without a router isn't asked about"); check(!may("172.20.0.9", "172.20.0.1") && ScreenNets.Blocked() != null, "net: until a device is refused on it");
                fresh(); on(new[] { v }); check(ScreenNets.Text == null, "net: nor is it ever the first");
                // switching the second screen on allows the network this PC is on now
                fresh(); ScreenNets.Text = "net:old=Old"; pc = new List<ScreenNets.Net> { Lan("a1", "0011") }; ScreenNets.AllowCurrent(); check(Until(delegate { return tablet(); }) && ScreenNets.Text == "net:old=Old;net:a1,router:0011=Home", "net: switched on: the network of this moment is allowed (" + ScreenNets.Text + ")");
                Until(delegate { return !ScreenNets.Looking; }); on(new[] { Lan("next", "4444") }); check(!tablet(), "net: but not the next one");
                fresh(); ScreenNets.AllowCurrent(); check(ScreenNets.Text != null, "net: switched on without a network leaves no free pass behind"); Until(delegate { return !ScreenNets.Looking; });
                foreach (string bad in new[] { "", ";;", "=x", ",", ",=;=" }) { ScreenNets.Text = bad; check(ScreenNets.Text == "", "net: a damaged list allows nothing (" + bad + ")"); }
                check(ScreenNets.Range(Ip("172.20.5.9"), Ip("255.255.240.0")) == "172.20.0.0/20", "net: the address range");
            } finally { ScreenNets.Reset(); ScreenNets.Adapters = delegate { return new List<ScreenNets.Net>(); }; ScreenNets.Identify = delegate { }; }
        }

        // ---- one device can't use up the server ----
        static void Limits() {
            { SecondScreen.Share v6 = new SecondScreen.Share(9, 2); check(v6.Take(Ip("fd00:1:2:3::1")) && v6.Take(Ip("fd00:1:2:3::2")) && !v6.Take(Ip("fd00:1:2:3::3")) && v6.Take(Ip("fd00:1:2:4::1")), "limits: one device's IPv6 addresses count together"); v6.Give(Ip("fd00:1:2:3::9")); check(v6.Total == 2 && v6.Take(Ip("fd00:1:2:3::4")), "limits: and are given back together"); }
            SecondScreen.Share s = new SecondScreen.Share(5, 2); IPAddress a = Ip("10.0.0.1"), b = Ip("10.0.0.2"), c = Ip("10.0.0.3"), d = Ip("10.0.0.4");
            check(s.Take(a) && s.Take(a) && !s.Take(a) && s.Take(b) && s.Total == 3, "share: so many from one address, others still get theirs"); check(s.Take(b) && s.Take(c) && !s.Take(c) && !s.Take(d) && s.Total == 5, "share: and so many altogether");
            s.Give(a); check(s.Take(d) && !s.Take(a) && s.Total == 5, "share: what is given back can be taken again");
            using (HttpListener h = new HttpListener()) { SecondScreen.Limits(h.TimeoutManager); check(h.TimeoutManager.EntityBody.TotalSeconds == 30 && h.TimeoutManager.HeaderWait.TotalSeconds == 10 && h.TimeoutManager.DrainEntityBody.TotalSeconds == 10 && h.TimeoutManager.IdleConnection.TotalSeconds == 30, "limits: connections that stop halfway are closed"); }
            check(SecondScreen.Why(new HttpListenerException(5)) == "needs StarMaster's one-time setup (Overlay tab > CPU temp tile)" && SecondScreen.Why(new HttpListenerException(183, "taken")) == "taken", "limits: why the server can't start");
        }

        // ---- the web server ----
        class Reply { public int Code; public string Head = "", Body = ""; }
        static string Good { get { return "localhost:" + SecondScreen.Port; } }
        // Every connection comes from a loopback address of its own (127.1.x.y). From one address, a busy PC that is short of ports gives a new
        // connection the port of one that has just closed; after a big upload Windows then ignores it as old traffic, and it times out.
        static int callers;
        static TcpClient Caller() { int n = Interlocked.Increment(ref callers); return new TcpClient(new IPEndPoint(new IPAddress(new byte[] { 127, 1, (byte)(n / 250), (byte)(n % 250 + 1) }), 0)); }
        static Reply Http(string request, byte[] body) {
            SecondScreen.tsAt = Environment.TickCount | 1;   // the cached Tailscale name stays fresh: tailscale.exe is never run
            using (TcpClient tc = Caller()) {
                try { tc.Connect(IPAddress.Loopback, SecondScreen.Port); }
                catch (SocketException ex) { if (SecondScreen.Running) Console.WriteLine("note: port " + SecondScreen.Port + ": " + ex.SocketErrorCode); return new Reply(); }   // code 0: the check that asked fails
                tc.ReceiveTimeout = 10000; NetworkStream s = tc.GetStream(); MemoryStream all = new MemoryStream();
                try { byte[] b = A(request); s.Write(b, 0, b.Length); if (body != null) s.Write(body, 0, body.Length); } catch (IOException) { }   // it may answer before it has read everything
                try { byte[] buf = new byte[65536]; int n; Stopwatch w = Stopwatch.StartNew(); while (w.ElapsedMilliseconds < 10000 && (n = s.Read(buf, 0, buf.Length)) > 0) all.Write(buf, 0, n); } catch (IOException) { }
                string t = Encoding.UTF8.GetString(all.ToArray()); Reply r = new Reply(); int e = t.IndexOf("\r\n\r\n"); if (e < 0) return r;
                r.Head = t.Substring(0, e); r.Body = t.Substring(e + 4); r.Code = int.Parse(t.Split(' ')[1]); return r;
            }
        }
        static Reply Get(string path) { return Http("GET " + path + " HTTP/1.1\r\nHost: " + Good + "\r\nConnection: close\r\n\r\n", null); }
        static Reply Post(string path, string header, byte[] body, bool noHost = false) {
            // Windows itself refuses a foreign Host on a localhost address, so only a request without one (HTTP/1.0) reaches StarMaster's own
            // Host check here; which names that check takes is tested with AllowedHost in Tests.cs
            return Http((noHost ? "POST http://" + Good + path + " HTTP/1.0" : "POST " + path + " HTTP/1.1\r\nHost: " + Good) + "\r\nConnection: close\r\nContent-Type: image/png\r\n" + (header == null ? "" : "X-StarMaster: " + header + "\r\n") + "Content-Length: " + body.Length + "\r\n\r\n", body);
        }
        static Reply PostChunked(string path, string header, int size) {   // no Content-Length: only the running total can stop it
            return Http("POST " + path + " HTTP/1.1\r\nHost: " + Good + "\r\nConnection: close\r\nX-StarMaster: " + header + "\r\nTransfer-Encoding: chunked\r\n\r\n", Cat(A(size.ToString("x") + "\r\n"), A(new string(' ', size)), A("\r\n0\r\n\r\n")));
        }

        // a port another web server is using
        static HttpListener Taken() { while (true) { SecondScreen.Port = FreePort(); HttpListener h = new HttpListener(); h.Prefixes.Add("http://localhost:" + SecondScreen.Port + "/"); try { h.Start(); return h; } catch (HttpListenerException) { } } }

        // one group of checks: an unexpected error is one failed check, never the end of the whole run
        static void Group(string name, Action run) { try { run(); } catch (Exception ex) { check(false, name + ": stopped by " + ex.GetType().Name + " (" + ex.Message + ") " + ex.StackTrace); } }

        // which names a page may be opened under; looking up the Tailscale name can take seconds, so only a name nothing else explains may cause it
        static void Hosts() {
            int asked = 0; Func<string> ask = SecondScreen.TsAsk; Func<List<string>> own = SecondScreen.OwnNames;
            try {
                SecondScreen.tsName = null; SecondScreen.tsAt = 0; SecondScreen.TsAsk = delegate { Interlocked.Increment(ref asked); return "pc.example-tail.ts.net"; }; SecondScreen.OwnNames = delegate { return new List<string> { "pc.fritz.box" }; };
                foreach (string h in new[] { "localhost:8420", "192.168.1.5:8420", "100.101.1.2", "[fd7a:115c::1]:8420", "[::1]", "PC:8420", "pc.local", "pc.lan:8420", "pc.home", "pc.home.arpa", "pc.internal", "pc.localdomain.", "PC.fritz.box:8420" }) check(SecondScreen.HostOk(h), "host: " + h + " is ours");
                check(!SecondScreen.HostOk(null) && !SecondScreen.HostOk("") && asked == 0, "host: none of that needs the Tailscale name");
                check(SecondScreen.HostOk("pc.example-tail.ts.net:8420") && SecondScreen.HostOk("pc.example-tail.ts.net") && asked == 1, "host: the Tailscale name is looked up once and kept");
                foreach (string h in new[] { "example.com", "pc.local.example.com", "local.example.com", "notlocal", "other.fritz.box", "xpc.fritz.box", "other.example-tail.ts.net", "example.com:8420", "evil.xlan" }) check(SecondScreen.HostOk(h) == (h.IndexOf('.') < 0), "host: " + h);
                // a minute later: the old name keeps working while the new one is looked up beside it
                ManualResetEvent go = new ManualResetEvent(false); SecondScreen.TsAsk = delegate { Interlocked.Increment(ref asked); go.WaitOne(10000); return "new.example-tail.ts.net"; }; asked = 0; SecondScreen.tsAt = (Environment.TickCount - 61000) | 1;
                Stopwatch w = Stopwatch.StartNew(); bool still = SecondScreen.HostOk("pc.example-tail.ts.net") && SecondScreen.HostOk("pc.example-tail.ts.net"); check(still && w.ElapsedMilliseconds < 5000, "host: the Tailscale name keeps working while it is looked up again"); go.Set();
                check(Until(delegate { return SecondScreen.HostOk("new.example-tail.ts.net"); }) && asked == 1, "host: then the new one counts");
                SecondScreen.TsAsk = delegate { Interlocked.Increment(ref asked); return null; }; SecondScreen.tsAt = (Environment.TickCount - 61000) | 1; SecondScreen.TailscaleName(); check(Until(delegate { return asked == 2; }) && SecondScreen.HostOk("new.example-tail.ts.net"), "host: a failed lookup keeps the last name");
            } finally { SecondScreen.TsAsk = ask; SecondScreen.OwnNames = own; }
        }

        static void Web(string dir) {
            string home = Path.Combine(dir, "home"), sc = Path.Combine(dir, "sc"), live = Path.Combine(sc, "LIVE", @"user\client\0\controls\mappings"); Directory.CreateDirectory(home); Directory.CreateDirectory(live);
            BindsServer.HomeRoot = delegate { return home; }; BindsServer.ScRoot = delegate { return sc; }; BindsServer.ICloudRoot = delegate { return Path.Combine(dir, "no-icloud"); }; BindBackups.Root = delegate { return Path.Combine(dir, "backups"); };
            string profile = Path.Combine(home, BindsServer.ProfileName), layouts = Path.Combine(dir, "screens.json"), xml = "<ActionMaps>\r\n<rebind input=\"js1_x\"/>\r\n</ActionMaps>";
            List<string> pressed = new List<string>(); int updates = 0; string exe = Path.Combine(dir, @"LIVE\Bin64\StarCitizen.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(exe)); ProcPath.GameHook = delegate { return exe; };
            SecondScreen.Host = "localhost"; SecondScreen.Page = "<html>v__SM_VERSION__</html>"; SecondScreen.Version = "9999"; SecondScreen.EditorPage = "<html>editor</html>"; SecondScreen.InitLayouts(layouts); SecondScreen.tsName = "pc.example-tail.ts.net";

            // the port is taken: says why, isn't running
            using (HttpListener other = Taken()) { SecondScreen.Start(); check(!SecondScreen.Running && !string.IsNullOrEmpty(SecondScreen.Error), "web: a port in use is reported (" + SecondScreen.Error + ")"); }
            for (int i = 0; i < 20 && !SecondScreen.Running; i++) { SecondScreen.Port = FreePort(); SecondScreen.Start(); }
            check(SecondScreen.Running && SecondScreen.Error == null, "web: starts (" + SecondScreen.Error + ")"); if (!SecondScreen.Running) return;
            SecondScreen.Start(); check(SecondScreen.Running && SecondScreen.Error == null, "web: starting twice changes nothing");

            Reply r = Get("/"); check(r.Code == 200 && r.Body == "<html>v9999</html>" && r.Head.Contains("text/html") && r.Head.Contains("no-store") && r.Head.Contains("nosniff") && Get("/index.html").Body == r.Body, "web: the page, with this version in it");
            check(SecondScreen.Watching && Get("/favicon.ico").Code == 204, "web: a request counts as someone watching"); r = Get("/editor"); check(r.Code == 302 && r.Head.Contains("Location: /editor/") && Get("/editor/").Body == "<html>editor</html>", "web: the binding editor");
            check(Get("/nope").Code == 404 && Get("/api/nope").Code == 404 && Get("/api/theme").Code == 404 && Get("/api/keys").Body == "{}" && Get("/api/names?c=x").Body == "{}", "web: unknown pages, and answers before the app has filled them in");
            SecondScreen.Keys = delegate { return "{\"k\":1}"; }; SecondScreen.Theme = delegate { return "{\"t\":1}"; }; SecondScreen.Names = delegate (string c) { return "[" + c + "]"; };
            check(Get("/api/keys").Body == "{\"k\":1}" && Get("/api/theme").Body == "{\"t\":1}" && Get("/api/names?c=a,b%20c").Body == "[a,b c]" && Get("/api/names").Body == "[]", "web: keys, theme and names");
            r = Get("/api/state"); check(r.Code == 200 && JsonCheck.IsObject(r.Body) && r.Body.Contains("\"version\":\"9999\"") && Get("/api/enums").Body == "{}", "web: the live state");
            check(Get("/api/update").Code == 200, "web: an update check with nobody listening"); SecondScreen.UpdateRequested = delegate { updates++; }; check(Get("/api/update").Body == "{\"checking\":true}" && updates == 1, "web: an update check from this PC");
            Func<string, int> upd = delegate (string h) { return Http("GET /api/update HTTP/1.1\r\nHost: " + Good + "\r\nConnection: close\r\n" + h + "\r\n", null).Code; };
            foreach (string h in new[] { "Sec-Fetch-Site: cross-site\r\n", "Sec-Fetch-Site: same-site\r\n", "Origin: https://example.com\r\n", "Origin: null\r\n", "Origin: http://localhost:1\r\n", "Sec-Fetch-Site: none\r\nOrigin: http://example.com\r\n" }) check(upd(h) == 403 && updates == 1, "web: an update check from a website is refused (" + h.Trim().Replace("\r\n", ", ") + ")");
            check(upd("User-Agent: curl/8.9.1\r\nAccept: */*\r\n") == 200 && upd("Sec-Fetch-Site: none\r\n") == 200 && upd("Sec-Fetch-Site: same-origin\r\nOrigin: http://" + Good + "\r\n") == 200 && updates == 4, "web: from a command line, the address bar or our own page it works"); updates = 1;
            foreach (string p in new[] { "/", "/api/state", "/api/update", "/editor/", "/binds/" }) check(Post(p, "binds", A("x")).Code == 405, "web: " + p + " takes GET only"); check(updates == 1, "web: a refused request does nothing");
            foreach (string p in new[] { "/", "/editor", "/editor/", "/binds/", "/api/state", "/nope" }) { r = Get(p); check(r.Head.Contains("X-Frame-Options: SAMEORIGIN") && r.Head.Contains("Content-Security-Policy: frame-ancestors 'self'"), "web: " + p + " can't be put inside another site's page"); }
            SecondScreen.Theme = delegate { throw new Exception("x"); }; check(Get("/api/theme").Code != 200 && Get("/api/keys").Code == 200, "web: a failing answer doesn't take the server down");

            // reads and pages too: a request that doesn't come to one of our own names gets nothing
            foreach (string p in new[] { "/", "/index.html", "/favicon.ico", "/editor", "/editor/", "/binds", "/binds/", "/binds/photos/x.png", "/nope", "/api/state", "/api/stream", "/api/keys", "/api/names?c=x", "/api/theme", "/api/enums", "/api/layouts", "/api/update", "/api/binds/profile", "/api/binds/status", "/api/binds/check", "/api/binds/photos", "/api/editor/open", "/api/editor/devices" })
                { r = Http("GET http://" + Good + p + " HTTP/1.0\r\n\r\n", null); check(r.Code == 403 && r.Body.Length < 300 && !r.Body.Contains("v9999"), "guard: " + p + " needs a Host it knows (" + r.Code + ")"); }
            check(updates == 1, "guard: and does nothing");

            // everything that presses a key or writes: our own header and a known Host, or nothing happens
            File.WriteAllText(profile, xml); SecondScreen.Press = delegate (string id) { lock (pressed) pressed.Add(id); return id == "gear" ? null : "no \"" + id + "\""; };
            byte[] edit = A(xml.Replace("js1_x", "js2_y")); string[][] writes = { new[] { "/api/press?id=gear", "press" }, new[] { "/api/layouts", "layouts" }, new[] { "/api/binds/save", "binds" }, new[] { "/api/binds/deploy", "binds" }, new[] { "/api/binds/photo?name=dev", "binds" }, new[] { "/api/binds/photo-delete?name=dev", "binds" },
                new[] { "/api/editor/view", "binds" }, new[] { "/api/editor/save", "binds" }, new[] { "/api/editor/game", "binds" }, new[] { "/api/editor/devices", "binds" } };
            foreach (string[] w in writes) {
                check(Post(w[0], null, edit).Code == 403 && Post(w[0], "wrong", edit).Code == 403, "guard: " + w[0] + " needs StarMaster's header");
                check(Post(w[0], w[1], edit, true).Code == 403, "guard: " + w[0] + " needs a Host it knows");
                if (w[0] != "/api/layouts" && !w[0].StartsWith("/api/editor")) check(Get(w[0]).Code == 405, "guard: " + w[0] + " refuses GET");
            }
            check(pressed.Count == 0 && !File.Exists(layouts) && File.ReadAllText(profile) == xml && Directory.GetFiles(live).Length == 0 && Directory.GetFileSystemEntries(home).Length == 1, "guard: none of the refused requests did anything");

            check(Post("/api/press?id=gear", "press", new byte[0]).Body == "{\"ok\":true}" && pressed.Count == 1 && pressed[0] == "gear", "press: a button reaches the app");
            r = Post("/api/press?id=no%3Cid", "press", new byte[0]); check(r.Code == 200 && r.Body == "{\"ok\":false,\"msg\":\"no \\\"no\\u003cid\\\"\"}", "press: the reason comes back (" + r.Body + ")");
            SecondScreen.Press = null; check(Post("/api/press", "press", new byte[0]).Body.Contains("can't press keys right now"), "press: not ready yet");

            check(Get("/api/layouts").Body == "{}" && Post("/api/layouts", "layouts", A("{\"left\":1}")).Code == 200 && Get("/api/layouts").Body == "{\"left\":1}", "layouts: saved and read back");
            check(Post("/api/layouts", "layouts", A("[1")).Code == 400 && Post("/api/layouts", "layouts", new byte[SecondScreen.MaxLayouts + 1]).Code == 413 && PostChunked("/api/layouts", "layouts", SecondScreen.MaxLayouts + 10).Code == 413 && Get("/api/layouts").Body == "{\"left\":1}", "layouts: broken or too big is refused and the saved one stays");

            // the old binding editor
            r = Get("/api/binds/profile"); check(r.Code == 200 && r.Body.Contains("\"eol\":\"crlf\"") && r.Body.Contains("\"rebinds\":1") && r.Body.Contains("js1_x"), "binds: the profile as JSON"); check(Get("/api/binds/status").Body.Contains("\"name\":\"LIVE\"") && Get("/api/binds/check").Body.Contains("\"ok\":true"), "binds: status and check");
            check(Post("/api/binds/save", "binds", edit).Code == 200 && File.ReadAllText(profile).Contains("js2_y") && Directory.GetFiles(Path.Combine(dir, "backups"), "*", SearchOption.AllDirectories).Length == 1, "binds: a save writes the profile and keeps the old one");
            check(Post("/api/binds/save", "binds", new byte[BindsServer.MaxSaveBytes + 1]).Code == 413 && PostChunked("/api/binds/save", "binds", BindsServer.MaxSaveBytes + 1).Code == 413 && PostChunked("/api/binds/save", "binds", BindsServer.MaxSaveBytes + 10).Code == 413 && File.ReadAllText(profile).Contains("js2_y"), "binds: a profile that is too big is refused, not cut off");
            r = Post("/api/binds/deploy", "binds", new byte[0]); check(r.Code == 200 && r.Body.StartsWith("{\"ok\":true") && File.ReadAllText(Path.Combine(live, BindsServer.ProfileName)).Contains("js2_y"), "binds: deploy puts it in the game's folder");
            File.Delete(profile); check(Get("/api/binds/profile").Body.Contains("\"ok\":false") && Post("/api/binds/deploy", "binds", new byte[0]).Code == 500, "binds: no profile is an error, not a success"); File.WriteAllText(profile, xml);

            byte[] pic = { 0x89, 0x50, 1, 2 }; check(Post("/api/binds/photo?name=231d-0200", "binds", pic).Body == "{\"ok\":true,\"file\":\"231d-0200.png\",\"url\":\"/binds/photos/231d-0200.png\"}" && Get("/api/binds/photos").Body.Contains("231d-0200"), "photos: stored and listed");
            r = Get("/binds/photos/231d-0200.png"); check(r.Code == 200 && r.Head.Contains("image/png") && r.Head.Contains("Content-Length: 4"), "photos: served");
            check(Post("/api/binds/photo", "binds", pic).Code == 400 && Post("/api/binds/photo-delete", "binds", pic).Code == 400 && PostChunked("/api/binds/photo?name=big", "binds", BindsServer.MaxPhotoBytes + 1).Code == 413, "photos: no name or too big is refused");
            Post("/api/binds/photo?name=..%2F..%2Fescape", "binds", pic); check(Directory.GetFiles(dir, "*escape*").Length == 0 && Directory.GetFiles(home, "*escape*").Length == 0, "photos: a name can't leave the photos folder");
            check(Post("/api/binds/photo-delete?name=231d-0200", "binds", new byte[0]).Code == 200 && Get("/binds/photos/231d-0200.png").Code == 404, "photos: deleted");

            if (!Directory.Exists(BindsServer.BundledWebDir())) { r = Get("/binds/"); check(r.Code == 200 && r.Body.Contains("not installed") && Get("/binds/x.js").Code == 404, "binds page: missing is explained"); }
            string web = Path.Combine(home, "web"); Directory.CreateDirectory(Path.Combine(web, "js")); File.WriteAllText(Path.Combine(web, "index.html"), "OLD"); File.WriteAllText(Path.Combine(web, @"js\a.js"), "JS"); File.WriteAllText(Path.Combine(home, "secret.txt"), "TOPSECRET");
            r = Get("/binds"); check(r.Code == 302 && r.Head.Contains("Location: /binds/") && Get("/binds/").Body == "OLD" && Get("/binds/js/a.js").Body == "JS" && Get("/binds/js/a.js").Head.Contains("javascript"), "binds page: served from the folder");
            foreach (string p in new[] { "/binds/../secret.txt", "/binds/%2e%2e/secret.txt", "/binds/..%5csecret.txt", "/binds/js/..%2f..%2fsecret.txt", "/binds/js/..\\..\\secret.txt", "/binds/photos/..%5csecret.txt", "/binds/photos/%2e%2e%2fsecret.txt", "/binds/%252e%252e/secret.txt", "/binds/" + home.Replace('\\', '/') + "/secret.txt" }) {
                r = Get(p); check(r.Code != 200 && !r.Body.Contains("TOPSECRET"), "binds page: " + (p.Contains(":") ? "a full path" : p) + " can't leave the folder (" + r.Code + ")");
            }

            File.WriteAllText(Path.Combine(web, "a b.js"), "SPACED"); File.WriteAllText(Path.Combine(web, "100%25.txt"), "PERCENT"); File.WriteAllText(Path.Combine(web, "\u00e9.txt"), "ACCENT");
            check(Get("/binds/a%20b.js").Body == "SPACED" && Get("/binds/100%2525.txt").Body == "PERCENT" && Get("/binds/%C3%A9.txt").Body == "ACCENT" && Get("/binds/js%2Fa.js").Body == "JS", "binds page: names with spaces, signs and accents are found, decoded once");
            check(Get("/binds/a%20b.js?v=1").Body == "SPACED" && Http("GET http://" + Good + "/binds/a%20b.js HTTP/1.1\r\nHost: " + Good + "\r\nConnection: close\r\n\r\n", null).Body == "SPACED" && Get("/binds/js%252Fa.js").Code == 404 && Get("/binds/js/%252e%252e/index.html").Code == 404 && Get("/x/../binds/a%20b.js").Code == 404, "binds page: a version mark or full address is fine, a name encoded twice isn't found");
            foreach (string p in new[] { "/binds/a:b:c", "/binds/index.html::$DATA", "/binds/x%3Cy%3E.js", "/binds/%22.js", "/binds/a%7Cb", "/binds/photos/a:b", "/binds/" + new string('x', 250) }) check(Get(p).Code == 404, "binds page: " + (p.Length > 60 ? "a very long name" : p) + " is not found");

            // StarMaster's own editor
            check(Get("/api/editor/devices").Body == "{}" && Post("/api/editor/devices", "binds", A("{\"231d:0200\":{\"x\":1}}")).Code == 200 && Get("/api/editor/devices").Body.Contains("231d:0200"), "editor: stick layouts are kept");
            r = Post("/api/editor/devices", "binds", A("nope")); check(r.Code == 400 && r.Body.Contains("can't read"), "editor: a broken request is told why"); check(Post("/api/editor/view", "binds", new byte[BindsEdit.MaxBody + 1]).Code == 413 && PostChunked("/api/editor/save", "binds", BindsEdit.MaxBody + 1).Code == 413, "editor: too big is refused");
            check(Get("/api/editor/open?channel=NOPE").Code == 400 && Get("/api/editor/save").Code == 404 && Post("/api/editor/nope", "binds", A("{}")).Code == 404 && Post("/api/editor/open", "binds", A("{}")).Code == 404, "editor: unknown requests");
            foreach (string w in new[] { "view", "save", "game" }) check(Post("/api/editor/" + w, "binds", A("not json")).Code >= 400, "editor: " + w + " refuses what it can't read"); check(File.ReadAllText(profile) == xml, "editor: and leaves the profile alone");

            // live updates, and the game's log being read while someone watches
            LiveState.Connected = true; File.WriteAllText(Path.Combine(dir, @"LIVE\Game.log"), new string('=', 200) + "\nmissionId [m7], contractDefinitionId[k7], x\nAdded notification \"New Objective: Find the wreck: \" [1] MissionId: [m7], ObjectiveId: [o1]\n");
            using (TcpClient tc = Caller()) {
                tc.Connect(IPAddress.Loopback, SecondScreen.Port); tc.ReceiveTimeout = 10000; NetworkStream s = tc.GetStream(); byte[] q = A("GET /api/stream HTTP/1.1\r\nHost: " + Good + "\r\n\r\n"); s.Write(q, 0, q.Length);
                StringBuilder got = new StringBuilder(); byte[] buf = new byte[65536]; Func<int> events = delegate { return got.ToString().Split(new[] { "data: {" }, StringSplitOptions.None).Length - 1; };
                while (events() < 3) { int n = s.Read(buf, 0, buf.Length); if (n <= 0) break; got.Append(Encoding.UTF8.GetString(buf, 0, n)); }
                check(events() >= 3 && got.ToString().Contains("text/event-stream") && SecondScreen.Clients == 1, "stream: updates keep coming"); check(Until(delegate { return ContractLog.MainGoal("k7", "", "") == "Find the wreck"; }), "stream: the game's log is read while a screen is open");
            }
            check(Until(delegate { return SecondScreen.Clients == 0; }), "stream: a closed page is dropped");
            // more pages than anyone has: the extra ones are told so, and everything else stays quick
            List<TcpClient> pages = new List<TcpClient>();
            try {
                Func<string> open = delegate { TcpClient tc = Caller(); pages.Add(tc); tc.Connect(IPAddress.Loopback, SecondScreen.Port); tc.ReceiveTimeout = 10000; byte[] q = A("GET /api/stream HTTP/1.1\r\nHost: " + Good + "\r\n\r\n"); tc.GetStream().Write(q, 0, q.Length); byte[] b = new byte[12]; int n = 0, k; while (n < 12 && (k = tc.GetStream().Read(b, n, 12 - n)) > 0) n += k; return Encoding.ASCII.GetString(b); };
                Stopwatch w = Stopwatch.StartNew(); int good = 0; for (int i = 0; i < 32; i++) if (open() == "HTTP/1.1 200") good++; long all = w.ElapsedMilliseconds;
                w.Restart(); int quick = Get("/api/keys").Code; check(good == 32 && quick == 200 && all < 5000 && w.ElapsedMilliseconds < 2000, "stream: 32 open pages don't slow the server down (" + good + " open in " + all + " ms, then a request in " + w.ElapsedMilliseconds + " ms)");
                check(open() == "HTTP/1.1 503" && SecondScreen.Clients == 32, "stream: one more is refused"); r = Get("/api/stream"); check(r.Code == 503 && r.Body.Contains("Too many"), "stream: and told why");
                pages[0].Close(); check(Until(delegate { return SecondScreen.Clients < 32; }) && open() == "HTTP/1.1 200", "stream: a closed page makes room");
            } finally { foreach (TcpClient tc in pages) tc.Close(); }
            check(Until(delegate { return SecondScreen.Clients == 0; }), "stream: all closed");
            // all from one address: it gets its share, everyone else still theirs
            pages.Clear(); Func<byte, string, TcpClient> from = delegate (byte n, string q) { TcpClient tc = new TcpClient(new IPEndPoint(new IPAddress(new byte[] { 127, 2, 0, n }), 0)); pages.Add(tc); tc.Connect(IPAddress.Loopback, SecondScreen.Port); tc.ReceiveTimeout = 10000; byte[] b = A(q); tc.GetStream().Write(b, 0, b.Length); return tc; };
            Func<TcpClient, string> code3 = delegate (TcpClient tc) { byte[] b = new byte[12]; int n = 0, k; while (n < 12 && (k = tc.GetStream().Read(b, n, 12 - n)) > 0) n += k; return Encoding.ASCII.GetString(b, 0, n).Substring(Math.Min(n, 9)); };
            try {
                string live1 = "GET /api/stream HTTP/1.1\r\nHost: " + Good + "\r\n\r\n", codes = ""; for (int i = 0; i < 9; i++) codes += code3(from(1, live1)) + " "; check(codes == "200 200 200 200 200 200 200 200 503 " && code3(from(2, live1)) == "200", "stream: eight pages from one device, and another still gets in (" + codes + ")");
                foreach (TcpClient tc in pages) tc.Close(); pages.Clear(); check(Until(delegate { return SecondScreen.Clients == 0; }), "stream: that device's pages are closed");
                // big uploads that never arrive: no memory for them, no more than a browser needs, and the rest goes on
                string stuck = "POST /api/binds/save HTTP/1.1\r\nHost: " + Good + "\r\nX-StarMaster: binds\r\nContent-Length: " + BindsServer.MaxSaveBytes + "\r\n\r\n<"; long mem = GC.GetTotalMemory(true); for (int i = 0; i < 6; i++) from(3, stuck); check(Until(delegate { return SecondScreen.bodies.Total == 6; }), "upload: six under way"); Thread.Sleep(200);
                mem = GC.GetTotalMemory(true) - mem; check(mem < 8 << 20, "upload: what hasn't arrived takes no memory (" + mem / 1024 + " KB)");
                check(code3(from(3, stuck)) == "503" && Post("/api/layouts", "layouts", A("{}")).Code == 200 && Get("/api/keys").Code == 200, "upload: a seventh from there is refused, others can still save");
                foreach (TcpClient tc in pages) tc.Close(); check(Until(delegate { return SecondScreen.bodies.Total == 0; }), "upload: given up when the sender is gone"); check(File.ReadAllText(profile) == xml, "upload: half a profile is never saved");
            } finally { foreach (TcpClient tc in pages) tc.Close(); }
            // a network that isn't allowed gets a reason and nothing else
            Func<IPAddress, IPAddress, bool> open1 = SecondScreen.May; string before = File.ReadAllText(layouts); SecondScreen.Press = delegate (string id) { lock (pressed) pressed.Add(id); return null; }; pressed.Clear(); updates = 0;
            try {
                SecondScreen.May = delegate { return false; }; r = Get("/"); check(r.Code == 403 && r.Head.Contains("Refresh: 10") && r.Body.Contains("Allow this network") && !r.Body.Contains("v9999"), "net: a page on another network says what to do, and tries again by itself");
                foreach (string p in new[] { "/editor/", "/binds/", "/api/state", "/api/stream", "/api/layouts", "/api/keys", "/api/update", "/api/binds/profile" }) { r = Get(p); check(r.Code == 403 && r.Body.Contains("isn't allowed yet"), "net: " + p + " is closed there"); }
                foreach (string[] q in writes) check(Post(q[0], q[1], edit).Code == 403, "net: " + q[0] + " is closed there"); check(pressed.Count == 0 && updates == 0 && File.ReadAllText(profile) == xml && File.ReadAllText(layouts) == before, "net: and nothing was done");
            } finally { SecondScreen.May = open1; }
            using (TcpClient tc = Caller()) {
                tc.Connect(IPAddress.Loopback, SecondScreen.Port); NetworkStream s = tc.GetStream(); byte[] q = A("GET /api/stream HTTP/1.1\r\nHost: " + Good + "\r\n\r\n"); s.Write(q, 0, q.Length); Until(delegate { return SecondScreen.Clients == 1; });
                List<string> adr = SecondScreen.Addresses(); check(adr.Count > 0 && adr[0] == "http://pc.example-tail.ts.net:" + SecondScreen.Port && adr.TrueForAll(delegate (string x) { return x.Contains(":" + SecondScreen.Port); }), "web: the addresses to open");
                SecondScreen.Stop(); check(!SecondScreen.Running && Until(delegate { return SecondScreen.Clients == 0; }), "web: stopping ends the open pages");
            }
            check(Get("/").Code != 200, "web: stopped means no more answers");
            SecondScreen.Start(); check(SecondScreen.Running && Get("/").Code == 200, "web: starts again"); SecondScreen.Stop(); SecondScreen.Stop();
            string code = SecondScreen.NewCode(); int v; check(code.Length == 6 && int.TryParse(code, out v) && v >= 100000, "web: a pairing code is six digits");
        }
    }
}
