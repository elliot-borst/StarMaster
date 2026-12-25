using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace StarMaster {
    // v146: spoken cockpit alerts, ported from SC Betty by TurboSock (https://github.com/TurboSock/sc-betty).
    // SC Betty's code is MIT licensed (Copyright (c) 2026 TurboSock); its voice clips and tones (voice\) are CC BY 4.0,
    // credit "TurboSock / SC Betty". See THIRD-PARTY.txt. This file is a line-by-line C# port of SC Betty 1.0's
    // betty/state.py, filters.py, signals.py, ship_voice.py, weapons.py, ships.py, rules.py and engine.py, with every
    // number from its settings.toml, field_map.toml and ship_classes.toml. Keep it close to the original so their
    // later fixes can be carried over: the comments name the Python each part comes from.
    // UI-free (compiled into the tests); the sound output lives in VoiceAudio.cs.

    // ---------------------------------------------------------------- field_map.toml
    public class VField {
        public string Name; public string[] Path; public char Kind;   // b bool, n number, e enum, s string, l list, m message
        public object Default; public string[] Enum; public string Prefix; public double InvalidAbove = double.NaN; public bool Optional;
    }

    public static class VFields {
        public static readonly string[] Ann = { "UNSPECIFIED", "NOMINAL", "OFF", "MINOR_FLASHING", "MINOR_ON", "MAJOR_FLASHING", "MAJOR_ON" };
        public static readonly string[] Dep = { "UNSPECIFIED", "RETRACTED", "DEPLOYING", "DEPLOYED", "RETRACTING" };
        public static readonly string[] VType = { "UNSPECIFIED", "SPACESHIP", "GROUND", "GRAVLEV", "BOAT" };
        public static readonly string[] Loco = { "UNSPECIFIED", "ON_FOOT", "EVA", "SEATED" };
        public static readonly string[] Role = { "UNSPECIFIED", "PILOT", "GUNNER", "CREW" };
        public static readonly string[] Cm = { "UNSPECIFIED", "DECOY", "NOISE" };
        public static readonly List<VField> All = new List<VField>();
        public static readonly Dictionary<string, VField> ByName = new Dictionary<string, VField>();
        static void F(string name, string path, char kind, object def, string[] en, string prefix, double invalid, bool optional) {
            VField f = new VField { Name = name, Path = path.Split('.'), Kind = kind, Default = def, Enum = en, Prefix = prefix, InvalidAbove = invalid, Optional = optional };
            All.Add(f); ByName[name] = f;
        }
        static VFields() {
            double N = double.NaN;
            const string DS = "VEHICLE_COMPONENT_DEPLOYMENT_STATE_", AS = "ANNUNCIATOR_STATE_";
            F("ship_model", "vehicle.state.class_name", 's', "", null, null, N, false);
            F("vehicle_type", "vehicle.state.type", 'e', "VEHICLE_TYPE_UNSPECIFIED", VType, "VEHICLE_TYPE_", N, false);
            F("locomotion", "actor.state.locomotion", 'e', "ACTOR_LOCOMOTION_STATE_UNSPECIFIED", Loco, "ACTOR_LOCOMOTION_STATE_", N, false);
            F("crew_role", "actor.state.crew_role", 'e', "ACTOR_CREW_ROLE_UNSPECIFIED", Role, "ACTOR_CREW_ROLE_", N, false);
            F("coupled", "vehicle.state.flight.settings.ifcs_coupled.enabled", 'b', false, null, null, N, false);
            F("engines_on", "vehicle.state.power.engines", 'b', false, null, null, N, false);
            F("hydrogen_fuel", "vehicle.state.flight.instruments.hydrogen_fuel", 'n', 0.0, null, null, N, false);
            F("quantum_fuel", "vehicle.state.flight.instruments.quantum_fuel", 'n', 0.0, null, null, N, false);
            F("boost_reserves", "vehicle.state.flight.instruments.boost.reserves", 'n', 0.0, null, null, N, false);
            F("boost_critical", "vehicle.state.flight.instruments.boost.critical", 'b', false, null, null, N, false);
            F("countermeasures", "weapons.countermeasures", 'l', new List<object>(), null, null, N, false);
            F("vtol", "vehicle.state.flight.state.vtol", 'e', DS + "UNSPECIFIED", Dep, DS, N, false);
            F("transformation", "vehicle.state.flight.state.transformation", 'e', DS + "UNSPECIFIED", Dep, DS, N, true);
            F("weapon_list", "weapons.weapons", 'l', new List<object>(), null, null, N, false);
            F("thr_light", "vehicle.state.annunciators.thr", 'e', AS + "UNSPECIFIED", Ann, AS, N, false);
            F("qdrv_light", "vehicle.state.annunciators.qdrv", 'e', AS + "UNSPECIFIED", Ann, AS, N, false);
            F("power_state", "vehicle.state.power", 'm', new Dictionary<string, object>(), null, null, N, false);
            F("atmospheric_density", "vehicle.state.flight.instruments.atmospheric_density", 'n', 0.0, null, null, N, false);
            F("radar_altitude", "vehicle.state.flight.instruments.radar_altitude", 'n', 0.0, null, null, 1e30, false);
            F("altitude", "vehicle.state.flight.instruments.altitude", 'n', 0.0, null, null, 1e30, false);
            F("vertical_speed", "vehicle.state.flight.instruments.vertical_speed_indicator", 'n', 0.0, null, null, N, false);
            F("speed", "vehicle.state.flight.instruments.speed", 'n', 0.0, null, null, N, false);
            F("gear", "vehicle.state.flight.state.gear", 'e', DS + "UNSPECIFIED", Dep, DS, N, false);
            F("is_landed", "vehicle.state.flight.state.is_landed", 'b', false, null, null, N, false);
            F("prox_light", "vehicle.state.annunciators.prox", 'e', AS + "UNSPECIFIED", Ann, AS, N, false);
            F("missile_light", "vehicle.state.annunciators.misl", 'e', AS + "UNSPECIFIED", Ann, AS, N, false);
            F("hit_light", "vehicle.state.annunciators.hit", 'e', AS + "UNSPECIFIED", Ann, AS, N, false);
            F("gsafe_on", "vehicle.state.flight.settings.ifcs_g_safe.enabled", 'b', true, null, null, N, true);
            F("gsafe_active", "vehicle.state.flight.settings.ifcs_g_safe.active", 'b', true, null, null, N, true);
            F("esp_on", "vehicle.state.flight.settings.ifcs_esp.enabled", 'b', true, null, null, N, true);
            F("esp_active", "vehicle.state.flight.settings.ifcs_esp.active", 'b', true, null, null, N, true);
        }
        // An enum as SC Betty sees it: the name without its prefix. Accepts the number StarMaster's decoder gives
        // and the full name a JSON recording holds.
        public static string EnumName(object v, string[] names, string prefix) {
            string s = v as string;
            if (s != null) return prefix != null && s.StartsWith(prefix, StringComparison.Ordinal) ? s.Substring(prefix.Length) : s;
            if (v is long || v is int || v is double) {
                long i = Convert.ToInt64(v);
                return names != null && i >= 0 && i < names.Length ? names[i] : i.ToString(CultureInfo.InvariantCulture);
            }
            return v == null ? null : v.ToString();
        }
        public static bool IsNum(object v) { return v is double || v is long || v is int || v is float || v is decimal; }
    }

    // ---------------------------------------------------------------- filters.py
    public class SpikeFilter {
        readonly int window; readonly double maxJumpPct, minJumpM, acceptAfter;
        readonly List<double> history = new List<double>();
        List<double> candidate = new List<double>();
        double? candidateSince;
        public double? Value;
        public int Rejected;
        public SpikeFilter(int windowFrames, double maxJumpPercent, double minJumpM, double acceptAfterS) {
            window = windowFrames; maxJumpPct = maxJumpPercent; this.minJumpM = minJumpM; acceptAfter = acceptAfterS;
        }
        static double Median(List<double> l) {
            List<double> s = new List<double>(l); s.Sort(); int n = s.Count;
            return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2.0;
        }
        bool IsJump(double v, double r) { double d = Math.Abs(v - r); return d > minJumpM && d / Math.Max(Math.Abs(r), 1.0) * 100 > maxJumpPct; }
        public double? Update(double? value, double t) {
            if (value == null) { history.Clear(); candidate = new List<double>(); candidateSince = null; Value = null; return null; }
            double v = value.Value;
            if (history.Count == 0) return Accept(v);
            if (!IsJump(v, Median(history))) return Accept(v);
            if (candidate.Count > 0 && !IsJump(v, Median(candidate))) candidate.Add(v);
            else { candidate = new List<double> { v }; candidateSince = t; }
            if (t - candidateSince.Value >= acceptAfter) {
                history.Clear();
                for (int i = Math.Max(0, candidate.Count - window); i < candidate.Count; i++) history.Add(candidate[i]);
                candidate = new List<double>(); candidateSince = null; Value = v; return v;
            }
            Rejected++;
            return Value;
        }
        double? Accept(double v) {
            history.Add(v); while (history.Count > window) history.RemoveAt(0);
            candidate = new List<double>(); candidateSince = null; Value = v; return v;
        }
    }

    // ---------------------------------------------------------------- state.py
    public class VGameState {
        static readonly object MISSING = new object();
        public double StaleAfter = 2.0, MissingAfter = 30.0;
        // true = live data from StarMaster's decoder, which (like protobuf) leaves out zeros / false. SC Betty decodes with
        // always_print_fields_with_no_presence, so a scalar inside a received message is always there for it: we treat a
        // missing scalar as its zero value. false = SC Betty's recording semantics (the field map's default), for the tests.
        public bool ProtoZeros;
        readonly Dictionary<string, Dictionary<string, object>> sections = new Dictionary<string, Dictionary<string, object>>();
        readonly Dictionary<string, double> sectionTime = new Dictionary<string, double>();
        readonly Dictionary<string, double> sectionFirst = new Dictionary<string, double>();
        readonly HashSet<string> seen = new HashSet<string>();
        public readonly HashSet<string> Disabled = new HashSet<string>();
        readonly Dictionary<string, SpikeFilter> filters = new Dictionary<string, SpikeFilter>();
        public readonly VSignals Signals;
        public readonly WeaponVoice WeaponVoice;
        public double Now;

        public VGameState(Dictionary<string, string> wingGuns, List<KeyValuePair<string, string>> weaponNames) {
            filters["radar_altitude"] = new SpikeFilter(5, 50, 20, 0.5);   // settings.toml [spike_filter]
            Signals = new VSignals(wingGuns);
            WeaponVoice = new WeaponVoice(weaponNames);
        }

        public void Update(Dictionary<string, object> frame, double t) {
            Now = t;
            foreach (KeyValuePair<string, object> kv in frame) {
                if (kv.Key == "t" || kv.Key == "_meta" || kv.Key == "events") continue;
                Dictionary<string, object> d = kv.Value as Dictionary<string, object>;
                if (d == null) continue;
                sections[kv.Key] = d; sectionTime[kv.Key] = t;
                if (!sectionFirst.ContainsKey(kv.Key)) sectionFirst[kv.Key] = t;
            }
            foreach (KeyValuePair<string, SpikeFilter> f in filters)
                if (frame.ContainsKey(VFields.ByName[f.Key].Path[0])) f.Value.Update(Num(f.Key), t);
            Signals.Update(this, t);
            TrackAvailability();
        }
        public void Tick(double t) { Now = Math.Max(Now, t); TrackAvailability(); }

        public object Get(string name) {
            if (Disabled.Contains(name)) return null;
            VField f; if (!VFields.ByName.TryGetValue(name, out f)) return null;
            object v = Raw(f);
            if (v == MISSING || v == null) return null;
            return Clean(v, f);
        }
        public double? Num(string name) { object v = Get(name); return v != null && VFields.IsNum(v) ? (double?)Convert.ToDouble(v, CultureInfo.InvariantCulture) : null; }
        public bool? Bool(string name) { object v = Get(name); return v is bool ? (bool?)(bool)v : null; }
        public string Str(string name) { return Get(name) as string; }
        public double? Filtered(string name) {
            double? raw = Num(name); SpikeFilter f;
            if (raw == null || !filters.TryGetValue(name, out f)) return raw;
            return f.Value;
        }
        public bool Has(string dotted) {
            string[] parts = dotted.Split('.');
            Dictionary<string, object> node;
            if (!sections.TryGetValue(parts[0], out node) || Now - sectionTime[parts[0]] > StaleAfter) return false;
            object cur = node;
            for (int i = 1; i < parts.Length; i++) {
                Dictionary<string, object> d = cur as Dictionary<string, object>; object nx;
                if (d == null || !d.TryGetValue(parts[i], out nx)) return false;
                cur = nx;
            }
            return true;
        }
        public bool Available(string name) { return VFields.ByName.ContainsKey(name) && !Disabled.Contains(name); }

        object Zero(VField f) {
            switch (f.Kind) {
                case 'b': return false;
                case 'n': return 0.0;
                case 'e': return (long)0;
                case 's': return "";
                case 'l': return new List<object>();
                default: return f.Default;   // a message: no presence-free zero, SC Betty uses the field map default
            }
        }
        object Raw(VField f) {
            Dictionary<string, object> data;
            if (!sections.TryGetValue(f.Path[0], out data)) return MISSING;
            if (Now - sectionTime[f.Path[0]] > StaleAfter) return MISSING;
            object node = data;
            for (int i = 1; i < f.Path.Length; i++) {
                Dictionary<string, object> d = node as Dictionary<string, object>;
                if (d == null) return MISSING;
                object nx;
                if (!d.TryGetValue(f.Path[i], out nx)) {
                    if (i != f.Path.Length - 1) return MISSING;
                    return ProtoZeros ? Zero(f) : f.Default;
                }
                node = nx;
            }
            return node;
        }
        bool Explicit(VField f) {
            Dictionary<string, object> data;
            if (!sections.TryGetValue(f.Path[0], out data)) return false;
            object node = data;
            for (int i = 1; i < f.Path.Length; i++) {
                Dictionary<string, object> d = node as Dictionary<string, object>;
                object nx;
                if (d == null) return false;
                if (!d.TryGetValue(f.Path[i], out nx)) return ProtoZeros && i == f.Path.Length - 1 && f.Kind != 'm';
                node = nx;
            }
            return true;
        }
        void TrackAvailability() {
            foreach (VField f in VFields.All) {
                if (f.Optional) continue;
                if (!seen.Contains(f.Name) && Explicit(f)) { seen.Add(f.Name); Disabled.Remove(f.Name); continue; }
                if (seen.Contains(f.Name) || Disabled.Contains(f.Name)) continue;
                double first;
                if (sectionFirst.TryGetValue(f.Path[0], out first) && Now - first > MissingAfter) Disabled.Add(f.Name);
            }
        }
        static object Clean(object v, VField f) {
            if (f.Kind == 'e') return VFields.EnumName(v, f.Enum, f.Prefix);
            if (f.Kind == 's' && v is string && f.Prefix != null && ((string)v).StartsWith(f.Prefix, StringComparison.Ordinal)) return ((string)v).Substring(f.Prefix.Length);
            if (VFields.IsNum(v) && !double.IsNaN(f.InvalidAbove) && Convert.ToDouble(v, CultureInfo.InvariantCulture) > f.InvalidAbove) return null;
            return v;
        }
    }

    // ---------------------------------------------------------------- small helpers for the ported dict lookups
    static class VD {
        public static object G(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
        public static bool Truthy(object v) {
            if (v == null) return false;
            if (v is bool) return (bool)v;
            if (VFields.IsNum(v)) return Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0;
            string s = v as string; if (s != null) return s.Length > 0;
            return true;
        }
        public static string S(object v) { return v == null ? "" : v is string ? (string)v : Convert.ToString(v, CultureInfo.InvariantCulture); }
        public static bool In(string v, params string[] set) { return v != null && Array.IndexOf(set, v) >= 0; }
    }

    // ---------------------------------------------------------------- weapons.py
    public class WeaponVoice {
        readonly List<KeyValuePair<string, string>> names;
        public WeaponVoice(List<KeyValuePair<string, string>> map) {
            // longest prefix first; a stable sort keeps the file order for equal lengths (like Python's sorted)
            names = (map ?? new List<KeyValuePair<string, string>>()).Select(kv => new KeyValuePair<string, string>(kv.Key.ToLowerInvariant(), kv.Value))
                .OrderBy(kv => -kv.Key.Length).ToList();
        }
        public static int? SizeOf(string feedName) {
            Match m = Regex.Match(feedName, @"_S(\d{1,2})(?:_|$)");
            return m.Success ? (int?)int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        }
        public static string ClassOf(string feedName) { return Regex.Replace(feedName, @"_\d{6,}$", ""); }
        public string NameClip(string feedName) {
            string cls = ClassOf(feedName).ToLowerInvariant();
            foreach (KeyValuePair<string, string> kv in names) if (cls.StartsWith(kv.Key, StringComparison.Ordinal)) return kv.Value;
            return "weapon";
        }
        public List<string> Clips(string feedName) {
            List<string> parts = new List<string>();
            int? size = SizeOf(feedName);
            if (size != null) parts.Add("weapons/size_" + size.Value + ".wav");
            parts.Add("weapons/" + NameClip(feedName) + ".wav");
            parts.Add("weapons/inop.wav");
            return parts;
        }
    }

    public class GunWatch {
        public const double InopAfterS = 5.0;
        const int MaxGuns = 100, MaxName = 128, MaxKept = 200;   // far beyond any ship; what is remembered stays small whatever is sent
        Dictionary<string, double> since; HashSet<string> inop;
        public List<string> Queue;
        public GunWatch() { Reset(); }
        public void Reset() { since = new Dictionary<string, double>(); inop = new HashSet<string>(); Queue = new List<string>(); }
        public void Update(object gunsObj, double t, bool settled) {
            List<object> guns = gunsObj as List<object>;
            if (guns == null) return;
            List<Dictionary<string, object>> powered = new List<Dictionary<string, object>>();
            foreach (object o in guns.Take(MaxGuns)) { Dictionary<string, object> g = o as Dictionary<string, object>; if (g != null && VD.Truthy(VD.G(g, "is_powered"))) powered.Add(g); }
            int ready = powered.Count(g => VD.Truthy(VD.G(g, "ready_to_fire")));
            HashSet<string> present = new HashSet<string>();
            foreach (Dictionary<string, object> g in powered) {
                string name = VD.S(VD.G(g, "name")); if (name.Length > MaxName) name = name.Substring(0, MaxName);
                present.Add(name);
                if (VD.Truthy(VD.G(g, "ready_to_fire"))) { since.Remove(name); inop.Remove(name); continue; }
                if (!since.ContainsKey(name)) since[name] = t;
                if (settled && !inop.Contains(name) && t - since[name] >= InopAfterS && ready >= 1) { inop.Add(name); if (Queue.Count < MaxKept) Queue.Add(name); }
            }
            foreach (string name in since.Keys.ToList()) if (!present.Contains(name)) since.Remove(name);
            if (inop.Count > MaxKept) inop.IntersectWith(present);
        }
    }

    // ---------------------------------------------------------------- ship_voice.py
    public class ShipVoice {
        static readonly string[][] Systems = {   // feed power switch -> clip name (voice\systems\<name>_online.wav)
            new[] { "powerplants", "power_plant" }, new[] { "engines", "engines" }, new[] { "shield_generators", "shields" },
            new[] { "weapons", "weapons" }, new[] { "life_support", "life_support" }, new[] { "sensors", "sensors" }, new[] { "coolers", "coolers" } };
        const double GroupGapS = 0.7, QuantumShieldQuietS = 3.0, JumpMinS = 1.0;
        const int GroupMin = 3, MaxWaiting = 100;   // callouts still to be spoken
        static readonly string[] Lit = { "NOMINAL", "MINOR_ON", "MINOR_FLASHING", "MAJOR_ON", "MAJOR_FLASHING" };
        static readonly string[] Major = { "MAJOR_ON", "MAJOR_FLASHING" };

        Dictionary<string, bool> power;
        List<Tuple<double, string, bool>> pending;
        public List<List<string>> Queue;
        bool? qdrv; double? qdrvChanged, jumpSince;
        Dictionary<string, double> events;
        public ShipVoice() { Reset(); }
        public void Reset() {
            power = null; pending = new List<Tuple<double, string, bool>>(); Queue = new List<List<string>>();
            qdrv = null; qdrvChanged = null; jumpSince = null; events = new Dictionary<string, double>();
        }
        public bool Event(string name, double now) { double u; return events.TryGetValue(name, out u) && now < u; }

        static bool Jumping(VGameState s) {
            List<bool> forced = new List<bool>();
            string[][] pairs = { new[] { "gsafe_on", "gsafe_active" }, new[] { "esp_on", "esp_active" } };
            foreach (string[] p in pairs)
                if (s.Bool(p[0]) != false) forced.Add(s.Bool(p[0]) != false && s.Bool(p[1]) == false);
            if (forced.Count > 0) return forced.All(x => x);
            return VD.In(s.Str("thr_light"), Major);
        }

        public void Update(VGameState s, double t, bool settled, double pulseS, bool systemsSettled) {
            string q = s.Str("qdrv_light");
            if (q != null) {
                bool on = VD.In(q, Lit);
                if (qdrv != null && on != qdrv.Value) { qdrvChanged = t; if (settled) events[on ? "quantum_on" : "quantum_off"] = t + pulseS; }
                qdrv = on;
            }
            if (qdrv == true && Jumping(s)) {
                if (jumpSince == null) { jumpSince = t; if (settled) events["jump_start"] = t + pulseS; }
            } else if (jumpSince != null) {
                if (settled && t - jumpSince.Value >= JumpMinS) events["jump_end"] = t + pulseS;
                jumpSince = null;
            }
            Dictionary<string, object> pw = s.Get("power_state") as Dictionary<string, object>;
            if (pw != null) {
                Dictionary<string, bool> now = new Dictionary<string, bool>();
                foreach (string[] sy in Systems) now[sy[0]] = VD.Truthy(VD.G(pw, sy[0]));
                if (power != null && systemsSettled)
                    foreach (string[] sy in Systems) {
                        if (now[sy[0]] == power[sy[0]]) continue;
                        if (sy[0] == "shield_generators" && (qdrv == true || (qdrvChanged != null && t - qdrvChanged.Value <= QuantumShieldQuietS))) continue;
                        if (pending.Count < MaxWaiting) pending.Add(Tuple.Create(t, sy[1], now[sy[0]]));
                    }
                power = now;
            }
            if (pending.Count > 0 && t - pending[pending.Count - 1].Item1 > GroupGapS) Flush();
        }
        void Flush() {
            List<Tuple<double, string, bool>> group = pending; pending = new List<Tuple<double, string, bool>>();
            if (Queue.Count >= MaxWaiting) return;
            HashSet<bool> ons = new HashSet<bool>(group.Select(g => g.Item3));
            if (group.Count >= GroupMin && ons.Count == 1) {
                Queue.Add(new List<string> { ons.First() ? "systems/systems_online.wav" : "systems/systems_offline.wav" }); return;
            }
            foreach (Tuple<double, string, bool> g in group) Queue.Add(new List<string> { "systems/" + g.Item2 + "_" + (g.Item3 ? "online" : "offline") + ".wav" });
        }
    }

    // ---------------------------------------------------------------- signals.py
    public class VSignals {
        const double ReadyAfterOffS = 1.0, ReadyPulseS = 3.0, CoupledHoldS = 1.0, SettleS = 3.0, SystemsSettleS = 1.0, PulseS = 3.0;
        const double AtmSteadyS = 2.0, AtmMinDensity = 0.0005, PlanetRecentS = 60.0, BrakeWindowS = 0.7;
        static readonly string[] Minor = { "MINOR_ON", "MINOR_FLASHING" }, Major = { "MAJOR_ON", "MAJOR_FLASHING" };
        static readonly string[] OnStates = { "DEPLOYING", "DEPLOYED" }, OffStates = { "RETRACTING", "RETRACTED" };

        public string Ship;
        readonly Dictionary<string, string> wingGuns = new Dictionary<string, string>();
        public readonly GunWatch Guns = new GunWatch();
        public readonly ShipVoice Voice = new ShipVoice();

        public bool H2Armed, QtArmed; bool boostWasLow; public double BoostReadyUntil; double? critOffSince;
        public Dictionary<string, int[]> Cm;   // "DECOY" / "NOISE" -> {amount, most seen in this ship}
        bool? coupledLast; Tuple<bool, double> coupledCand;
        double? shipSince; string vtol; public string Wings; Dictionary<string, double> events;
        List<double[]> vsHist; public double DescentBraking; string gear; bool? landed; bool? inAtmo; Tuple<bool, double> atmoCandidate;
        public bool ThrMinorSeen; double? lastPlanetT; public double? ThrMajorSince;

        public VSignals(Dictionary<string, string> wing) {
            if (wing != null) foreach (KeyValuePair<string, string> kv in wing) wingGuns[kv.Key.ToLowerInvariant()] = kv.Value;
            Reset();
        }
        public void Reset() {
            H2Armed = false; QtArmed = false; boostWasLow = false; BoostReadyUntil = 0.0; critOffSince = null;
            Cm = new Dictionary<string, int[]>(); coupledLast = null; coupledCand = null; shipSince = null;
            vtol = null; Wings = null; events = new Dictionary<string, double>(); vsHist = new List<double[]>(); DescentBraking = 0.0;
            gear = null; landed = null; inAtmo = null; atmoCandidate = null; ThrMinorSeen = false; lastPlanetT = null; ThrMajorSince = null;
            Guns.Reset(); Voice.Reset();
        }
        public bool Event(string name, double now) { double u; return events.TryGetValue(name, out u) && now < u; }

        public void Update(VGameState s, double t) {
            string ship = s.Str("ship_model"); if (ship == "") ship = null;
            if (ship != Ship || shipSince == null) {
                if (ship != Ship) Reset();
                Ship = ship; shipSince = t;
            }
            bool settled = shipSince != null && t - shipSince.Value >= SettleS;
            VtolAndWings(s, t, settled);
            Braking(s, t);
            Guns.Update(s.Get("weapon_list"), t, settled);
            bool systemsSettled = shipSince != null && t - shipSince.Value >= SystemsSettleS;
            Voice.Update(s, t, settled, PulseS, systemsSettled);
            GearAtmoDrives(s, t, settled);
            bool? coupled = s.Bool("coupled");
            if (coupled != null) {
                if (coupledLast == null) coupledLast = coupled;
                else if (coupled == coupledLast) coupledCand = null;
                else if (coupledCand == null || coupledCand.Item1 != coupled.Value) coupledCand = Tuple.Create(coupled.Value, t);
                else if (t - coupledCand.Item2 >= CoupledHoldS) {
                    if (settled) events[coupled.Value ? "coupled" : "decoupled"] = t + PulseS;
                    coupledLast = coupled; coupledCand = null;
                }
            }
            double? h2 = s.Num("hydrogen_fuel"), qt = s.Num("quantum_fuel");
            if (h2 != null && h2.Value > 0.001) H2Armed = true;
            if (qt != null && qt.Value > 0.001) QtArmed = true;
            bool? critical = s.Bool("boost_critical");
            if (critical == true) { boostWasLow = true; critOffSince = null; }
            else if (critical == false) {
                if (critOffSince == null) critOffSince = t;
                if (boostWasLow && t - critOffSince.Value >= ReadyAfterOffS) { boostWasLow = false; BoostReadyUntil = t + ReadyPulseS; }
            }
            List<object> cms = s.Get("countermeasures") as List<object>;
            if (cms != null)
                foreach (object o in cms) {
                    Dictionary<string, object> c = o as Dictionary<string, object>; if (c == null) continue;
                    string kind = VFields.EnumName(VD.G(c, "type"), VFields.Cm, "COUNTERMEASURE_TYPE_"); if (kind != "DECOY" && kind != "NOISE") continue;   // the only two there are callouts for
                    object am = VD.G(c, "amount");
                    int amount = VFields.IsNum(am) ? (int)Convert.ToDouble(am, CultureInfo.InvariantCulture) : 0;
                    int[] e; if (!Cm.TryGetValue(kind, out e)) { e = new[] { amount, 0 }; Cm[kind] = e; }
                    e[0] = amount; e[1] = Math.Max(e[1], amount);
                }
        }

        void VtolAndWings(VGameState s, double t, bool settled) {
            string v = s.Str("vtol");
            string vt = VD.In(v, OnStates) ? "on" : VD.In(v, OffStates) ? "off" : null;
            if (vt != null) {
                if (settled && vtol != null && vt != vtol) events["vtol_" + vt] = t + PulseS;
                vtol = vt;
            }
            string wings = null;
            string tr = s.Str("transformation");
            if (VD.In(tr, OnStates)) wings = "out";
            else if (VD.In(tr, OffStates)) wings = "in";
            else {
                string marker; wingGuns.TryGetValue((Ship ?? "").ToLowerInvariant(), out marker);
                List<object> guns = s.Get("weapon_list") as List<object>;
                if (!string.IsNullOrEmpty(marker) && guns != null)
                    wings = guns.Any(g => VD.S(VD.G(g as Dictionary<string, object>, "name")).ToLowerInvariant().Contains(marker.ToLowerInvariant())) ? "out" : "in";
            }
            if (wings != null) {
                if (settled && Wings != null && wings != Wings) events["wings_" + wings] = t + PulseS;
                Wings = wings;
            }
        }

        void GearAtmoDrives(VGameState s, double t, bool settled) {
            string g = s.Str("gear");
            string gr = g == "DEPLOYED" ? "down" : g == "RETRACTED" ? "up" : null;
            if (gr != null) {
                if (settled && gear != null && gr != gear) events["gear_" + gr] = t + PulseS;
                gear = gr;
            }
            bool? l = s.Bool("is_landed");
            if (l != null) {
                if (settled && landed != null && l != landed) events[l.Value ? "touchdown" : "takeoff"] = t + PulseS;
                landed = l;
            }
            if (s.Num("altitude") != null) lastPlanetT = t;
            bool nearPlanet = lastPlanetT != null && t - lastPlanetT.Value <= PlanetRecentS;
            double? d = s.Num("atmospheric_density");
            if (d != null) {
                bool air = d.Value > AtmMinDensity;
                if (inAtmo == null) inAtmo = air;
                else if (air != inAtmo.Value) {
                    if (atmoCandidate == null || atmoCandidate.Item1 != air) atmoCandidate = Tuple.Create(air, t);
                    else if (t - atmoCandidate.Item2 >= AtmSteadyS) {
                        inAtmo = air; atmoCandidate = null;
                        if (settled && nearPlanet) events[air ? "atmo_enter" : "atmo_leave"] = t + PulseS;
                    }
                } else atmoCandidate = null;
            }
            string thr = s.Str("thr_light");
            if (VD.In(thr, Minor)) ThrMinorSeen = true;
            if (VD.In(thr, Major)) { if (ThrMajorSince == null) ThrMajorSince = t; }
            else ThrMajorSince = null;
        }

        void Braking(VGameState s, double t) {
            double? vs = s.Num("vertical_speed");
            if (vs == null) { vsHist.Clear(); DescentBraking = 0.0; return; }
            if (vsHist.Count > 0 && vsHist[vsHist.Count - 1][0] == t) return;
            vsHist.Add(new[] { t, vs.Value });
            while (vsHist.Count > 0 && t - vsHist[0][0] > BrakeWindowS) vsHist.RemoveAt(0);
            double t0 = vsHist[0][0], vs0 = vsHist[0][1];
            DescentBraking = t - t0 >= 0.3 ? (vs.Value - vs0) / (t - t0) : 0.0;
        }
    }

    // ---------------------------------------------------------------- ships.py
    public class VShipEntry { public string Name, MakerCode, Maker, Size, Type, Kind; public HashSet<string> Tok; public string MakerLower; }
    public class VShipInfo { public string Cls, Source, Matched; public bool GroundVehicle, NoGroundAlerts; }

    public class ShipMatcher {
        static readonly HashSet<string> Noise = new HashSet<string> { "pu", "ai", "unmanned", "template", "base", "scitem" };
        public readonly List<VShipEntry> Ships = new List<VShipEntry>();
        readonly HashSet<string> makers = new HashSet<string>();
        public static HashSet<string> Tokens(string text) {
            string t = (text ?? "").ToLowerInvariant().Replace("-", " ").Replace("_", " ").Replace("'", "");
            t = Regex.Replace(t, @"\bmk\s*(ii|2)\b", "mk2");
            t = Regex.Replace(t, @"\bmk\s*(i|1)\b", "mk1");
            HashSet<string> r = new HashSet<string>();
            foreach (string w in Regex.Split(t, "[^a-z0-9]+")) if (w.Length > 0 && !Noise.Contains(w)) r.Add(w);
            return r;
        }
        static readonly Dictionary<string, string> SizeToClass = new Dictionary<string, string> { { "snub", "small" }, { "small", "small" }, { "medium", "medium" }, { "large", "heavy" }, { "capital", "heavy" } };
        public static string Kind(VShipEntry e) {
            string size = (e.Size ?? "").ToLowerInvariant(), typ = (e.Type ?? "").ToLowerInvariant();
            if (size == "" || size == "vehicle" || typ == "ground") return "ground";
            string c; return SizeToClass.TryGetValue(size, out c) ? c : null;
        }
        public ShipMatcher(IEnumerable<VShipEntry> ships) {
            foreach (VShipEntry s in ships) {
                string k = Kind(s); if (k == null) continue;
                s.Kind = k; s.Tok = Tokens(s.Name); s.MakerLower = (s.MakerCode ?? "").ToLowerInvariant();
                Ships.Add(s); makers.Add(s.MakerLower);
            }
        }
        public VShipEntry Match(string model) {
            string[] parts = model.ToLowerInvariant().Split(new[] { '_' }, 2);
            string maker = makers.Contains(parts[0]) ? parts[0] : null;
            HashSet<string> want = Tokens(maker != null && parts.Length > 1 ? parts[1] : model);
            if (want.Count == 0) return null;
            IEnumerable<VShipEntry> pool = maker != null ? Ships.Where(s => s.MakerLower == maker) : Ships;
            List<VShipEntry> best = new List<VShipEntry>(); int bh = 0, be = 0; bool have = false;
            foreach (VShipEntry s in pool) {
                int hits = s.Tok.Count(w => want.Contains(w));
                if (hits == 0) continue;
                int extra = -s.Tok.Count(w => !want.Contains(w));
                if (!have || hits > bh || (hits == bh && extra > be)) { best = new List<VShipEntry> { s }; bh = hits; be = extra; have = true; }
                else if (hits == bh && extra == be) best.Add(s);
            }
            if (best.Count == 0) return null;
            if (best.Select(s => s.Kind).Distinct().Count() > 1) return null;
            return best[0];
        }
    }

    public class ShipClasses {
        public static readonly List<KeyValuePair<string, string>> Overrides = new List<KeyValuePair<string, string>> {   // ship_classes.toml [ships]
            new KeyValuePair<string, string>("ANVL_Asgard", "medium"), new KeyValuePair<string, string>("ARGO_RAFT", "medium"),
            new KeyValuePair<string, string>("DRAK_Vulture", "medium"), new KeyValuePair<string, string>("VNCL_Scythe", "small"),
            new KeyValuePair<string, string>("ARGO_MOTH", "heavy") };
        public static readonly string[] NoGroundNames = {   // ship_classes.toml [no_ground_alerts]
            "ROC", "Greycat ROC", "Ursa", "Nova", "Spartan", "Lynx", "Cyclone", "Storm", "Ballista", "Centurion", "Mule", "PTV", "STV", "MTC",
            "Ranger", "G12", "G12a", "G12r", "ATLS", "MDC", "ORIG_X1", "XNAA_Nox", "DRAK_Dragonfly", "MRAI_Pulse", "CNOU_HoverQuad" };
        public static readonly Dictionary<string, string> WingGuns = new Dictionary<string, string> { { "DRAK_Corsair", "_S5" } };   // [wing_guns]
        public const string Default = "medium";

        readonly Dictionary<string, string> ships = new Dictionary<string, string>();
        readonly List<KeyValuePair<string, string>> families = new List<KeyValuePair<string, string>>();
        readonly List<string> noGroundPrefixes = new List<string>();
        readonly List<HashSet<string>> noGroundWords = new List<HashSet<string>>();
        public readonly ShipMatcher Matcher;
        readonly Dictionary<string, string> overrideByEntry = new Dictionary<string, string>();
        readonly Dictionary<string, VShipInfo> cache = new Dictionary<string, VShipInfo>();

        public ShipClasses(IEnumerable<KeyValuePair<string, string>> overrides, IEnumerable<KeyValuePair<string, string>> fams, IEnumerable<string> noGround, IEnumerable<VShipEntry> db) {
            foreach (KeyValuePair<string, string> kv in overrides) ships[kv.Key.ToLowerInvariant()] = kv.Value;
            families = (fams ?? new List<KeyValuePair<string, string>>()).Select(kv => new KeyValuePair<string, string>(kv.Key.ToLowerInvariant(), kv.Value)).OrderBy(kv => -kv.Key.Length).ToList();
            foreach (string n in noGround) { if (n.Contains("_")) noGroundPrefixes.Add(n.ToLowerInvariant()); else noGroundWords.Add(ShipMatcher.Tokens(n)); }
            Matcher = new ShipMatcher(db ?? new List<VShipEntry>());
            foreach (KeyValuePair<string, string> kv in overrides) { VShipEntry e = Matcher.Match(kv.Key); if (e != null) overrideByEntry[e.Name] = kv.Value; }
        }
        public static ShipClasses Standard(IEnumerable<VShipEntry> db) { return new ShipClasses(Overrides, null, NoGroundNames, db); }

        public VShipInfo Info(string model) {
            if (string.IsNullOrEmpty(model)) return new VShipInfo { Cls = Default, Source = "no ship" };
            if (model.Length > 128) model = model.Substring(0, 128);
            VShipInfo r;
            if (cache.TryGetValue(model, out r)) return r;
            if (cache.Count >= 256) cache.Clear();
            string key = model.ToLowerInvariant(); r = null; string c;
            if (ships.TryGetValue(key, out c)) r = new VShipInfo { Cls = c, Source = "override" };
            else foreach (KeyValuePair<string, string> f in families) if (key.StartsWith(f.Key, StringComparison.Ordinal)) { r = new VShipInfo { Cls = f.Value, Source = "override" }; break; }
            VShipEntry e = Matcher.Match(model);
            if (r == null && e != null && overrideByEntry.ContainsKey(e.Name)) r = new VShipInfo { Cls = overrideByEntry[e.Name], Source = "override" };
            if (r == null && e != null) r = new VShipInfo { Cls = e.Kind == "ground" ? Default : e.Kind, Source = "ship list", GroundVehicle = e.Kind == "ground", Matched = e.Name };
            else if (r != null && e != null) { r.GroundVehicle = e.Kind == "ground"; r.Matched = e.Name; }
            if (r == null) r = new VShipInfo { Cls = Default, Source = "unknown" };
            r.NoGroundAlerts = NoGroundFor(model, e);
            cache[model] = r;
            return r;
        }
        bool NoGroundFor(string model, VShipEntry e) {
            string key = (model ?? "").ToLowerInvariant();
            if (noGroundPrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal))) return true;
            HashSet<string> have = ShipMatcher.Tokens(model ?? "");
            if (e != null) { have.UnionWith(e.Tok); have.UnionWith(ShipMatcher.Tokens(e.Maker ?? "")); }
            return noGroundWords.Any(w => w.Count > 0 && w.IsSubsetOf(have));
        }

        // voice\ships.txt: name|maker code|maker|size|type
        public static List<VShipEntry> LoadDb(string path) {
            List<VShipEntry> l = new List<VShipEntry>();
            if (!File.Exists(path)) return l;
            foreach (string line in File.ReadAllLines(path)) {
                if (line.StartsWith("#") || line.Trim().Length == 0) continue;
                string[] p = line.Split('|'); if (p.Length < 5) continue;
                l.Add(new VShipEntry { Name = p[0], MakerCode = p[1], Maker = p[2], Size = p[3], Type = p[4] });
            }
            return l;
        }
        // voice\weapons.txt: <start of the class name>=<clip>
        public static List<KeyValuePair<string, string>> LoadWeapons(string path) {
            List<KeyValuePair<string, string>> l = new List<KeyValuePair<string, string>>();
            if (!File.Exists(path)) return l;
            foreach (string line in File.ReadAllLines(path)) {
                if (line.StartsWith("#")) continue;
                int i = line.IndexOf('='); if (i <= 0) continue;
                l.Add(new KeyValuePair<string, string>(line.Substring(0, i).Trim(), line.Substring(i + 1).Trim()));
            }
            return l;
        }
    }

    // ---------------------------------------------------------------- settings.toml [alerts.*]
    public class VAlert {
        public string Name, Label, Group, Sound;
        public bool Loop, Enabled = true;
        public double Repeat, Cooldown, Quiet; public int MaxPlays; public double? Confirm;
        public Dictionary<string, double> P = new Dictionary<string, double>();
        public double G(string k, double def) { double v; return P.TryGetValue(k, out v) ? v : def; }
    }

    public static class VAlerts {
        // [engine] priority: most urgent first
        public static readonly string[] Priority = { "pull_up", "terrain", "missile", "chaff", "lock", "sink_rate", "too_low_gear",
            "surfaces_warning", "drives_critical", "drives_damaged", "weapon_inop", "flares_out", "chaff_out", "bingo_fuel", "bingo_quantum",
            "boost_low", "flares_low", "chaff_low", "decoupled", "coupled", "touchdown", "takeoff", "gear_up", "gear_down", "vtol_on", "vtol_off",
            "wings_out", "wings_in", "atmo_enter", "atmo_leave", "quantum_jump", "quantum_complete", "quantum_on", "quantum_off", "systems",
            "boost_ready", "proximity", "hit" };
        public const double ConfirmS = 1.5, ClearS = 0.5;

        static VAlert A(string name, string group, string label, string sound, bool loop, double repeat, double cooldown, double? confirm, params object[] kv) {
            VAlert a = new VAlert { Name = name, Group = group, Label = label, Sound = sound, Loop = loop, Repeat = repeat, Cooldown = cooldown, Confirm = confirm };
            for (int i = 0; i + 1 < kv.Length; i += 2) {
                string k = (string)kv[i];
                if (k == "max_plays") a.MaxPlays = Convert.ToInt32(kv[i + 1]);
                else if (k == "quiet_seconds") a.Quiet = Convert.ToDouble(kv[i + 1]);
                else a.P[k] = Convert.ToDouble(kv[i + 1]);
            }
            return a;
        }
        public static List<VAlert> Catalog() {
            const string G = "Ground", C = "Combat", S = "Status", V = "Ship voice";
            return new List<VAlert> {
                A("pull_up", G, "Pull up", "pull_up.wav", false, 2, 2, 0.3, "min_descent_mps", 50),
                A("terrain", G, "Terrain", "terrain.wav", false, 3, 3, 0.3, "below_m", 200, "speed_above_mps", 80, "vs_below_mps", -10,
                  "fallback_enabled", 1, "fallback_near_planet_below_m", 3000, "fallback_vs_below_mps", -10),
                A("missile", C, "Missile warning tone", "missile.wav", true, 0, 0, 0.3),
                A("chaff", C, "Chaff, flares", "chaff_flares.wav", false, 2, 0, 0.3, "max_plays", 2),
                A("lock", C, "Missile lock tone", "lock.wav", true, 0, 0, 0.5),
                A("sink_rate", G, "Sink rate", "sink_rate.wav", false, 3, 3, null, "min_descent_mps", 60, "min_dive_angle_deg", 30),
                A("too_low_gear", G, "Deploy landing gear", "deploy_landing_gear.wav", false, 0, 30, null, "below_m", 50, "speed_below_mps", 60, "descending_mps", 1.0),
                A("decoupled", S, "Decoupled", "decoupled.wav", false, 0, 5, 0.3),
                A("coupled", S, "Coupled", "coupled.wav", false, 0, 5, 0.3),
                A("weapon_inop", C, "Size N, <gun>, INOP", "weapons/inop.wav", false, 0.5, 0, 0),
                A("surfaces_warning", G, "Control surfaces deployed", "warning_control_surfaces.wav", false, 0, 20, 0.5),
                A("drives_critical", C, "Primary drives critical", "primary_drives_critical.wav", false, 0, 60, 1.5, "major_alone_seconds", 8),
                A("drives_damaged", C, "Primary drives damaged", "primary_drives_damaged.wav", false, 0, 60, 1.5),
                A("touchdown", S, "Touchdown", "touchdown.wav", false, 0, 5, 1.0),
                A("takeoff", S, "Takeoff", "takeoff.wav", false, 0, 5, 1.0),
                A("gear_up", S, "Landing gear up", "landing_gear_up.wav", false, 0, 2, 0.3),
                A("gear_down", S, "Landing gear down", "landing_gear_down.wav", false, 0, 2, 0.3),
                A("atmo_enter", S, "Entering atmosphere", "entering_atmosphere.wav", false, 0, 10, 0.3),
                A("atmo_leave", S, "Leaving atmosphere", "leaving_atmosphere.wav", false, 0, 10, 0.3),
                A("quantum_on", V, "Quantum drive engaged", "quantum_engaged.wav", false, 0, 3, 0.3),
                A("quantum_jump", V, "Quantum jump", "quantum_jump.wav", false, 0, 3, 0),
                A("quantum_complete", V, "Quantum travel complete", "quantum_complete.wav", false, 0, 3, 0),
                A("quantum_off", V, "Quantum drive disengaged", "quantum_disengaged.wav", false, 0, 3, 0.3),
                A("systems", V, "Systems online / offline", "systems/systems_online.wav", false, 0.3, 0, 0),
                A("vtol_on", S, "VTOL on", "vtol_on.wav", false, 0, 2, 0.3),
                A("vtol_off", S, "VTOL off", "vtol_off.wav", false, 0, 2, 0.3),
                A("wings_out", S, "Control surface extended", "control_surface_extended.wav", false, 0, 2, 0.3),
                A("wings_in", S, "Control surface retracted", "control_surface_retracted.wav", false, 0, 2, 2.0),
                A("bingo_fuel", S, "Bingo fuel", "bingo_fuel.wav", false, 0, 60, null, "below_percent", 25),
                A("bingo_quantum", S, "Bingo quantum fuel", "bingo_quantum.wav", false, 0, 60, null, "below_percent", 25),
                A("boost_low", S, "Boost low", "boost_low.wav", false, 0, 10, 0.3),
                A("boost_ready", S, "Boost ready", "boost_ready.wav", false, 0, 10, 0.3),
                A("chaff_low", C, "Chaff low", "chaff_low.wav", false, 0, 10, null, "low_percent", 25),
                A("chaff_out", C, "Bingo chaff", "bingo_chaff.wav", false, 0, 10, null),
                A("flares_low", C, "Flares low", "flares_low.wav", false, 0, 10, null, "low_percent", 25),
                A("flares_out", C, "Bingo flares", "bingo_flares.wav", false, 0, 10, null),
                A("proximity", G, "Proximity", "proximity.wav", false, 0, 10, 1.0, "not_below_m", 300, "ground_impact_seconds", 20),
                A("hit", C, "Under attack", "under_attack.wav", false, 0, 0, 0.3, "quiet_seconds", 180),
            };
        }
        // [ship_classes]: seconds to impact per size class + how hard it can brake a descent
        public static readonly Dictionary<string, double[]> ClassLimits = new Dictionary<string, double[]> {
            { "small", new[] { 3.0, 1.5, 35 } }, { "medium", new[] { 4.0, 2.0, 25 } }, { "heavy", new[] { 5.0, 2.5, 18 } } };   // sink_rate_seconds, pull_up_seconds, braking_mps2
        public static readonly string[] GroundAlerts = { "sink_rate", "pull_up", "too_low_gear", "terrain" };            // [ground_alerts]
        public static readonly string[] LandingMuted = { "pull_up", "terrain", "sink_rate", "too_low_gear", "proximity" }; // [landing_mute]
        public const double MuteSpeedBelow = 40;
        public const double TtiMinDescent = 5, BrakingMargin = 0.8, MinBraking = 2.0;                               // [time_to_impact]
    }

    // ---------------------------------------------------------------- rules.py
    public class VResult {
        public bool Active, Approximate; public List<string> Sounds; public Action OnPlayed;
        public static readonly VResult Off = new VResult();
        public static VResult Of(bool a) { return a ? new VResult { Active = true } : Off; }
    }

    public static class VRules {
        static readonly string[] LightOn = { "MINOR_FLASHING", "MINOR_ON", "MAJOR_FLASHING", "MAJOR_ON" };
        static readonly string[] MissileInbound = { "MAJOR_FLASHING", "MAJOR_ON" }, MissileLock = { "MINOR_FLASHING", "MINOR_ON" };
        static readonly string[] GearUp = { "RETRACTED", "RETRACTING" };

        static bool Lt(double? v, double lim) { return v != null && v.Value < lim; }
        static bool Gt(double? v, double lim) { return v != null && v.Value > lim; }

        public static double? TimeToImpact(VGameState s, double minDescent) {
            double? radar = s.Filtered("radar_altitude"), vs = s.Num("vertical_speed");
            if (radar == null || vs == null || -vs.Value <= minDescent) return null;
            return Math.Max(radar.Value, 0.0) / -vs.Value;
        }
        static bool TooClose(VGameState s, Dictionary<string, double> c) {
            double? radar = s.Filtered("radar_altitude"), vs = s.Num("vertical_speed");
            if (radar == null || vs == null) return false;
            double descent = -vs.Value;
            if (descent <= c["min_descent_mps"]) return false;
            double height = descent * c["seconds"], braking = c["braking_mps2"];
            if (braking != 0) height += descent * descent / (2.0 * braking);
            return Math.Max(radar.Value, 0.0) < height;
        }
        static double? DiveAngle(VGameState s) {
            double? vs = s.Num("vertical_speed"), speed = s.Num("speed");
            if (vs == null || speed == null || speed.Value < 1) return null;
            return Math.Asin(Math.Max(-1.0, Math.Min(1.0, -vs.Value / speed.Value))) * 180.0 / Math.PI;
        }
        static bool BrakingOut(VGameState s, Dictionary<string, double> c) {
            double? radar = s.Filtered("radar_altitude"), vs = s.Num("vertical_speed");
            double brake = s.Signals.DescentBraking;
            if (radar == null || vs == null || vs.Value >= 0 || brake < c["min_braking_mps2"]) return false;
            return vs.Value * vs.Value / (2 * brake) < radar.Value * c["braking_margin"];
        }
        static bool InQuantum(VGameState s) { return VD.In(s.Str("qdrv_light"), "NOMINAL", "MINOR_ON", "MINOR_FLASHING", "MAJOR_ON", "MAJOR_FLASHING"); }
        static bool Flying(VGameState s) { return s.Bool("engines_on") != false && s.Bool("is_landed") != true; }
        static int[] CmOf(VGameState s, string which) {
            string kind = which == "chaff" ? "NOISE" : "DECOY";   // [states] countermeasure_types
            int[] e;
            if (!s.Signals.Cm.TryGetValue(kind, out e) || s.Get("countermeasures") == null) return null;
            return e;
        }
        static VResult CmLow(VGameState s, VAlert a, string which) { int[] e = CmOf(s, which); return VResult.Of(e != null && e[1] >= 2 && 0 < e[0] && e[0] <= e[1] * a.G("low_percent", 25) / 100); }
        static VResult CmOut(VGameState s, string which) { int[] e = CmOf(s, which); return VResult.Of(e != null && e[1] > 0 && e[0] == 0); }

        // c = the merged config for sink_rate / pull_up ([time_to_impact] + the alert + this ship's seconds and braking)
        public static VResult Eval(string name, VGameState s, VAlert a, Dictionary<string, double> c) {
            double now = s.Now;
            switch (name) {
                case "proximity": {
                    double? radar = s.Filtered("radar_altitude");
                    bool low = Lt(radar, a.G("not_below_m", 300));
                    double? tti = TimeToImpact(s, a.G("min_descent_mps", 5));
                    bool intoGround = tti != null && tti.Value < a.G("ground_impact_seconds", 20);
                    return VResult.Of(VD.In(s.Str("prox_light"), LightOn) && !low && !intoGround);
                }
                case "missile": case "chaff": return VResult.Of(VD.In(s.Str("missile_light"), MissileInbound));
                case "lock": return VResult.Of(VD.In(s.Str("missile_light"), MissileLock));
                case "hit": return VResult.Of(VD.In(s.Str("hit_light"), LightOn));
                case "sink_rate": {
                    double? angle = DiveAngle(s);
                    bool steep = angle != null && angle.Value >= c["min_dive_angle_deg"];
                    return VResult.Of(TooClose(s, c) && steep && !BrakingOut(s, c));
                }
                case "pull_up": return VResult.Of(TooClose(s, c) && !BrakingOut(s, c));
                case "too_low_gear":
                    if (s.Num("altitude") == null) return VResult.Off;
                    if (!Lt(s.Num("vertical_speed"), -a.G("descending_mps", 1.0))) return VResult.Off;
                    return VResult.Of(Lt(s.Num("radar_altitude"), a.P["below_m"]) && Lt(s.Num("speed"), a.P["speed_below_mps"]) && VD.In(s.Str("gear"), GearUp));
                case "terrain": {
                    bool prox = VD.In(s.Str("prox_light"), LightOn);
                    bool fast = Gt(s.Num("speed"), a.P["speed_above_mps"]);
                    bool desc = Lt(s.Num("vertical_speed"), a.G("vs_below_mps", -10));
                    double? radar = s.Filtered("radar_altitude");
                    if (radar != null) return VResult.Of(prox && fast && desc && radar.Value < a.P["below_m"]);
                    if (a.G("fallback_enabled", 1) == 0) return VResult.Off;
                    bool nearPlanet = Lt(s.Num("altitude"), a.P["fallback_near_planet_below_m"]);
                    desc = Lt(s.Num("vertical_speed"), a.P["fallback_vs_below_mps"]);
                    bool act = prox && fast && nearPlanet && desc;
                    return new VResult { Active = act, Approximate = act };
                }
                case "decoupled": return VResult.Of(s.Signals.Event("decoupled", now) && s.Bool("coupled") == false && Flying(s));
                case "coupled": return VResult.Of(s.Signals.Event("coupled", now) && s.Bool("coupled") == true && Flying(s));
                case "drives_damaged": return VResult.Of(VD.In(s.Str("thr_light"), "MINOR_ON", "MINOR_FLASHING") && !InQuantum(s));
                case "drives_critical": {
                    if (!VD.In(s.Str("thr_light"), "MAJOR_ON", "MAJOR_FLASHING") || InQuantum(s)) return VResult.Off;
                    double? since = s.Signals.ThrMajorSince;
                    bool longEnough = since != null && now - since.Value >= a.G("major_alone_seconds", 8);
                    return VResult.Of(s.Signals.ThrMinorSeen || longEnough);
                }
                case "gear_up": case "gear_down": case "atmo_enter": case "atmo_leave": case "vtol_on": case "vtol_off": case "wings_out": case "wings_in":
                    return VResult.Of(s.Signals.Event(name, now));
                case "touchdown": return VResult.Of(s.Signals.Event("touchdown", now) && s.Bool("is_landed") == true);
                case "takeoff": return VResult.Of(s.Signals.Event("takeoff", now) && s.Bool("is_landed") == false);
                case "surfaces_warning":
                    return VResult.Of(s.Signals.Wings == "out" && VD.In(s.Str("gear"), "DEPLOYED", "DEPLOYING") && VD.In(s.Str("prox_light"), LightOn));
                case "weapon_inop": {
                    List<string> queue = s.Signals.Guns.Queue;
                    if (queue.Count == 0) return VResult.Off;
                    string gun = queue[0];
                    return new VResult { Active = true, Sounds = s.WeaponVoice.Clips(gun), OnPlayed = delegate { if (queue.Count > 0 && queue[0] == gun) queue.RemoveAt(0); } };
                }
                case "quantum_on": return VResult.Of(s.Signals.Voice.Event("quantum_on", now));
                case "quantum_jump": return VResult.Of(s.Signals.Voice.Event("jump_start", now));
                case "quantum_complete": return VResult.Of(s.Signals.Voice.Event("jump_end", now));
                case "quantum_off": return VResult.Of(s.Signals.Voice.Event("quantum_off", now));
                case "systems": {
                    List<List<string>> queue = s.Signals.Voice.Queue;
                    if (queue.Count == 0) return VResult.Off;
                    List<string> clips = queue[0];
                    return new VResult { Active = true, Sounds = clips, OnPlayed = delegate { if (queue.Count > 0 && ReferenceEquals(queue[0], clips)) queue.RemoveAt(0); } };
                }
                case "bingo_fuel": { double? h2 = s.Num("hydrogen_fuel"); return VResult.Of(s.Signals.H2Armed && h2 != null && 0 < h2.Value * 100 && h2.Value * 100 < a.P["below_percent"]); }
                case "bingo_quantum": { double? qt = s.Num("quantum_fuel"); return VResult.Of(s.Signals.QtArmed && qt != null && 0 < qt.Value * 100 && qt.Value * 100 < a.P["below_percent"]); }
                case "boost_low": return VResult.Of(s.Bool("boost_critical") == true);
                case "boost_ready": return VResult.Of(now < s.Signals.BoostReadyUntil);
                case "chaff_low": return CmLow(s, a, "chaff");
                case "chaff_out": return CmOut(s, "chaff");
                case "flares_low": return CmLow(s, a, "flares");
                case "flares_out": return CmOut(s, "flares");
            }
            return VResult.Off;
        }

        // RULES registry: the fields each rule needs (any one set will do)
        static readonly Dictionary<string, string[][]> Needs = new Dictionary<string, string[][]> {
            { "pull_up", new[] { new[] { "radar_altitude", "vertical_speed" } } },
            { "terrain", new[] { new[] { "prox_light", "speed", "radar_altitude" }, new[] { "prox_light", "speed", "altitude", "vertical_speed" } } },
            { "missile", new[] { new[] { "missile_light" } } }, { "chaff", new[] { new[] { "missile_light" } } }, { "lock", new[] { new[] { "missile_light" } } },
            { "sink_rate", new[] { new[] { "radar_altitude", "vertical_speed" } } },
            { "too_low_gear", new[] { new[] { "radar_altitude", "speed", "gear" } } },
            { "proximity", new[] { new[] { "prox_light" } } },
            { "decoupled", new[] { new[] { "coupled" } } }, { "coupled", new[] { new[] { "coupled" } } },
            { "weapon_inop", new[] { new[] { "weapon_list" } } },
            { "drives_damaged", new[] { new[] { "thr_light" } } }, { "drives_critical", new[] { new[] { "thr_light" } } },
            { "gear_up", new[] { new[] { "gear" } } }, { "gear_down", new[] { new[] { "gear" } } },
            { "touchdown", new[] { new[] { "is_landed" } } }, { "takeoff", new[] { new[] { "is_landed" } } },
            { "quantum_on", new[] { new[] { "qdrv_light" } } }, { "quantum_jump", new[] { new[] { "qdrv_light" } } },
            { "quantum_complete", new[] { new[] { "qdrv_light" } } }, { "quantum_off", new[] { new[] { "qdrv_light" } } },
            { "systems", new[] { new[] { "power_state" } } },
            { "atmo_enter", new[] { new[] { "atmospheric_density" } } }, { "atmo_leave", new[] { new[] { "atmospheric_density" } } },
            { "surfaces_warning", new[] { new[] { "gear", "prox_light" } } },
            { "vtol_on", new[] { new[] { "vtol" } } }, { "vtol_off", new[] { new[] { "vtol" } } },
            { "wings_out", new[] { new[] { "ship_model" } } }, { "wings_in", new[] { new[] { "ship_model" } } },
            { "bingo_fuel", new[] { new[] { "hydrogen_fuel" } } }, { "bingo_quantum", new[] { new[] { "quantum_fuel" } } },
            { "boost_low", new[] { new[] { "boost_critical" } } }, { "boost_ready", new[] { new[] { "boost_critical" } } },
            { "chaff_low", new[] { new[] { "countermeasures" } } }, { "chaff_out", new[] { new[] { "countermeasures" } } },
            { "flares_low", new[] { new[] { "countermeasures" } } }, { "flares_out", new[] { new[] { "countermeasures" } } },
            { "hit", new[] { new[] { "hit_light" } } },
        };
        public static bool Available(string name, VGameState s) { return Needs[name].Any(opt => opt.All(s.Available)); }
    }

    // ---------------------------------------------------------------- sound.py BasePlayer: what the engine sees
    public abstract class VPlayer {
        public string LoopName, VoiceName; public double VoiceUntil;
        readonly object vgate = new object();
        readonly Dictionary<string, double> volumes = new Dictionary<string, double>();
        readonly HashSet<string> mutes = new HashSet<string>();
        public double Master = 1.0;
        public void SetVolume(string n, double v) { lock (vgate) volumes[n] = Math.Max(0, v); }
        public void SetMute(string n, bool m) { lock (vgate) { if (m) mutes.Add(n); else mutes.Remove(n); } }
        public bool IsMuted(string n) { lock (vgate) return mutes.Contains(n); }
        public double Gain(string n) { lock (vgate) { double v; if (n == null || mutes.Contains(n)) return 0; return (volumes.TryGetValue(n, out v) ? v : 1.0) * Master; } }
        public double Volume(string n) { lock (vgate) { double v; return volumes.TryGetValue(n, out v) ? v : 1.0; } }
        public bool VoiceBusy(double now) { return VoiceName != null && now < VoiceUntil; }
        public abstract void Loop(string name, string file, double now);
        public abstract void StopLoop();
        public abstract void PlayOnce(string name, List<string> files, double now);
        public abstract void Stop();
        public virtual void Update(double now) { }
    }

    public class FakePlayer : VPlayer {
        public readonly double Seconds;
        public readonly List<string> Calls = new List<string>();   // "<time> play|loop|stop <alert> <files>"
        public FakePlayer(double seconds) { Seconds = seconds; }
        public override void PlayOnce(string name, List<string> files, double now) {
            if (IsMuted(name)) return;
            Calls.Add("play " + name + " " + string.Join("+", files));
            VoiceName = name; VoiceUntil = now + Seconds;
        }
        public override void Loop(string name, string file, double now) { Calls.Add("loop " + name); LoopName = name; }
        public override void StopLoop() { Calls.Add("stop " + LoopName); LoopName = null; }
        public override void Stop() { Calls.Add("stop " + LoopName); LoopName = null; VoiceName = null; }
    }

    // ---------------------------------------------------------------- engine.py
    public class VTrack {
        public string Name; public VAlert Cfg;
        public double? TrueSince, FalseSince, LastPlayed, LastTrue; public bool Confirmed, Approximate, Available = true;
        public int Plays; public double QuietBefore = double.PositiveInfinity; public VResult Result;
    }

    public class VEngine {
        public readonly ShipClasses Ships;
        public string ShipModel, ShipClass = ShipClasses.Default, GroundOff;
        public bool Muted;
        public readonly VPlayer Player;
        public readonly List<string> Priority;
        public readonly Dictionary<string, VTrack> Tracks = new Dictionary<string, VTrack>();
        public Action<string, bool, bool, double> OnChange;

        public VEngine(VPlayer player, ShipClasses ships, List<VAlert> catalog) {
            Player = player; Ships = ships;
            Dictionary<string, VAlert> byName = catalog.ToDictionary(a => a.Name);
            Priority = VAlerts.Priority.Where(n => byName[n].Enabled).ToList();
            foreach (string n in Priority) Tracks[n] = new VTrack { Name = n, Cfg = byName[n] };
        }

        public void Tick(VGameState s, double now) {
            Muted = LandingMute(s);
            double[] lim = ShipLimits(s);
            GroundOff = GroundOffReason(s);
            foreach (string name in Priority) {
                VTrack tr = Tracks[name];
                bool ok = VRules.Available(name, s);
                tr.Available = ok;
                Dictionary<string, double> c = null;
                if (name == "sink_rate" || name == "pull_up") {
                    c = new Dictionary<string, double> { { "min_descent_mps", VAlerts.TtiMinDescent }, { "braking_margin", VAlerts.BrakingMargin }, { "min_braking_mps2", VAlerts.MinBraking } };
                    foreach (KeyValuePair<string, double> kv in tr.Cfg.P) c[kv.Key] = kv.Value;
                    if (!c.ContainsKey("min_dive_angle_deg")) c["min_dive_angle_deg"] = 0;
                    c["seconds"] = name == "sink_rate" ? lim[0] : lim[1];
                    c["braking_mps2"] = lim[2];
                }
                VResult r = ok ? VRules.Eval(name, s, tr.Cfg, c) : null;
                bool raw = r != null && r.Active;
                if (Muted && VAlerts.LandingMuted.Contains(name)) raw = false;
                if (GroundOff != null && VAlerts.GroundAlerts.Contains(name)) raw = false;
                Confirm(tr, raw, r, now);
            }
            ChooseSound(now);
        }

        public List<string> ActiveAlerts() { return Priority.Where(n => Tracks[n].Confirmed).ToList(); }

        double[] ShipLimits(VGameState s) {
            string model = s.Str("ship_model"); if (model != null && model.Length > 128) model = model.Substring(0, 128);
            ShipModel = string.IsNullOrEmpty(model) ? null : model;
            ShipClass = Ships != null ? Ships.Info(model).Cls : ShipClasses.Default;
            return VAlerts.ClassLimits[ShipClass];
        }

        string GroundOffReason(VGameState s) {
            string loc = s.Str("locomotion");
            if (loc == "ON_FOOT" || loc == "EVA") return loc == "ON_FOOT" ? "on foot" : "EVA";
            string role = s.Str("crew_role");
            if (loc == "SEATED" && !(role == null || role == "PILOT" || role == "UNSPECIFIED")) return "not the pilot (" + role.ToLowerInvariant() + ")";
            if (!s.Has("vehicle")) return "no ship data";
            string vt = s.Str("vehicle_type");
            if (vt == "GROUND") return "ground vehicle";
            if (vt == "GRAVLEV") return "hover vehicle";
            if (vt == "BOAT") return "boat";
            if (Ships != null && ShipModel != null) {
                VShipInfo i = Ships.Info(ShipModel);
                if (i.NoGroundAlerts) return "hover bike / ground vehicle (StarMaster list)";
                if (i.GroundVehicle) return "ground vehicle (ship list: " + i.Matched + ")";
            }
            if (!s.Has("vehicle.state.flight")) return "no flight frame";
            return null;
        }

        bool LandingMute(VGameState s) {
            if (s.Bool("is_landed") == true) return true;
            string gear = s.Str("gear"); double? speed = s.Num("speed");
            return gear != null && (gear == "DEPLOYED" || gear == "DEPLOYING") && speed != null && speed.Value < VAlerts.MuteSpeedBelow;
        }

        void Confirm(VTrack t, bool raw, VResult r, double now) {
            double confirm = t.Cfg.Confirm ?? VAlerts.ConfirmS;
            if (raw) {
                t.FalseSince = null;
                if (t.TrueSince == null) { t.TrueSince = now; if (t.LastTrue != null) t.QuietBefore = now - t.LastTrue.Value; }
                t.LastTrue = now; t.Result = r; t.Approximate = r != null && r.Approximate;
                if (!t.Confirmed && now - t.TrueSince.Value >= confirm) { t.Confirmed = true; Changed(t, now); }
            } else {
                t.TrueSince = null;
                if (t.Confirmed) {
                    if (t.FalseSince == null) t.FalseSince = now;
                    if (now - t.FalseSince.Value >= VAlerts.ClearS) { t.Confirmed = false; t.FalseSince = null; t.Plays = 0; Changed(t, now); }
                }
            }
        }
        void Changed(VTrack t, double now) { if (OnChange != null) OnChange(t.Name, t.Confirmed, t.Approximate, now); }

        bool WantsSound(VTrack t, double now) {
            if (t.Cfg.Quiet > 0) return t.Plays == 0 && t.QuietBefore >= t.Cfg.Quiet;
            if (t.Cfg.MaxPlays > 0 && t.Plays >= t.Cfg.MaxPlays) return false;
            if (t.LastPlayed == null) return true;
            double since = now - t.LastPlayed.Value;
            if (since < t.Cfg.Cooldown) return false;
            if (t.Cfg.Repeat <= 0) return false;
            return since >= t.Cfg.Repeat;
        }

        void ChooseSound(double now) {
            VPlayer p = Player;
            foreach (VTrack t in Tracks.Values)
                if (!t.Confirmed && t.TrueSince == null && t.Cfg.Repeat <= 0 && t.LastPlayed != null && now - t.LastPlayed.Value >= t.Cfg.Cooldown) t.LastPlayed = null;
            string wantLoop = Priority.FirstOrDefault(n => Tracks[n].Confirmed && Tracks[n].Cfg.Loop);
            if (wantLoop != p.LoopName) {
                if (wantLoop == null) p.StopLoop(); else p.Loop(wantLoop, Tracks[wantLoop].Cfg.Sound, now);
            }
            string top = Priority.FirstOrDefault(n => Tracks[n].Confirmed && !Tracks[n].Cfg.Loop && WantsSound(Tracks[n], now));
            if (top != null) {
                bool busy = p.VoiceBusy(now) && p.VoiceName != null && Tracks.ContainsKey(p.VoiceName);
                if (!(busy && Priority.IndexOf(p.VoiceName) <= Priority.IndexOf(top))) {
                    VTrack t = Tracks[top]; VResult r = t.Result;
                    p.PlayOnce(top, r != null && r.Sounds != null && r.Sounds.Count > 0 ? r.Sounds : new List<string> { t.Cfg.Sound }, now);
                    t.LastPlayed = now; t.Plays++;
                    if (r != null && r.OnPlayed != null) r.OnPlayed();
                }
            }
            p.Update(now);
        }
    }
}
