// Voice alerts: the rules and the scheduling. Pure: no Windows calls and no clock, time is always passed in.
// Everything in a frame comes from the game and is untrusted: read it only through Num / Word / Bool / Sub.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace StarMaster
{
    public class VoiceAlert
    {
        public string Id, Label, Group;
        public string[] TestClips;
        public bool Urgent;
        internal double Steady, Again;   // seconds; Again = Once: not again until it has been clear for a while
        internal bool Event;             // happens once, is not a condition that holds
    }

    // One name per row of VoiceRules.All, in the same order (the tests check it).
    enum V
    {
        pull_up, terrain, missile, launch_noise, @lock, engines_critical, hit, sink_rate, too_low_gear, surfaces, proximity,
        weapon_down, engine_damage, decoys_out, noise_out, decoys_low, noise_low, hydrogen_low, quantum_low, boost_low, boost_ready,
        systems, quantum_ready, quantum_jump, quantum_arrived, quantum_off, decoupled, coupled, takeoff, touchdown,
        gear_up, gear_down, vtol_on, vtol_off, wings_out, wings_in, atmo_enter, atmo_leave
    }

    public static class VoiceRules
    {
        internal const double Once = double.PositiveInfinity;
        const string G = "Ground", C = "Combat", F = "Fuel & atmosphere", S = "Ship voice", L = "Flight";

        // Most important first. Steady = how long it must hold, Again = when it may repeat while it still holds.
        // The label is the line as it is spoken (owner); weapon_down and systems show the line their Test button says.
        public static readonly VoiceAlert[] All =
        {
            Hold("pull_up", "Pull up! Pull up!", G, true, 0.1, 1.6),
            Hold("terrain", "Terrain! Terrain!", G, true, 0.3, 3),
            Hold("missile", "Missile inbound!", C, true, 0, 2.2),
            Hold("launch_noise", "Chaff! Chaff!", C, true, 1, 6),
            Hold("lock", "Missile lock!", C, false, 0.2, 5),
            Hold("engines_critical", "Engines critical!", C, true, 4, 20),
            Hold("hit", "Taking damage!", C, true, 0, 8),
            Hold("sink_rate", "Dropping fast!", G, true, 0.3, 4),
            Hold("too_low_gear", "Gear not down!", G, true, 0.6, 6),
            Hold("surfaces", "Wings! Wings!", G, true, 0.5, 8),
            Hold("proximity", "Proximity!", G, false, 0.4, 6),
            Happens("weapon_down", "Size four weapon offline", C, 0, "size_4", "gun_unknown"),
            Hold("engine_damage", "Engine damage", C, false, 1.5, Once),
            Hold("decoys_out", "Flares empty", C, false, 0.3, Once),
            Hold("noise_out", "Chaff empty", C, false, 0.3, Once),
            Hold("decoys_low", "Flares low", C, false, 0.3, Once),
            Hold("noise_low", "Chaff low", C, false, 0.3, Once),
            Hold("hydrogen_low", "Hydrogen fuel low", F, false, 3, 180),
            Hold("quantum_low", "Quantum fuel low", F, false, 3, 180),
            Hold("boost_low", "Boost low", F, false, 0.2, 12),
            Happens("boost_ready", "Boost ready", F, 0.3),
            Happens("systems", "All systems online", S, 0.7, "all_online"),
            Happens("quantum_ready", "Quantum drive ready", S, 0.5),
            Happens("quantum_jump", "Quantum jump", S, 0),
            Happens("quantum_arrived", "Quantum complete", S, 0.5),
            Happens("quantum_off", "Quantum drive off", S, 0.5),
            Happens("decoupled", "Decoupled", L, 0.25),
            Happens("coupled", "Coupled", L, 0.25),
            Happens("takeoff", "Airborne", L, 0.6),
            Happens("touchdown", "Landed", L, 0.6),
            Happens("gear_up", "Gear up", L, 0),
            Happens("gear_down", "Gear down", L, 0),
            Happens("vtol_on", "VTOL on", L, 0),
            Happens("vtol_off", "VTOL off", L, 0),
            Happens("wings_out", "Wings out", L, 0),
            Happens("wings_in", "Wings in", L, 0),
            Happens("atmo_enter", "Entering atmosphere", F, 1.5),
            Happens("atmo_leave", "Leaving atmosphere", F, 1.5)
        };

        static VoiceAlert Hold(string id, string label, string group, bool urgent, double steady, double again)
        {
            return new VoiceAlert { Id = id, Label = label, Group = group, TestClips = new[] { id }, Urgent = urgent, Steady = steady, Again = again };
        }

        static VoiceAlert Happens(string id, string label, string group, double steady, params string[] test)
        {
            return new VoiceAlert { Id = id, Label = label, Group = group, TestClips = test.Length > 0 ? test : new[] { id }, Steady = steady, Event = true };
        }

        internal static int IndexOf(string id)
        {
            for (int i = 0; i < All.Length; i++) if (All[i].Id == id) return i;
            return -1;
        }
    }

    public class Say { public string Id; public string[] Clips; public bool Cut; }

    public class VoiceEngine
    {
        // ---- numbers that are not in the table ----
        const double ShipGone = 3, Clear = 3, EventLife = 4, GunLife = 10, Gap = 0.12, FuelGrace = 5;
        const double PullReact = 1.2, SinkReact = 3, MinDescent = 6, BrakeStart = 20, BrakeMin = 12, BrakeMax = 45;
        const double RadarHold = 0.4, TakeoffQuiet = 4, JumpQuiet = 3, JumpSpeed = 5000, JumpOver = 2000;
        const double GunNotReady = 2.5, GunVanished = 2, GunHealed = 5, GunPowerQuiet = 3;
        const int MaxGuns = 64, MaxList = 256, MaxWaiting = 3;
        const double Never = -1e9, Eps = 1e-6;
        static readonly double SinkSine = Math.Sin(12 * Math.PI / 180);

        static readonly string[] LampWords = { "NOMINAL", "OFF", "MINOR_FLASHING", "MINOR_ON", "MAJOR_FLASHING", "MAJOR_ON" };
        static readonly string[] MoveWords = { "RETRACTED", "DEPLOYING", "DEPLOYED", "RETRACTING" };
        static readonly string[] RoleWords = { "PILOT", "GUNNER", "CREW" };
        static readonly string[] CounterWords = { "DECOY", "NOISE" };
        static readonly string[] PowerFields = { "powerplants", "engines", "weapons", "shield_generators", "coolers", "sensors", "life_support" };
        static readonly string[] PowerWords = { "power", "engines", "weapons", "shields", "coolers", "sensors", "life" };

        public Func<string, bool> Muted;
        public string Ship;
        public string GroundOff = "not in a ship";

        // One alert: is its condition true, since when, when was it last said. Fired = an event that waits to be said.
        sealed class Slot { public bool On; public double Since, Off = Never, Said = Never, Fired = Never; }

        // A value whose change counts only after it held for a while. The first value is the starting point.
        sealed class Track
        {
            public int Val = -1; public double At; int cand = -1;
            public bool Feed(int v, double now, double steady)
            {
                if (Val < 0) { Val = cand = v; At = now; return false; }
                if (v != cand) { cand = v; At = now; }
                if (v == Val || now - At < steady - Eps) return false;
                Val = v; return true;
            }
        }

        sealed class Gun
        {
            public string Class; public int Frame; public bool Ready, Down;
            public double First, Seen, ReadySince, NotSince, GoneSince, DownAt;
        }

        sealed class Counter { public double? Left; public double Most; }

        readonly Func<string, string> gunName;
        readonly List<KeyValuePair<string, string[]>> slugs = new List<KeyValuePair<string, string[]>>();   // slug, its words; longest first

        double clock = Never, busyAt = Never;
        int role;

        // Everything below is about the ship the player sits in and goes with it (Forget).
        bool aboard; double satAt, vehAt, weapAt;
        Slot[] slots;
        int wpn, thr, qdrv, prox, hit, misl;
        bool quantumBusy, cooling, thrJump; double quantumAt, coolAt;
        const double ThrAfterJump = 30;   // after this long a lit thruster lamp is real damage
        bool haveIns, engines, boostCritical, boostWas; double boostSince;
        double speed, vsi, takeoffAt, jumpEnd, slowSince; double? hyd, qfuel;
        bool jump, insSeen; int landRaw, gear, wings;
        Track land, gearT, vtolT, wingT, coupleT, driveT, airT;
        double? alt, cand; bool odd; double radAt, oddAt, holdAt, lowAt;           // radar filter
        List<double> histT, histV; double acc, acc1, acc2, hardest, brake; bool proven, lumpy;
        int sysBase, sysCur, sysPend, sysSeen; double sysAt, sysPendAt;             // bit masks over PowerFields, -1 = not known yet
        int weaponPower; double weaponPowerAt, recoverAt; int gunFrame;
        Dictionary<string, Gun> guns; List<Gun> waiting;
        Counter decoys, noise;

        public VoiceEngine(Func<string, string> gunName, IEnumerable<string> gunSlugs)
        {
            this.gunName = gunName;
            if (gunSlugs != null)
                foreach (string s in gunSlugs)
                {
                    if (string.IsNullOrEmpty(s) || s.Length > 80) continue;
                    string slug = s.StartsWith("gun_", StringComparison.Ordinal) ? s.Substring(4) : s;
                    string[] w = Words(slug);
                    if (w.Length > 0 && slug != "unknown") slugs.Add(new KeyValuePair<string, string[]>(slug, w));
                }
            slugs = slugs.OrderByDescending(s => s.Key.Length).ToList();   // keeps the given order for the same length
            Forget();
        }

        public void Reset() { Forget(); role = 0; clock = busyAt = Never; }

        void Forget()
        {
            aboard = false; Ship = null; GroundOff = "not in a ship";
            slots = new Slot[VoiceRules.All.Length];
            for (int i = 0; i < slots.Length; i++) slots[i] = new Slot();
            wpn = thr = qdrv = prox = hit = misl = 0;
            quantumBusy = cooling = thrJump = false; quantumAt = coolAt = Never;
            haveIns = engines = boostCritical = boostWas = jump = insSeen = false;
            speed = vsi = 0; hyd = qfuel = null; landRaw = gear = wings = 0;
            satAt = vehAt = weapAt = boostSince = takeoffAt = jumpEnd = slowSince = Never;
            land = new Track(); gearT = new Track(); vtolT = new Track(); wingT = new Track();
            coupleT = new Track(); driveT = new Track(); airT = new Track();
            alt = cand = null; odd = false; radAt = oddAt = holdAt = lowAt = Never;
            histT = new List<double>(); histV = new List<double>();
            acc = acc1 = acc2 = hardest = 0; brake = BrakeStart; proven = lumpy = false;
            sysBase = sysCur = sysPend = -1; sysSeen = 0; sysAt = sysPendAt = Never;
            weaponPower = -1; weaponPowerAt = recoverAt = Never; gunFrame = 0;
            guns = new Dictionary<string, Gun>(); waiting = new List<Gun>();
            decoys = new Counter(); noise = new Counter();
        }

        // ---- reading untrusted data ----
        static object Get(Dictionary<string, object> d, string key) { object o; return d != null && d.TryGetValue(key, out o) ? o : null; }
        static Dictionary<string, object> Sub(Dictionary<string, object> d, string key) { return Get(d, key) as Dictionary<string, object>; }
        static bool Bool(Dictionary<string, object> d, string key) { object o = Get(d, key); return o is bool && (bool)o; }
        static double? Num(Dictionary<string, object> d, string key) { return Num(Get(d, key)); }

        static double? Num(object o)
        {
            double v;
            switch (Convert.GetTypeCode(o))
            {
                case TypeCode.Single: case TypeCode.Double: case TypeCode.Decimal:
                case TypeCode.SByte: case TypeCode.Byte: case TypeCode.Int16: case TypeCode.UInt16:
                case TypeCode.Int32: case TypeCode.UInt32: case TypeCode.Int64: case TypeCode.UInt64:
                    v = Convert.ToDouble(o); break;
                default: return null;
            }
            return double.IsNaN(v) || double.IsInfinity(v) ? (double?)null : v;
        }

        // Physical range check: a value no ship can have is no value.
        static double? Num(Dictionary<string, object> d, string key, double min, double max)
        {
            double? v = Num(d, key);
            return v.HasValue && v.Value >= min && v.Value <= max ? v : null;
        }

        // An enum: its number, or its name with any prefix. 0 = no data.
        static int Word(object o, string[] names)
        {
            string s = o as string;
            if (s == null) { double? d = Num(o); return d.HasValue && d.Value >= 0 && d.Value <= names.Length ? (int)d.Value : 0; }
            if (s.Length > 100) return 0;
            for (int i = 0; i < names.Length; i++)
            {
                int before = s.Length - names[i].Length - 1;
                if (s.EndsWith(names[i], StringComparison.OrdinalIgnoreCase) && (before < 0 || !char.IsLetterOrDigit(s[before]))) return i + 1;
            }
            return 0;
        }

        static bool Lit(int lamp) { return lamp >= 3; }
        static bool Minor(int lamp) { return lamp == 3 || lamp == 4; }
        static bool Major(int lamp) { return lamp >= 5; }

        // ---- frames ----
        double Clock(double now)
        {
            if (double.IsNaN(now) || double.IsInfinity(now) || now < clock) return clock;   // time never runs backwards
            return clock = now;
        }

        void Leave(double now) { if (aboard && now - vehAt >= ShipGone - Eps) Forget(); }

        public void OnFrame(Dictionary<string, object> frame, double now)
        {
            if (frame == null) return;
            now = Clock(now);
            Leave(now);
            var actor = Sub(frame, "actor");
            if (actor != null) role = Word(Get(Sub(actor, "state"), "crew_role"), RoleWords);
            var v = Sub(Sub(frame, "vehicle"), "state");
            if (v != null) Vehicle(v, now);
            var w = Sub(frame, "weapons");
            if (w != null && aboard) Weapons(w, now);
            Judge(now);
        }

        void Vehicle(Dictionary<string, object> v, double now)
        {
            string cls = Get(v, "class_name") as string;
            if (cls != null && cls.Length > 100) cls = cls.Substring(0, 100);
            if (!string.IsNullOrEmpty(cls) && aboard && Ship.Length > 0 && cls != Ship) Forget();
            if (!aboard) { aboard = true; satAt = now; Ship = ""; }
            if (!string.IsNullOrEmpty(cls)) Ship = cls;
            vehAt = now;

            var lamps = Sub(v, "annunciators");
            wpn = Word(Get(lamps, "wpn"), LampWords); thr = Word(Get(lamps, "thr"), LampWords);
            prox = Word(Get(lamps, "prox"), LampWords); hit = Word(Get(lamps, "hit"), LampWords);
            misl = Word(Get(lamps, "misl"), LampWords); qdrv = Word(Get(lamps, "qdrv"), LampWords);

            string qt = Get(Sub(v, "quantum_travel"), "state") as string;   // 5.0: OFF, IDLE, ALIGNING, TRAVELING, COOLDOWN
            quantumBusy = qt == "ALIGNING" || qt == "TRAVELING";
            // The game can stay in COOLDOWN for minutes: only its first ThrAfterJump seconds belong to the jump.
            if (qt == "COOLDOWN" && !cooling) coolAt = now;
            cooling = qt == "COOLDOWN";

            Power(Sub(v, "power"), now);
            var flight = Sub(v, "flight");
            State(Sub(flight, "state"), now);
            Instruments(Sub(flight, "instruments"), now);
            Drive(lamps != null, now);

            // Coupled means something only in flight with the engines on; outside that the starting point is forgotten.
            var ifcs = Sub(Sub(flight, "settings"), "ifcs_coupled");
            if (!(engines && land.Val == 0 && landRaw == 0 && Bool(ifcs, "enabled"))) coupleT.Val = -1;
            else if (coupleT.Feed(Bool(ifcs, "active") ? 1 : 0, now, Steady(V.coupled)))
                Pair(V.coupled, V.decoupled, coupleT.Val == 1, now);
        }

        static double Steady(V id) { return VoiceRules.All[(int)id].Steady; }

        void Fire(V id, double now) { slots[(int)id].Fired = now; }
        void Drop(V id) { slots[(int)id].Fired = Never; }

        // Two opposite events: the newer one makes a waiting older one pointless.
        void Pair(V yes, V no, bool isYes, double now) { Drop(isYes ? no : yes); Fire(isYes ? yes : no, now); }

        void Power(Dictionary<string, object> p, double now)
        {
            engines = Bool(p, "engines");
            if (p == null) return;   // not sent: nothing is known about it now, so nothing changed
            int w = Bool(p, "weapons") ? 1 : 0;
            if (weaponPower >= 0 && w != weaponPower) weaponPowerAt = now;
            weaponPower = w;
            int cur = 0;
            for (int i = 0; i < PowerFields.Length; i++) if (Bool(p, PowerFields[i])) cur |= 1 << i;
            sysSeen |= cur;
            if (sysBase < 0) sysBase = sysCur = cur;
            else if (cur != sysCur) { sysCur = cur; sysAt = now; }
        }

        // 1 = down / out / on (or on its way), 0 = the other way, -1 = unknown
        static int Side(int move) { return move == 2 || move == 3 ? 1 : move == 1 || move == 4 ? 0 : -1; }

        void Moved(Track t, int move, V yes, V no, double now)
        {
            int side = Side(move);
            if (side >= 0 && t.Feed(side, now, Steady(yes))) Pair(yes, no, side == 1, now);
        }

        void State(Dictionary<string, object> s, double now)
        {
            gear = Word(Get(s, "gear"), MoveWords); wings = Word(Get(s, "transformation"), MoveWords);
            if (s == null) return;
            landRaw = Bool(s, "is_landed") ? 1 : 0;
            if (land.Feed(landRaw, now, Steady(V.takeoff)))
            {
                if (landRaw == 0) takeoffAt = land.At;
                Pair(V.touchdown, V.takeoff, landRaw == 1, now);
            }
            Moved(gearT, gear, V.gear_down, V.gear_up, now);
            Moved(vtolT, Word(Get(s, "vtol"), MoveWords), V.vtol_on, V.vtol_off, now);
            Moved(wingT, wings, V.wings_out, V.wings_in, now);
        }

        void Instruments(Dictionary<string, object> n, double now)
        {
            haveIns = n != null;
            if (n == null) { hyd = null; boostCritical = false; return; }
            // A speed of exactly 0 is not sent. No rule fires on a low speed alone, and a jump must be able to end.
            speed = Num(n, "speed", 0, 1e10) ?? 0;
            double? vs = Num(n, "vertical_speed_indicator", -20000, 20000);
            vsi = vs ?? 0;
            Braking(vs, now);
            Radar(Num(n, "radar_altitude", -100, 1e8), now);

            // Gone with the engines off and in a gunner's seat; for a pilot with engines on, gone means empty.
            object h = Get(n, "hydrogen_fuel");
            hyd = h == null ? (role == 1 && engines ? 0 : (double?)null) : Num(n, "hydrogen_fuel", 0, 100);
            qfuel = Num(n, "quantum_fuel", 0, 100) ?? qfuel;

            var b = Sub(n, "boost");
            boostCritical = Bool(b, "critical");
            if (boostCritical) { boostWas = true; boostSince = Never; Drop(V.boost_ready); }
            else if (boostWas && (Num(b, "reserves") ?? 0) > 0.9)
            {
                if (boostSince == Never) boostSince = now;
                if (now - boostSince >= Steady(V.boost_ready) - Eps) { boostWas = false; Fire(V.boost_ready, now); }
            }
            else boostSince = Never;

            // Between the two limits the air counts as what it was before (2 = sat down right between them).
            object dens = Get(n, "atmospheric_density");
            double? air = dens == null ? 0 : Num(dens);
            if (air.HasValue)
            {
                int a = air.Value > 0.02 ? 1 : air.Value < 0.005 ? 0 : airT.Val < 0 ? 2 : airT.Val;
                if (airT.Feed(a, now, Steady(V.atmo_enter))) Pair(V.atmo_enter, V.atmo_leave, a == 1, now);
            }
        }

        void Drive(bool lampsSent, double now)
        {
            if (haveIns)
            {
                if (!jump && speed > JumpSpeed && (qdrv == 1 || Lit(qdrv)))
                {
                    jump = true; slowSince = Never;
                    if (insSeen) Pair(V.quantum_jump, V.quantum_arrived, true, now);   // sitting down during a jump is no news
                }
                if (jump && speed >= JumpOver) slowSince = Never;
                else if (jump)
                {
                    if (slowSince == Never) slowSince = now;
                    if (now - slowSince >= Steady(V.quantum_arrived) - Eps)
                    {
                        jump = false; jumpEnd = now;
                        Pair(V.quantum_jump, V.quantum_arrived, false, now);
                    }
                }
                insSeen = true;
            }
            if (!lampsSent) return;
            int on = qdrv == 1 || Lit(qdrv) ? 1 : 0;
            if (!driveT.Feed(on, now, Steady(V.quantum_ready))) return;
            if (on == 1) Pair(V.quantum_ready, V.quantum_off, true, now);
            else if (jump || driveT.At - jumpEnd < JumpQuiet) Drop(V.quantum_ready);
            else Pair(V.quantum_ready, V.quantum_off, false, now);
        }

        // How hard the ship brakes: change of vertical speed over about half a second. The smallest of three readings
        // in a row, so that a glitch of a frame or two is not taken for braking.
        void Braking(double? v, double now)
        {
            if (!v.HasValue || histT.Count > 0 && now - histT[histT.Count - 1] > 1) { histT.Clear(); histV.Clear(); }
            double a = 0; lumpy = true;
            if (v.HasValue)
            {
                while (histT.Count > 1 && now - histT[1] >= 0.5) { histT.RemoveAt(0); histV.RemoveAt(0); }
                if (histT.Count > 0 && now - histT[0] >= 0.3)
                {
                    a = (v.Value - histV[0]) / (now - histT[0]);
                    double step = 0;
                    for (int i = 0; i < histV.Count; i++)
                        step = Math.Max(step, (i + 1 < histV.Count ? histV[i + 1] : v.Value) - histV[i]);
                    lumpy = step > 0.6 * (v.Value - histV[0]);   // one big step is a crash or a bump, not thrusters
                }
                if (histT.Count == 0 || now - histT[histT.Count - 1] >= 0.02) { histT.Add(now); histV.Add(v.Value); }
            }
            acc = Math.Max(0, Math.Min(a, Math.Min(acc1, acc2)));
            acc2 = acc1; acc1 = a;
        }

        // The radar altitude jumps for a frame or two. A reading near the expected height is taken at once;
        // a sudden big change (also to or from "nothing below") only after it has held.
        void Radar(double? raw, double now)
        {
            if (raw < 0) raw = 0;
            double dt = radAt == Never ? 0 : Math.Min(now - radAt, 2);
            radAt = now;
            if (alt.HasValue) alt = Math.Max(0, alt.Value + vsi * dt);   // keeps falling while a jump is being judged
            if (Same(raw, alt, dt)) { alt = raw; odd = false; }
            else
            {
                if (!odd) { odd = true; oddAt = holdAt = now; }
                else if (!Same(raw, cand, dt)) holdAt = now;
                cand = raw;
                // Twice the time without one reading near the old height: that height is wrong whatever comes now.
                if (now - holdAt >= RadarHold - Eps || now - oddAt >= 2 * RadarHold) { alt = raw; odd = false; }
            }
            if (alt < 250) lowAt = now;
        }

        bool Same(double? a, double? b, double dt)
        {
            if (!a.HasValue || !b.HasValue) return a.HasValue == b.HasValue;
            return Math.Abs(a.Value - b.Value) <= Math.Max(15, 0.2 * b.Value) + 1.2 * speed * dt;   // ground can rise as fast as we fly
        }

        // ---- weapons ----
        void Weapons(Dictionary<string, object> w, double now)
        {
            bool quiet = weaponPower == 0 || now - weaponPowerAt < GunPowerQuiet || now - weapAt > 2;   // after a hole in the data the clocks start again
            weapAt = now; gunFrame++;
            var list = Get(w, "weapons") as List<object>;
            for (int i = 0; list != null && i < list.Count && i < MaxList; i++)
            {
                var d = list[i] as Dictionary<string, object>;
                string name = Get(d, "name") as string;
                if (string.IsNullOrEmpty(name) || name.Length > 200) continue;
                bool ready = Bool(d, "ready_to_fire");
                Gun g;
                if (!guns.TryGetValue(name, out g))
                {
                    if (!ready || !Room(now)) continue;   // counts once it has been seen ready
                    guns[name] = g = new Gun { Class = Regex.Replace(name, @"_\d{6,}$", ""), Ready = true, First = now, ReadySince = now };
                }
                if (g.Frame == gunFrame) continue;        // listed twice
                g.Frame = gunFrame; g.Seen = g.GoneSince = now;
                if (ready && !g.Ready) { g.ReadySince = now; recoverAt = now; }
                g.Ready = ready;
                if (ready || !(Bool(d, "is_powered") || weaponPower == 1)) g.NotSince = now;
            }
            foreach (Gun g in guns.Values)
            {
                bool here = g.Frame == gunFrame;
                if (!here) { g.Ready = false; g.NotSince = now; if (!OthersStay(g)) g.GoneSince = now; }
                if (quiet) { g.NotSince = g.GoneSince = now; continue; }
                if (g.Ready) { if (g.Down && now - g.ReadySince >= GunHealed - Eps) g.Down = false; continue; }
                if (g.Down) continue;
                // Another gun coming back means the guns are firing or cooling, so the clock starts again.
                bool dead = here ? Lit(wpn) && now - Math.Max(g.NotSince, recoverAt) >= GunNotReady - Eps : now - g.GoneSince >= GunVanished - Eps;
                if (!dead) continue;
                g.Down = true; g.DownAt = now;
                if (waiting.Count < MaxWaiting) waiting.Add(g);
            }

            var cms = Get(w, "countermeasures") as List<object>;
            double?[] left = new double?[3];
            for (int i = 0; cms != null && i < cms.Count && i < MaxList; i++)
            {
                var d = cms[i] as Dictionary<string, object>;
                int type = Word(Get(d, "type"), CounterWords);
                if (type == 0) continue;
                object a = Get(d, "amount");
                double? n = a == null ? 0 : Num(d, "amount", 0, 1e6);
                if (n.HasValue) left[type] = (left[type] ?? 0) + n;   // several launchers of one kind count together
            }
            Count(decoys, left[1]); Count(noise, left[2]);
        }

        static void Count(Counter c, double? left) { c.Left = left; if (left > c.Most) c.Most = left.Value; }

        // At least one gun that was already there when this one went missing is still there.
        bool OthersStay(Gun gone)
        {
            foreach (Gun g in guns.Values) if (g.Frame == gunFrame && g.First < gone.Seen) return true;
            return false;
        }

        // The table of guns never grows past MaxGuns: a full one drops a gun that has been gone for a while.
        bool Room(double now)
        {
            if (guns.Count < MaxGuns) return true;
            string old = null;
            foreach (var g in guns) if (now - g.Value.GoneSince > 4 && !waiting.Contains(g.Value)) { old = g.Key; break; }
            return old != null && guns.Remove(old);
        }

        static string[] Words(string s)
        {
            return s.ToLowerInvariant().Split(Array.FindAll(s.ToLowerInvariant().ToCharArray(), c => !char.IsLetterOrDigit(c)), StringSplitOptions.RemoveEmptyEntries);
        }

        string[] GunClips(Gun g)
        {
            var clips = new List<string>();
            Match m = Regex.Match(g.Class, @"_S(\d{1,2})(?![0-9A-Za-z])");
            int size = m.Success ? int.Parse(m.Groups[1].Value) : 0;
            if (size >= 1 && size <= 10) clips.Add("size_" + size);
            string shown = null;
            try { if (gunName != null) shown = gunName(g.Class); } catch { }   // the app's lookup must not stop the alert
            string slug = "unknown";
            if (!string.IsNullOrEmpty(shown))
            {
                var words = new HashSet<string>(Words(shown.Length > 200 ? shown.Substring(0, 200) : shown));
                foreach (var s in slugs) if (Array.TrueForAll(s.Value, words.Contains)) { slug = s.Key; break; }
            }
            clips.Add("gun_" + slug);
            return clips.ToArray();
        }

        // ---- the rules ----
        // known = false: we can't tell now, so it is not true, but it doesn't count as clear either.
        void Set(V id, bool on, double now, bool known = true)
        {
            Slot s = slots[(int)id];
            if (on)
            {
                if (!s.On) { if (now - s.Off >= Clear - Eps) s.Said = Never; s.On = true; s.Since = now; }
                return;
            }
            if (s.On || !known) s.Off = now;
            s.On = false;
        }

        bool Held(V id, double now, double time) { Slot s = slots[(int)id]; return s.On && now - s.Since >= time - Eps; }

        void Judge(double now)
        {
            if (!aboard) return;
            for (int i = 0; i < slots.Length; i++) if (slots[i].Fired != Never && now - slots[i].Fired > EventLife + Eps) slots[i].Fired = Never;

            bool travel = jump || speed > JumpSpeed || now - jumpEnd < JumpQuiet || Lit(qdrv) && speed > 1500;
            GroundOff = !haveIns ? "no flight instruments" : landRaw == 1 || land.Val == 1 ? "landed"
                : now - takeoffAt < TakeoffQuiet - Eps ? "just took off" : travel ? "quantum travel" : null;

            bool ground = GroundOff == null, near = Lit(prox);
            double fall = Math.Max(0, -vsi), h = alt ?? double.MaxValue;
            bool gearDown = Side(gear) == 1, gearUp = Side(gear) == 0;
            bool gentle = gearDown && h < 80 && fall < 12;                          // a normal landing
            bool stopping = acc > 0 && fall * fall / (2 * acc) <= 0.85 * h;         // already braking hard enough

            if (ground && vsi < 0 && !lumpy && h >= 5 && acc < 100) hardest = Math.Max(hardest, acc);
            // Gentle braking says nothing about what a ship can do. It only counts as weak once the pilot had to pull up.
            if (acc >= 4 && Held(V.pull_up, now, 1)) proven = true;
            brake = Math.Min(BrakeMax, Math.Max(proven ? BrakeMin : BrakeStart, 0.85 * hardest));

            bool tooFast = ground && fall > MinDescent && !gentle && !stopping;
            double stopDist = fall * fall / (2 * brake);
            bool pull = tooFast && h < fall * PullReact + stopDist;
            bool sink = tooFast && h < fall * SinkReact + stopDist && fall > SinkSine * speed;
            bool terrain = ground && near && speed > 120 && fall > 8 && h < 900 && !gentle;
            Set(V.pull_up, pull, now);
            Set(V.sink_rate, sink, now);
            Set(V.terrain, terrain, now);
            Set(V.too_low_gear, ground && gearUp && h < 45 && speed < 60 && fall > 0.8, now);
            Set(V.surfaces, ground && wings == 3 && gearDown && near && h < 60, now);
            // Right on the ground the radar altitude is 0 and so not sent: that is not "unknown".
            Set(V.proximity, ground && near && !pull && !terrain && !sink && (alt.HasValue ? h > 250 : now - lowAt > 5), now);

            // A jump lights the thruster lamp too, and it can stay lit after arriving: it counts again once it has gone out.
            if (travel || quantumBusy || Lit(qdrv)) { thrJump = true; quantumAt = now; }
            else if (cooling && now - coolAt < ThrAfterJump - Eps) { thrJump = true; quantumAt = coolAt; }
            else if (!Lit(thr) || now - quantumAt >= ThrAfterJump - Eps) thrJump = false;
            bool thrusters = engines && !thrJump, cm = now - weapAt < ShipGone;
            double? dec = cm ? decoys.Left : null, noi = cm ? noise.Left : null;
            Set(V.missile, Major(misl), now);
            Set(V.launch_noise, Major(misl) && noi != 0, now);
            Set(V.@lock, Minor(misl), now);
            Set(V.hit, Lit(hit), now);
            Set(V.engines_critical, thrusters && Major(thr), now);
            Set(V.engine_damage, thrusters && Minor(thr), now, thrusters && !Major(thr));   // back from major to minor is not new damage
            Set(V.decoys_out, dec == 0 && decoys.Most > 0, now, dec.HasValue);
            Set(V.noise_out, noi == 0 && noise.Most > 0, now, noi.HasValue);
            Set(V.decoys_low, Low(dec, decoys.Most), now, dec.HasValue);
            Set(V.noise_low, Low(noi, noise.Most), now, noi.HasValue);
            Set(V.hydrogen_low, hyd < 0.2, now, hyd.HasValue);
            Set(V.quantum_low, qfuel < 0.2, now, qfuel.HasValue);
            Set(V.boost_low, boostCritical, now, haveIns);

            // Systems: wait until nothing changed for a moment, then compare with what was said last.
            if (now - sysAt >= Steady(V.systems) - Eps)
            {
                if (sysCur == sysBase) sysPendAt = Never;
                else if (sysPendAt == Never || sysCur != sysPend) { sysPend = sysCur; sysPendAt = now; }
            }
            if (sysPendAt != Never && now - sysPendAt > EventLife + Eps) { sysBase = sysPend; sysPendAt = Never; }

            // Guns that came back, lost their power on purpose or waited too long are not news any more.
            waiting.RemoveAll(g => g.Ready || weaponPower == 0 || now - g.DownAt > GunLife);
        }

        static bool Low(double? left, double most) { return left > 0 && most >= 4 && left <= most / 4; }

        // ---- speaking ----
        bool Due(int i, double now)
        {
            VoiceAlert a = VoiceRules.All[i]; Slot s = slots[i];
            if (i == (int)V.weapon_down) return waiting.Count > 0;
            if (i == (int)V.systems) return sysPendAt != Never && sysPend == sysCur;
            if (a.Event) return s.Fired != Never;
            if ((i == (int)V.hydrogen_low || i == (int)V.quantum_low) && now - satAt < FuelGrace - Eps) return false;
            return s.On && now - s.Since >= a.Steady - Eps && (s.Said == Never || now - s.Said >= a.Again - Eps);
        }

        // Takes the alert off the list and gives its clips. Muted ones go through here too, so they never come late.
        string[] Take(int i, double now, bool muted)
        {
            Slot s = slots[i];
            s.Said = now; s.Fired = Never;
            if (i == (int)V.weapon_down)
            {
                Gun g = waiting[0];
                if (muted) { waiting.Clear(); return null; }
                waiting.RemoveAt(0);
                return GunClips(g);
            }
            if (i == (int)V.systems)
            {
                string[] clips = SystemClips();
                sysBase = sysPend; sysPendAt = Never;
                return clips;
            }
            return new[] { VoiceRules.All[i].Id };
        }

        string[] SystemClips()
        {
            int changed = sysBase ^ sysPend, n = 0;
            var clips = new List<string>();
            for (int i = 0; i < PowerFields.Length; i++)
            {
                if ((changed >> i & 1) == 0) continue;
                n++;
                if (clips.Count < 2) clips.Add(PowerWords[i] + ((sysPend >> i & 1) == 1 ? "_online" : "_offline"));
            }
            // A system this ship never had on may not exist in it, so it doesn't count.
            if (n >= 3 && (changed & ~sysPend) == 0 && sysPend == sysSeen) return new[] { "all_online" };
            if (n >= 3 && sysPend == 0) return new[] { "all_offline" };
            return clips.ToArray();
        }

        bool IsMuted(string id) { try { return Muted != null && Muted(id); } catch { return false; } }

        public Say Next(double now, string playingId)
        {
            now = Clock(now); Leave(now); Judge(now);
            bool cut = playingId != null;
            int end = VoiceRules.All.Length, playing = cut ? VoiceRules.IndexOf(playingId) : -1;
            if (cut)
            {
                busyAt = now;
                if (playing >= 0) { if (VoiceRules.All[playing].Urgent) return null; end = playing; }
            }
            else if (now - busyAt < Gap - Eps) return null;
            if (!aboard) return null;
            for (int i = 0; i < end; i++)
            {
                VoiceAlert a = VoiceRules.All[i];
                if (cut && !a.Urgent || !Due(i, now)) continue;
                bool muted = IsMuted(a.Id);
                string[] clips = Take(i, now, muted);
                if (muted) continue;
                if (cut && playing >= 0) slots[playing].Said = Never;   // it was not heard, so it may come again if it still holds
                busyAt = now;
                return new Say { Id = a.Id, Clips = clips, Cut = cut };
            }
            return null;
        }

        public List<string> Active(double now)
        {
            now = Clock(now); Leave(now); Judge(now);
            var ids = new List<string>();
            if (!aboard) return ids;
            for (int i = 0; i < slots.Length; i++)
            {
                VoiceAlert a = VoiceRules.All[i];
                bool on = slots[i].On && now - slots[i].Since >= a.Steady - Eps;
                if (i == (int)V.weapon_down) foreach (Gun g in guns.Values) on |= g.Down && !g.Ready;
                if (on) ids.Add(a.Id);
            }
            return ids;
        }
    }
}
