using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace StarMaster {
    // v106: live game telemetry -> a web page for a second screen / iPad.
    //
    // The game (with telemetry switched on, see Telemetry in GameSettings.cs) runs ONE gRPC service on 127.0.0.1:2942,
    // plaintext HTTP/2 (h2c), no reflection:
    //   service sc.game.telemetry.v1.GameTelemetryService { rpc TelemetryStream(TelemetryStreamRequest) returns (stream TelemetryStreamResponse); }
    // The message layouts below were decoded from the protobuf descriptors embedded in LIVE\Bin64\StarCitizen.exe
    // (files sc/game/telemetry/v1/types.proto + api.proto) and checked against the live stream (2026-12-08/09).
    // .NET Framework has no HTTP/2 client, so GrpcStream speaks just enough HTTP/2 by hand for this one call.
    // Nothing here touches the game process: it is the game's own local service.
    public static class TelemetrySchema {
        // field spec per message: "num:name:kind[:Msg]" - kinds: b bool, f float, i int/varint, e enum, s string, m message; '*' after kind = repeated
        static readonly string[][] Spec = {
            new[] { "TelemetryStreamResponse", "3:vehicle:m:VehicleFrame,4:weapons:m:WeaponsFrame,5:events:m:EventsFrame,6:actor:m:ActorFrame,8:turret:m:TurretFrame" },
            new[] { "Availability", "1:enabled:b,2:active:b" },
            new[] { "Gauge", "1:current:f,2:max:f" },
            new[] { "VehicleDoorState", "1:open_state:e,2:lock_state:e" },
            new[] { "VehicleFlightSettings", "1:ifcs_coupled:m:Availability,2:ifcs_esp:m:Availability,3:ifcs_gravity_compensation:m:Availability,4:ifcs_g_safe:m:Availability,5:ifcs_cruise_mode:m:Availability,6:ifcs_spacebreak_enables_boost:b,7:ifcs_speed_limiter:m:Availability,8:ifcs_proximity_assist:m:Availability,9:ifcs_proximity_assist_landing:m:Availability,10:ifcs_stability:m:Availability,11:ifcs_core:m:Availability,12:advanced_hud_enabled_scm:b,13:advanced_hud_enabled_nav:b,14:advanced_hud_labels:b,15:course_prediction:b,16:ifcs_wind_compensation:m:Availability,17:ifcs_g_safe_disabled_by_boost:b,18:ifcs_command_behaviour:m:Availability,19:flight_light_amplification:b" },
            new[] { "VehicleFlightState", "1:is_landed:b,2:gear:e,3:vtol:e,4:transformation:e" },
            new[] { "VehicleFlight", "1:state:m:VehicleFlightState,2:settings:m:VehicleFlightSettings,3:instruments:m:VehicleFlightInstruments" },
            new[] { "VehicleFlightInstruments", "1:speed:f,2:hydrogen_fuel:f,3:quantum_fuel:f,4:g_meter:m:Gauge,5:boost:m:VehicleThrusterBoost,6:altitude:f,7:radar_altitude:f,8:vertical_speed_indicator:f,9:atmospheric_density:f,10:heading:f" },
            new[] { "VehicleThrusterBoost", "1:engaged:b,2:output:f,3:reserves:f,4:critical:b" },
            new[] { "VehiclePowerState", "1:powerplants:b,2:engines:b,3:weapons:b,4:coolers:b,5:life_support:b,6:gravity_generators:b,7:sensors:b,8:shield_generators:b,9:shield_emitters:b" },
            new[] { "VehicleAnnunciator", "1:pwr:e,2:wpn:e,3:thr:e,4:shld:e,5:cool:e,6:qdrv:e,7:radr:e,8:prox:e,9:hit:e,10:misl:e" },
            new[] { "VehicleState", "1:name:s,2:class_name:s,3:manufacturer:s,4:type:e,5:lights_enabled:b,6:doors:m:VehicleDoorState,7:annunciators:m:VehicleAnnunciator,8:flight:m:VehicleFlight,9:power:m:VehiclePowerState" },
            new[] { "VehicleFrame", "2:state:m:VehicleState" },
            new[] { "WeaponsSettings", "1:fallback_convergence_distance:b,2:magnified_ui:b,3:precision_lines:b,4:staggered_fire:b,5:use_lag_pips:b,6:use_single_pips:b,7:use_fading_pips:b,8:gimbals_locked:b" },
            new[] { "WeaponState", "1:name:s,2:is_powered:b,3:ready_to_fire:b,4:contained_in_preset:b" },
            new[] { "Countermeasures", "1:type:e,2:amount:i" },
            new[] { "WeaponsFrame", "1:settings:m:WeaponsSettings,2:preset_index:i,3:preset_name:s,4:weapons:m*:WeaponState,5:countermeasures:m*:Countermeasures" },
            new[] { "GameEvent", "1:type:e" },
            new[] { "EventsFrame", "1:events:m*:GameEvent" },
            new[] { "ActorVitals", "1:health:m:Gauge,2:oxygen:m:Gauge,3:hunger:m:Gauge,4:thirst:m:Gauge,5:body_temperature:m:Gauge,7:heart_rate:f,8:gravity:f,9:pressure:f,10:intoxication_level:i" },
            new[] { "ActorEnvironment", "1:external_temperature:f,2:ambient_radiation_rate:f,3:breathable_atmosphere:b" },
            new[] { "ActorState", "1:locomotion:e,2:crew_role:e,3:seat_name:s,4:uec_balance:i" },
            new[] { "ActorFrame", "1:vitals:m:ActorVitals,2:state:m:ActorState,3:environment:m:ActorEnvironment" },
            new[] { "TurretFrame", "1:light_amplification:b" },
        };
        class F { public string Name, Msg; public char Kind; public bool Rep; }
        static readonly Dictionary<string, Dictionary<int, F>> map = Build();
        static Dictionary<string, Dictionary<int, F>> Build() {
            Dictionary<string, Dictionary<int, F>> m = new Dictionary<string, Dictionary<int, F>>();
            foreach (string[] s in Spec) {
                Dictionary<int, F> fs = new Dictionary<int, F>();
                foreach (string part in s[1].Split(',')) {
                    string[] p = part.Split(':');
                    F f = new F { Name = p[1], Kind = p[2][0], Rep = p[2].EndsWith("*"), Msg = p.Length > 3 ? p[3] : null };
                    fs[int.Parse(p[0])] = f;
                }
                m[s[0]] = fs;
            }
            return m;
        }

        static ulong Varint(byte[] b, ref int p, int end) {
            ulong v = 0; int sh = 0;
            while (p < end) { byte x = b[p++]; v |= (ulong)(x & 0x7F) << sh; if ((x & 0x80) == 0) return v; sh += 7; if (sh > 63) break; }
            throw new InvalidDataException("bad varint");
        }
        // Decodes one message into name -> value (bool, double, long, string, Dictionary, List). Unknown fields are skipped,
        // so a newer game build that adds fields doesn't break anything. proto3 leaves out zero/false values.
        public static Dictionary<string, object> Decode(byte[] b, int start, int end, string msg) {
            Dictionary<string, object> o = new Dictionary<string, object>();
            Dictionary<int, F> fs; map.TryGetValue(msg, out fs);
            int p = start;
            while (p < end) {
                ulong key = Varint(b, ref p, end); int num = (int)(key >> 3), wire = (int)(key & 7);
                F f = null; if (fs != null) fs.TryGetValue(num, out f);
                object val = null;
                if (wire == 0) {
                    ulong v = Varint(b, ref p, end);
                    if (f != null) val = f.Kind == 'b' ? (object)(v != 0) : (object)(long)v;
                } else if (wire == 5) {
                    if (p + 4 > end) throw new InvalidDataException("short fixed32");
                    if (f != null) val = (double)BitConverter.ToSingle(b, p);
                    p += 4;
                } else if (wire == 1) {
                    if (p + 8 > end) throw new InvalidDataException("short fixed64");
                    if (f != null) val = BitConverter.ToDouble(b, p);
                    p += 8;
                } else if (wire == 2) {
                    int len = (int)Varint(b, ref p, end);
                    if (len < 0 || p + len > end) throw new InvalidDataException("bad length");
                    if (f != null) val = f.Kind == 's' ? (object)Encoding.UTF8.GetString(b, p, len) : f.Kind == 'm' ? (object)Decode(b, p, p + len, f.Msg) : null;
                    p += len;
                } else throw new InvalidDataException("unsupported wire type " + wire);
                if (f == null || val == null) continue;
                if (f.Rep) { object l; if (!o.TryGetValue(f.Name, out l)) { l = new List<object>(); o[f.Name] = l; } ((List<object>)l).Add(val); }
                else o[f.Name] = val;
            }
            return o;
        }

        // ---- minimal JSON writer (no dependencies) ----
        public static void Json(StringBuilder sb, object v) {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is string) { Str(sb, (string)v); return; }
            if (v is double || v is float) { double d = Convert.ToDouble(v); if (double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d) > 1e30) sb.Append("null"); else sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return; }
            if (v is int || v is long) { sb.Append(Convert.ToInt64(v).ToString(CultureInfo.InvariantCulture)); return; }
            IDictionary<string, object> dict = v as IDictionary<string, object>;
            if (dict != null) { sb.Append('{'); bool first = true; foreach (KeyValuePair<string, object> kv in dict) { if (!first) sb.Append(','); first = false; Str(sb, kv.Key); sb.Append(':'); Json(sb, kv.Value); } sb.Append('}'); return; }
            System.Collections.IEnumerable list = v as System.Collections.IEnumerable;
            if (list != null) { sb.Append('['); bool first = true; foreach (object x in list) { if (!first) sb.Append(','); first = false; Json(sb, x); } sb.Append(']'); return; }
            Str(sb, v.ToString());
        }
        static void Str(StringBuilder sb, string s) {
            sb.Append('"');
            foreach (char c in s) {
                if (c == '"' || c == '\\') { sb.Append('\\').Append(c); }
                else if (c < 0x20 || c == '<' || c == '>' || c == '&') sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            sb.Append('"');
        }
    }

    // The live state the web page reads: the newest frame of each kind, merged.
    public static class LiveState {
        static readonly object gate = new object();
        static Dictionary<string, object> vehicle, weapons, actor, turret, perf;
        static int tVehicle, tWeapons, tActor, tPerf, tFrame;
        static readonly List<Dictionary<string, object>> events = new List<Dictionary<string, object>>();
        public static volatile string Status = "Not connected";
        public static volatile bool Connected;

        public static void OnMessage(Dictionary<string, object> m) {
            int now = Environment.TickCount;
            lock (gate) {
                object v;
                tFrame = now;
                if (m.TryGetValue("vehicle", out v)) {
                    vehicle = (Dictionary<string, object>)v; tVehicle = now;
                    // v151: a new ship starts with VTOL assumed off (the tracked state follows the player's VTOL binds)
                    string ship = ShipName(vehicle); if (ship != null && ship != vtolShip) { vtolShip = ship; vtolOn = false; }
                }
                if (m.TryGetValue("weapons", out v)) { weapons = (Dictionary<string, object>)v; tWeapons = now; }
                if (m.TryGetValue("actor", out v)) { actor = (Dictionary<string, object>)v; tActor = now; }
                if (m.TryGetValue("turret", out v)) turret = (Dictionary<string, object>)v;
                if (m.TryGetValue("events", out v)) {
                    object list; if (((Dictionary<string, object>)v).TryGetValue("events", out list))
                        foreach (object e in (List<object>)list) {
                            Dictionary<string, object> ev = new Dictionary<string, object>((Dictionary<string, object>)e);
                            ev["at"] = DateTime.UtcNow.ToString("o"); events.Add(ev);
                        }
                    while (events.Count > 12) events.RemoveAt(0);
                }
            }
        }
        static string vtolShip; static bool vtolOn;
        static string ShipName(Dictionary<string, object> veh) {
            object s, n; Dictionary<string, object> sd;
            if (veh != null && veh.TryGetValue("state", out s) && (sd = s as Dictionary<string, object>) != null && sd.TryGetValue("name", out n)) return n as string;
            return null;
        }
        // v151: the player pressed a VTOL bind while in the game (from MainWindow's bind watcher)
        public static void VtolPress(string action) { lock (gate) { if (vtolShip != null && Fresh(tVehicle, 2500)) vtolOn = VtolTrack.Apply(vtolOn, action); } }
        public static bool InVehicle { get { lock (gate) return Fresh(tVehicle, 2500); } }
        // System Monitor numbers (FPS, CPU/GPU load, temperatures, memory, watts), pushed from the UI thread
        public static void SetPerf(Dictionary<string, object> p) { lock (gate) { perf = p; tPerf = Environment.TickCount; } }

        static bool Fresh(int t, int ms) { return t != 0 && unchecked(Environment.TickCount - t) < ms; }
        public static string Json() {
            StringBuilder sb = new StringBuilder(2048);
            Dictionary<string, object> o = new Dictionary<string, object>();
            lock (gate) {
                o["connected"] = Connected && Fresh(tFrame, 3000);
                o["status"] = Status;
                // a frame kind the game stops sending (e.g. the vehicle once you leave the seat) drops out after a few seconds
                if (Fresh(tVehicle, 2500)) { o["vehicle"] = vehicle; o["vtol_track"] = vtolOn; }
                if (Fresh(tWeapons, 2500)) o["weapons"] = weapons;
                if (Fresh(tActor, 4000)) o["actor"] = actor;
                if (turret != null && Fresh(tFrame, 3000)) o["turret"] = turret;
                if (Fresh(tPerf, 5000)) o["perf"] = perf;
                o["events"] = new List<Dictionary<string, object>>(events);
                o["time"] = DateTime.Now.ToString("HH:mm:ss");
                o["version"] = SecondScreen.Version;
                TelemetrySchema.Json(sb, o);
            }
            return sb.ToString();
        }
    }

    // A tiny hand-rolled HTTP/2 (h2c, prior knowledge) client that makes ONE gRPC server-streaming call and hands every
    // decoded message to LiveState. Reconnects on its own while Run is true.
    public static class GrpcStream {
        public const string Host = "127.0.0.1"; public const int Port = 2942;
        const string Path = "/sc.game.telemetry.v1.GameTelemetryService/TelemetryStream";
        static Thread thread; static volatile bool run; static volatile int gen;
        // v146: a generation number, so a quick Stop + Start (second screen and voice alerts share this stream) can't leave
        // the old thread running next to the new one
        static bool Live(int g) { return run && g == gen; }
        public static void Start() { if (run) return; run = true; int g = ++gen; thread = new Thread(delegate () { Loop(g); }) { IsBackground = true, Name = "StarMaster telemetry" }; thread.Start(); }
        public static void Stop() { run = false; }

        static void Loop(int g) {
            while (Live(g)) {
                try { RunOnce(g); }
                catch (Exception ex) { if (Live(g)) LiveState.Status = "Waiting for the game (" + Short(ex) + ")"; }
                if (Live(g)) LiveState.Connected = false;
                for (int i = 0; i < 30 && Live(g); i++) Thread.Sleep(100);   // retry every ~3 s
            }
            if (!run) { LiveState.Status = "Off"; LiveState.Connected = false; }
        }
        static string Short(Exception ex) {
            SocketException se = ex as SocketException;
            if (se != null && se.SocketErrorCode == SocketError.ConnectionRefused) return "telemetry service not running - is the game open with telemetry on?";
            return ex.Message;
        }

        static void Frame(Stream s, byte type, byte flags, int stream, byte[] payload) {
            int len = payload == null ? 0 : payload.Length;
            byte[] h = { (byte)(len >> 16), (byte)(len >> 8), (byte)len, type, flags, (byte)((stream >> 24) & 0x7F), (byte)(stream >> 16), (byte)(stream >> 8), (byte)stream };
            s.Write(h, 0, 9); if (len > 0) s.Write(payload, 0, len);
        }
        static byte[] U32(int v) { return new byte[] { (byte)((v >> 24) & 0x7F), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
        static void Lit(List<byte> blk, byte prefix, string value) {   // HPACK literal value (no Huffman), lengths here are < 127
            byte[] v = Encoding.ASCII.GetBytes(value); blk.Add(prefix); blk.Add((byte)v.Length); blk.AddRange(v);
        }
        static void ReadExact(Stream s, byte[] buf, int n) { int got = 0; while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) throw new IOException("connection closed"); got += r; } }

        static void RunOnce(int g) {
            using (TcpClient tc = new TcpClient()) {
                IAsyncResult ar = tc.BeginConnect(Host, Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(2000)) throw new IOException("telemetry service not running - is the game open with telemetry on?");
                tc.EndConnect(ar); tc.NoDelay = true; tc.ReceiveTimeout = 10000;
                NetworkStream s = tc.GetStream();
                object wlock = new object();
                lock (wlock) {
                    byte[] pre = Encoding.ASCII.GetBytes("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"); s.Write(pre, 0, pre.Length);
                    // SETTINGS: ENABLE_PUSH = 0, INITIAL_WINDOW_SIZE = 2^31-1 (so the stream is never throttled)
                    Frame(s, 4, 0, 0, new byte[] { 0, 2, 0, 0, 0, 0, 0, 4, 0x7F, 0xFF, 0xFF, 0xFF });
                    Frame(s, 8, 0, 0, U32(0x7FFFFFFF - 65535));   // widen the connection window too
                    List<byte> blk = new List<byte>();
                    blk.Add(0x83); blk.Add(0x86);                       // :method POST, :scheme http (static table)
                    Lit(blk, 0x04, Path);                                // :path
                    Lit(blk, 0x01, Host + ":" + Port);                   // :authority
                    blk.Add(0x0F); blk.Add(0x10); byte[] ct = Encoding.ASCII.GetBytes("application/grpc"); blk.Add((byte)ct.Length); blk.AddRange(ct);   // content-type (static 31)
                    blk.Add(0x00); blk.Add(2); blk.AddRange(Encoding.ASCII.GetBytes("te")); blk.Add(8); blk.AddRange(Encoding.ASCII.GetBytes("trailers"));
                    Frame(s, 1, 0x4, 1, blk.ToArray());                // HEADERS, END_HEADERS
                    Frame(s, 0, 0x1, 1, new byte[5]);                  // DATA: empty TelemetryStreamRequest, END_STREAM
                    s.Flush();
                }
                if (!Live(g)) return;
                LiveState.Status = "Connected to the game";
                byte[] hdr = new byte[9]; byte[] payload = new byte[16384 * 4];
                MemoryStream acc = new MemoryStream(); long consumed = 0;
                while (Live(g)) {
                    ReadExact(s, hdr, 9);
                    int len = (hdr[0] << 16) | (hdr[1] << 8) | hdr[2]; byte type = hdr[3], flags = hdr[4];
                    int sid = ((hdr[5] & 0x7F) << 24) | (hdr[6] << 16) | (hdr[7] << 8) | hdr[8];
                    if (len > payload.Length) payload = new byte[len];
                    ReadExact(s, payload, len);
                    if (type == 0 && sid == 1) {   // DATA
                        int off = 0, n = len;
                        if ((flags & 0x8) != 0) { int pad = payload[0]; off = 1; n = len - 1 - pad; }
                        acc.Write(payload, off, n); consumed += len;
                        if (!Live(g)) return;   // stopped (or restarted) while blocked in a read: drop the frame
                        Drain(acc);
                        if (consumed > (8 << 20)) { lock (wlock) { Frame(s, 8, 0, 0, U32((int)consumed)); Frame(s, 8, 0, 1, U32((int)consumed)); s.Flush(); } consumed = 0; }
                        if ((flags & 0x1) != 0) throw new IOException("the game ended the stream");
                    } else if (type == 1 || type == 9) {   // HEADERS / CONTINUATION (response headers, or trailers = the end)
                        if ((flags & 0x1) != 0 && sid == 1) throw new IOException("the game ended the stream");
                    } else if (type == 4) {   // SETTINGS
                        if ((flags & 0x1) == 0) lock (wlock) { Frame(s, 4, 0x1, 0, null); s.Flush(); }
                    } else if (type == 6) {   // PING
                        if ((flags & 0x1) == 0) { byte[] p8 = new byte[8]; Array.Copy(payload, p8, 8); lock (wlock) { Frame(s, 6, 0x1, 0, p8); s.Flush(); } }
                    } else if (type == 7) throw new IOException("the game closed the connection");   // GOAWAY
                    else if (type == 3 && sid == 1) throw new IOException("the game reset the stream");   // RST_STREAM
                }
            }
        }
        // pull every complete gRPC message (1 byte compressed flag + 4 byte length + protobuf) out of the buffer
        static void Drain(MemoryStream acc) {
            byte[] b = acc.GetBuffer(); int len = (int)acc.Length, p = 0;
            while (len - p >= 5) {
                int mlen = (b[p + 1] << 24) | (b[p + 2] << 16) | (b[p + 3] << 8) | b[p + 4];
                if (len - p - 5 < mlen) break;
                if (b[p] == 0) {
                    try { Dictionary<string, object> msg = TelemetrySchema.Decode(b, p + 5, p + 5 + mlen, "TelemetryStreamResponse"); LiveState.OnMessage(msg); LiveState.Connected = true; VoiceHost.OnFrame(msg); }
                    catch { }   // one bad message never stops the stream
                }
                p += 5 + mlen;
            }
            if (p > 0) { byte[] rest = new byte[len - p]; Array.Copy(b, p, rest, 0, rest.Length); acc.SetLength(0); acc.Write(rest, 0, rest.Length); }
        }
    }

    // The web server the second screen / iPad opens: GET / (the page), /api/state (JSON), /api/stream (live, Server-Sent
    // Events). Reachable from the home network + Tailscale only (`LocalPeer`). Served by http.sys (HttpListener) since v116, so it needs admin (it only starts elevated).
    public static class SecondScreen {
        public static int Port = 8420;
        public static string Host = "+";   // tests use localhost (no admin needed)
        public static string Code = "";
        public static string Page = "";
        public static string Version = "";   // the app version; the page reloads itself when it changes (v110)
        // v116: served by Windows' own HTTP server (http.sys, HttpListener) instead of our own TcpListener. A socket
        // our process opens makes Windows ask "allow this app?" on every update whatever rules exist (proven on the
        // owner's PC: even an allow-everything program rule still got a prompt + a Query User block rule); http.sys
        // owns the socket in the kernel (the System process), so no app prompt is possible - a port rule lets it in.
        static HttpListener listener; static volatile bool run; static int clients; static int lastHit;
        public static volatile string Error;
        public static Func<string, string> Press;   // v119: POST /api/press?id=<RemoteAction.Id> -> null = pressed, else why not
        public static Func<string> Keys;   // v130: GET /api/keys -> {"<id>":{"k":"R Alt + L","ok":true},...} for the Controls buttons
        public static Func<string, string> Names;   // v141: GET /api/names?c=<class>,<class> -> {"<class>":{"n":"Deadbolt IV Cannon","s":"Deadbolt-4"},...}
        public static Action UpdateRequested;   // v112: GET /api/update from this PC only -> StarMaster checks for an update now
        public static bool Running { get { return run && listener != null; } }
        public static int Clients { get { return clients; } }
        // someone's watching (an open live stream, or a request in the last 10 s) - the System Monitor keeps sampling for them
        public static bool Watching { get { return clients > 0 || (lastHit != 0 && unchecked(Environment.TickCount - lastHit) < 10000); } }

        public static void Start() {
            if (run) return;
            try {
                listener = new HttpListener();
                listener.Prefixes.Add("http://" + Host + ":" + Port + "/");   // "+" = all addresses; needs admin (or a URL ACL)
                listener.Start(); run = true; Error = null;
                Thread t = new Thread(AcceptLoop) { IsBackground = true, Name = "StarMaster second screen" }; t.Start();
            } catch (Exception ex) { Error = ex.Message; try { if (listener != null) listener.Close(); } catch { } listener = null; run = false; }
        }
        public static void Stop() { run = false; try { if (listener != null) listener.Close(); } catch { } listener = null; }

        static void AcceptLoop() {
            HttpListener l = listener;
            while (run && l != null) {
                try { HttpListenerContext c = l.GetContext(); ThreadPool.QueueUserWorkItem(delegate { Handle(c); }); }
                catch { if (!run) return; Thread.Sleep(200); }
            }
        }
        static void Handle(HttpListenerContext c) {
            try {
                IPAddress peer = c.Request.RemoteEndPoint.Address;
                // the firewall rule is port-only, so the scope lives here: this PC, the home network and Tailscale
                if (!LocalPeer(peer)) { c.Response.Abort(); return; }
                string path = c.Request.Url.AbsolutePath;
                if (path == "/api/press") { DoPress(c); return; }
                if (c.Request.HttpMethod != "GET") { Send(c, 405, "text/plain", "GET only"); return; }
                lastHit = Environment.TickCount;
                if (path == "/" || path == "/index.html") { Send(c, 200, "text/html; charset=utf-8", Page.Replace("__SM_VERSION__", Version)); return; }
                if (path == "/favicon.ico") { Send(c, 204, "text/plain", ""); return; }
                if (!path.StartsWith("/api/")) { Send(c, 404, "text/plain", "not found"); return; }
                // v107: no pairing code (owner decision) - the page is only reachable from the home network and Tailscale
                if (path == "/api/update") {
                    if (!IPAddress.IsLoopback(peer)) { Send(c, 403, "application/json", "{\"error\":\"only from this PC\"}"); return; }
                    Action a = UpdateRequested; if (a != null) a();
                    Send(c, 200, "application/json", "{\"checking\":true}"); return;
                }
                if (path == "/api/keys") { Func<string> kf = Keys; Send(c, 200, "application/json", kf == null ? "{}" : kf()); return; }
                if (path == "/api/names") { Func<string, string> nf = Names; Send(c, 200, "application/json", nf == null ? "{}" : nf(c.Request.QueryString["c"] ?? "")); return; }
                if (path == "/api/state") { Send(c, 200, "application/json", LiveState.Json()); return; }
                if (path == "/api/stream") { Stream(c); return; }
                Send(c, 404, "text/plain", "not found");
            } catch { try { c.Response.Abort(); } catch { } }
        }
        // v119: a Controls button. Presses a key in the game, so on top of the home-network/Tailscale scope it needs
        // POST + our own header (a page on another site can't send a custom header without a CORS preflight, which we
        // never answer) and a Host we know (an IP, a single-label name or this PC's MagicDNS name - stops DNS rebinding).
        static void DoPress(HttpListenerContext c) {
            if (c.Request.HttpMethod != "POST") { Send(c, 405, "application/json", "{\"error\":\"POST only\"}"); return; }
            if (c.Request.Headers["X-StarMaster"] != "press" || !AllowedHost(c.Request.UserHostName, TailscaleName())) { Send(c, 403, "application/json", "{\"error\":\"refused\"}"); return; }
            string id = c.Request.QueryString["id"] ?? "";
            Func<string, string> p = Press; string why = p == null ? "StarMaster can't press keys right now" : p(id);
            Send(c, 200, "application/json", why == null ? "{\"ok\":true}" : JsonMsg(why));
        }
        static string JsonMsg(string why) { StringBuilder sb = new StringBuilder("{\"ok\":false,\"msg\":"); TelemetrySchema.Json(sb, why); return sb.Append('}').ToString(); }
        public static bool AllowedHost(string hostHeader, string magicDns) {
            if (string.IsNullOrEmpty(hostHeader)) return false;
            string h = hostHeader.Trim().ToLowerInvariant();
            if (h.StartsWith("[")) { int e = h.IndexOf(']'); if (e < 0) return false; h = h.Substring(1, e - 1); }   // [ipv6]:port
            else { int colon = h.LastIndexOf(':'); if (colon >= 0 && h.IndexOf(':') == colon) h = h.Substring(0, colon); }
            IPAddress ip; if (IPAddress.TryParse(h, out ip)) return true;
            h = h.TrimEnd('.');
            if (h.Length == 0) return false;
            if (h.IndexOf('.') < 0) return true;   // localhost / the PC's own name
            return !string.IsNullOrEmpty(magicDns) && h == magicDns.Trim().TrimEnd('.').ToLowerInvariant();
        }
        static void Stream(HttpListenerContext c) {
            HttpListenerResponse r = c.Response;
            r.StatusCode = 200; r.ContentType = "text/event-stream"; r.SendChunked = true;
            r.Headers["Cache-Control"] = "no-store"; r.Headers["X-Content-Type-Options"] = "nosniff";
            Interlocked.Increment(ref clients);
            try {
                System.IO.Stream s = r.OutputStream;
                while (run) {
                    byte[] d = Encoding.UTF8.GetBytes("data: " + LiveState.Json() + "\n\n");
                    s.Write(d, 0, d.Length); s.Flush();
                    lastHit = Environment.TickCount;
                    Thread.Sleep(200);   // 5 updates a second
                }
                r.Close();
            } catch { try { r.Abort(); } catch { } } finally { Interlocked.Decrement(ref clients); }
        }
        static void Send(HttpListenerContext c, int code, string type, string body) {
            byte[] b = Encoding.UTF8.GetBytes(body ?? "");
            HttpListenerResponse r = c.Response;
            r.StatusCode = code; r.ContentType = type; r.ContentLength64 = b.Length; r.KeepAlive = false;
            r.Headers["Cache-Control"] = "no-store"; r.Headers["X-Content-Type-Options"] = "nosniff";
            if (b.Length > 0) r.OutputStream.Write(b, 0, b.Length);
            r.Close();
        }
        // ---- addresses to show the user ----
        public static List<string> Addresses() {
            List<string> outl = new List<string>();
            string ts = TailscaleName();
            if (ts != null) { outl.Add("http://" + ts + ":" + Port); }
            try {
                foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    foreach (System.Net.NetworkInformation.UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses) {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        byte[] a = ua.Address.GetAddressBytes();
                        bool tailscale = a[0] == 100 && (a[1] & 0xC0) == 64;
                        bool lan = a[0] == 10 || (a[0] == 172 && a[1] >= 16 && a[1] <= 31) || (a[0] == 192 && a[1] == 168);
                        if (tailscale || lan) outl.Add("http://" + ua.Address + ":" + Port + (tailscale ? "   (Tailscale)" : "   (home network)"));
                    }
                }
            } catch { }
            return outl;
        }
        static string tsName; static int tsAt;
        // the machine's MagicDNS name from `tailscale status --json` (Self.DNSName), cached for a minute
        public static string TailscaleName() {
            if (tsAt != 0 && unchecked(Environment.TickCount - tsAt) < 60000) return tsName;
            tsAt = Environment.TickCount; tsName = null;
            try {
                string exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Tailscale\tailscale.exe");
                if (!File.Exists(exe)) return null;
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(exe, "status --json") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)) {
                    string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(3000);
                    int self = o.IndexOf("\"Self\""); if (self < 0) return null;
                    System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(o.Substring(self), "\"DNSName\"\\s*:\\s*\"([^\"]+)\"");
                    if (m.Success) tsName = m.Groups[1].Value.TrimEnd('.');
                }
            } catch { }
            return tsName;
        }
        // let the port through Windows Firewall from the home network and Tailscale only (needs admin)
        public static void AllowFirewall() {
            try { AllowFirewall(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName); } catch { }
        }
        public const string RuleName = "StarMaster Second Screen";
        // v116: one port rule (TCP 8420, any program - the socket belongs to http.sys / the System process now).
        // Also removes every rule naming our exe: the "StarMaster" Query User BLOCK rules Windows added while we
        // listened ourselves (v106-v115), and v114/v115's program rules. netsh's deletes never took effect here and
        // the COM API's Remove fails on duplicate names, so this uses the NetSecurity cmdlets (by unique ID). Needs admin.
        public static void AllowFirewall(string exe) {
            string q = exe.Replace("'", "''");
            string ps =
                "$exe='" + q + "'\n" +
                "$old = @(Get-NetFirewallRule -DisplayName '" + RuleName + "' -ErrorAction SilentlyContinue) + @(Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object { $_.Program -eq $exe } | Get-NetFirewallRule)\n" +
                "$old | Sort-Object Name -Unique | Remove-NetFirewallRule -ErrorAction SilentlyContinue\n" +
                "New-NetFirewallRule -DisplayName '" + RuleName + "' -Description 'StarMaster second screen, served by Windows (http.sys); StarMaster refuses anything but this PC, the local network and Tailscale' -Direction Inbound -Action Allow -Protocol TCP -LocalPort " + Port + " -Profile Any | Out-Null\n";
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(sys, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(ps))) { UseShellExecute = false, CreateNoWindow = true };
            using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)) p.WaitForExit(30000);
        }
        // loopback, private LAN (RFC 1918), link-local and Tailscale/CGNAT (100.64.0.0/10)
        public static bool LocalPeer(IPAddress a) {
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (IPAddress.IsLoopback(a)) return true;
            if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || (a.GetAddressBytes()[0] & 0xFE) == 0xFC;
            byte[] b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }
        public static string NewCode() { byte[] r = new byte[4]; using (System.Security.Cryptography.RandomNumberGenerator g = System.Security.Cryptography.RandomNumberGenerator.Create()) g.GetBytes(r); return ((BitConverter.ToUInt32(r, 0) % 900000) + 100000).ToString(); }
    }
}
