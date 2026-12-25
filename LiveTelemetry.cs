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
    // v173: reads the telemetry message layouts straight from the game's exe (the protobuf FileDescriptorProtos the game
    // embeds for sc/game/telemetry/v1/*.proto), so a new game build (5.0 adds shields, hull, quantum travel...) is decoded
    // with its new fields - by name - without a StarMaster update. Spec strings are the same "num:name:kind[*][:Msg]" form
    // as TelemetrySchema's built-in ones. UI-free, tested.
    // v183: a process's exe path. Star Citizen 5.0 refuses Process.MainModule (full query rights; seen live, even for an
    // elevated StarMaster), but QueryFullProcessImageName only needs PROCESS_QUERY_LIMITED_INFORMATION, which it allows.
    public static class ProcPath {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        public static string Of(int pid) {
            try {
                IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
                if (h != IntPtr.Zero) {
                    try { StringBuilder sb = new StringBuilder(1024); int n = sb.Capacity; if (QueryFullProcessImageName(h, 0, sb, ref n)) return sb.ToString(0, n); }
                    finally { CloseHandle(h); }
                }
            } catch { }
            try { using (System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById(pid)) return p.MainModule.FileName; } catch { return null; }
        }
        // the first running StarCitizen.exe's path, or null
        public static string Game() { return GameHook != null ? GameHook() : Find("StarCitizen"); }
        internal static Func<string> GameHook;   // tests: a stand-in for the running game
        internal static string Find(string process) {
            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(process)) {
                try { string f = Of(p.Id); if (f != null) return f; } finally { p.Dispose(); }
            }
            return null;
        }
    }

    public static class ProtoDescriptors {
        public const string Prefix = "sc/game/telemetry/";
        internal const int MaxDepth = 32;   // the game nests a handful; without a limit a damaged file could run the thread out of stack
        // message name -> spec, for every message in every embedded file whose name starts with prefix (null = none found)
        public static Dictionary<string, string> ScanFile(string path, string prefix) {
            byte[] pat = Encoding.ASCII.GetBytes(prefix);
            Dictionary<string, string> all = new Dictionary<string, string>();
            HashSet<string> files = new HashSet<string>();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                const int chunk = 16 << 20, over = 256;
                byte[] buf = new byte[chunk + over]; long baseOff = 0; int carry = 0;
                while (true) {
                    int n = fs.Read(buf, carry, chunk);
                    if (n <= 0) break;
                    int len = carry + n;
                    for (int i = 2; i + pat.Length <= len; i++) {
                        if (buf[i] != pat[0] || buf[i - 2] != 0x0A) continue;
                        int k = 1; while (k < pat.Length && buf[i + k] == pat[k]) k++;
                        if (k < pat.Length) continue;
                        int nameLen = buf[i - 1]; if (nameLen < pat.Length || nameLen > 120) continue;
                        long at = baseOff + i - 2;
                        byte[] win = new byte[1 << 20]; long keep = fs.Position;
                        fs.Position = at; int got = 0, r; while (got < win.Length && (r = fs.Read(win, got, win.Length - got)) > 0) got += r; fs.Position = keep;
                        string fname; Dictionary<string, string> msgs = ParseFile(win, got, out fname);
                        if (fname == null || !fname.EndsWith(".proto") || msgs.Count == 0 || !files.Add(fname)) continue;
                        foreach (KeyValuePair<string, string> kv in msgs) Put(all, kv.Key, kv.Value);
                    }
                    int tail = Math.Min(over, len); Buffer.BlockCopy(buf, len - tail, buf, 0, tail); baseOff += len - tail; carry = tail;
                }
            }
            return all.Count > 0 ? all : null;
        }
        // two different enums with the same short name (nested "State"s) = ambiguous: keep neither, they stay numbers
        static void Put(Dictionary<string, string> d, string k, string v) { string old; if (k.StartsWith("enum:") && d.TryGetValue(k, out old) && old != v) v = ""; d[k] = v; }
        static ulong V(byte[] b, ref int p, int end) {
            ulong v = 0; int sh = 0;
            while (p < end) { byte x = b[p++]; v |= (ulong)(x & 0x7F) << sh; if ((x & 0x80) == 0) return v; sh += 7; if (sh > 63) break; }
            throw new InvalidDataException("varint");
        }
        static void Skip(byte[] b, ref int p, int end, int wire) {
            if (wire == 0) V(b, ref p, end);
            else if (wire == 1) p += 8;
            else if (wire == 5) p += 4;
            else if (wire == 2) { int l = (int)V(b, ref p, end); if (l < 0 || l > end - p) throw new InvalidDataException("len"); p += l; }
            else throw new InvalidDataException("wire");
            if (p > end) throw new InvalidDataException("end");
        }
        static string Str(byte[] b, ref int p, int end) { int l = (int)V(b, ref p, end); if (l < 0 || l > end - p) throw new InvalidDataException("len"); string s = Encoding.UTF8.GetString(b, p, l); p += l; return s; }
        // a FileDescriptorProto from b[0..]: stops at the first thing that can't be part of one (the bytes after it are
        // whatever the linker put there - often the next file's descriptor, which starts with another field 1)
        public static Dictionary<string, string> ParseFile(byte[] b, int end, out string name) {
            Dictionary<string, string> msgs = new Dictionary<string, string>(); name = null;
            int p = 0;
            while (p < end) {
                int start = p; ulong tag;
                try { tag = V(b, ref p, end); } catch { break; }
                int num = (int)(tag >> 3), wire = (int)(tag & 7);
                bool ok = (num >= 1 && num <= 9 || num == 12 || num == 13) ? wire == 2 : (num == 10 || num == 11) ? (wire == 0 || wire == 2) : num == 14 ? wire == 0 : false;
                if (!ok || (num == 1 && name != null)) break;
                try {
                    if (num == 1) { name = Str(b, ref p, end); continue; }
                    if (num == 4 || num == 5) {
                        int l = (int)V(b, ref p, end); if (l < 0 || l > end - p) break;
                        Dictionary<string, string> one = new Dictionary<string, string>();
                        if (num == 4) Message(b, p, p + l, one, 0); else Enum(b, p, p + l, one);
                        p += l;
                        foreach (KeyValuePair<string, string> kv in one) Put(msgs, kv.Key, kv.Value);
                        continue;
                    }
                    Skip(b, ref p, end, wire);
                } catch { p = start; break; }
            }
            return msgs;
        }
        static void Message(byte[] b, int p, int end, Dictionary<string, string> into, int depth) {
            if (depth > MaxDepth) throw new InvalidDataException("nested too deep");
            string name = null; List<string> fields = new List<string>(); List<int[]> nested = new List<int[]>();
            while (p < end) {
                ulong tag = V(b, ref p, end); int num = (int)(tag >> 3), wire = (int)(tag & 7);
                if (num == 1 && wire == 2) { name = Str(b, ref p, end); continue; }
                if (num == 4 && wire == 2) { int l = (int)V(b, ref p, end); if (l < 0 || l > end - p) throw new InvalidDataException("len"); Enum(b, p, p + l, into); p += l; continue; }
                if ((num == 2 || num == 3) && wire == 2) {
                    int l = (int)V(b, ref p, end); if (l < 0 || l > end - p) throw new InvalidDataException("len");
                    if (num == 2) { string f = Field(b, p, p + l); if (f != null) fields.Add(f); } else nested.Add(new[] { p, p + l });
                    p += l; continue;
                }
                Skip(b, ref p, end, wire);
            }
            if (string.IsNullOrEmpty(name)) throw new InvalidDataException("message without a name");
            into[name] = string.Join(",", fields.ToArray());
            foreach (int[] n in nested) Message(b, n[0], n[1], into, depth + 1);
        }
        static void Enum(byte[] b, int p, int end, Dictionary<string, string> into) {
            string name = null; List<string> names = new List<string>(); List<long> nums = new List<long>();
            while (p < end) {
                ulong tag = V(b, ref p, end); int num = (int)(tag >> 3), wire = (int)(tag & 7);
                if (num == 1 && wire == 2) { name = Str(b, ref p, end); continue; }
                if (num == 2 && wire == 2) {
                    int l = (int)V(b, ref p, end); if (l < 0 || l > end - p) throw new InvalidDataException("len");
                    int q = p, qe = p + l; string vn = null; long vv = 0;
                    while (q < qe) { ulong tg = V(b, ref q, qe); int n2 = (int)(tg >> 3), w2 = (int)(tg & 7);
                        if (n2 == 1 && w2 == 2) vn = Str(b, ref q, qe); else if (n2 == 2 && w2 == 0) vv = (long)V(b, ref q, qe); else Skip(b, ref q, qe, w2); }
                    if (vn != null && vn.IndexOfAny(new[] { '=', ',' }) < 0) { names.Add(vn); nums.Add(vv); }
                    p += l; continue;
                }
                Skip(b, ref p, end, wire);
            }
            if (string.IsNullOrEmpty(name) || names.Count == 0) return;
            string pre = EnumPrefix(names); List<string> parts = new List<string>();
            for (int i = 0; i < names.Count; i++) parts.Add(nums[i] + "=" + names[i].Substring(pre.Length));
            Put(into, "enum:" + name, string.Join(",", parts.ToArray()));
        }
        // MASTER_MODE_SCM, MASTER_MODE_NAVIGATION -> "MASTER_MODE_" (whole words only, never the whole name)
        public static string EnumPrefix(List<string> names) {
            string pre = names[0];
            foreach (string n in names) { int k = 0; while (k < pre.Length && k < n.Length && pre[k] == n[k]) k++; pre = pre.Substring(0, k); }
            int cut = pre.LastIndexOf('_'); pre = cut < 0 ? "" : pre.Substring(0, cut + 1);
            foreach (string n in names) if (n.Length <= pre.Length) return "";
            return pre;
        }
        static string Field(byte[] b, int p, int end) {
            string name = null, type = null; long number = 0, label = 0, kind = 0;
            while (p < end) {
                ulong tag = V(b, ref p, end); int num = (int)(tag >> 3), wire = (int)(tag & 7);
                if (num == 1 && wire == 2) name = Str(b, ref p, end);
                else if (num == 3 && wire == 0) number = (long)V(b, ref p, end);
                else if (num == 4 && wire == 0) label = (long)V(b, ref p, end);
                else if (num == 5 && wire == 0) kind = (long)V(b, ref p, end);
                else if (num == 6 && wire == 2) type = Str(b, ref p, end);
                else Skip(b, ref p, end, wire);
            }
            if (name == null || number <= 0 || name.IndexOfAny(new[] { ':', ',' }) >= 0) return null;
            char k;
            switch (kind) {
                case 8: k = 'b'; break;
                case 2: k = 'f'; break;
                case 1: k = 'd'; break;   // v182: double (8 bytes) - only matters inside a packed list
                case 9: k = 's'; break;
                case 11: k = 'm'; break;
                case 14: k = 'e'; break;
                case 17: case 18: k = 'z'; break;
                case 12: k = 'x'; break;
                default: k = 'i'; break;
            }
            string t = type == null ? null : type.Substring(type.LastIndexOf('.') + 1);
            return number + ":" + name + ":" + k + (label == 3 ? "*" : "") + ((k == 'm' || k == 'e') && t != null ? ":" + t : "");
        }
    }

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
        class F { public string Name, Msg; public char Kind; public bool Rep, Named; }
        static volatile Dictionary<string, Dictionary<long, string>> enums = new Dictionary<string, Dictionary<long, string>>();
        static volatile Dictionary<string, Dictionary<int, F>> map = Build(null);
        // built-in layouts (checked against the game, v106) + any read from the game's own exe, which win (v173)
        static Dictionary<string, Dictionary<int, F>> Build(Dictionary<string, string> fromGame) {
            Dictionary<string, Dictionary<int, F>> m = new Dictionary<string, Dictionary<int, F>>();
            Dictionary<string, Dictionary<long, string>> en = new Dictionary<string, Dictionary<long, string>>();
            Action<string, string, bool> add = delegate(string msg, string spec, bool game) {
                Dictionary<int, F> fs = new Dictionary<int, F>(), old; m.TryGetValue(msg, out old);
                if (spec.Length > 0) foreach (string part in spec.Split(',')) {
                    string[] p = part.Split(':'); int num = int.Parse(p[0]);
                    F f = new F { Name = p[1], Kind = p[2][0], Rep = p[2].EndsWith("*"), Msg = p.Length > 3 ? p[3] : null };
                    f.Named = game && f.Kind == 'e' && (old == null || !old.ContainsKey(num));   // the page reads built-in enums as numbers
                    fs[num] = f;
                }
                m[msg] = fs;
            };
            foreach (string[] s in Spec) add(s[0], s[1], false);
            if (fromGame != null) foreach (KeyValuePair<string, string> kv in fromGame) {
                if (kv.Key.StartsWith("enum:")) {
                    Dictionary<long, string> vals = new Dictionary<long, string>();
                    foreach (string part in kv.Value.Split(',')) { int eq = part.IndexOf('='); long n; if (eq > 0 && long.TryParse(part.Substring(0, eq), out n)) vals[n] = part.Substring(eq + 1); }
                    en[kv.Key.Substring(5)] = vals;
                } else add(kv.Key, kv.Value, true);
            }
            if (fromGame != null) enums = en;
            return m;
        }
        // v173: where the layouts came from - "built in" or "game (<exe date>)"; shown on the Telemetry tab / in /api/state
        public static volatile string Source = "built in";
        static string loadedKey;
        // the game's layouts, once per exe build (path + size + date). Only adopted when they hold the stream's root message.
        public static bool UseGame(Dictionary<string, string> fromGame, string source) {
            if (fromGame == null || !fromGame.ContainsKey("TelemetryStreamResponse") || !fromGame.ContainsKey("VehicleState")) return false;
            try { map = Build(fromGame); Source = source; return true; } catch { return false; }
        }
        public static void ResetBuiltIn() { map = Build(null); enums = new Dictionary<string, Dictionary<long, string>>(); Source = "built in"; loadedKey = null; }
        public static void EnsureFromGame() {
            try {
                string exe = null;
                exe = ProcPath.Game();
                if (exe == null || !File.Exists(exe)) return;
                FileInfo fi = new FileInfo(exe); string key = exe + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (key == loadedKey) return;
                loadedKey = key;
                Dictionary<string, string> got = ProtoDescriptors.ScanFile(exe, ProtoDescriptors.Prefix);
                if (!UseGame(got, "game (" + fi.LastWriteTime.ToString("yyyy-MM-dd") + ", " + (got == null ? 0 : got.Count) + " messages)")) Source = "built in (couldn't read the game's)";
            } catch { }
        }
        // v174: the words for the enum fields the page gets as numbers (the built-in ones), by path from the stream root,
        // e.g. "vehicle.state.flight.state.vtol" -> {"3":"DEPLOYED"}. Imported VerseMFD panels compare against the words.
        // Inside lists the path has no index ("weapons.countermeasures.type"). Empty until the game exe has been read.
        public static string EnumsJson() {
            Dictionary<string, object> o = new Dictionary<string, object>();
            Dictionary<string, Dictionary<int, F>> m = map; Dictionary<string, Dictionary<long, string>> en = enums;
            Action<string, string, int> walk = null; int left = 20000;   // fields to visit: messages that contain each other would multiply without end
            walk = delegate(string msg, string path, int depth) {
                Dictionary<int, F> fs; if (depth > 12 || !m.TryGetValue(msg, out fs)) return;
                foreach (F f in fs.Values) {
                    if (--left < 0) return;
                    string p = path.Length == 0 ? f.Name : path + "." + f.Name;
                    if (f.Kind == 'm' && f.Msg != null) walk(f.Msg, p, depth + 1);
                    else if (f.Kind == 'e' && !f.Named && f.Msg != null) {
                        Dictionary<long, string> ev; if (!en.TryGetValue(f.Msg, out ev)) continue;
                        Dictionary<string, object> names = new Dictionary<string, object>();
                        foreach (KeyValuePair<long, string> kv in ev) if (!string.IsNullOrEmpty(kv.Value)) names[kv.Key.ToString(CultureInfo.InvariantCulture)] = kv.Value;
                        o[p] = names;
                    }
                }
            };
            walk("TelemetryStreamResponse", "", 0);
            StringBuilder sb = new StringBuilder(); Json(sb, o); return sb.ToString();
        }
        public static string SpecOf(string msg) {
            Dictionary<int, F> fs; if (!map.TryGetValue(msg, out fs)) return null;
            List<string> parts = new List<string>(); List<int> nums = new List<int>(fs.Keys); nums.Sort();
            foreach (int n in nums) { F f = fs[n]; parts.Add(n + ":" + f.Name + ":" + f.Kind + (f.Rep ? "*" : "") + (f.Msg != null ? ":" + f.Msg : "")); }
            return string.Join(",", parts.ToArray());
        }

        static ulong Varint(byte[] b, ref int p, int end) {
            ulong v = 0; int sh = 0;
            while (p < end) { byte x = b[p++]; v |= (ulong)(x & 0x7F) << sh; if ((x & 0x80) == 0) return v; sh += 7; if (sh > 63) break; }
            throw new InvalidDataException("bad varint");
        }
        // Decodes one message into name -> value (bool, double, long, string, Dictionary, List). Unknown fields are skipped,
        // so a newer game build that adds fields doesn't break anything. proto3 leaves out zero/false values.
        public static Dictionary<string, object> Decode(byte[] b, int start, int end, string msg) { return Decode(b, start, end, msg, 0); }
        static Dictionary<string, object> Decode(byte[] b, int start, int end, string msg, int depth) {
            if (depth > ProtoDescriptors.MaxDepth) throw new InvalidDataException("nested too deep");
            Dictionary<string, object> o = new Dictionary<string, object>();
            Dictionary<int, F> fs; Dictionary<string, Dictionary<int, F>> mp = map; if (msg != null) mp.TryGetValue(msg, out fs); else fs = null;
            int p = start;
            while (p < end) {
                ulong key = Varint(b, ref p, end); int num = (int)(key >> 3), wire = (int)(key & 7);
                F f = null; if (fs != null) fs.TryGetValue(num, out f);
                object val = null;
                if (wire == 0) {
                    ulong v = Varint(b, ref p, end);
                    if (f != null) val = f.Kind == 'b' ? (object)(v != 0) : f.Kind == 'z' ? (object)((long)(v >> 1) ^ -(long)(v & 1)) : (object)(long)v;
                    if (f != null && f.Named && f.Msg != null) { Dictionary<long, string> ev; string nm; if (enums.TryGetValue(f.Msg, out ev) && ev.TryGetValue((long)v, out nm)) val = nm; }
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
                    if (len < 0 || len > end - p) throw new InvalidDataException("bad length");
                    if (f != null && f.Rep && f.Kind != 's' && f.Kind != 'm' && f.Kind != 'x') {
                        // v182: a packed list of numbers (proto3 packs repeated scalars), e.g. 5.0's VehicleShields.faces
                        List<object> l; object have; if (o.TryGetValue(f.Name, out have)) l = (List<object>)have; else { l = new List<object>(); o[f.Name] = l; }
                        int q = p, qe = p + len;
                        while (q < qe) {
                            if (f.Kind == 'f') { if (q + 4 > qe) break; l.Add((double)BitConverter.ToSingle(b, q)); q += 4; }
                            else if (f.Kind == 'd') { if (q + 8 > qe) break; l.Add(BitConverter.ToDouble(b, q)); q += 8; }
                            else { ulong v = Varint(b, ref q, qe); l.Add(f.Kind == 'b' ? (object)(v != 0) : f.Kind == 'z' ? (object)((long)(v >> 1) ^ -(long)(v & 1)) : (object)(long)v); }
                        }
                        p += len; continue;
                    }
                    if (f != null) val = f.Kind == 's' ? (object)Encoding.UTF8.GetString(b, p, len) : f.Kind == 'm' ? (object)Decode(b, p, p + len, f.Msg, depth + 1) : null;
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
    // v224: the contract's main objective ("Eliminate Hostiles at Shubin Construction Site FWO-717"). The telemetry sends only
    // the innermost one ("Hostiles Remaining"); the game's own Game.log names every objective as it starts and ends, with the
    // contract it belongs to. Read-only, and only while a second screen is open and the game is connected.
    public static class ContractLog {
        sealed class Goal { public string Id, Text; public bool Open; }
        sealed class Job { public string Title = "", Kind = ""; public bool Over; public int Order; public List<Goal> Goals = new List<Goal>(); }
        // v225: how many hostiles are down / left. The game never sends the number (its HUD only shows a percentage), but the log has one
        // update per kill, and one marker per hostile once the game marks the last few.
        sealed class Tally { public string Mission = "", Text = "", Flags = ""; public bool Whole, Over; public int Down, Order; public HashSet<string> Marks = new HashSet<string>(); public bool Marked; }
        static readonly Dictionary<string, Tally> tallies = new Dictionary<string, Tally>();
        static Tally TallyOf(string goal) { Tally t; if (!tallies.TryGetValue(goal, out t)) tallies[goal] = t = new Tally { Order = ++order }; return t; }
        static bool Has(string flags, string f) { return ("|" + flags).IndexOf("|" + f + "|", StringComparison.Ordinal) >= 0; }
        const int MaxCatchUp = 64 * 1024 * 1024, MaxRead = 8 * 1024 * 1024;   // some logs grow to gigabytes
        static readonly object gate = new object();
        static readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>();
        static int order, pendingLines; static string pending, file, stamp; static long pos;

        public static void Reset() { lock (gate) { jobs.Clear(); tallies.Clear(); order = 0; pending = null; pendingLines = 0; } }

        static Job Of(string mission) { Job j; if (!jobs.TryGetValue(mission, out j)) jobs[mission] = j = new Job { Order = ++order }; return j; }
        static string Between(string s, string a, string b) {
            int i = s.IndexOf(a, StringComparison.Ordinal); if (i < 0) return ""; i += a.Length;
            int e = s.IndexOf(b, i, StringComparison.Ordinal); return e < 0 ? "" : s.Substring(i, e - i);
        }
        static string Plain(string s) { return System.Text.RegularExpressions.Regex.Replace(s, "<[^>]*>", "").Trim().TrimEnd(':').Trim(); }

        public static void Line(string s) {
            lock (gate) {
                const string Note = "Added notification \"";
                int n = s.IndexOf(Note, StringComparison.Ordinal);
                if (n >= 0) { pending = s.Substring(n + Note.Length); pendingLines = 0; }
                else if (pending != null) { pending += "\n" + s; if (++pendingLines > 4) pending = null; }   // "Objective Complete" runs over two lines
                if (pending != null && pending.IndexOf("MissionId: [", StringComparison.Ordinal) >= 0) { string p = pending; pending = null; Notice(p); return; }
                if (s.IndexOf("<ObjectiveUpserted>", StringComparison.Ordinal) >= 0) {
                    string m = Between(s, "mission_id ", " "), o = Between(s, "objective_id ", " "), st = Between(s, " state ", " ");
                    if (m != "" && st != "" && st != "MISSION_OBJECTIVE_STATE_INPROGRESS") Close(m, o);
                    if (m != "" && o != "" && st != "") {
                        Tally t = TallyOf(o); string fl = Between(s, "flags=", " "); t.Mission = m; t.Over = st != "MISSION_OBJECTIVE_STATE_INPROGRESS";
                        if (s.IndexOf(" created 1 ", StringComparison.Ordinal) >= 0) { t.Whole = true; t.Down = 0; }
                        else if (Has(fl, "ShowProgress") && fl == t.Flags) t.Down++;   // the first one, and one that changes the flags, only sets it up
                        t.Flags = fl;
                    }
                } else if (s.IndexOf("::UpdateActiveObjective>", StringComparison.Ordinal) >= 0) {
                    string o = Between(s, " id=", ","); if (o != "") TallyOf(o).Text = Plain(Between(s, "[Text=", "]"));
                } else if (s.IndexOf("ToPlayerDataBank>", StringComparison.Ordinal) >= 0 || s.IndexOf("FromPlayerDataBank>", StringComparison.Ordinal) >= 0) {
                    string o = Between(s, "objectiveId[", "]"), k = Between(s, "MissionObjectiveMarker_", "["); if (o == "" || k == "") return;
                    Tally t = TallyOf(o); if (s.IndexOf("::AddTo", StringComparison.Ordinal) >= 0) { t.Marks.Add(k); t.Marked = true; } else t.Marks.Remove(k);
                } else if (s.IndexOf("contractDefinitionId[", StringComparison.Ordinal) >= 0) {
                    string m = Between(s, "missionId [", "]"), k = Between(s, "contractDefinitionId[", "]"); if (m != "" && k != "") Of(m).Kind = k;
                }
            }
        }
        static void Close(string mission, string goal) { Job j; if (jobs.TryGetValue(mission, out j)) foreach (Goal g in j.Goals) if (g.Id == goal) g.Open = false; }
        static void Notice(string p) {
            string m = Between(p, "MissionId: [", "]"), o = Between(p, "ObjectiveId: [", "]"); if (m == "") return;
            int q = p.IndexOf('"'), c = p.IndexOf(": ", StringComparison.Ordinal); if (c < 0 || (q >= 0 && c > q)) c = p.IndexOf('\n'); if (c < 0) return;
            string kind = p.Substring(0, c), text = Plain(q > c ? p.Substring(c + 1, q - c - 1).Split('\n')[0] : "");
            if (kind == "New Objective") { Job j = Of(m); j.Over = false; j.Goals.RemoveAll(delegate (Goal g) { return g.Id == o; }); j.Goals.Add(new Goal { Id = o, Text = text, Open = true }); }
            else if (kind.StartsWith("Objective ", StringComparison.Ordinal)) Close(m, o);
            else if (kind == "Contract Accepted") { Job j = Of(m); j.Title = text; j.Order = ++order; j.Over = false; }
            else if (kind == "Contract Complete" || kind == "Contract Failed" || kind == "Contract Withdrawn" || kind == "Contract Abandoned") Of(m).Over = true;
        }

        static Job Pick(string kind, string title) {
            Job best = null; bool bestKind = false;
            foreach (Job j in jobs.Values) {
                if (j.Over) continue;
                bool k = !string.IsNullOrEmpty(kind) && j.Kind == kind; if (!k && (string.IsNullOrEmpty(title) || j.Title != title.Trim())) continue;
                if (best == null || (k && !bestKind) || (k == bestKind && j.Order > best.Order)) { best = j; bestKind = k; }
            }
            return best;
        }
        // hostiles for the objective the telemetry names: down = killed so far (-1 = its start isn't in what we read),
        // left = still alive (-1 = not known until the game marks them). False = nothing to show.
        public static bool Hostiles(string kind, string title, string current, out int down, out int left) {
            down = left = -1; current = (current ?? "").Trim(); if (current.IndexOf("hostile", StringComparison.OrdinalIgnoreCase) < 0) return false;
            lock (gate) {
                Job job = Pick(kind, title); if (job == null) return false; Tally best = null;
                foreach (Tally t in tallies.Values) {
                    Job j; if (t.Over || Has(t.Flags, "HiddenInUI") || !Has(t.Flags, "ShowProgress") || !string.Equals(t.Text, current, StringComparison.OrdinalIgnoreCase)) continue;
                    if (jobs.TryGetValue(t.Mission, out j) && j == job && (best == null || t.Order > best.Order)) best = t;
                }
                if (best == null) return false;
                if (best.Whole) down = best.Down; if (best.Marked) left = best.Marks.Count;
                return down >= 0 || left >= 0;
            }
        }

        // the newest objective still open in the tracked contract that isn't the one the telemetry already names; "" = none known
        public static string MainGoal(string kind, string title, string current) {
            lock (gate) {
                Job best = Pick(kind, title); if (best == null) return "";
                for (int i = best.Goals.Count - 1; i >= 0; i--) {
                    Goal g = best.Goals[i];
                    if (!g.Open || g.Text == "" || g.Text.IndexOf("~mission(", StringComparison.Ordinal) >= 0 || g.Text.StartsWith("OPTIONAL", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(g.Text, (current ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return g.Text;
                }
                return "";
            }
        }

        // reads what the game added since last time; a new or shorter file (the game was restarted) starts over
        public static void Poll(string path) {
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                byte[] head = new byte[160]; int hn = f.Read(head, 0, head.Length); string st = Encoding.UTF8.GetString(head, 0, hn);
                if (hn < head.Length) return;
                if (path != file || st != stamp || f.Length < pos) { Reset(); file = path; stamp = st; pos = Math.Max(0, f.Length - MaxCatchUp); }
                byte[] buf = null;
                while (pos < f.Length) {
                    int want = (int)Math.Min(MaxRead, f.Length - pos), got = 0, r; if (buf == null || buf.Length < want) buf = new byte[want];
                    f.Position = pos; while (got < want && (r = f.Read(buf, got, want - got)) > 0) got += r;
                    int end = got; while (end > 0 && buf[end - 1] != 10) end--;
                    if (end == 0) { if (got == MaxRead) { pos += got; continue; } return; }   // half a line: wait for the rest
                    foreach (string l in Encoding.UTF8.GetString(buf, 0, end).Split('\n')) Line(l.TrimEnd('\r'));
                    pos += end; if (got < want) return;
                }
            }
        }
        internal static void Watch(Func<bool> on) {
            string log = null; int asked = 0;
            while (on()) {
                try {
                    if (SecondScreen.Watching && LiveState.Connected) {
                        if (log == null || unchecked(Environment.TickCount - asked) > 10000) { asked = Environment.TickCount; string exe = ProcPath.Game(); log = exe == null ? null : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(exe)), "Game.log"); }
                        if (log != null && File.Exists(log)) Poll(log);
                    }
                } catch { }   // the log is a bonus: without it the panel shows what the telemetry sends
                Thread.Sleep(1000);
            }
        }
    }

    public static class LiveState {
        static readonly object gate = new object();
        static Dictionary<string, object> vehicle, weapons, actor, turret, perf;
        static int tVehicle, tWeapons, tActor, tPerf, tFrame;
        static readonly List<Dictionary<string, object>> events = new List<Dictionary<string, object>>();
        static readonly Dictionary<string, object> extra = new Dictionary<string, object>(); static readonly Dictionary<string, int> tExtra = new Dictionary<string, int>();
        public static volatile string Status = "Not connected";
        public static volatile bool Connected;

        // v223: the game sends the tracked contract's details once per change, then only a revision number, so the last
        // details are kept and put back into every frame that still tracks a contract (a page can connect at any time)
        static Dictionary<string, object> contract;
        internal static void KeepContract(Dictionary<string, object> a, ref Dictionary<string, object> last) {
            object v; Dictionary<string, object> state = a.TryGetValue("state", out v) ? v as Dictionary<string, object> : null;
            Dictionary<string, object> tc = state != null && state.TryGetValue("tracked_contract", out v) ? v as Dictionary<string, object> : null;
            if (tc == null) return;
            Dictionary<string, object> det = tc.TryGetValue("details", out v) ? v as Dictionary<string, object> : null;
            if (det != null) last = det; else if (last != null) tc["details"] = last;
        }

        static Dictionary<string, object> Sub(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }
        static string Str(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as string ?? "" : ""; }
        internal static string ContractMain(Dictionary<string, object> a) {
            Dictionary<string, object> det = Sub(Sub(Sub(a, "state"), "tracked_contract"), "details");
            return det == null ? "" : ContractLog.MainGoal(Str(det, "contract_id"), Str(det, "title"), Str(Sub(det, "current_objective"), "text"));
        }

        internal static Dictionary<string, object> ContractHostiles(Dictionary<string, object> a) {
            Dictionary<string, object> det = Sub(Sub(Sub(a, "state"), "tracked_contract"), "details"); int down, left;
            if (det == null || !ContractLog.Hostiles(Str(det, "contract_id"), Str(det, "title"), Str(Sub(det, "current_objective"), "text"), out down, out left)) return null;
            Dictionary<string, object> r = new Dictionary<string, object>(); if (down >= 0) r["down"] = (long)down; if (left >= 0) r["left"] = (long)left; return r;
        }

        public static void OnMessage(Dictionary<string, object> m) {
            int now = Environment.TickCount;
            lock (gate) {
                object v;
                tFrame = now;
                if (m.TryGetValue("vehicle", out v)) { vehicle = (Dictionary<string, object>)v; tVehicle = now; }
                if (m.TryGetValue("weapons", out v)) { weapons = (Dictionary<string, object>)v; tWeapons = now; }
                if (m.TryGetValue("actor", out v)) { actor = (Dictionary<string, object>)v; KeepContract(actor, ref contract); tActor = now; }
                if (m.TryGetValue("turret", out v)) turret = (Dictionary<string, object>)v;
                // v173: frame kinds a newer game sends that we don't know yet - kept by name, passed to the page as they are
                foreach (KeyValuePair<string, object> kv in m) {
                    if (kv.Key == "vehicle" || kv.Key == "weapons" || kv.Key == "actor" || kv.Key == "turret" || kv.Key == "events" || kv.Key == "force_feedback") continue;   // force feedback: many frames a second, nothing to show
                    extra[kv.Key] = kv.Value; tExtra[kv.Key] = now;
                }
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
        // System Monitor numbers (FPS, CPU/GPU load, temperatures, memory, watts), pushed from the UI thread
        public static void SetPerf(Dictionary<string, object> p) { lock (gate) { perf = p; tPerf = Environment.TickCount; } }

        static bool Fresh(int t, int ms) { return t != 0 && unchecked(Environment.TickCount - t) < ms; }
        // v160: the game is sending the player's own data = spawned into the universe (not the menu or a loading screen)
        public static bool ActorFresh(int ms) { lock (gate) return Connected && Fresh(tActor, ms); }
        public static string Json() {
            StringBuilder sb = new StringBuilder(2048);
            Dictionary<string, object> o = new Dictionary<string, object>();
            lock (gate) {
                o["connected"] = Connected && Fresh(tFrame, 3000);
                o["status"] = Status;
                // a frame kind the game stops sending (e.g. the vehicle once you leave the seat) drops out after a few seconds
                if (Fresh(tVehicle, 2500)) o["vehicle"] = vehicle;
                if (Fresh(tWeapons, 2500)) o["weapons"] = weapons;
                if (Fresh(tActor, 4000)) { o["actor"] = actor; string main = ContractMain(actor); if (main != "") o["contract_main"] = main; Dictionary<string, object> hc = ContractHostiles(actor); if (hc != null) o["contract_hostiles"] = hc; }
                if (turret != null && Fresh(tFrame, 3000)) o["turret"] = turret;
                if (Fresh(tPerf, 5000)) o["perf"] = perf;
                foreach (KeyValuePair<string, object> kv in extra) if (!o.ContainsKey(kv.Key) && Fresh(tExtra[kv.Key], 4000)) o[kv.Key] = kv.Value;
                o["schema"] = TelemetrySchema.Source;
                o["events"] = new List<Dictionary<string, object>>(events);
                o["time"] = DateTime.Now.ToString("HH:mm:ss");
                o["version"] = SecondScreen.Version;
                o["layouts"] = SecondScreen.LayoutsStamp;   // v171: changes when a Screen Designer layout is saved -> pages reload into it
                TelemetrySchema.Json(sb, o);
            }
            return sb.ToString();
        }
    }

    // A tiny hand-rolled HTTP/2 (h2c, prior knowledge) client that makes ONE gRPC server-streaming call and hands every
    // decoded message to LiveState. Reconnects on its own while Run is true.
    // v185 (Star Citizen 5.0): game actions by name (TriggerGameAction) - what the Controls buttons use when the game
    // allows it, so they need no key bind and Star Citizen needn't be the active window. Needs the user.cfg CVar
    // server.game.telemetry.trigger.actions.enabled = 1 (Telemetry.TrigVar). The list of actions comes from the game
    // (ListTriggerableActions, cached for a minute); anything else falls back to pressing keys.
    public static class GameActions {
        static readonly object gate = new object(); internal static HashSet<string> names; static DateTime fetched;
        public static HashSet<string> Names(string pass) {
            lock (gate) {
                if (names != null && (DateTime.UtcNow - fetched).TotalSeconds < (names.Count > 0 ? 60 : 10)) return names;
                HashSet<string> h = new HashSet<string>();
                byte[] m = GrpcStream.Unary("ListTriggerableActions", new byte[0], pass, 2000);
                if (m != null) foreach (byte[] a in Fields(m, 1)) { byte[] n = Fields(a, 1).Count > 0 ? Fields(a, 1)[0] : null; if (n != null) h.Add(Encoding.UTF8.GetString(n)); }
                names = h; fetched = DateTime.UtcNow; return h;
            }
        }
        // "" = done, null = can't trigger it this way (press the key instead), else why the game refused
        public static string Trigger(string action, Func<string> passSource) {
            if (string.IsNullOrEmpty(action)) return null;
            string pass = null; try { if (passSource != null) pass = passSource(); } catch { }
            if (!Names(pass).Contains(action)) return null;
            byte[] n = Encoding.UTF8.GetBytes(action); List<byte> req = new List<byte>(); req.Add(0x0A); Varint(req, n.Length); req.AddRange(n);
            byte[] m = GrpcStream.Unary("TriggerGameAction", req.ToArray(), pass, 2000);
            if (m == null) return null;   // e.g. game actions are off in the game's settings
            int st = StatusOf(m);
            if (st == 1) return "";
            if (st == 3) return "not available in this seat";
            if (st == 4) return "pressed too quickly";
            if (st == 7) return "the game is blocking it right now";
            return null;   // unknown action / failed: try the key
        }
        public static int StatusOf(byte[] m) { int i = 0; while (i < m.Length) { int key = (int)Var(m, ref i); if (key == 8) return (int)Var(m, ref i); if (!Skip(m, ref i, key & 7)) break; } return 0; }
        static void Varint(List<byte> b, int v) { while (v >= 0x80) { b.Add((byte)(v | 0x80)); v >>= 7; } b.Add((byte)v); }
        static long Var(byte[] b, ref int i) { long r = 0; int sh = 0; while (i < b.Length) { byte x = b[i++]; r |= (long)(x & 0x7F) << sh; if (x < 0x80) break; sh += 7; } return r; }
        static bool Skip(byte[] b, ref int i, int wire) {
            if (wire == 0) { Var(b, ref i); return true; } if (wire == 1) { i += 8; return true; } if (wire == 5) { i += 4; return true; }
            if (wire == 2) { long l = Var(b, ref i); if (l < 0 || l > b.Length - i) return false; i += (int)l; return true; } return false;
        }
        // every length-delimited field number f in a message
        public static List<byte[]> Fields(byte[] m, int f) {
            List<byte[]> r = new List<byte[]>(); int i = 0;
            while (i < m.Length) {
                int key = (int)Var(m, ref i);
                if ((key & 7) == 2) { long l = Var(m, ref i); if (l < 0 || l > m.Length - i) break; if ((key >> 3) == f) { byte[] x = new byte[l]; Array.Copy(m, i, x, 0, l); r.Add(x); } i += (int)l; }
                else if (!Skip(m, ref i, key & 7)) break;
            }
            return r;
        }
    }

    public static class GrpcStream {
        public const string Host = "127.0.0.1"; internal static int Port = 2942;   // tests use a free port
        const string Path = "/sc.game.telemetry.v1.GameTelemetryService/TelemetryStream";
        static Thread thread; static volatile bool run; static volatile int gen;
        public static bool Running { get { return run; } }
        // v146: a generation number, so a quick Stop + Start (second screen and voice alerts share this stream) can't leave
        // the old thread running next to the new one
        static bool Live(int g) { return run && g == gen; }
        public static void Start() { if (run) return; run = true; int g = ++gen; thread = new Thread(delegate () { Loop(g); }) { IsBackground = true, Name = "StarMaster telemetry" }; thread.Start(); }
        public static void Stop() { run = false; }

        static void Loop(int g) {
            while (Live(g)) {
                TelemetrySchema.EnsureFromGame();   // v173: read the running game build's layouts (once per build)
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
        static void Lit(List<byte> blk, byte prefix, string value) {   // HPACK literal value (no Huffman)
            byte[] v = Encoding.ASCII.GetBytes(value); blk.Add(prefix); HInt(blk, v.Length); blk.AddRange(v);
        }
        static void HInt(List<byte> blk, int n) {   // HPACK integer with a 7-bit prefix (H bit 0)
            if (n < 127) { blk.Add((byte)n); return; }
            blk.Add(127); n -= 127; while (n >= 128) { blk.Add((byte)(n % 128 + 128)); n /= 128; } blk.Add((byte)n);
        }
        // v181 (5.0): the passphrase the game wants ("authorization: Bearer <it>"); set by MainWindow (running channel's user.cfg)
        public static Func<string> PassSource;
        // a trailers-only answer (no data) = the game refused the call; grpc-status read when it is sent as plain text
        public static string Refusal(byte[] blk, int off, int len, bool havePass) {
            int code = -1; byte[] key = Encoding.ASCII.GetBytes("grpc-status");
            for (int i = off; i + key.Length + 2 <= off + len; i++) {
                int k = 0; while (k < key.Length && blk[i + k] == key[k]) k++;
                if (k < key.Length) continue;
                int p = i + key.Length, l = blk[p]; if ((l & 0x80) != 0 || l < 1 || l > 2 || p + 1 + l > off + len) break;
                int v = 0; for (int j = 0; j < l; j++) { int d = blk[p + 1 + j] - '0'; if (d < 0 || d > 9) { v = -1; break; } v = v * 10 + d; }
                code = v; break;
            }
            if (code == 16 || (code < 0 && havePass)) return havePass ? "the game refused StarMaster's passphrase - switch Game telemetry off and on in StarMaster, then restart the game" : "the game wants a passphrase - switch Game telemetry off and on in StarMaster, then restart the game";
            if (code == 14) return "the game has no passphrase yet";
            if (code == 8) return "too many wrong passphrases - retrying";
            if (code < 0) return "the game wants a passphrase - switch Game telemetry off and on in StarMaster, then restart the game";
            return "the game ended the stream (gRPC status " + code + ")";
        }
        // the game's messages are a few KB; anything far beyond that means the stream is broken, so start over instead of buffering it
        const int MaxMessage = 4 << 20;
        static IOException Unreadable() { return new IOException("the game sent something StarMaster can't read"); }
        static void ReadExact(Stream s, byte[] buf, int n) { int got = 0; while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) throw new IOException("connection closed"); got += r; } }

        // Only the game gets the passphrase: any program can listen on this port while the game doesn't. True = the game, false = another
        // program, null = Windows doesn't say. Asked per connection, so it can't change hands in between.
        internal static string GameProcess = "StarCitizen";   // tests stand in for the game
        static bool? ToGame(TcpClient tc) {
            try {
                int pid = OwnerOf(((IPEndPoint)tc.Client.RemoteEndPoint).Port, ((IPEndPoint)tc.Client.LocalEndPoint).Port); if (pid <= 0) return null;
                string exe = ProcPath.Of(pid); if (string.IsNullOrEmpty(exe)) return null;
                return string.Equals(System.IO.Path.GetFileNameWithoutExtension(exe), GameProcess, StringComparison.OrdinalIgnoreCase);
            } catch { return null; }
        }
        [System.Runtime.InteropServices.DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(byte[] table, ref int size, bool order, int family, int kind, int reserved);
        internal static Func<int, int, int> OwnerOf = Owner;   // tests answer for Windows
        // the process at the other end of our connection: the row whose own port is the server's and whose remote port is ours
        static int Owner(int server, int ours) {
            int size = 32768;
            for (int tries = 0; tries < 5; tries++) {
                byte[] t = new byte[size]; int e = GetExtendedTcpTable(t, ref size, false, 2, 5, 0);   // IPv4, every state, with process ids
                if (e == 122) { size += 4096; continue; } if (e != 0) return 0;   // 122 = the table grew
                int n = BitConverter.ToInt32(t, 0);
                for (int i = 0, o = 4; i < n && o + 24 <= t.Length; i++, o += 24) if ((t[o + 8] << 8 | t[o + 9]) == server && (t[o + 16] << 8 | t[o + 17]) == ours) return BitConverter.ToInt32(t, o + 20);
                return 0;
            }
            return 0;
        }

        static void RunOnce(int g) {
            using (TcpClient tc = new TcpClient()) {
                IAsyncResult ar = tc.BeginConnect(Host, Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(2000)) throw new IOException("telemetry service not running - is the game open with telemetry on?");
                tc.EndConnect(ar); tc.NoDelay = true; tc.ReceiveTimeout = 10000;
                NetworkStream s = tc.GetStream();
                object wlock = new object();
                bool? game = ToGame(tc); if (game == false) throw new IOException("another program is using the game's telemetry port");
                string pass = null; try { if (game == true && PassSource != null) pass = PassSource(); } catch { }
                bool gotData = false;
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
                    if (!string.IsNullOrEmpty(pass)) { blk.Add(0x0F); Lit(blk, 0x08, "Bearer " + pass); }   // authorization = static 23: 0x0F 0x08, literal not indexed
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
                    if (len > MaxMessage + 5) throw Unreadable();
                    if (len > payload.Length) payload = new byte[len];
                    ReadExact(s, payload, len);
                    if (type == 0 && sid == 1) {   // DATA
                        int off = 0, n = len;
                        if ((flags & 0x8) != 0) { int pad = payload[0]; off = 1; n = len - 1 - pad; }
                        acc.Write(payload, off, n); consumed += len; gotData = true;
                        if (!Live(g)) return;   // stopped (or restarted) while blocked in a read: drop the frame
                        Drain(acc);
                        if (consumed > (8 << 20)) { lock (wlock) { Frame(s, 8, 0, 0, U32((int)consumed)); Frame(s, 8, 0, 1, U32((int)consumed)); s.Flush(); } consumed = 0; }
                        if ((flags & 0x1) != 0) throw new IOException("the game ended the stream");
                    } else if (type == 1 || type == 9) {   // HEADERS / CONTINUATION (response headers, or trailers = the end)
                        if ((flags & 0x1) != 0 && sid == 1) throw new IOException(gotData ? "the game ended the stream" : Refusal(payload, 0, len, !string.IsNullOrEmpty(pass)));
                    } else if (type == 4) {   // SETTINGS
                        if ((flags & 0x1) == 0) lock (wlock) { Frame(s, 4, 0x1, 0, null); s.Flush(); }
                    } else if (type == 6) {   // PING
                        if ((flags & 0x1) == 0) { byte[] p8 = new byte[8]; Array.Copy(payload, p8, 8); lock (wlock) { Frame(s, 6, 0x1, 0, p8); s.Flush(); } }
                    } else if (type == 7) throw new IOException("the game closed the connection");   // GOAWAY
                    else if (type == 3 && sid == 1) throw new IOException("the game reset the stream");   // RST_STREAM
                }
            }
        }
        // v185 (5.0): one unary call (ListTriggerableActions / TriggerGameAction) on its own connection. Returns the
        // response message (without the 5-byte gRPC prefix), or null when the call failed or returned no message.
        public static byte[] Unary(string method, byte[] request, string pass, int timeoutMs) {
            try {
                using (TcpClient tc = new TcpClient()) {
                    IAsyncResult ar = tc.BeginConnect(Host, Port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(1000)) return null;
                    tc.EndConnect(ar); tc.NoDelay = true; tc.ReceiveTimeout = timeoutMs; tc.SendTimeout = timeoutMs;
                    bool? game = ToGame(tc); if (game == false) return null; if (game == null) pass = null;
                    NetworkStream s = tc.GetStream();
                    byte[] pre = Encoding.ASCII.GetBytes("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"); s.Write(pre, 0, pre.Length);
                    Frame(s, 4, 0, 0, new byte[] { 0, 2, 0, 0, 0, 0 });
                    List<byte> blk = new List<byte>();
                    blk.Add(0x83); blk.Add(0x86);
                    Lit(blk, 0x04, "/sc.game.telemetry.v1.GameTelemetryService/" + method);
                    Lit(blk, 0x01, Host + ":" + Port);
                    blk.Add(0x0F); blk.Add(0x10); byte[] ct = Encoding.ASCII.GetBytes("application/grpc"); blk.Add((byte)ct.Length); blk.AddRange(ct);
                    blk.Add(0x00); blk.Add(2); blk.AddRange(Encoding.ASCII.GetBytes("te")); blk.Add(8); blk.AddRange(Encoding.ASCII.GetBytes("trailers"));
                    if (!string.IsNullOrEmpty(pass)) { blk.Add(0x0F); Lit(blk, 0x08, "Bearer " + pass); }
                    Frame(s, 1, 0x4, 1, blk.ToArray());
                    byte[] body = new byte[5 + request.Length]; int rl = request.Length;
                    body[1] = (byte)(rl >> 24); body[2] = (byte)(rl >> 16); body[3] = (byte)(rl >> 8); body[4] = (byte)rl; Array.Copy(request, 0, body, 5, rl);
                    Frame(s, 0, 0x1, 1, body); s.Flush();
                    MemoryStream data = new MemoryStream(); byte[] hdr = new byte[9]; byte[] payload = new byte[16384];
                    DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    while (DateTime.UtcNow < end) {
                        ReadExact(s, hdr, 9);
                        int len = (hdr[0] << 16) | (hdr[1] << 8) | hdr[2]; byte type = hdr[3], flags = hdr[4];
                        int sid = ((hdr[5] & 0x7F) << 24) | (hdr[6] << 16) | (hdr[7] << 8) | hdr[8];
                        if (len > MaxMessage + 5) throw Unreadable();
                        if (len > payload.Length) payload = new byte[len];
                        ReadExact(s, payload, len);
                        if (type == 0 && sid == 1) { int off = 0, n = len; if ((flags & 0x8) != 0) { off = 1; n = len - 1 - payload[0]; } data.Write(payload, off, n); if (data.Length > MaxMessage + 5) return null; if ((flags & 0x1) != 0) break; }
                        else if ((type == 1 || type == 9) && sid == 1 && (flags & 0x1) != 0) break;   // trailers = the end
                        else if (type == 4 && (flags & 0x1) == 0) { Frame(s, 4, 0x1, 0, null); s.Flush(); }
                        else if (type == 7 || (type == 3 && sid == 1)) return null;
                    }
                    byte[] d = data.ToArray();
                    if (d.Length < 5 || d[0] != 0) return null;
                    int ml = (d[1] << 24) | (d[2] << 16) | (d[3] << 8) | d[4];
                    if (ml < 0 || ml > d.Length - 5) return null;
                    byte[] m = new byte[ml]; Array.Copy(d, 5, m, 0, ml); return m;
                }
            } catch { return null; }
        }
        // pull every complete gRPC message (1 byte compressed flag + 4 byte length + protobuf) out of the buffer
        static void Drain(MemoryStream acc) {
            byte[] b = acc.GetBuffer(); int len = (int)acc.Length, p = 0;
            while (len - p >= 5) {
                int mlen = (b[p + 1] << 24) | (b[p + 2] << 16) | (b[p + 3] << 8) | b[p + 4];
                if (mlen < 0 || mlen > MaxMessage) throw Unreadable();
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

    // v229: on which networks the second screen answers. This PC always; Tailscale addresses only when they come in through the Tailscale
    // adapter; other private addresses only on a network the player has allowed, because every hotel or campus network has private addresses
    // too. (Windows' own private / public label is no help: many home networks are "public" there.) A network is known by the id Windows
    // gives it or by its router's hardware address, whichever matches, so one of them changing doesn't lock anyone out.
    public static class ScreenNets {
        public sealed class Net {
            public string Adapter = "", Name = "", Subnet = "", Gateway = "", Id, Router;   // Id / Router: null = not known
            public bool Tailscale, Virtual, Asked; public List<IPAddress> Own = new List<IPAddress>();
            public bool Known { get { return Id != null || Router != null; } }
            // what the allowed list holds. Address range and gateway are the same in countless homes: only for a network with nothing better
            public List<string> Keys() {
                List<string> k = new List<string>(); if (Id != null) k.Add("net:" + Id); if (Router != null) k.Add("router:" + Router);
                if (k.Count == 0 && Asked && Subnet != "") k.Add("range:" + Subnet + "@" + Gateway); return k;
            }
        }
        sealed class Entry { public string Name; public List<string> Keys; }
        static readonly object gate = new object();
        static volatile List<Entry> allowed;   // null = never set: the network this PC is on is allowed once
        static volatile List<Net> now; static volatile string refused; static int at, adoptUntil, eagerUntil, busy, asking, watching; static volatile bool again;
        public static Action Changed;   // the allowed list or the networks changed
        internal static Func<List<Net>> Adapters = ReadAdapters; internal static Action<List<Net>> Identify = AskWindows;   // tests replace them

        // ---- the allowed list, as config.txt keeps it: key,key=name;key=name ----
        public static string Text {
            get { List<Entry> l = allowed; if (l == null) return null; List<string> p = new List<string>(); foreach (Entry e in l) p.Add(string.Join(",", e.Keys.ToArray()) + "=" + e.Name); return string.Join(";", p.ToArray()); }
            set {
                List<Entry> l = new List<Entry>();
                foreach (string s in (value ?? "").Split(';')) {
                    int eq = s.IndexOf('='); List<string> k = new List<string>(); foreach (string x in (eq < 0 ? s : s.Substring(0, eq)).Split(',')) if (x.Trim() != "") k.Add(x.Trim());
                    if (k.Count > 0) l.Add(new Entry { Keys = k, Name = eq < 0 ? "" : s.Substring(eq + 1).Trim() });
                }
                allowed = value == null ? null : l;
            }
        }
        static string Plain(string name) { string n = System.Text.RegularExpressions.Regex.Replace(name ?? "", @"[^\w \-.()']", "_").Trim(); return n.Length > 60 ? n.Substring(0, 60) : n; }
        static bool Match(Entry e, List<string> keys) { foreach (string k in keys) if (e.Keys.Contains(k)) return true; return false; }
        static bool IsAllowed(Net n) { List<Entry> l = allowed; if (l != null) { List<string> k = n.Keys(); foreach (Entry e in l) if (Match(e, k)) return true; } return false; }
        public static void Allow(Net n) { lock (gate) Add(n); Tell(); }
        static void Add(Net n) {
            List<string> k = n.Keys(); if (k.Count == 0) return;
            List<Entry> l = new List<Entry>(); foreach (Entry e in allowed ?? new List<Entry>()) if (!Match(e, k)) l.Add(e); else foreach (string x in e.Keys) if (!k.Contains(x)) k.Add(x);
            l.Add(new Entry { Name = Plain(n.Name), Keys = k }); allowed = l;
        }
        // keeps only the networks this PC is on now
        public static int Others { get { List<Entry> l = allowed; int n = 0; if (l != null && now != null) foreach (Entry e in l) if (!Here(e)) n++; return n; } }
        static bool Here(Entry e) { List<Net> l = now; if (l != null) foreach (Net n in l) if (Match(e, n.Keys())) return true; return false; }
        public static void ForgetOthers() { lock (gate) { if (allowed == null || now == null) return; List<Entry> l = new List<Entry>(); foreach (Entry e in allowed) if (Here(e)) l.Add(e); allowed = l; } Tell(); }
        static void Tell() { Action c = Changed; if (c != null) c(); }

        // ---- may this address connect? ----
        static IPAddress V4(IPAddress a) { return a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a; }
        static bool Same(IPAddress a, IPAddress b) {
            byte[] x = a.GetAddressBytes(), y = b.GetAddressBytes(); if (x.Length != y.Length) return false; for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return x.Length == 4 || !a.IsIPv6LinkLocal || a.ScopeId == 0 || b.ScopeId == 0 || a.ScopeId == b.ScopeId;
        }
        public static bool TailscaleRange(IPAddress a) {   // 100.64.0.0/10 and fd7a:115c:a1e0::/48
            byte[] b = V4(a).GetAddressBytes(); if (b.Length == 4) return b[0] == 100 && (b[1] & 0xC0) == 64;
            return b[0] == 0xFD && b[1] == 0x7A && b[2] == 0x11 && b[3] == 0x5C && b[4] == 0xA1 && b[5] == 0xE0;
        }
        // peer = who asks, local = the address of this PC it came to. Never waits: what isn't known yet is refused and looked up beside it.
        public static bool May(IPAddress peer, IPAddress local) {
            peer = V4(peer); local = V4(local);
            if (IPAddress.IsLoopback(peer) || Same(peer, local)) return true;   // this PC, also under its own network address
            if (!SecondScreen.LocalPeer(peer)) return false;
            Look(); Net n = null; List<Net> l = now; if (l != null) foreach (Net x in l) foreach (IPAddress o in x.Own) if (Same(o, local)) n = x;
            if (n == null) { Look(1000); return false; }
            if (n.Tailscale || TailscaleRange(peer)) return n.Tailscale && TailscaleRange(peer);
            if (IsAllowed(n)) return true;
            refused = n.Adapter; return false;
        }
        // the network to ask the player about: one a device was refused on, else one with a router. null = nothing to ask
        public static Net Blocked() {
            List<Net> l = now; if (l == null) return null; Net first = null;
            foreach (Net n in l) { if (n.Tailscale || n.Keys().Count == 0 || IsAllowed(n)) continue; if (n.Adapter == refused) return n; if (first == null && n.Gateway != "") first = n; }
            return first;
        }

        // ---- looking ----
        static bool Before(int t) { return t != 0 && unchecked(Environment.TickCount - t) < 0; }
        static bool Unsettled { get { if (allowed == null || Before(adoptUntil) || Before(eagerUntil)) return true; List<Net> l = now; if (l != null) foreach (Net n in l) if (!n.Tailscale && n.Gateway != "" && !n.Known) return true; return false; } }
        // looks again in the background when the last look is too old: sooner while something isn't known yet
        public static void Look() { Look(Unsettled ? 2000 : 10000); }
        static void Look(int age) { if (now == null || at == 0 || unchecked(Environment.TickCount - at) >= age) Refresh(); }
        public static void Watch() {
            if (Interlocked.Exchange(ref watching, 1) == 0) System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += delegate { eagerUntil = Later(30000); if (SecondScreen.Running) Refresh(); };
            Look();
        }
        static int Later(int ms) { return unchecked(Environment.TickCount + ms) | 1; }
        // the player switched the second screen on: the network this PC is on now is allowed
        public static void AllowCurrent() { lock (gate) { if (allowed == null) allowed = new List<Entry>(); adoptUntil = Later(60000); } Refresh(); }
        static void Refresh() {
            again = true; if (Interlocked.Exchange(ref busy, 1) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate { try { while (again) { again = false; Run(); at = Environment.TickCount | 1; } } catch { } finally { at = Environment.TickCount | 1; busy = 0; } });
        }
        static string Places(List<Net> l) { List<string> p = new List<string>(); foreach (Net n in l) foreach (IPAddress a in n.Own) p.Add(n.Adapter + n.Gateway + a); p.Sort(StringComparer.Ordinal); return string.Join(" ", p.ToArray()); }
        static readonly object running = new object();
        internal static void Run() { lock (running) RunOnce(); }
        static void RunOnce() {
            List<Net> l = Adapters(), old = now;
            if (old == null || Places(old) != Places(l)) now = l;   // moved: what was known about the old network ends here, Tailscale works at once
            List<Net> full = new List<Net>(); foreach (Net n in l) full.Add(new Net { Adapter = n.Adapter, Name = n.Name, Subnet = n.Subnet, Gateway = n.Gateway, Tailscale = n.Tailscale, Virtual = n.Virtual, Own = n.Own });
            Identify(full); foreach (Net n in full) n.Asked = true;
            if (Places(Adapters()) != Places(l)) { again = true; return; }   // moved while asking: the answers may be the next network's
            bool changed = false;
            lock (gate) {
                if (allowed == null || Before(adoptUntil)) foreach (Net n in full) if (!n.Tailscale && !n.Virtual && n.Gateway != "" && n.Known) { adoptUntil = 0; if (!IsAllowed(n)) { Add(n); changed = true; } }
                // an allowed network known by one of the two learns the other
                foreach (Net n in full) if (n.Known && IsAllowed(n)) foreach (Entry e in allowed) if (Match(e, n.Keys())) {
                    if (n.Id != null && !e.Keys.Exists(delegate (string k) { return k.StartsWith("net:"); }) || n.Router != null && !e.Keys.Exists(delegate (string k) { return k.StartsWith("router:"); })) { Add(n); changed = true; } break; }
                now = full;
            }
            if (changed) Tell();
        }
        internal static bool Looking { get { return busy != 0; } }
        internal static void Reset() { lock (gate) { allowed = null; now = null; refused = null; at = adoptUntil = eagerUntil = 0; Changed = null; } }

        // ---- this PC's adapters and what Windows knows about their networks; none of it needs admin rights ----
        internal static List<Net> ReadAdapters() {
            List<Net> l = new List<Net>();
            foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                try {
                    Net n = new Net { Adapter = ni.Id.Trim('{', '}').ToLowerInvariant(), Name = ni.Name, Tailscale = ni.Name.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0 || ni.Description.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0 };
                    n.Virtual = (int)ni.NetworkInterfaceType == 53 || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Ppp || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Tunnel;   // a VPN: never the home network
                    System.Net.NetworkInformation.IPInterfaceProperties p = ni.GetIPProperties();
                    foreach (System.Net.NetworkInformation.UnicastIPAddressInformation u in p.UnicastAddresses) { n.Own.Add(u.Address); if (n.Subnet == "" && u.Address.AddressFamily == AddressFamily.InterNetwork) n.Subnet = Range(u.Address, u.IPv4Mask); }
                    foreach (System.Net.NetworkInformation.GatewayIPAddressInformation g in p.GatewayAddresses) if (!g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any) && (n.Gateway == "" || n.Gateway.IndexOf(':') >= 0)) n.Gateway = g.Address.ToString();
                    l.Add(n);
                } catch { }   // an adapter that is just going away
            }
            return l;
        }
        internal static string Range(IPAddress a, IPAddress mask) { byte[] b = a.GetAddressBytes(), m = mask.GetAddressBytes(); int bits = 0; for (int i = 0; i < 4; i++) { b[i] &= m[i]; for (int v = m[i]; v != 0; v >>= 1) bits += v & 1; } return new IPAddress(b) + "/" + bits; }

        [System.Runtime.InteropServices.DllImport("iphlpapi.dll")] static extern int SendARP(uint ip, uint source, byte[] mac, ref int size);
        internal static void AskWindows(List<Net> l) {
            foreach (Net n in l) try {
                IPAddress g; if (n.Tailscale || !IPAddress.TryParse(n.Gateway, out g) || g.AddressFamily != AddressFamily.InterNetwork) continue;
                byte[] mac = new byte[8]; int size = mac.Length; if (SendARP(BitConverter.ToUInt32(g.GetAddressBytes(), 0), 0, mac, ref size) != 0 || size != 6) continue;
                string m = BitConverter.ToString(mac, 0, 6).Replace("-", "").ToLowerInvariant(); if (m != "000000000000") n.Router = m;
            } catch { }
            // Windows' Network List Manager: only on a thread of this kind does it say whether it really knows the network. It gets five
            // seconds; while an earlier question is still open it isn't asked again.
            if (Interlocked.Exchange(ref asking, 1) != 0) return;
            Dictionary<string, string[]> found = null; Thread t = new Thread(delegate () { try { found = Windows(); } catch { } finally { asking = 0; } }) { IsBackground = true, Name = "StarMaster networks" };
            t.SetApartmentState(ApartmentState.STA); t.Start(); if (!t.Join(5000) || found == null) return;
            foreach (Net n in l) { string[] w; if (n.Gateway == "" || !found.TryGetValue(n.Adapter, out w)) continue; n.Id = w[0]; if (w[1] != "") n.Name = w[1]; }
        }
        // adapter -> the id and name of its network. A network Windows hasn't identified shares its id with others, so it is left out
        static Dictionary<string, string[]> Windows() {
            Dictionary<string, string[]> d = new Dictionary<string, string[]>(); IConnections all = (IConnections)((IManager)new Manager()).GetNetworkConnections(); IConnection c; int got;
            while (all.Next(1, out c, out got) == 0 && got == 1) {
                INetwork n = c.GetNetwork(); object kind = null; if (((IBag)n).Read("NA_NetworkClass", ref kind, IntPtr.Zero) != 0 || !(kind is int || kind is uint) || Convert.ToInt32(kind) != 2) continue;
                d[c.GetAdapterId().ToString()] = new[] { n.GetNetworkId().ToString(), n.GetName() ?? "" };
            }
            return d;
        }
        // netlistmgr.h, as far as the methods used here
        const System.Runtime.InteropServices.UnmanagedType Unk = System.Runtime.InteropServices.UnmanagedType.IUnknown, Bstr = System.Runtime.InteropServices.UnmanagedType.BStr;
        const System.Runtime.InteropServices.ComInterfaceType Dual = System.Runtime.InteropServices.ComInterfaceType.InterfaceIsDual;
        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")] class Manager { }
        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), System.Runtime.InteropServices.InterfaceType(Dual)]
        interface IManager { [return: System.Runtime.InteropServices.MarshalAs(Unk)] object GetNetworks(int which); [return: System.Runtime.InteropServices.MarshalAs(Unk)] object GetNetwork(Guid id); [return: System.Runtime.InteropServices.MarshalAs(Unk)] object GetNetworkConnections(); }
        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), System.Runtime.InteropServices.InterfaceType(Dual)]
        interface IConnections { [return: System.Runtime.InteropServices.MarshalAs(Unk)] object NewEnum(); [System.Runtime.InteropServices.PreserveSig] int Next(int n, out IConnection c, out int got); }
        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), System.Runtime.InteropServices.InterfaceType(Dual)]
        interface IConnection { INetwork GetNetwork(); bool OnInternet(); bool Connected(); int GetConnectivity(); Guid GetConnectionId(); Guid GetAdapterId(); }
        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), System.Runtime.InteropServices.InterfaceType(Dual)]
        interface INetwork { [return: System.Runtime.InteropServices.MarshalAs(Bstr)] string GetName(); void SetName([System.Runtime.InteropServices.MarshalAs(Bstr)] string s); [return: System.Runtime.InteropServices.MarshalAs(Bstr)] string GetDescription(); void SetDescription([System.Runtime.InteropServices.MarshalAs(Bstr)] string s); Guid GetNetworkId(); }
        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("55272A00-42CB-11CE-8135-00AA004BB851"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
        interface IBag { [System.Runtime.InteropServices.PreserveSig] int Read([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string name, ref object value, IntPtr log); }
    }

    // The web server the second screen / iPad opens: GET / (the page), /api/state (JSON), /api/stream (live, Server-Sent
    // Events). Reachable from allowed networks + Tailscale only (`ScreenNets`). Served by http.sys (HttpListener) since v116. Listening
    // without admin rights needs Windows' permission for this address (a URL reservation), which the one-time setup makes.

    public static class SecondScreen {
        public static int Port = 8420;
        public static string Host = "+";   // tests use localhost (no reservation needed)
        public static string Code = "";
        public static string Page = "";
        public static string Version = "";   // the app version; the page reloads itself when it changes (v110)
        // v116: served by Windows' own HTTP server (http.sys, HttpListener) instead of our own TcpListener. A socket
        // our process opens makes Windows ask "allow this app?" on every update whatever rules exist (proven on the
        // owner's PC: even an allow-everything program rule still got a prompt + a Query User block rule); http.sys
        // owns the socket in the kernel (the System process), so no app prompt is possible - a port rule lets it in.
        static HttpListener listener; static volatile bool run; static int lastHit;
        public static volatile string Error;
        public static Func<string, string> Press;   // v119: POST /api/press?id=<RemoteAction.Id> -> null = pressed, else why not
        public static Func<string> Keys;   // v130: GET /api/keys -> {"<id>":{"k":"R Alt + L","ok":true},...} for the Controls buttons
        public static Func<string, string> Names;   // v141: GET /api/names?c=<class>,<class> -> {"<class>":{"n":"Deadbolt IV Cannon","s":"Deadbolt-4"},...}
        public static Func<string> Theme;   // v200: GET /api/theme -> the active theme's name and colours, for the binding editor
        public static Action UpdateRequested;
        // v171: Screen Designer layouts - one JSON object {"<screen>": layout, ...} in screens.json next to the exe
        public static string LayoutsPath;
        public const int MaxLayouts = 1024 * 1024;   // v174: 1 MB (was 256 KB) - imported VerseMFD panels live here too
        static readonly object layoutsLock = new object();
        static string layoutsStamp = "0";
        public static string LayoutsStamp { get { return layoutsStamp; } }
        public static void InitLayouts(string path) {
            LayoutsPath = path;
            try { if (File.Exists(path)) layoutsStamp = File.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture); } catch { }
        }
        public static string ReadLayouts() {
            lock (layoutsLock) {
                try { string p = LayoutsPath; if (p != null && File.Exists(p)) { string s = File.ReadAllText(p, Encoding.UTF8); if (JsonCheck.IsObject(s)) return s; } } catch { }
                return "{}";
            }
        }
        // null = saved, else why not. Written to a temp file first so a crash can't leave half a file.
        public static string SaveLayouts(string json) {
            if (json == null || json.Length > MaxLayouts) return "too big";
            if (!JsonCheck.IsObject(json)) return "not a layout";
            lock (layoutsLock) {
                try {
                    string p = LayoutsPath; if (p == null) return "StarMaster can't save layouts";
                    string tmp = p + ".tmp"; File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (File.Exists(p)) File.Replace(tmp, p, null); else File.Move(tmp, p);
                    layoutsStamp = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
                    return null;
                } catch (Exception ex) { return ex.Message; }
            }
        }   // v112: GET /api/update from this PC only -> StarMaster checks for an update now
        public static bool Running { get { return run && listener != null; } }
        public static int Clients { get { return streams.Total; } }
        // someone's watching (an open live stream, or a request in the last 10 s) - the System Monitor keeps sampling for them
        public static bool Watching { get { return Clients > 0 || (lastHit != 0 && unchecked(Environment.TickCount - lastHit) < 10000); } }

        public static void Start() {
            if (run) return;
            try {
                listener = new HttpListener();
                listener.Prefixes.Add("http://" + Host + ":" + Port + "/");   // "+" = all addresses; has to match the setup's reservation exactly
                Limits(listener.TimeoutManager); ScreenNets.Watch(); listener.Start(); run = true; Error = null;
                Thread t = new Thread(AcceptLoop) { IsBackground = true, Name = "StarMaster second screen" }; t.Start();
                HttpListener mine = listener; new Thread(delegate () { ContractLog.Watch(delegate { return run && listener == mine; }); }) { IsBackground = true, Name = "StarMaster contract log" }.Start();
            } catch (Exception ex) { Error = Why(ex); try { if (listener != null) listener.Close(); } catch { } listener = null; run = false; }
        }
        public static void Stop() { run = false; try { if (listener != null) listener.Close(); } catch { } listener = null; }

        internal static Func<IPAddress, IPAddress, bool> May = ScreenNets.May;   // tests answer for other networks
        const string NoRight = "needs StarMaster's one-time setup (Overlay tab > CPU temp tile)";
        public static bool NeedsSetup { get { return !run && Error == NoRight; } }   // the CPU temp tile then offers the setup, even while the sensors work
        internal static string Why(Exception ex) {
            HttpListenerException h = ex as HttpListenerException;
            return h != null && h.ErrorCode == 5 ? NoRight : ex.Message;
        }
        // a connection that stops halfway doesn't stay open
        internal static void Limits(HttpListenerTimeoutManager t) { t.HeaderWait = TimeSpan.FromSeconds(10); t.EntityBody = TimeSpan.FromSeconds(30); t.DrainEntityBody = TimeSpan.FromSeconds(10); t.IdleConnection = TimeSpan.FromSeconds(30); t.MinSendBytesPerSecond = 1000; }
        // So many at once, and so many from one address: one device can't use up what the others need.
        internal sealed class Share {
            readonly int all, each; readonly Dictionary<IPAddress, int> by = new Dictionary<IPAddress, int>(); volatile int total;
            public Share(int all, int each) { this.all = all; this.each = each; }
            public int Total { get { return total; } }
            // one device has countless IPv6 addresses, but they share their first half
            internal static IPAddress Device(IPAddress a) { if (a.IsIPv4MappedToIPv6) return a.MapToIPv4(); byte[] b = a.GetAddressBytes(); if (b.Length == 4 || a.IsIPv6LinkLocal) return a; Array.Clear(b, 8, 8); return new IPAddress(b); }
            public bool Take(IPAddress a) { a = Device(a); lock (by) { int n; by.TryGetValue(a, out n); if (total >= all || n >= each) return false; by[a] = n + 1; total++; return true; } }
            public void Give(IPAddress a) { a = Device(a); lock (by) { int n = by[a] - 1; if (n == 0) by.Remove(a); else by[a] = n; total--; } }
        }
        // Live pages: far more than anyone has, as a closed tablet's connection can linger.
        internal static readonly Share streams = new Share(32, 8);
        // Requests that send something. A browser has at most 6 on the way to one server.
        internal static readonly Share bodies = new Share(16, 6);
        static void Busy(HttpListenerContext c, string why) {
            c.Response.Headers["Retry-After"] = "10"; if (c.Request.Url.AbsolutePath == "/api/stream") Send(c, 503, "text/plain", why); else Send(c, 503, "application/json", JsonMsg(why));
        }

        static void AcceptLoop() {
            HttpListener l = listener;
            while (run && l != null) {
                try { HttpListenerContext c = l.GetContext(); ThreadPool.QueueUserWorkItem(delegate { Handle(c); }); }
                catch { if (!run) return; Thread.Sleep(200); }
            }
        }
        static void Handle(HttpListenerContext c) {
            IPAddress from = null;
            try {
                if (c.Request.HasEntityBody) { IPAddress a = c.Request.RemoteEndPoint.Address; if (LocalPeer(a)) { if (!bodies.Take(a)) { Busy(c, "StarMaster is busy. Try again in a moment."); return; } from = a; } }
                Answer(c);
            } catch { try { c.Response.Abort(); } catch { } } finally { if (from != null) bodies.Give(from); }
        }
        static void Answer(HttpListenerContext c) {
            IPAddress peer = c.Request.RemoteEndPoint.Address;
            // never from the internet. Which of the rest may connect is up to ScreenNets, below.
            if (!LocalPeer(peer)) { c.Response.Abort(); return; }
            string path = c.Request.Url.AbsolutePath;
            c.Response.Headers["X-Frame-Options"] = "SAMEORIGIN"; c.Response.Headers["Content-Security-Policy"] = "frame-ancestors 'self'";   // every answer: no other site may show our pages inside its own
            // every request, pages and reads included: only under a name that is this PC's, so a page on another site can't use our answers
            if (!May(peer, c.Request.LocalEndPoint.Address)) { const string no = "This network isn't allowed yet. On the PC, open StarMaster's Telemetry tab and press Allow this network."; if (path.StartsWith("/api/")) Send(c, 403, "application/json", JsonMsg(no)); else { c.Response.Headers["Refresh"] = "10"; Send(c, 403, "text/plain", no); } return; }
            if (!HostOk(c.Request.UserHostName)) { if (path.StartsWith("/api/")) Send(c, 403, "application/json", JsonMsg("refused")); else Send(c, 403, "text/plain", "StarMaster doesn't know this address. Use one of the addresses on its Telemetry tab."); return; }
            if (path == "/api/press") { DoPress(c); return; }
            if (path == "/api/layouts" && c.Request.HttpMethod == "POST") { DoSaveLayouts(c); return; }
            // the binding editor's writes. POST has to be matched before the GET-only guard
            // below, the same reason /api/press and /api/layouts are up here.
            if (path == "/api/binds/save") { DoBindsSave(c); return; }
            if (path == "/api/binds/deploy") { DoBindsDeploy(c); return; }
            if (path == "/api/binds/photo") { DoBindsPhoto(c); return; }
            if (path == "/api/binds/photo-delete") { DoBindsPhotoDelete(c); return; }
            if (path.StartsWith("/api/editor/")) { DoEditor(c, path.Substring(12)); return; }
            if (c.Request.HttpMethod != "GET") { Send(c, 405, "text/plain", "GET only"); return; }
            lastHit = Environment.TickCount;
            if (path == "/" || path == "/index.html") { Send(c, 200, "text/html; charset=utf-8", Page.Replace("__SM_VERSION__", Version)); return; }
            if (path == "/favicon.ico") { Send(c, 204, "text/plain", ""); return; }
            if (path == "/editor") { c.Response.StatusCode = 302; c.Response.RedirectLocation = "/editor/"; c.Response.Close(); return; }
            if (path == "/editor/") { Send(c, 200, "text/html; charset=utf-8", EditorPage); return; }
            // the old binding editor, served from disk out of the bindings folder. Matched before
            // the /api/ guard because these are not API paths.
            if (path == "/binds" || path.StartsWith("/binds/")) { DoBinds(c, path); return; }
            if (!path.StartsWith("/api/")) { Send(c, 404, "text/plain", "not found"); return; }
            if (path == "/api/binds/status") { Send(c, 200, "application/json", BindsServer.StatusJson()); return; }
            if (path == "/api/binds/profile") { Send(c, 200, "application/json", BindsProfileJson()); return; }
            if (path == "/api/binds/check") { Send(c, 200, "application/json", BindsCheck.Json()); return; }
            if (path == "/api/binds/photos") { Send(c, 200, "application/json", BindsServer.PhotosJson()); return; }
            // v107: no pairing code (owner decision) - the page is only reachable from allowed networks and Tailscale
            if (path == "/api/update") {
                if (!IPAddress.IsLoopback(peer)) { Send(c, 403, "application/json", "{\"error\":\"only from this PC\"}"); return; }
                if (FromWebsite(c.Request)) { Send(c, 403, "application/json", "{\"error\":\"not from a website\"}"); return; }
                Action a = UpdateRequested; if (a != null) a();
                Send(c, 200, "application/json", "{\"checking\":true}"); return;
            }
            if (path == "/api/layouts") { Send(c, 200, "application/json", ReadLayouts()); return; }
            if (path == "/api/keys") { Func<string> kf = Keys; Send(c, 200, "application/json", kf == null ? "{}" : kf()); return; }
            if (path == "/api/names") { Func<string, string> nf = Names; Send(c, 200, "application/json", nf == null ? "{}" : nf(c.Request.QueryString["c"] ?? "")); return; }
            if (path == "/api/theme") { Func<string> tf = Theme; if (tf == null) Send(c, 404, "application/json", "{}"); else Send(c, 200, "application/json", tf()); return; }
            if (path == "/api/enums") { Send(c, 200, "application/json", TelemetrySchema.EnumsJson()); return; }
            if (path == "/api/state") { Send(c, 200, "application/json", LiveState.Json()); return; }
            if (path == "/api/stream") { OpenStream(c); return; }
            Send(c, 404, "text/plain", "not found");
        }
        // a browser says where a request comes from: another site's page isn't allowed. A command line (curl, PowerShell) sends neither header.
        static bool FromWebsite(HttpListenerRequest r) {
            string site = r.Headers["Sec-Fetch-Site"], origin = r.Headers["Origin"];
            if (!string.IsNullOrEmpty(site) && site != "none" && site != "same-origin") return true;
            return !string.IsNullOrEmpty(origin) && !string.Equals(origin, "http://" + r.UserHostName, StringComparison.OrdinalIgnoreCase);
        }
        // v119: a Controls button. Presses a key in the game, so on top of the home-network/Tailscale scope it needs
        // POST + our own header (a page on another site can't send a custom header without a CORS preflight, which we
        // never answer). The Host is checked in Handle, as for every request.
        static void DoPress(HttpListenerContext c) {
            if (c.Request.HttpMethod != "POST") { Send(c, 405, "application/json", "{\"error\":\"POST only\"}"); return; }
            if (c.Request.Headers["X-StarMaster"] != "press") { Send(c, 403, "application/json", "{\"error\":\"refused\"}"); return; }
            string id = c.Request.QueryString["id"] ?? "";
            Func<string, string> p = Press; string why = p == null ? "StarMaster can't press keys right now" : p(id);
            Send(c, 200, "application/json", why == null ? "{\"ok\":true}" : JsonMsg(why));
        }
        // v171: Screen Designer save - same guards as a key press (POST + our header), size-capped
        static void DoSaveLayouts(HttpListenerContext c) {
            if (c.Request.Headers["X-StarMaster"] != "layouts") { Send(c, 403, "application/json", "{\"error\":\"refused\"}"); return; }
            byte[] b = ReadBodyBytes(c, MaxLayouts); if (b == null) { Send(c, 413, "application/json", JsonMsg("too big")); return; }
            string why = SaveLayouts(Text(b));
            Send(c, why == null ? 200 : 400, "application/json", why == null ? "{\"ok\":true}" : JsonMsg(why));
        }
        // v202: StarMaster's own binding editor (BindsEdit.cs). Reads are GETs; everything with a body needs the same guards as a key press.
        public static string EditorPage = "";
        static void DoEditor(HttpListenerContext c, string what) {
            try {
                string json;
                if (c.Request.HttpMethod == "GET" && what == "open") json = BindsEdit.OpenJson(c.Request.QueryString["channel"], c.Request.QueryString["source"]);
                else if (c.Request.HttpMethod == "GET" && what == "devices") json = BindsEdit.DevicesJson();
                else if (c.Request.HttpMethod == "POST" && (what == "view" || what == "save" || what == "game" || what == "devices")) {
                    if (c.Request.Headers["X-StarMaster"] != "binds") { Send(c, 403, "application/json", JsonMsg("refused")); return; }
                    byte[] b = ReadBodyBytes(c, BindsEdit.MaxBody); if (b == null) { Send(c, 413, "application/json", JsonMsg("too big")); return; }
                    string t = Encoding.UTF8.GetString(b); json = what == "view" ? BindsEdit.ViewJson(t) : what == "save" ? BindsEdit.SaveJson(t) : what == "game" ? BindsEdit.GameJson(t) : BindsEdit.SaveDevices(t);
                } else { Send(c, 404, "application/json", JsonMsg("not found")); return; }
                Send(c, 200, "application/json", json);
            } catch (ToolError ex) { Send(c, 400, "application/json", JsonMsg(ex.Message)); }
            catch (Exception ex) { Send(c, 500, "application/json", JsonMsg("StarMaster hit a problem: " + ex.Message)); }
        }
        // ---- the old binding editor -------------------------------------------------------------
        // Serves web\ out of StarMaster's bindings folder, from disk rather than as an embedded resource,
        // so editing the page needs no rebuild. Reachable from the home network and the tailnet,
        // exactly like the second screen.
        // the part after /binds as the browser sent it, decoded exactly once (Url.AbsolutePath has already been decoded too often),
        // so BindsServer checks the name that is really opened. null = not a /binds/ address as written.
        internal static string RawFile(string raw) {
            int host = raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? raw.IndexOf('/', 7) : 0; if (host < 0) return null;
            string p = raw.Substring(host).Split('?')[0];
            return p.StartsWith("/binds/", StringComparison.Ordinal) ? Uri.UnescapeDataString(p.Substring("/binds".Length)) : null;
        }
        static void DoBinds(HttpListenerContext c, string path) {
            string rel = path == "/binds" ? "" : RawFile(c.Request.RawUrl); if (rel == null) { Send(c, 404, "text/plain", "not found"); return; }
            // "/binds" with no slash would make the page's relative js/... and css/... URLs
            // resolve against the root, so send the browser to the slashed form first.
            if (rel == "" || rel == "/binds") {
                c.Response.StatusCode = 302;
                c.Response.RedirectLocation = "/binds/";
                c.Response.ContentLength64 = 0;
                c.Response.Close();
                return;
            }
            string trimmed = rel.TrimStart('/');
            byte[] body;
            // custom photos live next to the profile, not under web\ - the page asks
            // for them at /binds/photos/<file>, so they are served from their own folder here
            try {
                if (trimmed == "photos" || trimmed.StartsWith("photos/", StringComparison.OrdinalIgnoreCase)) body = BindsServer.ServePhoto(trimmed.Substring("photos".Length));
                else body = BindsServer.ServeWeb(trimmed);
            } catch (Exception) { body = null; }   // not a name a file can have
            if (body == null) {
                // The page itself is missing and there is no web root at all: the installer was
                // built without a bundle (no StarBinding checkout beside it) and the bindings
                // folder has no page. Say so instead of a bare 404.
                if ((trimmed == "" || trimmed == "index.html") && BindsServer.WebDir() == null) {
                    SendBytes(c, 200, "text/html; charset=utf-8", BindsServer.MissingPage());
                    return;
                }
                Send(c, 404, "text/plain", "not found under web\\");
                return;
            }
            SendBytes(c, 200, BindsServer.ContentType(trimmed), body);
        }
        // The profile as JSON, for the page to load. The XML travels as a string; the page hands it
        // straight to its own XML layer, which is what makes the round trip byte-identical.
        static string BindsProfileJson() {
            string xml = BindsServer.ReadFile(BindsServer.ProfilePath());
            StringBuilder sb = new StringBuilder("{\"ok\":");
            sb.Append(xml == null ? "false" : "true");
            sb.Append(",\"path\":").Append(BindsServer.JStr(BindsServer.ProfilePath()));
            if (xml == null) sb.Append(",\"msg\":").Append(BindsServer.JStr("no profile in the bindings folder yet"));
            else {
                sb.Append(",\"xml\":").Append(BindsServer.JStr(xml));
                sb.Append(",\"eol\":\"").Append(BindsServer.DetectEol(xml) == "\r\n" ? "crlf" : "lf").Append('"');
                sb.Append(",\"rebinds\":").Append(BindsServer.CountOf(xml, "rebind"));
            }
            return sb.Append('}').ToString();
        }
        // Save edits back to the bindings folder - the source of truth. Deploying is a separate step.
        static void DoBindsSave(HttpListenerContext c) {
            if (c.Request.HttpMethod != "POST") { Send(c, 405, "application/json", "{\"ok\":false,\"msg\":\"POST only\"}"); return; }
            if (c.Request.Headers["X-StarMaster"] != "binds") { Send(c, 403, "application/json", "{\"ok\":false,\"msg\":\"refused\"}"); return; }
            byte[] b = ReadBodyBytes(c, BindsServer.MaxSaveBytes); if (b == null) { Send(c, 413, "application/json", JsonMsg("too big")); return; }
            string why = BindsServer.SaveProfile(Text(b));
            Send(c, why == null ? 200 : 400, "application/json",
                 why == null ? "{\"ok\":true}" : JsonMsg(why));
        }
        // bindings folder -> every channel + iCloud, backing up what it overwrites.
        static void DoBindsDeploy(HttpListenerContext c) {
            if (c.Request.HttpMethod != "POST") { Send(c, 405, "application/json", "{\"ok\":false,\"msg\":\"POST only\"}"); return; }
            if (c.Request.Headers["X-StarMaster"] != "binds") { Send(c, 403, "application/json", "{\"ok\":false,\"msg\":\"refused\"}"); return; }
            int code;
            string json = BindsDeployJson(out code);
            Send(c, code, "application/json", json);
        }
        // Any failed target makes this a 500: the editor only shows msg as an error when the status isn't 2xx.
        internal static string BindsDeployJson(out int code) {
            List<string> log = new List<string>();
            string why = BindsServer.Deploy(true, delegate(string s) { log.Add(s); });
            code = why == null ? 200 : 500;
            StringBuilder sb = new StringBuilder("{\"ok\":");
            sb.Append(why == null ? "true" : "false");
            if (why != null) sb.Append(",\"msg\":").Append(BindsServer.JStr(why));
            sb.Append(",\"log\":[");
            for (int i = 0; i < log.Count; i++) { if (i > 0) sb.Append(','); sb.Append(BindsServer.JStr(log[i])); }
            return sb.Append("]}").ToString();
        }
        // A custom photo: the raw image bytes in the request body, the device key in ?name=.
        // Same guards as the other binds writes (POST + our header), and the
        // body is read as bytes, not text - it is a picture, not a profile.
        static void DoBindsPhoto(HttpListenerContext c) {
            if (c.Request.HttpMethod != "POST") { Send(c, 405, "application/json", "{\"ok\":false,\"msg\":\"POST only\"}"); return; }
            if (c.Request.Headers["X-StarMaster"] != "binds") { Send(c, 403, "application/json", "{\"ok\":false,\"msg\":\"refused\"}"); return; }
            byte[] bytes = ReadBodyBytes(c, BindsServer.MaxPhotoBytes);
            if (bytes == null) { Send(c, 413, "application/json", JsonMsg("photo too large")); return; }
            string saved;
            string why = BindsServer.SavePhoto(c.Request.QueryString["name"] ?? "", bytes, c.Request.ContentType, out saved);
            if (why != null) { Send(c, 400, "application/json", JsonMsg(why)); return; }
            Send(c, 200, "application/json",
                 "{\"ok\":true,\"file\":" + BindsServer.JStr(saved) +
                 ",\"url\":\"/binds/" + BindsServer.PhotosDirName + "/" + saved + "\"}");
        }
        static void DoBindsPhotoDelete(HttpListenerContext c) {
            if (c.Request.HttpMethod != "POST") { Send(c, 405, "application/json", "{\"ok\":false,\"msg\":\"POST only\"}"); return; }
            if (c.Request.Headers["X-StarMaster"] != "binds") { Send(c, 403, "application/json", "{\"ok\":false,\"msg\":\"refused\"}"); return; }
            string why = BindsServer.DeletePhoto(c.Request.QueryString["name"] ?? "");
            Send(c, why == null ? 200 : 400, "application/json", why == null ? "{\"ok\":true}" : JsonMsg(why));
        }
        static string Text(byte[] b) { using (StreamReader rd = new StreamReader(new MemoryStream(b), Encoding.UTF8)) return rd.ReadToEnd(); }   // drops a byte order mark
        // Read the request body into memory, refusing anything over max. ContentLength64 is
        // the honest size when the browser sends one; the running total catches a lie.
        // Memory is only taken as the bytes arrive, and a body that trickles in for minutes is given up on.
        static byte[] ReadBodyBytes(HttpListenerContext c, long max) {
            if (c.Request.ContentLength64 > max) return null;
            try {
                using (MemoryStream ms = new MemoryStream((int)Math.Min(65536, Math.Max(0, c.Request.ContentLength64)))) {
                    byte[] chunk = new byte[81920];
                    int n, began = Environment.TickCount;
                    while ((n = c.Request.InputStream.Read(chunk, 0, chunk.Length)) > 0) {
                        if (ms.Length + n > max || unchecked(Environment.TickCount - began) > 120000) return null;
                        ms.Write(chunk, 0, n);
                    }
                    return ms.ToArray();
                }
            } catch { return null; }
        }
        static void SendBytes(HttpListenerContext c, int code, string type, byte[] body) {
            HttpListenerResponse r = c.Response;
            r.StatusCode = code; r.ContentType = type; r.ContentLength64 = body == null ? 0 : body.Length; r.KeepAlive = false;
            r.Headers["Cache-Control"] = "no-store"; r.Headers["X-Content-Type-Options"] = "nosniff";
            if (body != null && body.Length > 0) r.OutputStream.Write(body, 0, body.Length);
            r.Close();
        }
        static string JsonMsg(string why) { StringBuilder sb = new StringBuilder("{\"ok\":false,\"msg\":"); TelemetrySchema.Json(sb, why); return sb.Append('}').ToString(); }
        // Is this Host header one of this PC's own names? The cheap answers first: finding the Tailscale name can take seconds.
        internal static bool HostOk(string host) {
            if (AllowedHost(host, null)) return true;
            if (string.IsNullOrEmpty(host)) return false;
            foreach (string own in OwnNames()) if (AllowedHost(host, own)) return true;
            return AllowedHost(host, TailscaleName());
        }
        // this PC's name with the domain each network gives it, e.g. pc.fritz.box from the router; usually the Tailscale name as well
        internal static Func<List<string>> OwnNames = delegate {
            List<string> l = new List<string>();
            try {
                string pc = Dns.GetHostName();
                foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) {
                    string d = ni.GetIPProperties().DnsSuffix; if (!string.IsNullOrEmpty(d)) l.Add(pc + "." + d.Trim('.'));
                }
            } catch { }
            return l;
        };
        // endings that only exist inside a home network: nobody can register them on the internet
        static readonly string[] HomeNames = { ".local", ".lan", ".home", ".home.arpa", ".internal", ".localdomain" };
        public static bool AllowedHost(string hostHeader, string magicDns) {
            if (string.IsNullOrEmpty(hostHeader)) return false;
            string h = hostHeader.Trim().ToLowerInvariant();
            if (h.StartsWith("[")) { int e = h.IndexOf(']'); if (e < 0) return false; h = h.Substring(1, e - 1); }   // [ipv6]:port
            else { int colon = h.LastIndexOf(':'); if (colon >= 0 && h.IndexOf(':') == colon) h = h.Substring(0, colon); }
            IPAddress ip; if (IPAddress.TryParse(h, out ip)) return true;
            h = h.TrimEnd('.');
            if (h.Length == 0) return false;
            if (h.IndexOf('.') < 0) return true;   // localhost / the PC's own name
            foreach (string e in HomeNames) if (h.EndsWith(e, StringComparison.Ordinal)) return true;
            return !string.IsNullOrEmpty(magicDns) && h == magicDns.Trim().TrimEnd('.').ToLowerInvariant();
        }
        // Each live page gets a small thread of its own, so open pages never hold up the shared threads that answer everything else.
        static void OpenStream(HttpListenerContext c) {
            IPAddress a = c.Request.RemoteEndPoint.Address;
            if (!streams.Take(a)) { Busy(c, "Too many screens are open. Close one and try again."); return; }
            try { new Thread(delegate () { Stream(c, a); }, 256 * 1024) { IsBackground = true, Name = "StarMaster live page" }.Start(); } catch { streams.Give(a); throw; }
        }
        static void Stream(HttpListenerContext c, IPAddress a) {
            HttpListenerResponse r = c.Response;
            try {
                r.StatusCode = 200; r.ContentType = "text/event-stream"; r.SendChunked = true;
                r.Headers["Cache-Control"] = "no-store"; r.Headers["X-Content-Type-Options"] = "nosniff";
                System.IO.Stream s = r.OutputStream;
                while (run) {
                    byte[] d = Encoding.UTF8.GetBytes("data: " + LiveState.Json() + "\n\n");
                    s.Write(d, 0, d.Length); s.Flush();
                    lastHit = Environment.TickCount;
                    Thread.Sleep(200);   // 5 updates a second
                }
                r.Close();
            } catch { try { r.Abort(); } catch { } } finally { streams.Give(a); }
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
        internal static volatile string tsName; internal static volatile int tsAt;   // internal: tests fill the cache so tailscale.exe never runs
        internal static Func<string> TsAsk = AskTailscale; static readonly object tsLock = new object(); static int tsBusy;
        static bool TsFresh() { return tsAt != 0 && unchecked(Environment.TickCount - tsAt) < 60000; }
        // the machine's MagicDNS name, kept for a minute. A known name stays in use while it is looked up again, so nobody waits for that.
        public static string TailscaleName() {
            if (TsFresh()) return tsName;
            string old = tsName;
            if (old != null) {
                if (Interlocked.Exchange(ref tsBusy, 1) == 0) ThreadPool.QueueUserWorkItem(delegate { try { string n = TsAsk(); if (n != null) tsName = n; tsAt = Environment.TickCount | 1; } catch { } finally { Interlocked.Exchange(ref tsBusy, 0); } });
                return old;
            }
            lock (tsLock) { if (!TsFresh()) { tsName = TsAsk(); tsAt = Environment.TickCount | 1; } return tsName; }
        }
        // from `tailscale status --json` (Self.DNSName); null when it isn't there, isn't signed in or doesn't answer within 3 seconds
        static string AskTailscale() {
            try {
                string exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Tailscale\tailscale.exe");
                if (!File.Exists(exe)) return null;
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(exe, "status --json") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)) {
                    System.Threading.Tasks.Task<string> read = p.StandardOutput.ReadToEndAsync();
                    if (!read.Wait(3000)) { try { p.Kill(); } catch { } return null; }
                    string o = read.Result; int self = o.IndexOf("\"Self\""); if (self < 0) return null;
                    System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(o.Substring(self), "\"DNSName\"\\s*:\\s*\"([^\"]+)\"");
                    return m.Success ? m.Groups[1].Value.TrimEnd('.') : null;
                }
            } catch { return null; }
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
