using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace StarMaster {
    // v146: voice alert tests (part of the test build only). The recordings in tests\voice were run through SC Betty's own
    // Python engine (tests\voice\tools\oracle.py, real settings + ship list + weapon names); the C# port must make exactly
    // the same alert changes and sound calls at the same moments.
    static class VoiceTests {
        public static void Run(Action<bool, string> check) {
            string dir = Path.Combine("tests", "voice");
            List<VShipEntry> db = ShipClasses.LoadDb(Path.Combine("voice", "ships.txt"));
            List<KeyValuePair<string, string>> wn = ShipClasses.LoadWeapons(Path.Combine("voice", "weapons.txt"));
            check(db.Count > 200 && wn.Count > 100, "voice: ship list + weapon names load");
            string[][] cases = { new[] { "flight.jsonl.gz", "flight.expected.txt", "0" }, new[] { "flight.proto.jsonl.gz", "flight.expected.txt", "1" },
                                 new[] { "sample_flight.jsonl.gz", "sample_flight.expected.txt", "0" }, new[] { "radar_glitch.jsonl.gz", "radar_glitch.expected.txt", "0" } };
            foreach (string[] c in cases) {
                List<string> got = Replay(Path.Combine(dir, c[0]), c[2] == "1", db, wn);
                List<string> want = File.ReadAllLines(Path.Combine(dir, c[1])).Where(l => l.Length > 0).ToList();
                int i = 0; while (i < got.Count && i < want.Count && got[i] == want[i]) i++;
                bool same = i == got.Count && i == want.Count;
                check(same, "voice: " + c[0] + " matches SC Betty" + (same ? "" : " - first difference at line " + (i + 1) + ": got '" + (i < got.Count ? got[i] : "<end>") + "', SC Betty '" + (i < want.Count ? want[i] : "<end>") + "'"));
            }
            // every callout fires somewhere in the scripted flight
            HashSet<string> fired = new HashSet<string>(File.ReadAllLines(Path.Combine(dir, "flight.expected.txt")).Where(l => l.StartsWith("ON ")).Select(l => l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)[2]));
            check(VAlerts.Priority.All(fired.Contains), "voice: the scripted flight covers all " + VAlerts.Priority.Length + " callouts");
            check(VAlerts.Catalog().Count == VAlerts.Priority.Length && VAlerts.Catalog().All(a => File.Exists(Path.Combine("voice", a.Sound.Replace('/', Path.DirectorySeparatorChar)))), "voice: every alert has its sound file");
            // small units
            // names the game would never send: nothing breaks and nothing piles up
            check(WeaponVoice.SizeOf("X_S99999999999999999999_1") == null && WeaponVoice.SizeOf("X_S100") == null && WeaponVoice.SizeOf("X_S10") == 10, "voice: an impossible weapon size is no size");
            GunWatch gw = new GunWatch(); for (int fr0 = 0; fr0 < 60; fr0++) for (int late = 0; late < 2; late++) { List<object> gs = new List<object>(); for (int n = 0; n < 300; n++) { Dictionary<string, object> g = new Dictionary<string, object>(); g["name"] = "f" + fr0 + "n" + n + new string('x', 5000); g["is_powered"] = true; g["ready_to_fire"] = n == 0; gs.Add(g); } gw.Update(gs, fr0 * 100 + late * 10, true); }
            System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance; int kept = ((HashSet<string>)typeof(GunWatch).GetField("inop", priv).GetValue(gw)).Count;
            check(gw.Queue.Count == 200 && gw.Queue.TrueForAll(delegate (string q) { return q.Length <= 128; }) && kept <= 300, "voice: weapon names don't pile up (" + gw.Queue.Count + ", " + kept + ")");
            ShipClasses sc0 = ShipClasses.Standard(null); for (int n = 0; n < 2000; n++) sc0.Info("made_up_" + n); sc0.Info(new string('y', 100000)); System.Collections.ICollection cached = (System.Collections.ICollection)typeof(ShipClasses).GetField("cache", priv).GetValue(sc0); bool shortNames = true; foreach (string k in ((System.Collections.IDictionary)cached).Keys) if (k.Length > 128) shortNames = false;
            check(cached.Count <= 256 && shortNames, "voice: nor do ship names (" + cached.Count + ")");
            VGameState gst = new VGameState(null, null); VSignals sig = gst.Signals; List<object> cms = new List<object>(); for (int n = 0; n < 500; n++) { Dictionary<string, object> cm = new Dictionary<string, object>(); cm["type"] = "KIND" + n; cm["amount"] = 3L; cms.Add(cm); }
            Dictionary<string, object> dec = new Dictionary<string, object>(); dec["type"] = 1L; dec["amount"] = "many"; cms.Add(dec); Dictionary<string, object> noi = new Dictionary<string, object>(); noi["type"] = 2L; noi["amount"] = 7L; cms.Add(noi);
            Dictionary<string, object> wpn = new Dictionary<string, object>(), fr = new Dictionary<string, object>(); wpn["countermeasures"] = cms; fr["weapons"] = wpn; gst.Update(fr, 1);
            check(sig.Cm.Count == 2 && sig.Cm["DECOY"][0] == 0 && sig.Cm["NOISE"][0] == 7, "voice: only decoys and noise are counted, an amount that is no number counts as none (" + sig.Cm.Count + ")");
            check(WeaponVoice.SizeOf("GATS_BallisticCannon_S2_2000000123") == 2 && WeaponVoice.SizeOf("X_Gun") == null, "voice: weapon size from the name");
            check(new WeaponVoice(wn).NameClip("AMRS_LaserCannon_S3_2000000123") == "omnisky" && new WeaponVoice(wn).NameClip("Nope_S1") == "weapon", "voice: weapon name clip by longest prefix");
            check(ShipMatcher.Tokens("Hornet_F7C_Mk2").SetEquals(ShipMatcher.Tokens("F7C Hornet Mk II")), "voice: ship tokens match feed and matrix names");
            ShipClasses sc = ShipClasses.Standard(db);
            check(sc.Info("ANVL_Lightning_F8C").Cls == "small" && sc.Info("ARGO_MOTH").Cls == "heavy" && sc.Info("ORIG_X1_Velocity").NoGroundAlerts, "voice: ship classes + overrides + hover bikes");
            SpikeFilter f = new SpikeFilter(5, 50, 20, 0.5);
            foreach (double v in new[] { 2179.0, 2178, 2177 }) f.Update(v, 0);
            check(f.Update(338, 0.1) == 2177 && f.Update(2163, 0.4) == 2163, "voice: a one-off radar spike is ignored");
            check(VFields.EnumName((long)6, VFields.Ann, "ANNUNCIATOR_STATE_") == "MAJOR_ON" && VFields.EnumName("ANNUNCIATOR_STATE_OFF", VFields.Ann, "ANNUNCIATOR_STATE_") == "OFF", "voice: enums from numbers and names");
            byte[] wav = VoiceAudio.MakeBeep(1000, 0.35, 22050);
            float[] clip = VoiceAudio.Decode(wav, 48000);
            check(clip != null && Math.Abs(clip.Length / 2 - (int)((0.35 + 0.15) * 48000)) < 50, "voice: WAV decode + resample to 48 kHz stereo");
            // v149: a long 24 kHz clip (betty's are) overflowed the resampler and fell back to the beep
            float[] longClip = null; try { longClip = VoiceAudio.Decode(VoiceAudio.MakeBeep(800, 2.5, 24000), 48000); } catch { }
            check(longClip != null && Math.Abs(longClip.Length / 2 - (int)((2.5 + 0.15) * 48000)) < 50, "voice: a 2.6 s 24 kHz clip decodes (no int overflow in the resampler)");
            string vdir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\voice");
            if (System.IO.Directory.Exists(vdir)) {
                int bad = 0;
                foreach (string wf in System.IO.Directory.GetFiles(vdir, "*.wav", System.IO.SearchOption.AllDirectories)) { try { if (VoiceAudio.Decode(System.IO.File.ReadAllBytes(wf), 48000) == null) bad++; } catch { bad++; } }
                check(bad == 0, "voice: every bundled clip in voice\\ decodes (" + bad + " failed)");
            }
        }

        // replay.py replay(..., fast=True): frames at their own times, the engine ticked at 20 Hz in between
        static List<string> Replay(string path, bool protoZeros, List<VShipEntry> db, List<KeyValuePair<string, string>> wn) {
            List<string> log = new List<string>();
            VGameState state = new VGameState(ShipClasses.WingGuns, wn) { ProtoZeros = protoZeros };
            FakeLogPlayer player = new FakeLogPlayer(log);
            VEngine engine = new VEngine(player, ShipClasses.Standard(db), VAlerts.Catalog());
            double? start = null;
            engine.OnChange = delegate(string name, bool on, bool approx, double t) {
                long ms = (long)Math.Floor((t - start.Value) * 1000 + 0.5);
                log.Add((on ? "ON  " : "off ") + (ms / 1000) + "." + (ms % 1000).ToString("000") + " " + name + (approx && on ? " approx" : ""));
            };
            double? last = null; const int hz = 20;
            using (StreamReader r = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress), Encoding.UTF8)) {
                string line;
                while ((line = r.ReadLine()) != null) {
                    if (line.Trim().Length == 0) continue;
                    Dictionary<string, object> rec = MiniJson.Parse(line) as Dictionary<string, object>;
                    if (rec == null || rec.ContainsKey("_meta") || !rec.ContainsKey("tk")) continue;
                    double t = Convert.ToInt64(rec["tk"]) / 1024.0;
                    rec.Remove("t"); rec.Remove("tk");
                    if (start == null) start = t;
                    if (last != null) {
                        double step = 1.0 / hz, tt = last.Value + step;
                        while (tt < t) { state.Tick(tt); engine.Tick(state, tt); tt += step; }
                    }
                    state.Update(rec, t); engine.Tick(state, t); last = t;
                }
            }
            for (int i = 1; i < 4 * hz; i++) { double tt = last.Value + i / (double)hz; state.Tick(tt); engine.Tick(state, tt); }
            player.Stop();
            return log;
        }

        class FakeLogPlayer : VPlayer {
            readonly List<string> log;
            public FakeLogPlayer(List<string> l) { log = l; }
            public override void PlayOnce(string name, List<string> files, double now) {
                if (IsMuted(name)) return;
                log.Add("play " + name + " " + string.Join("+", files)); VoiceName = name; VoiceUntil = now + 1.0;
            }
            public override void Loop(string name, string file, double now) { log.Add("loop " + name); LoopName = name; }
            public override void StopLoop() { log.Add("stop " + (LoopName ?? "None")); LoopName = null; }
            public override void Stop() { log.Add("stop " + (LoopName ?? "None")); LoopName = null; VoiceName = null; }
        }
    }

    // A minimal JSON reader for the test recordings: objects, arrays, strings, numbers (long, or double when there's a . or e), true/false/null.
    static class MiniJson {
        public static object Parse(string s) { int p = 0; object v = Val(s, ref p); return v; }
        static void Ws(string s, ref int p) { while (p < s.Length && char.IsWhiteSpace(s[p])) p++; }
        static object Val(string s, ref int p) {
            Ws(s, ref p);
            char c = s[p];
            if (c == '{') {
                Dictionary<string, object> o = new Dictionary<string, object>(); p++; Ws(s, ref p);
                if (s[p] == '}') { p++; return o; }
                while (true) {
                    Ws(s, ref p); string k = Str(s, ref p); Ws(s, ref p); p++;   // ':'
                    o[k] = Val(s, ref p); Ws(s, ref p);
                    if (s[p++] == '}') return o;
                }
            }
            if (c == '[') {
                List<object> l = new List<object>(); p++; Ws(s, ref p);
                if (s[p] == ']') { p++; return l; }
                while (true) { l.Add(Val(s, ref p)); Ws(s, ref p); if (s[p++] == ']') return l; }
            }
            if (c == '"') return Str(s, ref p);
            if (s.Substring(p).StartsWith("true")) { p += 4; return true; }
            if (s.Substring(p).StartsWith("false")) { p += 5; return false; }
            if (s.Substring(p).StartsWith("null")) { p += 4; return null; }
            int st = p; while (p < s.Length && "+-0123456789.eE".IndexOf(s[p]) >= 0) p++;
            string n = s.Substring(st, p - st);
            if (n.IndexOfAny(new[] { '.', 'e', 'E' }) < 0) return long.Parse(n, CultureInfo.InvariantCulture);
            return double.Parse(n, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        static string Str(string s, ref int p) {
            StringBuilder sb = new StringBuilder(); p++;
            while (s[p] != '"') {
                if (s[p] == '\\') {
                    p++; char e = s[p++];
                    if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(p, 4), 16)); p += 4; }
                    else sb.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e == 'b' ? '\b' : e == 'f' ? '\f' : e);
                } else sb.Append(s[p++]);
            }
            p++; return sb.ToString();
        }
    }
}
