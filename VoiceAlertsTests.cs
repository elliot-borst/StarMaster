// Tests for the voice alerts. Frames are built the way the game sends them: false, 0 and empty are left out.
// No sound: VoiceAudio is Silent, or gets a fake sound card.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace StarMaster
{
    public static class VoiceTests
    {
        static Action<bool, string> check;

        // ---- a ship to fly ----
        sealed class Craft
        {
            public string Class = "DRAK_Corsair";
            public int Pwr = 1, Wpn = 1, Thr = 1, Shld = 1, Cool = 1, Qdrv = 2, Radr = 1, Prox = 1, Hit = 1, Misl = 1;
            public bool Landed; public int Gear = 1, Vtol = 1, Wings = 1;
            public bool Offered = true, Coupled = true;
            public HashSet<string> Power = new HashSet<string> { "powerplants", "engines", "weapons", "coolers", "life_support", "gravity_generators", "sensors", "shield_generators", "shield_emitters" };
            public double Speed = 100, Vsi, Density, Reserves = 1; public double? Hyd = 0.8, Quant = 0.8, Radar;
            public bool Critical, NoIns, NoVehicle, NoWeapons;
            public int Role = 1; public string Quantum = "IDLE";
            public List<object> Guns = new List<object>();
            public int? Decoys, Noise;

            static void Put(Dictionary<string, object> d, string k, object v)
            {
                if (v == null || v is bool && !(bool)v || v is int && (int)v == 0 || v is double && (double)v == 0) return;
                d[k] = v;
            }

            public Dictionary<string, object> Frame()
            {
                var f = new Dictionary<string, object>();
                if (!NoVehicle)
                {
                    var lamps = new Dictionary<string, object>();
                    Put(lamps, "pwr", Pwr); Put(lamps, "wpn", Wpn); Put(lamps, "thr", Thr); Put(lamps, "shld", Shld); Put(lamps, "cool", Cool);
                    Put(lamps, "qdrv", Qdrv); Put(lamps, "radr", Radr); Put(lamps, "prox", Prox); Put(lamps, "hit", Hit); Put(lamps, "misl", Misl);
                    var power = new Dictionary<string, object>(); foreach (string p in Power) power[p] = true;
                    var st = new Dictionary<string, object>();
                    Put(st, "is_landed", Landed); Put(st, "gear", Gear); Put(st, "vtol", Vtol); Put(st, "transformation", Wings);
                    var ifcs = new Dictionary<string, object>(); Put(ifcs, "enabled", Offered); Put(ifcs, "active", Coupled);
                    var flight = D("state", st, "settings", D("ifcs_coupled", ifcs));
                    if (!NoIns)
                    {
                        var n = new Dictionary<string, object>();
                        Put(n, "speed", Speed); Put(n, "vertical_speed_indicator", Vsi); Put(n, "atmospheric_density", Density);
                        Put(n, "hydrogen_fuel", Hyd); Put(n, "quantum_fuel", Quant); Put(n, "radar_altitude", Radar);
                        var b = new Dictionary<string, object>(); Put(b, "critical", Critical); Put(b, "reserves", Reserves);
                        n["boost"] = b; flight["instruments"] = n;
                    }
                    f["vehicle"] = D("state", D("name", "x", "class_name", Class, "annunciators", lamps, "flight", flight, "power", power, "quantum_travel", D("state", Quantum)));
                    var a = new Dictionary<string, object>(); Put(a, "crew_role", Role);
                    f["actor"] = D("state", a);
                }
                if (!NoWeapons)
                {
                    var w = new Dictionary<string, object>();
                    if (Guns.Count > 0) w["weapons"] = Guns;
                    var cm = new List<object>();
                    if (Decoys.HasValue) { var c = D("type", 1); Put(c, "amount", Decoys.Value); cm.Add(c); }
                    if (Noise.HasValue) { var c = D("type", 2); Put(c, "amount", Noise.Value); cm.Add(c); }
                    if (cm.Count > 0) w["countermeasures"] = cm;
                    f["weapons"] = w;
                }
                return f;
            }
        }

        static Dictionary<string, object> D(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        static object Gun(string name, bool ready, bool powered = true)
        {
            var d = D("name", name); if (ready) d["ready_to_fire"] = true; if (powered) d["is_powered"] = true; return d;
        }

        // Frames at 30 a second, Next at 20 a second, each line takes Length seconds: as the host does it.
        sealed class Sim
        {
            public Craft C = new Craft(); public VoiceEngine E;
            public List<KeyValuePair<double, Say>> Said = new List<KeyValuePair<double, Say>>();
            public double Length = 0.8, Until; public string Playing; public bool Send = true; public int Every = 2;   // 2 = 30 frames a second
            int tick;

            public double T { get { return tick / 60.0; } }

            public Sim(Func<string, string> names = null, params string[] slugs)
            {
                E = new VoiceEngine(names, slugs);
            }

            public Sim Run(double seconds, Action<double> each = null)
            {
                int end = tick + (int)Math.Round(seconds * 60), start = tick;
                for (; tick < end; tick++)
                {
                    if (tick % Every == 0) { if (each != null) each((tick - start) / 60.0); if (Send) E.OnFrame(C.Frame(), T); }
                    if (tick % 3 != 0) continue;
                    if (Playing != null && T >= Until - 1e-9) Playing = null;
                    Say s = E.Next(T, Playing);
                    if (s == null) continue;
                    Said.Add(new KeyValuePair<double, Say>(T, s));
                    Playing = s.Id; Until = T + Length;
                }
                return this;
            }

            public string Ids { get { return string.Join(" ", Said.Select(s => s.Value.Id)); } }
            public string Lines { get { return string.Join(" ", Said.Select(s => string.Join("+", s.Value.Clips))); } }
            public string Timed { get { return string.Join(" ", Said.Select(s => s.Key.ToString("0.00", CultureInfo.InvariantCulture) + ":" + string.Join("+", s.Value.Clips))); } }
            public int Count(string id) { return Said.Count(s => s.Value.Id == id); }
            public double First(string id) { foreach (var s in Said) if (s.Value.Id == id) return s.Key; return -1; }
            public Sim Clear() { Said.Clear(); return this; }
        }

        static void Same(string got, string want, string name) { check(got == want, name + (got == want ? "" : "  [want: " + want + "]  [got: " + got + "]")); }
        static void Near(double got, double want, double off, string name) { check(Math.Abs(got - want) <= off, name + "  [" + got.ToString("0.####", CultureInfo.InvariantCulture) + "]"); }

        // Settle in, change something, return the ids said in the next seconds.
        static string After(Action<Craft> before, Action<Craft> change, double seconds)
        {
            var s = new Sim();
            if (before != null) before(s.C);
            s.Run(6).Clear();
            change(s.C);
            return s.Run(seconds).Ids;
        }

        public static void Run(Action<bool, string> c)
        {
            check = c;
            Table(); Ground(); GroundQuiet(); Combat(); Weapons(); Fuel(); Systems(); Events(); Speaking(); Ship(); Junk(); Flight();
            Codec(); Sound(); Mixer(); Device(); Host();
        }

        static void Table()
        {
            var all = VoiceRules.All;
            check(all.Length == 38, "38 alerts");
            check(all.Select(a => a.Id).SequenceEqual(Enum.GetNames(typeof(V))), "the table and the enum have the same order");
            check(all.All(a => a.Label.Length > 0 && a.TestClips.Length > 0 && new[] { "Ground", "Combat", "Fuel & atmosphere", "Ship voice", "Flight" }.Contains(a.Group)), "every alert has a label, a group and test clips");
            Same(string.Join(" ", all.Where(a => a.Urgent).Select(a => a.Id)), "pull_up terrain missile launch_noise engines_critical hit sink_rate too_low_gear surfaces", "the urgent ones");
            var idle = new Sim().Run(30);
            Same(idle.Ids, "", "nothing is said in quiet flight");
        }

        // ---- ground ----
        static Sim Falling(double height, double fall, double seconds, Action<Craft> more = null, double speed = 0)
        {
            var s = new Sim();
            s.C.Radar = 5000; s.C.Speed = speed > 0 ? speed : fall * 4;
            if (more != null) more(s.C);
            s.Run(1); s.C.Radar = height; s.C.Vsi = 0; s.Run(1).Clear();   // the filter takes the new height
            s.C.Vsi = -fall;
            return s.Run(seconds, t => { s.C.Radar = Math.Max(1, height - fall * t); });
        }

        static void Ground()
        {
            // fall 60: 60*1.2 + 3600/40 = 162 m for pull_up, 270 m for sink_rate
            var s = Falling(600, 60, 9);
            Near(s.First("pull_up"), 2 + (600 - 162) / 60.0 + 0.1, 0.15, "pull up at 1.2 s before the last moment to brake");
            Near(s.First("sink_rate"), 2 + (600 - 270) / 60.0 + 0.3, 0.15, "descending too fast comes first, at 3 s");
            check(Falling(600, 60, 9, null, 60 / Math.Sin(11.5 * Math.PI / 180)).Count("sink_rate") == 0, "not on a path of 11.5 degrees");
            check(Falling(600, 60, 9, null, 60 / Math.Sin(12.5 * Math.PI / 180)).Count("sink_rate") > 0, "but on one of 12.5 degrees");
            check(Falling(600, 60, 9, null, 60 / Math.Sin(5 * Math.PI / 180)).Count("pull_up") > 0, "pull up doesn't care about the path");
            Same(Falling(40, 5.9, 6, null, 100).Ids, "", "falling at under 6 m/s says nothing");
            check(Falling(40, 7, 6, null, 100).Count("pull_up") > 0, "falling at 7 m/s to the ground does");

            // it repeats every 1.6 s while it holds
            s = new Sim(); s.C.Radar = 100; s.C.Vsi = -50; s.C.Speed = 1000; s.Run(6);
            var t = s.Said.Where(x => x.Value.Id == "pull_up").Select(x => x.Key).ToList();
            check(t.Count == 4 && t.Zip(t.Skip(1), (a, b) => b - a).All(d => Math.Abs(d - 1.6) < 0.06), "pull up repeats every 1.6 s  " + s.Timed);
            s.C.Vsi = 0; s.Clear().Run(5); Same(s.Ids, "", "and stops once the ship is level");

            // braking: 100 m/s down at 700 m
            s = new Sim(); Brake(s, 700, 100, 550, 25);
            check(s.Count("pull_up") == 0, "braking hard in time: no pull up  " + s.Timed);
            s = new Sim(); Brake(s, 700, 100, 550, 0);
            check(s.Count("pull_up") >= 2, "not braking: pull up  " + s.Timed);
            s = new Sim(); Brake(s, 700, 100, 350, 8);
            check(s.Count("pull_up") >= 1, "braking too weakly: pull up  " + s.Timed);
            // the same dive again: a ship that showed 40 m/s2 is given less warning than an unknown one, a weak one more
            double plain = Falling(700, 100, 7).First("pull_up");
            s = new Sim(); Brake(s, 2000, 100, 1800, 40); double strong = Redo(s);
            s = new Sim(); Brake(s, 1500, 100, 380, 14); double weak = Redo(s);
            check(strong > plain + 0.4, "a ship that brakes hard is warned later  " + plain + " " + strong);
            check(weak < plain - 0.3, "a weak one earlier  " + plain + " " + weak);
            s = new Sim(); Brake(s, 2000, 60, 1800, 5);
            Near(Redo(s), plain, 0.1, "gentle braking without need changes nothing");
            s = new Sim(); s.C.Radar = 3000; s.C.Vsi = -90; s.Run(3); s.C.Vsi = -50; s.Run(2);
            Near(Redo(s), plain, 0.1, "a bump is not taken for strong brakes");

            // terrain
            Action<Craft> low = c => { c.Radar = 850; c.Speed = 200; };
            Action<Craft> dive = c => { c.Radar = 850; c.Vsi = -9; c.Prox = 3; };
            check(After(low, dive, 7).StartsWith("terrain"), "terrain");
            s = new Sim(); low(s.C); s.Run(2).Clear(); dive(s.C); s.Run(7);
            Near(s.First("terrain"), 2.3, 0.07, "terrain after 0.3 s"); check(s.Count("terrain") == 3, "and again every 3 s  " + s.Timed);
            foreach (var no in new Action<Craft>[] { c => c.Prox = 2, c => c.Speed = 120, c => c.Vsi = -8, c => c.Radar = 900 })
                check(!After(low, c => { dive(c); no(c); }, 4).Contains("terrain"), "no terrain just outside its limits");

            // too low without gear
            Action<Craft> final = c => { c.Radar = 40; c.Speed = 30; }, sinking = c => c.Vsi = -2;
            s = new Sim(); final(s.C); s.Run(2).Clear(); sinking(s.C); s.Run(7);
            Same(s.Timed, "2.60:too_low_gear 8.60:too_low_gear", "landing gear: after 0.6 s, again after 6");
            check(After(final, c => { sinking(c); c.Gear = 4; }, 3).Contains("too_low_gear"), "also while the gear goes up");
            foreach (var no in new Action<Craft>[] { c => c.Gear = 3, c => c.Gear = 2, c => c.Speed = 60, c => c.Vsi = -0.8, c => c.Radar = 45 })
                check(!After(c => { final(c); }, c => { sinking(c); no(c); }, 4).Contains("too_low_gear"), "no landing gear call just outside its limits");

            // wings, proximity
            Action<Craft> wide = c => { c.Radar = 50; c.Speed = 20; c.Wings = 3; c.Gear = 3; };
            s = new Sim(); wide(s.C); s.Run(2).Clear(); s.C.Prox = 4; s.Run(10);
            Same(s.Timed, "2.50:surfaces 10.50:surfaces", "wings near the ground");
            foreach (var no in new Action<Craft>[] { c => c.Radar = 60, c => c.Gear = 1, c => c.Wings = 4, c => c.Prox = 1 })
                check(!After(wide, c => { c.Prox = 4; no(c); }, 3).Contains("surfaces"), "no wings call outside its limits");
            s = new Sim().Run(1); s.C.Prox = 3; s.Run(8);
            Same(s.Timed, "1.40:proximity 7.40:proximity", "proximity in space");
            Same(After(c => c.Radar = 260, c => c.Prox = 3, 2), "proximity", "proximity high above ground");
            Same(After(c => c.Radar = 240, c => c.Prox = 3, 2), "", "not near the ground");
            check(!After(c => { c.Radar = 800; c.Speed = 200; }, c => { c.Prox = 3; c.Vsi = -20; }, 3).Contains("proximity"), "not together with terrain");

            s = new Sim(); s.C.Gear = 3; s.C.Prox = 4; s.C.Radar = 3; s.C.Speed = 1; s.Run(3); s.C.Radar = 0; s.Run(3); s.C.Landed = true; s.Run(1);
            Same(s.Ids, "touchdown", "no proximity call in the last metre, where the radar altitude is 0 and not sent");

            // when they are off, and what the app shows for it
            Action<Craft> doom = c => { c.Radar = 60; c.Vsi = -50; c.Speed = 200; c.Prox = 3; };
            Same(After(doom, c => { c.NoIns = true; }, 3).Replace("pull_up", "").Trim(), "", "nothing without flight instruments");
            foreach (var off in new[] {
                new KeyValuePair<string, Action<Craft>>("landed", c => c.Landed = true), new KeyValuePair<string, Action<Craft>>("no flight instruments", c => c.NoIns = true),
                new KeyValuePair<string, Action<Craft>>("quantum travel", c => { c.Speed = 1e6; c.Qdrv = 4; }), new KeyValuePair<string, Action<Craft>>(null, c => { }) })
            {
                s = new Sim(); doom(s.C); off.Value(s.C); s.Run(3);
                Same(s.E.GroundOff ?? "on", off.Key ?? "on", "ground alerts: " + (off.Key ?? "on"));
                check((s.Count("pull_up") + s.Count("terrain") + s.Count("sink_rate") > 0) == (off.Key == null), "and that is what they do: " + (off.Key ?? "on"));
            }
            check(new Sim().E.GroundOff == "not in a ship", "ground alerts are off without a ship");
            s = new Sim(); s.C.Qdrv = 3; doom(s.C); s.Run(2);
            check(s.Count("pull_up") > 0, "spooling at normal speed doesn't switch pull up off");
        }

        // Falls at `fall` from `height` and brakes with `a` m/s2 from height `at` on; ends level, or at the ground.
        static void Brake(Sim s, double height, double fall, double at, double a)
        {
            double h = height, v = fall;
            s.C.Radar = h; s.C.Vsi = -v; s.C.Speed = v * 1.5;
            for (int i = 0; i < 1200 && h > 2 && v > 0; i++)
                s.Run(1 / 30.0, x => { h -= v / 30; if (h < at) v = Math.Max(0, v - a / 30); s.C.Radar = Math.Max(1, h); s.C.Vsi = -v; s.C.Speed = v * 1.5; });
        }

        // The dive of Falling(700, 100) with a ship that already flew; when pull_up came, on the clock of a fresh one.
        static double Redo(Sim s)
        {
            s.C.Vsi = 0; s.C.Speed = 400; s.C.Radar = 700; s.Run(6).Clear();
            double start = s.T;
            s.C.Vsi = -100; s.Run(7, t => s.C.Radar = Math.Max(1, 700 - 100 * t));
            return s.First("pull_up") - start + 2;
        }

        static void GroundQuiet()
        {
            // radar altitude that jumps
            foreach (int frames in new[] { 1, 2, 4, 9 })
                foreach (double wrong in new[] { 5.0, 0, 9000 })
                {
                    int n = 0; var x = new Sim(); x.C.Radar = 1500; x.C.Vsi = -40; x.C.Speed = 300; x.Run(1).Clear();
                    x.Run(10, t => { double h = 1500 - 40 * t; x.C.Radar = n++ % 45 < frames ? wrong : h; });
                    Same(x.Ids, "", "radar jumps to " + wrong + " for " + frames + " frames: silent");
                }
            var s = new Sim(); s.C.Radar = 2000; s.C.Vsi = -80; s.C.Speed = 330; s.Run(2).Clear(); s.C.Radar = 150; s.Run(1.5);
            Near(s.First("pull_up"), 2.5, 0.07, "a real cliff is believed after 0.4 s");
            s = new Sim(); s.C.Vsi = -80; s.C.Speed = 330; s.Run(2).Clear(); s.C.Radar = 150; s.Run(1.5);
            Near(s.First("pull_up"), 2.5, 0.07, "and so is ground that shows up from nowhere");
            var r = new Random(5); double fell = 0;
            s = new Sim(); s.C.Radar = 3000; s.C.Speed = 400; s.Run(1).Clear();
            s.C.Vsi = -100; s.Run(29, t => { fell = 100 * t; s.C.Radar = Math.Max(1, 3000 - fell) + (r.NextDouble() - 0.5) * 16; });
            Near(s.First("pull_up"), 1 + (3000 - 370) / 100.0 + 0.1, 0.25, "rough ground at speed doesn't delay pull up");

            // normal landings, from 400 m, several styles; every one only says its events
            foreach (double top in new[] { 10.0, 20, 30, 40 })
                foreach (double flare in new[] { 3.0, 5 })
                {
                    s = new Sim(); double h = 400, v = 0; s.C.Radar = h; s.C.Speed = 60; s.C.Density = 1; s.Run(6).Clear();
                    s.Run(120, t =>
                    {
                        double want = Math.Min(top, Math.Max(1, Math.Sqrt(2 * flare * Math.Max(0, h - 12)) * 0.8));
                        v += Math.Max(-flare * 1.3 / 30, Math.Min(4 / 30.0, want - v)); h = Math.Max(0, h - v / 30);
                        if (h < 150) s.C.Gear = 3;
                        s.C.Vsi = h > 0 ? -v : 0; s.C.Speed = h > 0 ? Math.Max(v, h / 4) : 0; s.C.Radar = h; s.C.Prox = h < 30 ? 4 : 1; s.C.Landed = h <= 0;
                    });
                    Same(s.Ids, "gear_down touchdown", "a normal landing at " + top + " m/s, flare " + flare);
                    s.Clear(); h = 0;   // and up again
                    s.C.Landed = false;
                    s.Run(20, t => { h += Math.Min(25, 3 * t) / 30; s.C.Radar = h; s.C.Vsi = Math.Min(25, 3 * t); s.C.Speed = 10 + 5 * t; s.C.Prox = h < 30 ? 4 : 1; if (t > 3) s.C.Gear = 1; });
                    Same(s.Ids, "takeoff gear_up", "a normal take-off");
                }
            // 300 random landings: fast or slow, gear early or late, uneven ground, frames at 30, 10 or 5 a second
            string loud = ""; int sinks = 0;
            for (int k = 0; k < 300; k++)
            {
                double top = 8 + r.NextDouble() * 50, flare = 1.5 + r.NextDouble() * (k < 200 ? 2.5 : 10), gearAt = 60 + r.NextDouble() * 150, h = 600, v = 0, bump = 0;
                s = new Sim { Every = new[] { 2, 6, 12 }[k % 3] }; s.C.Radar = h; s.C.Speed = 100; s.C.Density = 1; s.Run(6).Clear();
                double dt = s.Every / 60.0;
                for (int i = 0; i < 100 * 60 / s.Every && !s.C.Landed; i++)
                    s.Run(dt, t =>
                    {
                        double want = Math.Min(top, Math.Max(1, Math.Sqrt(2 * flare * Math.Max(0, h - 15)) * 0.7));
                        v += Math.Max(-flare * 1.5 * dt, Math.Min(5 * dt, want - v)); h = Math.Max(0, h - v * dt);
                        bump = Math.Max(-1, Math.Min(1, bump + (r.NextDouble() - 0.5) * 0.4));
                        if (h < gearAt) s.C.Gear = 3;
                        s.C.Vsi = -v + (r.NextDouble() - 0.5) * 0.4; s.C.Speed = Math.Max(v, h / 3); s.C.Radar = h + bump * Math.Min(10, h / 10); s.C.Prox = h < 40 ? 3 : 1; s.C.Landed = h <= 0;
                    });
                s.C.Vsi = 0; s.C.Speed = 0; s.C.Radar = 0; s.Run(3);
                // The last 100 pilots brake late and hard: only "descending too fast" may be said to them.
                if (k >= 200) { sinks += s.Count("sink_rate"); s.Said.RemoveAll(x => x.Value.Id == "sink_rate"); }
                if (s.Ids != "gear_down touchdown") loud += k + " (" + top.ToString("0") + " m/s, " + flare.ToString("0") + "): " + s.Timed + "; ";
            }
            check(loud == "", "300 random landings are silent (late, hard braking may bring \"descending too fast\")  " + loud);
            check(sinks < 80, "and even then it is said about once at most  " + sinks);
            // and 200 random crashes: always warned, at least 1.2 s before the ground, whatever the frame rate
            string late = "";
            for (int k = 0; k < 200; k++)
            {
                double fall = 20 + r.NextDouble() * 200, h0 = 1500;
                s = new Sim { Every = new[] { 2, 6, 12 }[k % 3] }; s.C.Radar = h0; s.C.Speed = fall * (1 + 5 * r.NextDouble()); s.Run(2).Clear(); s.C.Vsi = -fall;
                int spike = 0;
                s.Run(h0 / fall + 0.2, t => { double h = Math.Max(0, h0 - fall * t); s.C.Radar = r.Next(40) == 0 && spike++ < 9 ? 9000 : h; });
                double left = 2 + h0 / fall - s.First("pull_up");
                if (s.First("pull_up") < 0 || left < 1.2) late += fall.ToString("0") + " m/s: " + left.ToString("0.00") + "; ";
            }
            check(late == "", "200 random dives into the ground are all called in time  " + late);

            s = new Sim(); s.C.Gear = 3; s.C.Radar = 79; s.C.Speed = 40; s.Run(1).Clear(); s.C.Vsi = -11.9;
            s.Run(6, t => s.C.Radar = 79 - 11.9 * t);
            Same(s.Ids, "", "gear down, below 80 m, under 12 m/s: silent down to the ground");
            s = new Sim(); s.C.Radar = 20; s.C.Landed = true; s.Run(2).Clear(); s.C.Landed = false; s.C.Radar = 10; s.C.Vsi = -9; s.Run(6);
            check(s.First("pull_up") >= 5.9 && s.First("pull_up") < 6.3, "ground alerts wait 4 s after take-off  " + s.Timed);
        }

        static void Combat()
        {
            var s = new Sim(); s.C.Noise = 5; s.Run(1); s.C.Misl = 5; s.Run(6.5);
            Same(s.Timed, "1.00:missile 2.00:launch_noise 3.20:missile 5.40:missile", "missile at once, then noise after 1 s");
            s.C.Misl = 1; s.Clear().Run(5); Same(s.Ids, "", "over when the lamp is off");
            s = new Sim(); s.C.Noise = 5; s.Run(1); s.C.Noise = 0; s.C.Misl = 6; s.Run(3);
            check(s.Count("launch_noise") == 0 && s.Count("missile") == 2, "no launch noise with none left");
            s = new Sim(); s.C.NoWeapons = true; s.C.Misl = 6; s.Run(3);
            check(s.Count("launch_noise") == 1, "launch noise when the number is unknown");
            Same(After(null, c => c.Misl = 6, 0.9), "missile", "launch noise not before 1 s");
            s = new Sim().Run(1); s.C.Misl = 3; s.Run(11);
            Same(s.Timed, "1.20:lock 6.20:lock 11.20:lock", "missile lock");
            Same(After(null, c => c.Misl = 2, 3), "", "lamp state OFF is not a lock");
            foreach (string name in new[] { "ANNUNCIATOR_STATE_MAJOR_ON", "MAJOR_FLASHING", "major_on" })
            {
                var e = new VoiceEngine(null, null);
                e.OnFrame(D("vehicle", D("state", D("annunciators", D("misl", name)))), 1);
                Say say = e.Next(1, null); check(say != null && say.Id == "missile", "lamp by name: " + name);
            }
            foreach (object other in new object[] { "ANNUNCIATOR_STATE_NOMINAL", "OFF", "SEMAJOR_ON", "", "UNSPECIFIED", -5, 77, 1.0, new object() })
            {
                var e = new VoiceEngine(null, null);
                e.OnFrame(D("vehicle", D("state", D("annunciators", D("misl", other)))), 1);
                check(e.Next(2, null) == null, "no missile from lamp value " + other);
            }
            foreach (object six in new object[] { (byte)6, (sbyte)6, (short)6, (ushort)6, 6u, 6L, 6ul, 6f, 6.0, 6m })
            {
                var e = new VoiceEngine(null, null);
                e.OnFrame(D("vehicle", D("state", D("annunciators", D("misl", six)))), 1);
                check(e.Next(1, null) != null, "lamp as " + six.GetType().Name);
            }

            s = new Sim().Run(1); s.C.Hit = 4; s.Run(9); Same(s.Timed, "1.00:hit 9.00:hit", "taking hits");
            s = new Sim().Run(1); s.Run(6, t => s.C.Hit = t % 1 < 0.3 ? 4 : 1);
            check(s.Count("hit") == 1, "hit after hit is said once in 8 s");
            s.C.Hit = 1; s.Run(3.5).Clear(); s.C.Hit = 4; s.Run(1); Same(s.Ids, "hit", "after 3 s of peace a hit is news");

            s = new Sim().Run(1); s.C.Thr = 6; s.Run(25); Same(s.Timed, "5.00:engines_critical 25.00:engines_critical", "engines critical");
            Same(After(null, c => c.Thr = 5, 3.9), "", "not before 4 s");
            Same(After(c => c.Power.Remove("engines"), c => c.Thr = 5, 9), "", "not with the engines off");
            Same(After(c => c.Qdrv = 4, c => c.Thr = 5, 9), "", "not in quantum");
            foreach (string q in new[] { "ALIGNING", "TRAVELING", "COOLDOWN" }) { Same(After(c => c.Quantum = q, c => c.Thr = 5, 9), "", "not while " + q); Same(After(c => c.Quantum = q, c => c.Thr = 4, 9), "", "no engine damage while " + q); }
            s = new Sim().Run(2); s.C.Quantum = "ALIGNING"; s.C.Thr = 6; s.Run(6); s.C.Quantum = "TRAVELING"; s.C.Speed = 2e7; s.Run(10); s.C.Speed = 200; s.C.Quantum = "COOLDOWN"; s.Run(6); s.C.Quantum = "IDLE"; s.Run(12); s.C.Thr = 4; s.Run(5); s.C.Thr = 1; s.Run(1);
            Same(string.Join(" ", s.Said.Select(x => x.Value.Id).Where(x => x.StartsWith("engine"))), "", "a whole jump with the thruster lamp lit, and lit for a while after it (#200)");
            s.Clear(); s.C.Thr = 6; s.Run(6); Same(s.Ids, "engines_critical", "real damage after the jump is spoken");
            s = new Sim().Run(1); s.C.Quantum = "TRAVELING"; s.C.Thr = 6; s.Run(5); s.C.Quantum = "IDLE"; s.Run(29); Same(s.Ids, "", "still lit 29 s after the jump"); s.Run(7); Same(s.Ids, "engines_critical", "lit for longer: real damage");
            s = new Sim().Run(1); s.C.Quantum = "TRAVELING"; s.Run(5); s.C.Quantum = "COOLDOWN"; s.Run(90).Clear(); s.C.Thr = 6; s.Run(6); Same(s.Ids, "engines_critical", "the game can stay in COOLDOWN for minutes: real damage is still spoken (#205)");
            s = new Sim().Run(1); s.C.Quantum = "COOLDOWN"; s.C.Thr = 6; s.Run(28); Same(s.Ids, "", "quiet for the first 30 s of a cooldown");
            s = new Sim().Run(1); s.C.Thr = 4; s.Run(30); Same(s.Timed, "2.50:engine_damage", "engine damage, once");
            s.Clear().Run(12, t => s.C.Thr = t < 6 ? 6 : 4); Same(s.Ids, "engines_critical", "back from major to minor is not new damage");
            s.C.Thr = 1; s.Clear().Run(2.5); s.C.Thr = 3; s.Run(4); Same(s.Ids, "", "clear for less than 3 s: still the same damage");
            s.C.Thr = 1; s.Run(3.5); s.C.Thr = 3; s.Run(4); Same(s.Ids, "engine_damage", "clear for 3 s: new damage");

            s = new Sim(); s.C.Decoys = 8; s.C.Noise = 3; s.Run(2); s.C.Decoys = 3; s.Run(1); Same(s.Ids, "", "3 of 8 decoys is fine");
            s.C.Decoys = 2; s.Run(5); Same(s.Ids, "decoys_low", "a quarter is low, said once");
            s.C.Decoys = 0; s.Run(5); Same(s.Ids, "decoys_low decoys_out", "then out");
            s.C.Noise = 1; s.Clear().Run(2); Same(s.Ids, "", "never low when the ship only had 3");
            s.C.Noise = 0; s.Run(2); Same(s.Ids, "noise_out", "but out of noise");
            s = new Sim(); s.C.Noise = 12; s.Run(1); s.C.Noise = 3; s.Run(1); Same(s.Ids, "noise_low", "noise low");
            s = new Sim(); s.C.Decoys = 0; s.C.Noise = 0; s.Run(5); Same(s.Ids, "", "a ship that never had any says nothing");
        }

        const string G1 = "ESPR_BallisticCannon_S4_974832380122", G2 = "KLWE_LaserRepeater_S3_100000000002", G3 = "BEHR_Gatling_S10_100000000003";

        static Sim Armed(params string[] names)
        {
            var s = new Sim(c => c == "ESPR_BallisticCannon_S4" ? "Deadbolt IV Cannon" : c == "KLWE_LaserRepeater_S3" ? "FL-33 Repeater" : null, "cannon", "deadbolt", "fl_33", "fl", "unknown");
            foreach (string n in names) s.C.Guns.Add(Gun(n, true));
            s.C.Wpn = 4;
            return s.Run(4);
        }

        static void Weapons()
        {
            var s = Armed(G1, G2, G3); Same(s.Ids, "", "guns that work are silent, whatever the lamp says");
            s.C.Guns[0] = Gun(G1, false); s.Run(20);
            Same(s.Timed, "6.50:size_4+gun_deadbolt", "a dead gun after 2.5 s, once, with its size and name");
            check(s.E.Active(s.T).Contains("weapon_down"), "and it stays in the list of active alerts");
            s.C.Guns[0] = Gun(G1, true); s.Run(3); s.C.Guns[0] = Gun(G1, false); s.Clear().Run(8); Same(s.Ids, "", "back for 3 s only: still the same failure");
            s.C.Guns[0] = Gun(G1, true); s.Run(5.2); s.C.Guns[0] = Gun(G1, false); s.Run(4); Same(s.Lines, "size_4+gun_deadbolt", "back for 5 s: a new failure");

            s = Armed(G1, G2); s.C.Wpn = 1; s.C.Guns[1] = Gun(G2, false); s.Run(5); Same(s.Ids, "", "not without the lamp");
            s.C.Wpn = 3; s.Run(1); Same(s.Lines, "size_3+gun_fl_33", "FL-33 is fl_33");
            s = Armed(G1, G3); s.C.Guns.RemoveAt(1); s.Run(1.9); Same(s.Ids, "", "gone for less than 2 s");
            s.Run(0.3); Same(s.Lines, "size_10+gun_unknown", "a gun that is gone while others stay");
            s = Armed(G1, G3); s.C.Guns.Clear(); s.Run(6); Same(s.Ids, "", "all gone at once is no failure");
            s.C.Guns.Add(Gun(G1, true)); s.Run(0.5); Same(s.Ids, "", "nor when the first comes back");
            s = Armed(G1); s.C.Guns.Clear(); s.C.Guns.Add(Gun(G2, true)); s.C.Guns.Add(Gun(G3, true)); s.Run(6); Same(s.Ids, "", "nor when other guns take its place");
            s = Armed("NAME_WITHOUT_SIZE_1234567", G1); s.C.Guns.RemoveAt(0); s.Run(3); Same(s.Lines, "gun_unknown", "unknown size is left out");

            s = Armed(G1, G2, G3); int n = 0;
            s.Run(20, t => { n++; for (int i = 0; i < 3; i++) s.C.Guns[i] = Gun(new[] { G1, G2, G3 }[i], (n + 7 * i) % 20 < 6); });
            Same(s.Ids, "", "guns that blink while firing are silent");
            s = Armed(G1, G2, G3);
            s.Run(20, t => { for (int i = 0; i < 3; i++) s.C.Guns[i] = Gun(new[] { G1, G2, G3 }[i], (t + 2 * i) % 6 > 3); });
            Same(s.Ids, "", "guns that overheat in turn, 3 s each, are silent");
            s = Armed(G1, G2); s.C.Guns[0] = Gun(G1, false);
            s.Run(10, t => s.C.Guns[1] = Gun(G2, t % 1 < 0.5)); Same(s.Ids, "", "a dead gun waits while another still fires");
            s.C.Guns[1] = Gun(G2, true); s.Run(3); Same(s.Lines, "size_4+gun_deadbolt", "and is said when the firing stops");

            s = Armed(G1, G2); s.C.Power.Remove("weapons"); s.C.Guns[0] = Gun(G1, false, false); s.C.Guns[1] = Gun(G2, false, false); s.Run(8);
            Same(s.Lines, "weapons_offline", "weapons switched off: no failures");
            s.C.Power.Add("weapons"); s.Clear().Run(5.3); Same(s.Lines, "weapons_online", "quiet for 3 s after power comes back");
            s = Armed(G1, G2); s.C.Guns.Add(Gun("NEW_Gun_S1_100000000009", false)); s.Run(9); Same(s.Ids, "", "a gun that was never ready doesn't count");
            s = Armed(G1, G2, G3, "A_S1_1000001", "B_S2_1000002");
            for (int i = 0; i < 5; i++) s.C.Guns[i] = Gun((string)((Dictionary<string, object>)s.C.Guns[i])["name"], false);
            s.Run(12); Same(s.Lines, "size_4+gun_deadbolt size_3+gun_fl_33 size_10+gun_unknown", "at most three wait");
            s = Armed(G1, G2, G3); s.Length = 3; for (int i = 0; i < 2; i++) s.C.Guns[i] = Gun(new[] { G1, G2 }[i], false);
            s.Run(3.5); s.C.Guns[1] = Gun(G2, true); s.Run(6); Same(s.Lines, "size_4+gun_deadbolt", "a gun that is back before its turn isn't said");
            var bad = new VoiceEngine(x => { throw new Exception("no"); }, new[] { "gun_x", null, "" });
            var c = new Craft { Wpn = 4 }; c.Guns.Add(Gun(G1, true)); c.Guns.Add(Gun(G2, true));
            for (int i = 0; i < 30; i++) bad.OnFrame(c.Frame(), i * 0.1);
            c.Guns.RemoveAt(0); Say say = null;
            for (int i = 30; i < 60 && say == null; i++) { bad.OnFrame(c.Frame(), i * 0.1); say = bad.Next(i * 0.1, null); }
            check(say != null && string.Join("+", say.Clips) == "size_4+gun_unknown", "a name lookup that fails gives gun_unknown");
        }

        static void Fuel()
        {
            var s = new Sim(); s.C.Hyd = 0.19; s.C.Quant = 0.1; s.Run(200);
            Same(s.Timed, "5.00:hydrogen_low 5.90:quantum_low 185.00:hydrogen_low 185.90:quantum_low", "low fuel when sitting down: after 5 s, again after 3 minutes");
            s = new Sim().Run(10); s.C.Hyd = 0.2; s.Run(5); Same(s.Ids, "", "20 % is not low");
            s.C.Hyd = 0.199; s.Run(5); Same(s.Timed, "18.00:hydrogen_low", "under it is, after 3 s");
            s = new Sim(); s.C.Hyd = null; s.Run(9); Same(s.Ids, "hydrogen_low", "a pilot with engines on and no value: empty");
            s = new Sim(); s.C.Hyd = null; s.C.Role = 2; s.Run(9); Same(s.Ids, "", "a gunner without a value: unknown");
            s = new Sim(); s.C.Hyd = null; s.C.Power.Remove("engines"); s.Run(9); Same(s.Ids, "", "engines off without a value: unknown");
            s = new Sim(); s.C.Hyd = 0.1; s.Run(9).Clear(); s.C.Hyd = null; s.C.Power.Remove("engines"); s.Run(10); s.C.Hyd = 0.1; s.C.Power.Add("engines"); s.Run(9);
            Same(s.Lines, "engines_offline engines_online", "engines off and on again doesn't repeat low fuel");
            s = new Sim(); s.C.Quant = null; s.Run(9); Same(s.Ids, "", "quantum fuel not sent: unknown");
            s = new Sim(); s.C.Quant = 0.1; s.Run(1); s.C.Quant = null; s.Run(8); Same(s.Ids, "quantum_low", "the last quantum value is kept");

            s = new Sim().Run(1); s.C.Critical = true; s.C.Reserves = 0; s.Run(13); Same(s.Timed, "1.20:boost_low 13.20:boost_low", "boost low");
            s.C.Critical = false; s.C.Reserves = 0.9; s.Clear().Run(3); Same(s.Ids, "", "90 % is not ready");
            s.C.Reserves = 0.95; s.Run(6); Same(s.Ids, "boost_ready", "boost ready, once");
            Same(After(c => c.Reserves = 0.3, c => c.Reserves = 1, 3), "", "not ready when it never was critical");
        }

        static void Systems()
        {
            Func<string[], string[], string> change = (off, on) =>
            {
                var s = new Sim(); foreach (string x in on) s.C.Power.Remove(x);
                s.Run(2); foreach (string x in off) s.C.Power.Remove(x); foreach (string x in on) s.C.Power.Add(x);
                return s.Run(3).Timed;
            };
            var none = new string[0];
            Same(change(new[] { "shield_generators" }, none), "2.70:shields_offline", "one system off, after 0.7 s");
            Same(change(none, new[] { "coolers", "engines" }), "2.70:engines_online+coolers_online", "two systems on");
            Same(change(new[] { "coolers" }, new[] { "engines" }), "2.70:engines_online+coolers_offline", "one on, one off");
            Same(change(new[] { "coolers", "sensors", "life_support" }, none), "2.70:coolers_offline+sensors_offline", "three of seven: the two most important");
            Same(change(new[] { "gravity_generators", "shield_emitters" }, none), "", "the others have no clip");
            string[] seven = { "powerplants", "engines", "weapons", "shield_generators", "coolers", "sensors", "life_support" };
            Same(change(seven, none), "2.70:all_offline", "all off");
            Same(change(none, seven), "2.70:all_online", "all on");
            Same(change(new[] { "powerplants" }, new[] { "engines", "coolers", "sensors" }), "2.70:power_offline+engines_online", "a mix of four");
            var m = new Sim(); m.C.Power.Remove("weapons"); m.C.Power.Remove("life_support"); m.Run(2);
            foreach (string x in seven) m.C.Power.Remove(x); m.Run(3);
            foreach (string x in seven.Take(4).Where(x => x != "weapons").Concat(new[] { "coolers", "sensors" })) m.C.Power.Add(x); m.Run(3);
            Same(m.Lines, "all_offline all_online", "systems the ship never had on don't count");
            m = new Sim().Run(2); m.Run(3, t => { if ((int)(t * 5) % 2 == 0) m.C.Power.Remove("coolers"); else m.C.Power.Add("coolers"); }); m.C.Power.Add("coolers"); m.Run(3);
            Same(m.Ids, "", "a flicker that ends where it began says nothing");
        }

        static void Events()
        {
            Same(After(null, c => c.Gear = 2, 1), "gear_down", "gear down as it starts to move");
            Same(After(null, c => c.Gear = 3, 1), "gear_down", "or when it jumps to the end");
            Same(After(c => c.Gear = 3, c => c.Gear = 4, 1), "gear_up", "gear up");
            var s = new Sim().Run(1); s.C.Gear = 2; s.Run(2); s.C.Gear = 3; s.Run(5); Same(s.Timed, "1.00:gear_down", "once per move");
            Same(After(null, c => c.Vtol = 2, 1), "vtol_on", "VTOL on"); Same(After(c => c.Vtol = 3, c => c.Vtol = 4, 1), "vtol_off", "VTOL off");
            Same(After(null, c => c.Wings = 2, 1), "wings_out", "wings out"); Same(After(c => c.Wings = 3, c => c.Wings = 1, 1), "wings_in", "wings in");
            Same(After(null, c => { c.Gear = 0; c.Vtol = 0; c.Wings = 0; }, 3), "", "a value that goes missing is no change");
            s = new Sim(); s.C.Landed = true; s.C.Gear = 3; s.C.Vtol = 3; s.C.Wings = 3; s.C.Qdrv = 1; s.C.Density = 1; s.C.Coupled = false; s.C.Critical = false; s.Run(8);
            Same(s.Ids, "", "the state when sitting down is never announced");

            s = new Sim(); s.C.Landed = true; s.Run(1); s.C.Landed = false; s.Run(0.4); s.C.Landed = true; s.Run(2); Same(s.Ids, "", "a hop of 0.4 s is no take-off");
            s.C.Landed = false; s.Run(3); s.C.Landed = true; s.Run(3); Same(s.Ids, "takeoff touchdown", "take-off and landing");
            Same(After(null, c => c.Coupled = false, 1), "decoupled", "decoupled"); Same(After(c => c.Coupled = false, c => c.Coupled = true, 1), "coupled", "coupled");
            Same(After(c => c.Landed = true, c => c.Coupled = false, 2), "", "not on the ground");
            Same(After(c => c.Offered = false, c => c.Coupled = false, 2), "", "not when the ship doesn't offer it");
            Same(After(c => c.Power.Remove("engines"), c => c.Coupled = false, 2), "", "not with the engines off");
            s = new Sim().Run(2); s.C.Power.Remove("engines"); s.C.Coupled = false; s.Run(2); s.C.Power.Add("engines"); s.Run(0.5); s.C.Coupled = true; s.Run(3);
            Same(s.Lines, "engines_offline engines_online coupled", "engines off and on: only what the pilot does after counts");

            Same(After(null, c => c.Density = 0.021, 3), "atmo_enter", "entering atmosphere"); Same(After(null, c => c.Density = 0.019, 3), "", "not yet");
            Same(After(c => c.Density = 1, c => c.Density = 0.004, 3), "atmo_leave", "leaving"); Same(After(c => c.Density = 1, c => c.Density = 0.006, 3), "", "not yet");
            Same(After(null, c => c.Density = 0.5, 1.4), "", "only after 1.5 s");
            Same(After(c => c.Density = 0.01, c => c.Density = 0.03, 3), "atmo_enter", "from in between, up"); Same(After(c => c.Density = 0.01, c => c.Density = 0, 3), "atmo_leave", "or down");

            Same(After(null, c => c.Qdrv = 1, 2), "quantum_ready", "quantum drive ready"); Same(After(null, c => c.Qdrv = 1, 0.4), "", "after 0.5 s");
            Same(After(c => c.Qdrv = 1, c => c.Qdrv = 2, 2), "quantum_off", "quantum drive off"); Same(After(c => c.Qdrv = 1, c => c.Qdrv = 0, 2), "quantum_off", "0 is off too");
            Same(After(c => c.Qdrv = 1, c => c.Qdrv = 4, 5), "", "spooling is no news");
            s = new Sim(); s.C.Qdrv = 4; s.Run(2); s.C.Speed = 2e7; s.C.Thr = 6; s.Run(10); s.C.Speed = 200; s.C.Thr = 1; s.Run(1); s.C.Qdrv = 2; s.Run(5);
            Same(s.Timed, "2.00:quantum_jump 12.50:quantum_arrived", "a jump, and the drive going off after it is silent");
            s.C.Qdrv = 1; s.Run(2); s.C.Qdrv = 2; s.Clear().Run(2); Same(s.Ids, "quantum_off", "later it is news again");
            s = new Sim(); s.C.Qdrv = 3; s.C.Speed = 1e8; s.Run(3); Same(s.Ids, "", "sitting down in a jump"); s.C.Speed = 0; s.Run(2); Same(s.Ids, "quantum_arrived", "arrived, even at speed 0");
            Same(After(null, c => c.Speed = 9000, 3), "", "a high speed with the drive off is no jump");
            s = new Sim(); s.C.Qdrv = 1; s.C.Speed = 1e5; s.C.Radar = 30000; s.C.Vsi = -5000; s.Run(2); s.C.Speed = 1700; s.C.Vsi = -1600; s.Run(1); s.C.Speed = 300; s.C.Vsi = -200; s.Run(1.5);
            check(s.Count("pull_up") == 0, "and none on the way");
            Same(After(c => { c.Qdrv = 4; c.Speed = 3000; c.Radar = 60000; }, c => c.Vsi = -2900, 3), "", "gathering speed for a jump: no pull up");
            Same(s.Ids, "quantum_arrived", "slowing down out of a jump over a planet: no pull up");
        }

        static void Speaking()
        {
            var s = new Sim(); s.Length = 3; s.Run(1); s.C.Gear = 3; s.Run(0.5); s.C.Misl = 6; s.Run(0.2);
            check(s.Ids == "gear_down missile" && s.Said[1].Value.Cut && Math.Abs(s.Said[1].Key - 1.5) < 0.06, "missile cuts off a normal line at once  " + s.Timed);
            check(!s.Said[0].Value.Cut, "the first line cuts nothing");
            s.C.Radar = 100; s.C.Vsi = -80; s.Run(2.2); check(s.Count("pull_up") == 0, "pull up waits for an urgent line");
            s.Run(1); check(s.Said[2].Value.Id == "pull_up" && !s.Said[2].Value.Cut, "then goes before launch noise  " + s.Timed);
            s = new Sim(); s.Length = 3; s.Run(1); s.C.Misl = 3; s.Run(1); s.C.Hit = 4; s.C.Thr = 6; s.Run(1.5);
            Same(s.Ids, "lock", "an urgent one that is less important doesn't cut a missile lock"); s.Run(1.2); check(s.Said[1].Value.Id == "hit" && !s.Said[1].Value.Cut, "it comes after");
            s = new Sim(); s.Length = 2; s.Run(1); s.C.Gear = 3; s.C.Vtol = 3; s.C.Wings = 3; s.Run(9);
            Same(s.Timed, "1.00:gear_down 3.10:vtol_on", "events in table order, 0.12 s apart, dropped after 4 s");
            s = new Sim(); s.Length = 2; s.Run(1); s.C.Gear = 3; s.C.Critical = true; s.Run(1); s.C.Critical = false; s.C.Reserves = 0; s.Run(3);
            Same(s.Ids, "gear_down", "a condition that ended before its turn isn't said");
            s = new Sim(); s.Length = 2; s.Run(1); s.C.Vtol = 3; s.Run(0.5); s.C.Gear = 3; s.Run(0.5); s.C.Gear = 1; s.Run(2); Same(s.Ids, "vtol_on gear_up", "the newer of two opposites wins");
            s = new Sim(); s.Length = 1; s.Run(1); s.C.Thr = 4; s.Run(1.9); s.C.Misl = 6; s.Run(0.5); s.C.Misl = 1; s.Run(2);
            Same(s.Ids, "engine_damage missile engine_damage", "a once-only alert that was cut off is said again");

            s = new Sim(); s.E.Muted = id => id == "missile" || id == "gear_down"; s.Run(1); s.C.Misl = 6; s.C.Gear = 3; s.C.Vtol = 3; s.Run(0.5);
            Same(s.Timed, "1.00:vtol_on", "muted alerts take no time"); check(s.E.Active(s.T).Contains("missile"), "a muted condition is still active");
            s.E.Muted = null; s.C.Misl = 1; s.Run(5); Same(s.Ids, "vtol_on", "and a muted event doesn't come later");
            s = new Sim(); s.E.Muted = id => { throw new Exception(); }; s.Run(1); s.C.Misl = 6; s.Run(1); check(s.Count("missile") == 1, "a mute test that fails doesn't silence anything");
            var e = new VoiceEngine(null, null); var c = new Craft { Misl = 6 }; e.OnFrame(c.Frame(), 1);
            Say x = e.Next(1, "something else"); check(x != null && x.Cut, "an unknown line that plays is a normal one");
            e = new VoiceEngine(null, null); e.OnFrame(c.Frame(), 1); e.Next(1, null); check(e.Next(1.05, null) == null, "nothing within 0.12 s of the last line");
            check(e.Next(double.NaN, null) == null && e.Next(-5, null) == null, "a broken clock is ignored");
        }

        static void Ship()
        {
            var s = new Sim(); check(s.E.Ship == null, "no ship at first"); s.Run(1); check(s.E.Ship == "DRAK_Corsair", "the ship's class");
            s.C.Gear = 3; s.C.Landed = true; s.C.Radar = 5; s.Run(3).Clear(); s.C.NoVehicle = true; s.C.NoWeapons = true; s.Run(2.9); check(s.E.Ship != null, "still in the ship after 2.9 s");
            s.Run(0.2); check(s.E.Ship == null && s.E.GroundOff == "not in a ship" && s.E.Active(s.T).Count == 0, "left after 3 s");
            s.C.NoVehicle = false; s.C.Gear = 1; s.C.Landed = false; s.C.Qdrv = 1; s.Run(5); Same(s.Ids, "", "back in, all different: a new starting point");
            s.C.Class = "RSI_Zeus"; s.C.Gear = 3; s.C.Vtol = 3; s.C.Wings = 3; s.C.Decoys = 0; s.Run(5); Same(s.Ids, "", "another ship: a new starting point"); check(s.E.Ship == "RSI_Zeus", "its class");
            s = new Sim(); s.C.Thr = 4; s.Run(3).Clear(); s.C.Class = "X"; s.Run(3); Same(s.Ids, "engine_damage", "another ship has its own damage");
            s = new Sim(); s.C.Class = null; s.Run(1); check(s.E.Ship == "", "a ship without a class"); s.C.Class = "A"; s.C.Gear = 3; s.Run(1); check(s.E.Ship == "A" && s.Ids == "gear_down", "the class may come later");
            s.C.Class = null; s.C.Gear = 1; s.Run(1); check(s.E.Ship == "A" && s.Count("gear_up") == 1, "or be left out");
            s = new Sim(); s.C.Misl = 6; s.Run(1); s.Send = false; s.Clear().Run(9); check(s.Count("missile") == 1 && s.Said[0].Key < 4, "nothing is repeated once the data stopped  " + s.Timed);
            s = new Sim(); s.C.Misl = 6; s.Run(1); s.E.Reset(); check(s.E.Ship == null && s.E.Next(s.T, null) == null, "Reset forgets everything");
            s.E.OnFrame(s.C.Frame(), 0.1); check(s.E.Next(0.1, null) != null, "and the clock may start again");
            s = new Sim(); s.C.NoVehicle = true; s.Run(3); check(s.E.Ship == null && s.Ids == "", "weapons without a vehicle are no ship");
        }

        static object Rubbish(Random r, int depth)
        {
            switch (r.Next(depth > 3 ? 12 : 16))
            {
                case 0: return null; case 1: return double.NaN; case 2: return double.PositiveInfinity; case 3: return -1; case 4: return 3; case 5: return 1e300; case 6: return true;
                case 7: return "MAJOR_ON"; case 8: return new string('x', r.Next(3000)); case 9: return new DateTime(5); case 10: return r.NextDouble() * 100; case 11: return decimal.MaxValue;
                case 12: case 13: return new List<object> { Rubbish(r, depth + 1), Rubbish(r, depth + 1), Rubbish(r, depth + 1) };
                default: return Junky(r, depth + 1);
            }
        }

        static readonly string[] Keys = { "vehicle", "weapons", "actor", "state", "flight", "instruments", "annunciators", "power", "settings", "ifcs_coupled", "boost", "name", "class_name", "misl", "thr", "qdrv", "gear", "vtol",
            "is_landed", "speed", "radar_altitude", "vertical_speed_indicator", "atmospheric_density", "hydrogen_fuel", "quantum_fuel", "countermeasures", "type", "amount", "ready_to_fire", "is_powered", "crew_role", "critical", "reserves", "active", "enabled", "engines" };

        static Dictionary<string, object> Junky(Random r, int depth)
        {
            var d = new Dictionary<string, object>();
            for (int i = r.Next(12); i >= 0; i--) d[Keys[r.Next(Keys.Length)]] = Rubbish(r, depth);
            return d;
        }

        static void Junk()
        {
            var r = new Random(1); var e = new VoiceEngine(null, null); string failed = null;
            try
            {
                e.OnFrame(null, 0);
                for (int i = 0; i < 20000; i++)
                {
                    // random at every depth: half of the frames are real ones with a few values replaced
                    var f = i % 2 == 0 ? Junky(r, 0) : new Craft { Misl = r.Next(8), Radar = 50, Vsi = -30 }.Frame();
                    if (i % 2 == 1)
                    {
                        var at = f;
                        for (int k = r.Next(1, 6); k > 0; k--) { var next = at.Values.OfType<Dictionary<string, object>>().ToList(); if (next.Count == 0) break; at = next[r.Next(next.Count)]; }
                        foreach (string k in at.Keys.ToList()) if (r.Next(2) == 0) at[k] = Rubbish(r, 0);
                    }
                    e.OnFrame(f, i / 30.0); e.Next(i / 30.0, r.Next(3) == 0 ? "gear_up" : null); if (i % 50 == 0) e.Active(i / 30.0);
                }
            }
            catch (Exception x) { failed = x.ToString(); }
            check(failed == null, "20,000 frames of rubbish throw nothing  " + failed);

            // every field once NaN: no alert comes out of it
            foreach (string field in new[] { "speed", "vertical_speed_indicator", "radar_altitude", "atmospheric_density", "hydrogen_fuel", "quantum_fuel" })
            {
                e = new VoiceEngine(null, null); Say got = null;
                for (int i = 0; i < 300; i++)
                {
                    var f = new Craft { Radar = 500 }.Frame();
                    var ins = (Dictionary<string, object>)((Dictionary<string, object>)((Dictionary<string, object>)((Dictionary<string, object>)f["vehicle"])["state"])["flight"])["instruments"];
                    ins[field] = i % 2 == 0 ? (object)double.NaN : "12";
                    e.OnFrame(f, i / 30.0); got = got ?? e.Next(i / 30.0, null);
                }
                check(got == null, "NaN and text in " + field + " say nothing");
            }

            e = new VoiceEngine(null, null); long before = 0; int name = 0;
            for (int i = 0; i < 400; i++)
            {
                if (i == 100) before = GC.GetTotalMemory(true);
                var c = new Craft { Wpn = 4 }; for (int g = 0; g < 5000; g++) c.Guns.Add(Gun("GUN_S" + g % 12 + "_" + (100000000 + name++), true));
                e.OnFrame(c.Frame(), i / 10.0); e.Next(i / 10.0, null);
            }
            long grown = GC.GetTotalMemory(true) - before;
            check(grown < 300000, "5,000 new guns every frame: memory stays the same  " + grown); GC.KeepAlive(e);
            e = new VoiceEngine(null, null); var huge = new Craft { Class = new string('C', 1000000) }; huge.Guns.Add(Gun(new string('G', 1000000), true));
            e.OnFrame(huge.Frame(), 1); check(e.Ship.Length == 100, "a very long class name is cut");
        }

        // One flight from the hangar to a crash landing, line by line with the times.
        static void Flight()
        {
            var s = new Sim(c => "Deadbolt IV Cannon", "deadbolt"); var c1 = s.C;
            c1.Power.Clear(); c1.Landed = true; c1.Gear = 3; c1.Speed = 0; c1.Density = 1; c1.Hyd = null; c1.Decoys = 8; c1.Noise = 4;
            c1.Guns.Add(Gun(G1, false, false)); c1.Guns.Add(Gun(G2, false, false));
            s.Run(5);                                                                                                       // sits in a cold ship
            foreach (string p in new Craft().Power) c1.Power.Add(p); c1.Hyd = 0.9; s.Run(1);                                // 5 power on
            c1.Guns[0] = Gun(G1, true); c1.Guns[1] = Gun(G2, true); s.Run(4);
            double h = 0;
            c1.Landed = false; s.Run(10, t => { h += Math.Min(40, 5 * t) / 30; c1.Radar = h; c1.Vsi = Math.Min(40, 5 * t); c1.Speed = 10 + 12 * t; if (t >= 5) c1.Gear = t < 7 ? 4 : 1; }); // 10 take-off, 15 gear
            c1.Radar = null; c1.Density = 0; c1.Vsi = 0; c1.Speed = 250; s.Run(5);                                          // 20 space
            c1.Qdrv = 1; s.Run(4); c1.Qdrv = 3; c1.Thr = 4; s.Run(4); c1.Qdrv = 4; c1.Speed = 3e7; s.Run(12);               // 25 drive on, 33 jump
            c1.Speed = 240; c1.Thr = 1; c1.Qdrv = 1; s.Run(1); c1.Qdrv = 2; s.Run(4);                                       // 45 arrived
            c1.Misl = 3; s.Run(2); c1.Misl = 6; s.Run(3); c1.Noise = 1; c1.Misl = 1; s.Run(3);                              // 50 fight
            c1.Hit = 4; c1.Wpn = 4; c1.Guns[0] = Gun(G1, false); s.Run(0.5); c1.Hit = 1; s.Run(5.5);                        // 58 hit, gun dies
            c1.Coupled = false; s.Run(2); c1.Coupled = true; s.Run(2);                                                      // 64
            c1.Density = 0.5; h = 850; c1.Speed = 170; s.Run(3, t => c1.Radar = h);                                        // 68 air
            s.Run(8, t => { c1.Vsi = -80; h -= 80 / 30.0; c1.Radar = h; });                                                 // 71 dives, nobody brakes
            double v = 80; s.Run(6, t => { v = Math.Max(2, v - 40 / 30.0); h = Math.Max(20, h - v / 30); c1.Radar = h; c1.Vsi = h > 20 ? -v : 0; c1.Speed = Math.Max(20, v); }); // 79 pulls up
            c1.Gear = 2; s.Run(2); c1.Gear = 3; s.Run(4, t => { h = Math.Max(0, 20 - 6 * t); c1.Radar = h; c1.Vsi = h > 0 ? -6 : 0; c1.Speed = h > 0 ? 6 : 0; c1.Landed = h <= 0; }); // 85 lands
            s.Run(3); c1.Power.Clear(); c1.Hyd = null; s.Run(3); c1.NoVehicle = c1.NoWeapons = true; s.Run(9);               // 94 off and out
            Same(s.Timed, "5.70:all_online 10.60:takeoff 15.00:gear_up 21.50:atmo_leave 25.50:quantum_ready 33.00:quantum_jump 45.50:quantum_arrived 50.20:lock 52.00:missile 53.00:launch_noise " +
                "54.20:missile 55.30:noise_low 58.00:hit 60.50:size_4+gun_deadbolt 64.30:decoupled 66.30:coupled 69.50:atmo_enter 76.90:sink_rate 78.50:pull_up 85.00:gear_down 90.95:touchdown 94.70:all_offline", "a whole flight");
        }

        // ---- sound ----
        static short[] Speech(int rate, double seconds)
        {
            // a voice-like sound: harmonics of a gliding pitch under slow syllables
            var o = new short[(int)(rate * seconds)]; double ph = 0;
            for (int i = 0; i < o.Length; i++)
            {
                double t = (double)i / rate, v = 0; ph += 2 * Math.PI * (180 + 30 * Math.Sin(3 * t)) / rate;
                for (int k = 1; k <= 18; k++) v += Math.Sin(k * ph + k) * (Bell(k * 180, 550, 250) + 0.25 * Bell(k * 180, 1500, 300) + 0.1 * Bell(k * 180, 2700, 350));
                o[i] = (short)(v * 5000 * Math.Pow(Math.Sin(Math.PI * 3.5 * t), 2));
            }
            return o;
        }
        static double Bell(double f, double at, double width) { return Math.Exp(-(f - at) * (f - at) / (2 * width * width)); }

        static void Codec()
        {
            short[] a = Speech(24000, 2), b = VoxCodec.Decode(VoxCodec.Encode(a));
            double err = 0, all = 0; for (int i = 0; i < a.Length; i++) { err += Math.Pow(a[i] - b[i], 2); all += Math.Pow(a[i], 2); }
            double peak = a.Max(v => Math.Abs((int)v)), rms = Math.Sqrt(err / a.Length);
            check(a.Length == b.Length && rms / peak < 0.02 && Math.Sqrt(err / all) < 0.05, "codec: error under 2 % of the peak (4-bit ADPCM can't do 2 % of the average level)  " + rms / peak + " " + Math.Sqrt(err / all));
            foreach (int n in new[] { 0, 1, 2, 3, 101 }) check(VoxCodec.Decode(VoxCodec.Encode(a.Skip(5000).Take(n).ToArray())).Length == n, "codec: " + n + " samples");
            var wild = new short[3000]; var r = new Random(3); for (int i = 0; i < wild.Length; i++) wild[i] = (short)(r.Next(2) == 0 ? -32768 : 32767);
            check(VoxCodec.Decode(VoxCodec.Encode(wild)).Length == 3000, "codec: the loudest noise there is");
            byte[] good = VoxCodec.Encode(a);
            check(good[0] == 'S' && good[3] == '1' && BitConverter.ToInt32(good, 4) == a.Length && BitConverter.ToInt16(good, 8) == a[0] && good.Length == 12 + a.Length / 2, "codec: the header");
            // known values, by hand: predictor 0, index 0, nibbles 7 then 15 (step 7: +11; index 8, step 16: -30)
            short[] two = VoxCodec.Decode(new byte[] { 83, 77, 86, 49, 2, 0, 0, 0, 0, 0, 0, 0, 0xF7 });
            check(two != null && two[0] == 11 && two[1] == -19, "codec: low nibble first");
            check(VoxCodec.Decode(null) == null && VoxCodec.Decode(new byte[0]) == null && VoxCodec.Decode(new byte[11]) == null, "codec: empty files are refused");
            Action<string, Action<byte[]>> broken = (n, change) => { var x = (byte[])good.Clone(); change(x); check(VoxCodec.Decode(x) == null, "codec: refuses " + n); };
            broken("another magic", x => x[0] = 0); broken("a count that is too big", x => x[6]++); broken("a negative count", x => x[7] = 255); broken("a huge count", x => x[7] = 127);
            broken("a step out of range", x => x[10] = 89); broken("a reserved byte", x => x[11] = 1);
            check(VoxCodec.Decode(good.Take(good.Length - 1).ToArray()) == null, "codec: refuses a file that is cut short");
            bool threw = false; try { for (int i = 0; i < 3000; i++) { var x = (byte[])good.Clone(); for (int k = 0; k < 5; k++) x[r.Next(20)] = (byte)r.Next(256); VoxCodec.Decode(x); } } catch { threw = true; }
            check(!threw, "codec: random damage never throws");
        }

        static float[] Tone(double hz, double level, int n) { var x = new float[n]; for (int i = 0; i < n; i++) x[i] = (float)(level * Math.Sin(2 * Math.PI * hz * i / 48000)); return x; }
        static double Db(double a, double b) { return 20 * Math.Log10(a / b); }
        // Strength of one frequency
        static double At(float[] x, double hz) { double s = 0, c = 0; for (int i = 0; i < x.Length; i++) { double w = 2 * Math.PI * hz * i / 48000, k = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / x.Length); s += k * x[i] * Math.Sin(w); c += k * x[i] * Math.Cos(w); } return 4 * Math.Sqrt(s * s + c * c) / x.Length; }

        static void Sound()
        {
            foreach (int hz in new[] { 200, 1000, 5000, 9000 })
            {
                var t = new short[4800]; for (int i = 0; i < t.Length; i++) t[i] = (short)(16000 * Math.Sin(2 * Math.PI * hz * i / 24000.0));
                float[] up = VoiceDsp.Upsample(t); double err = 0; for (int i = 200; i < up.Length - 200; i++) err = Math.Max(err, Math.Abs(up[i] - 16000 / 32768.0 * Math.Sin(2 * Math.PI * hz * i / 48000.0)));
                check(up.Length == 9600 && err < 0.002, "resampler: " + hz + " Hz stays a clean sine  " + err);
                check(Db(At(up, hz), Math.Max(1e-9, At(up, 24000 - hz))) > 60, "resampler: no mirror tone of " + hz + " Hz");
            }
            check(VoiceDsp.Upsample(new short[0]).Length == 0 && VoiceDsp.Upsample(new short[] { 5 }).Length == 2, "resampler: very short clips");

            check(VoiceDsp.Radio(new float[48000]).All(v => v == 0), "radio: silence stays silent");
            float[] clean = VoiceDsp.Upsample(Speech(24000, 2)), radio = VoiceDsp.Radio(clean);
            check(Math.Abs(Db(VoiceDsp.Rms(radio), VoiceDsp.Rms(clean))) < 1, "radio: as loud as the clean clip"); check(radio.Length == clean.Length, "radio: same length");
            var gap = new float[96000]; VoiceDsp.Upsample(Speech(24000, 0.5)).CopyTo(gap, 0); float[] rg = VoiceDsp.Radio(gap);
            check(rg.Skip(30000).All(v => Math.Abs(v) < 1e-4), "radio: nothing is added in a pause");
            // the band, measured against a steady 1,000 Hz tone in the same clip (so the levelling is the same for both)
            Func<double, double> band = hz => { float[] m = Tone(1000, 0.3, 48000), q = Tone(hz, 0.02, 48000); for (int i = 0; i < m.Length; i++) m[i] += q[i]; float[] o = VoiceDsp.Radio(m); return Db(At(o, hz) / At(o, 1000), 0.02 / 0.3); };
            check(band(100) < -30 && band(12000) < -30, "radio: 100 and 12,000 Hz are gone"); check(band(600) > -1.5 && band(2600) > -2, "radio: speech passes");
            double lift = band(1700); check(lift > 1 && lift < 2.6, "radio: a small lift at 1,700 Hz  " + lift);
            Near(band(320), -3.3, 1, "radio: 3 dB down at 320 Hz");
            float[] pure = VoiceDsp.Radio(Tone(1000, 0.3, 48000)); check(Db(At(pure, 1000), At(pure, 3000)) > 40, "radio: no distortion");
            float[] step = Tone(1000, 0.05, 96000); for (int i = 48000; i < 96000; i++) step[i] *= 8; float[] ev = VoiceDsp.Radio(step);
            double ratio = Db(VoiceDsp.Rms(ev.Skip(72000).ToArray()), VoiceDsp.Rms(ev.Skip(24000).Take(20000).ToArray())); check(ratio > 8 && ratio < 12, "radio: 18 dB of difference becomes about 10  " + ratio);

            var spiky = clean.Select((v, i) => i % 5000 == 77 ? 1f : v).ToArray(); float[] p = VoiceDsp.Peaks(spiky);
            check(Enumerable.Range(0, spiky.Length).All(i => { int b = i / 64; double t = i % 64 / 64.0; return p[b] * (1 - t) + p[b + 1] * t >= Math.Abs(spiky[i]) - 1e-6; }), "limiter: its level is never under the sound");
        }

        static string Folder(params string[] names)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-clips-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            foreach (string v in new[] { "us_f", "gb_m" })
            {
                Directory.CreateDirectory(Path.Combine(dir, v));
                foreach (string n in names) File.WriteAllBytes(Path.Combine(dir, v, n + ".vox"), VoxCodec.Encode(Speech(24000, v == "us_f" ? 0.5 : 0.25)));
            }
            return dir;
        }

        static short[] Take(VoiceAudio a, int frames) { var b = new short[frames * 2]; a.Render(b); return b; }
        static double Loud(short[] s) { double x = 0; foreach (short v in s) x += (double)v * v; return Math.Sqrt(x / Math.Max(1, s.Length)) / 32768; }
        static double Step(short[] s) { double m = 0; for (int i = 2; i < s.Length; i++) m = Math.Max(m, Math.Abs(s[i] - s[i - 2])); return m / 32768; }
        static int PlayOut(VoiceAudio a) { int n = 0; while (a.Playing != null && n < 1000) { Take(a, 480); n++; } return n * 10; }   // ms

        static void Mixer()
        {
            string dir = Folder("one", "two", "gear_down", "gun_fl_33");
            try
            {
                var a = new VoiceAudio(dir) { Silent = true, Radio = false };
                check(a.Voice == "us_f" && a.Playing == null && Take(a, 960).All(v => v == 0), "mixer: silent at first");
                a.Play("gear_down", new[] { "one" }, false); check(a.Playing == "gear_down", "mixer: says what plays");
                short[] s = Take(a, 24000); double loud = Loud(s), plain = Step(s);
                check(loud > 0.01 && Enumerable.Range(0, 24000).All(i => s[2 * i] == s[2 * i + 1]), "mixer: sound, the same left and right"); check(a.Playing == null, "mixer: and it ends");
                a.Play("x", new[] { "one", "two" }, false); Near(PlayOut(a), 1040, 10, "mixer: two clips with 40 ms between them");
                a.Play("x", new[] { "one", "nope", "..\\us_f\\two", null, "bad name" }, false); Near(PlayOut(a), 500, 10, "mixer: missing clips are skipped");
                Same(string.Join(" ", a.MissingFiles), "us_f\\..\\us_f\\two.vox us_f\\?.vox us_f\\bad name.vox us_f\\nope.vox", "mixer: and named");
                a.Play("x", new[] { "nope" }, false); int ms = PlayOut(a); check(ms > 200 && ms < 400, "mixer: a chime when nothing is left  " + ms);
                a.Play("x", new[] { "nope" }, false); check(Loud(Take(a, 5000)) > 0.05, "mixer: which can be heard"); a.Play("x", null, true); check(a.Playing == "x", "mixer: no clips at all");
                PlayOut(a);
                File.WriteAllBytes(Path.Combine(dir, "us_f", "broken.vox"), new byte[50]); a.Play("x", new[] { "broken" }, false); check(a.Playing == "x" && a.MissingFiles.Contains("us_f\\broken.vox") && a.LastError != null, "mixer: a damaged clip"); PlayOut(a);
                File.WriteAllBytes(Path.Combine(dir, "us_f", "nope.vox"), VoxCodec.Encode(Speech(24000, 0.3))); a.Play("x", new[] { "nope" }, false); PlayOut(a); check(!a.MissingFiles.Contains("us_f\\nope.vox"), "mixer: a clip that turned up is no longer missing");

                a.Play("p", new[] { "one" }, false); Take(a, 6000); a.Play("q", new[] { "two" }, false); check(a.Playing == "p", "mixer: without cut the first line goes on");
                a.Play("q", new[] { "two" }, true); check(a.Playing == "q", "mixer: with cut it doesn't"); s = Take(a, 4800); check(Step(s) < 1.2 * plain, "mixer: no click at the cut  " + Step(s));
                a.Stop(); check(a.Playing == null, "mixer: stop"); Take(a, 480); check(Take(a, 480).All(v => v == 0), "mixer: silent 10 ms later");

                a.Play("v", new[] { "one" }, false); a.SetVolume("v", 0.5); double half = Loud(Take(a, 24000)); a.Stop(); Take(a, 480);
                Near(half / loud, 0.5, 0.03, "mixer: volume 50 %"); a.SetVolume("v", 0); a.Play("v", new[] { "one" }, false); check(Loud(Take(a, 24000)) == 0, "mixer: volume 0");
                a.SetVolume("v", 99); a.Master = 99; a.Play("v", new[] { "one" }, false); s = Take(a, 24000);
                check(s.Max(v => Math.Abs((int)v)) < 32300 && Loud(s) > loud * 1.5, "limiter: 200 % x 200 % is louder and never clips"); check(Step(s) < 0.5, "limiter: no crackle  " + Step(s));
                // distortion of a loud steady tone at 200 % x 200 %
                var tone = new short[24000]; for (int i = 0; i < tone.Length; i++) tone[i] = (short)(20000 * Math.Sin(2 * Math.PI * 1000 * i / 24000.0));
                File.WriteAllBytes(Path.Combine(dir, "us_f", "tone.vox"), VoxCodec.Encode(tone)); a.Play("v", new[] { "tone" }, false); Take(a, 12000);
                float[] mono = Take(a, 24000).Where((v, i) => i % 2 == 0).Select(v => v / 32768f).ToArray(); check(Db(At(mono, 1000), At(mono, 3000)) > 40, "limiter: a pure tone stays pure"); PlayOut(a);
                a.SetVolume("v", double.NaN); a.Master = double.NaN; a.Play("v", new[] { "one" }, false); Near(Loud(Take(a, 24000)) / loud, 1, 0.02, "mixer: NaN volumes count as 100 %");
                a.Master = 1; a.SetVolume("v", 1);

                a.SetMute("m", true); check(a.IsMuted("m") && !a.IsMuted("n") && !a.IsMuted(null), "mute"); a.Play("m", new[] { "one" }, true); check(a.Playing == null, "mute: a muted alert doesn't play");
                a.Test(new VoiceAlert { Id = "m", TestClips = new[] { "one" } }); check(a.Playing == "m", "mute: but its test does"); a.Test(null); a.Test(new VoiceAlert()); PlayOut(a);
                a.SetMute("m", false); a.Play("m", new[] { "one" }, false); a.SetMute("m", true); check(a.Playing == null, "mute: also stops what plays");
                Take(a, 480);

                a.Voice = "gb_m"; check(a.MissingFiles.Length == 0, "voice: a new one starts clean"); a.Play("x", new[] { "one" }, false); Near(PlayOut(a), 250, 10, "voice: its own clips");
                a.Voice = "someone"; check(a.Voice == "us_f", "voice: an unknown one is us_f"); a.Voice = null; check(a.Voice == "us_f", "voice: null too"); a.Play("x", new[] { "one" }, false); Near(PlayOut(a), 500, 10, "voice: back");

                a.Play("x", new[] { "one" }, false); short[] dry = Take(a, 24000); a.Radio = true; a.Play("x", new[] { "one" }, false); short[] wet = Take(a, 24000);
                check(!dry.SequenceEqual(wet) && Math.Abs(Db(Loud(wet), Loud(dry))) < 1, "radio switch: another sound, as loud");
                a.Play("x", new[] { "one" }, false); s = Take(a, 9000); a.Radio = false; s = s.Concat(Take(a, 15000)).ToArray(); check(Step(s) < 1.2 * Math.Max(Step(wet), Step(dry)), "radio switch: no click while it plays  " + Step(s));
                a.Play("x", new[] { "one" }, false); a.Render(null); a.Render(new short[0]); a.Render(new short[7]); check(a.Playing == "x", "mixer: odd buffers"); a.Stop();
                var none = new VoiceAudio("Q:\\does|not<exist") { Silent = true }; none.Play("x", new[] { "one" }, false); check(none.Playing == "x", "mixer: no folder gives the chime");
                check(VoiceAudio.Voices.Length == 8 && VoiceAudio.Voices.Select(v => v.Id).Distinct().Count() == 8, "8 voices");
            }
            finally { Directory.Delete(dir, true); }
        }

        // A sound card that takes everything at once and makes no sound.
        sealed class FakeCard : WaveDevice
        {
            public static int Open_, Opened, Writes; public static string Fail = ""; public static double Loudest;
            int wait;
            public override void Open() { Interlocked.Increment(ref Opened); if (Fail == "open") throw new InvalidOperationException("Sound device: open failed (2)"); Interlocked.Increment(ref Open_); }
            public override bool Free(int i) { return Fail != "stuck" && wait == 0; }
            public override void Write(int i, short[] s) { if (Fail == "write") throw new Exception("write"); Writes++; Loudest = Math.Max(Loudest, Loud(s)); if (i == 3 && Writes % 40 == 0) wait = 1; }
            public override void Wait(int ms) { Thread.Sleep(1); wait = 0; }
            public override void Close() { if (Fail != "open") Interlocked.Decrement(ref Open_); }
        }

        static bool Until(Func<bool> f, int ms) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!f()) { if (w.ElapsedMilliseconds > ms) return false; Thread.Sleep(2); } return true; }

        static void Device()
        {
            var a = new VoiceAudio("nowhere") { NewDevice = () => new FakeCard() };
            check(FakeCard.Opened == 0, "card: not opened before something plays");
            a.Play("x", null, false); check(Until(() => a.Playing == null, 2000) && FakeCard.Loudest > 0.01, "card: a line plays to its end");
            check(Until(() => FakeCard.Open_ == 0, 2000), "card: closed after silence"); check(FakeCard.Writes > 150 && FakeCard.Writes < 200, "card: 3 s of it  " + FakeCard.Writes);
            a.Play("x", null, false); check(Until(() => a.Playing == null && FakeCard.Open_ == 0, 2000) && FakeCard.Opened == 2, "card: opened again for the next line");
            foreach (string f in new[] { "open", "write" })
            {
                FakeCard.Fail = f; a.Play("x", null, false); check(Until(() => a.Playing == null, 2000) && a.LastError.StartsWith("Sound device"), "card: an error at " + f + " is noted and the line dropped");
                Until(() => FakeCard.Open_ == 0, 1000); FakeCard.Fail = ""; a.Play("x", null, false);
                check(Until(() => a.Playing == null && FakeCard.Open_ == 0, 2000) && a.LastError == null, "card: and the next line works");
            }
            FakeCard.Fail = "stuck"; a.Play("x", null, false); check(Until(() => a.Playing == null, 4000), "card: one that stops answering is given up"); FakeCard.Fail = "";
            check(Until(() => FakeCard.Open_ == 0, 1000), "card: and closed");
            // lines from two threads while the card opens and closes: every line must end
            var ts = Enumerable.Range(0, 3).Select(k => new Thread(() => { for (int i = 0; i < 60; i++) { a.Play("x", null, k == 0); if (k == 1) a.Stop(); if (i % 9 == 0) Thread.Sleep(5); } })).ToList();
            ts.ForEach(t => t.Start()); ts.ForEach(t => t.Join()); check(Until(() => a.Playing == null && FakeCard.Open_ == 0, 3000), "card: no line gets lost between closing and opening");
        }

        static void Host()
        {
            string dir = Folder("missile", "gun_fl_33", "gun_deadbolt"), ship, off; List<string> active;
            try
            {
                VoiceHost.OnFrame(new Craft().Frame()); check(!VoiceHost.On && !VoiceHost.Snapshot(out ship, out off, out active) && active != null, "host: off, nothing happens");
                VoiceHost.SetOn(true); VoiceHost.OnFrame(new Craft().Frame()); VoiceHost.SetOn(false); check(VoiceHost.LastError == null, "host: on before Init is harmless");
                VoiceHost.Init(dir); VoiceHost.Audio.Silent = true; VoiceHost.SetOn(true); check(VoiceHost.On, "host: on");
                check(!VoiceHost.Snapshot(out ship, out off, out active), "host: no frames yet");
                var c = new Craft { Misl = 6 }; VoiceHost.OnFrame(c.Frame());
                check(Until(() => VoiceHost.Audio.Playing == "missile", 1000), "host: a missile is said"); check(VoiceHost.Snapshot(out ship, out off, out active) && ship == "DRAK_Corsair" && off == null && active.Contains("missile"), "host: snapshot");
                VoiceHost.SetOn(false); check(VoiceHost.Audio.Playing == null, "host: off stops the voice"); check(Until(() => VoiceHost.Tickers == 0, 1000), "host: and its ticker");
                VoiceHost.OnFrame(c.Frame()); VoiceHost.SetOn(true); Thread.Sleep(120); check(VoiceHost.Audio.Playing == null, "host: nothing left from before");
                VoiceHost.Audio.SetMute("missile", true); VoiceHost.OnFrame(c.Frame()); Thread.Sleep(120); check(VoiceHost.Audio.Playing == null, "host: a muted alert is silent");
                VoiceHost.Audio.SetMute("missile", false);
                VoiceHost.GunName = x => { throw new Exception(); };
                var ts = Enumerable.Range(0, 4).Select(k => new Thread(() => { for (int i = 0; i < 400; i++) { if (k < 2) VoiceHost.SetOn((i + k) % 2 == 0); else VoiceHost.OnFrame(c.Frame()); } })).ToList();
                ts.ForEach(t => t.Start()); ts.ForEach(t => t.Join()); VoiceHost.SetOn(false); VoiceHost.SetOn(true); VoiceHost.SetOn(false); VoiceHost.SetOn(true);
                Thread.Sleep(200); check(VoiceHost.Tickers == 1, "host: fast off and on leaves one ticker  " + VoiceHost.Tickers);
                var audio = VoiceHost.Audio; VoiceHost.Audio = null; Thread.Sleep(120); VoiceHost.Audio = audio; check(VoiceHost.Tickers == 1 && VoiceHost.LastError == null, "host: the ticker survives a missing player  " + VoiceHost.LastError);
            }
            finally { VoiceHost.SetOn(false); check(Until(() => VoiceHost.Tickers == 0, 1000), "host: no ticker left"); VoiceHost.GunName = null; Directory.Delete(dir, true); }
        }
    }
}
