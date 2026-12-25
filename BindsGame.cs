using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace StarMaster {
    // The game's own list of actions, the player's binds on top of it, and the rules for what really clashes.
    // Used by the MCP tools (BindsTools.cs). Read-only and UI-free; works from Star Citizen's files alone:
    //   - actions, default binds, timings: defaultProfile.xml inside the channel's Data.p4k
    //   - the names players see: global.ini
    //   - the player's binds: user\client\0\Profiles\default\actionmaps.xml

    // Text out of a binds file ends up in the change log and in what Claude reads, and the file can come from anywhere. All of it goes
    // through here, so that it can never look like anything but a name.
    public static class BindText {
        public const string UnknownMode = "unknown press type";
        static readonly Regex IdRx = new Regex(@"^[A-Za-z0-9_.-]{1,80}\z", RegexOptions.CultureInvariant);
        public static bool IsId(string s) { return s.Length <= 80 && IdRx.IsMatch(s); }   // a section's or action's name
        static bool Hidden(char c) {
            switch (char.GetUnicodeCategory(c)) { case UnicodeCategory.Control: case UnicodeCategory.Format: case UnicodeCategory.LineSeparator: case UnicodeCategory.ParagraphSeparator: case UnicodeCategory.PrivateUse: case UnicodeCategory.Surrogate: case UnicodeCategory.OtherNotAssigned: return true; }
            return false;
        }
        // One line, without control characters or the log's own separator, at most max long
        public static string Clean(string s, int max) {
            StringBuilder sb = new StringBuilder(); bool gap = false; if (s == null) return "";
            foreach (char c in s) {
                if (Hidden(c) || char.IsWhiteSpace(c)) { gap = sb.Length > 0; continue; }
                if (sb.Length + (gap ? 1 : 0) >= max) return sb.ToString(0, Math.Min(sb.Length, Math.Max(0, max - 3))).TrimEnd() + "...";
                if (gap) { sb.Append(' '); gap = false; } sb.Append(c == '|' ? '/' : c);
            }
            return sb.ToString();
        }
        // A whole answer: its own line breaks stay
        public static string Lines(string s) { StringBuilder sb = new StringBuilder(s.Length); foreach (char c in s) if (c == '\n' || !Hidden(c)) sb.Append(c); return sb.ToString(); }
        // " VKB   Gladiator   {0201231D-...}" -> "VKB Gladiator"
        public static string Stick(string product) {
            string s = product.TrimEnd(); int at = s.EndsWith("}", StringComparison.Ordinal) ? s.LastIndexOf('{') : -1;
            return Clean(at < 0 ? s : s.Substring(0, at), 64);
        }
    }

    public class BindInput {
        // An input as binds files write it, e.g. "js1_button3", "kb1_lalt+t"; "js2_ " = cleared (Input is then ""). null = no input the game could have
        static readonly Regex Rx = new Regex(@"^([kK][bB]|[mM][oO]|[gG][pP]|[jJ][sS])([1-9][0-9]?)_((?:[A-Za-z0-9_\[\]]{1,24}(?: ?\+ ?[A-Za-z0-9_\[\]]{1,24}){0,4})?)\z", RegexOptions.CultureInvariant);
        public static BindInput Read(string text) {
            if (text == null || text.Length > 200) return null; Match m = Rx.Match(text.Trim()); if (!m.Success) return null;
            BindInput i = new BindInput(); i.Dev = m.Groups[1].Value.ToLowerInvariant(); i.Inst = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); i.Input = m.Groups[3].Value; return i;
        }

        public string Dev;      // kb, mo, gp, js
        public int Inst = 1;
        public string Input;    // as the game writes it, e.g. lalt+t, button3, hat1_up
        public string Mode;     // activation mode; null = the action's own
        // Identifies the physical input. Keyboard and mouse share one group because the game mixes them ("lalt+mouse2").
        public string Key { get { return KeyOf(Dev, Inst, Input); } }
        public static string KeyOf(string dev, int inst, string input) {
            string[] p = input.Trim().ToLowerInvariant().Split('+');
            for (int i = 0; i < p.Length; i++) p[i] = p[i].Trim();
            Array.Sort(p, StringComparer.Ordinal);
            return (dev == "mo" ? "kb" : dev) + inst + "_" + string.Join("+", p);
        }
        public string Show { get { return Dev + Inst + "_" + Input; } }
    }

    public class BindAction {
        public string Section, Name, Label, Desc, Mode;
        public List<BindInput> Defaults = new List<BindInput>();
        public Dictionary<string, string> DevModes = new Dictionary<string, string>();   // device -> its own activation mode, where it differs from Mode
    }

    // One activation mode's timing, from the game's own table. Short = fires when let go within that many seconds;
    // Long = fires once held that long; Taps = presses needed.
    public class BindMode { public double Short = -1, Long = -1; public int Taps = 1; public bool OnPress = true; }

    // Everything one installed channel says about its actions
    public class BindGame {
        public string Channel, Dir;
        public Version Version;
        public Dictionary<string, string> Sections = new Dictionary<string, string>();   // name -> label
        public List<BindAction> Actions = new List<BindAction>();
        public Dictionary<string, BindMode> Modes = new Dictionary<string, BindMode>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, BindAction> index = new Dictionary<string, BindAction>();

        public BindAction Find(string section, string name) { BindAction a; return index.TryGetValue(section + ":" + name, out a) ? a : null; }
        public void Add(BindAction a) {
            string id = a.Section + ":" + a.Name; if (index.ContainsKey(id)) return;
            index[id] = a; Actions.Add(a);
        }
        public string SectionLabel(string s) { string l; return Sections.TryGetValue(s, out l) && !string.IsNullOrEmpty(l) ? l : s; }

        static readonly string[] Tags = { "keyboard", "mouse", "gamepad", "joystick" }, Devs = { "kb", "mo", "gp", "js" };

        // The action list out of the game's binary XML (CryXmlB, see BindsCheck.Sections; a parent always comes before its children)
        public void ReadProfile(byte[] b) {
            if (b.Length < 44 || Encoding.ASCII.GetString(b, 0, 7) != "CryXmlB") throw new InvalidDataException("defaultProfile.xml is in an unknown format");
            int nodes = BitConverter.ToInt32(b, 12), count = BitConverter.ToInt32(b, 16), attrs = BitConverter.ToInt32(b, 20), str = BitConverter.ToInt32(b, 36);
            Dictionary<int, string> maps = new Dictionary<int, string>(), devs = new Dictionary<int, string>(), devMode = new Dictionary<int, string>();
            Dictionary<int, BindAction> acts = new Dictionary<int, BindAction>();
            for (int i = 0; i < count; i++) {
                int p = nodes + i * 28, parent = BitConverter.ToInt32(b, p + 12);
                string tag = Str(b, str + BitConverter.ToInt32(b, p));
                Dictionary<string, string> at = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // the game spells activationMode both ways
                int n = BitConverter.ToInt16(b, p + 8), first = BitConverter.ToInt32(b, p + 16);
                for (int k = 0; k < n; k++) { int q = attrs + (first + k) * 8; at[Str(b, str + BitConverter.ToInt32(b, q))] = Str(b, str + BitConverter.ToInt32(b, q + 4)); }
                string name = Get(at, "name"), section; BindAction a;
                if (tag == "ActivationMode" && name.Length > 0) {
                    BindMode m = new BindMode(); m.Short = Num(Get(at, "releaseTriggerThreshold")); m.Long = Num(Get(at, "pressTriggerThreshold"));
                    m.Taps = Math.Max(1, (int)Num(Get(at, "multiTap"))); m.OnPress = Get(at, "onPress") != "0"; Modes[name] = m;
                } else if (tag == "actionmap" && name.Length > 0) {
                    maps[i] = name; if (!Sections.ContainsKey(name)) Sections[name] = Get(at, "UILabel");
                } else if (tag == "action" && name.Length > 0 && maps.TryGetValue(parent, out section)) {
                    a = new BindAction(); a.Section = section; a.Name = name; a.Label = Get(at, "UILabel"); a.Desc = Get(at, "UIDescription"); a.Mode = Get(at, "activationMode");
                    for (int d = 0; d < Tags.Length; d++) AddDefault(a, Devs[d], Get(at, Tags[d]), null);
                    acts[i] = a; Add(a);
                } else if (Array.IndexOf(Tags, tag) >= 0 && acts.TryGetValue(parent, out a)) {   // <keyboard input= activationMode=> inside an action
                    acts[i] = a; devs[i] = Devs[Array.IndexOf(Tags, tag)]; devMode[i] = Get(at, "activationMode"); if (devMode[i].Length > 0) a.DevModes[devs[i]] = devMode[i];
                    AddDefault(a, devs[i], Get(at, "input"), devMode[i]);
                } else if (tag == "inputdata" && devs.ContainsKey(parent)) AddDefault(acts[parent], devs[parent], Get(at, "input"), devMode[parent]);
            }
            if (Find(BindsCheck.FlightSection, "v_pitch") == null) throw new InvalidDataException("defaultProfile.xml has no flight controls in it");
        }
        static void AddDefault(BindAction a, string dev, string input, string mode) {
            if (input.Trim().Length == 0) return;
            BindInput n = new BindInput(); n.Dev = dev; n.Input = input.Trim(); n.Mode = string.IsNullOrEmpty(mode) ? null : mode;
            foreach (BindInput o in a.Defaults) if (o.Key == n.Key) return;
            a.Defaults.Add(n);
        }
        static string Get(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? v : ""; }
        static double Num(string s) { double d; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : -1; }
        static string Str(byte[] b, int at) { int e = at; while (b[e] != 0) e++; return Encoding.UTF8.GetString(b, at, e - at); }

        // "@ui_CIBrake" -> "Spacebrake", from the game's text file. An unknown one becomes empty (the id is always shown too).
        public void ReadNames(string ini) {
            HashSet<string> want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string l in Sections.Values) want.Add(Key(l));
            foreach (BindAction a in Actions) { want.Add(Key(a.Label)); want.Add(Key(a.Desc)); }
            Dictionary<string, string> t = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (StringReader r = new StringReader(ini)) {
                string line;
                while ((line = r.ReadLine()) != null) {
                    int eq = line.IndexOf('='); if (eq < 1) continue;
                    string k = line.Substring(0, eq).TrimStart('\uFEFF').Trim(); int c = k.IndexOf(','); if (c >= 0) k = k.Substring(0, c);
                    if (want.Contains(k)) t[k] = line.Substring(eq + 1).Replace("\\n", " ").Trim();
                }
            }
            foreach (string s in new List<string>(Sections.Keys)) Sections[s] = Text(t, Sections[s]);
            foreach (BindAction a in Actions) { a.Label = Text(t, a.Label); a.Desc = Text(t, a.Desc); }
        }
        static string Key(string s) { return (s ?? "").Trim().TrimStart('@'); }
        static string Text(Dictionary<string, string> t, string s) { string v; return t.TryGetValue(Key(s), out v) ? v : ""; }
    }

    // One <rebind> that means something; anything else in the file is skipped here, for every reader
    public class Rebind {
        public string Section, Action, Mode;   // Mode: as in the file, "" = none
        public BindInput In;
        public static IEnumerable<Rebind> All(XmlDocument doc) {
            foreach (XmlElement e in doc.SelectNodes("//actionmap/action/rebind")) {
                XmlElement a = (XmlElement)e.ParentNode; Rebind r = new Rebind(); r.Section = ((XmlElement)a.ParentNode).GetAttribute("name"); r.Action = a.GetAttribute("name");
                if (!BindText.IsId(r.Section) || !BindText.IsId(r.Action) || (r.In = BindInput.Read(e.GetAttribute("input"))) == null) continue;
                r.Mode = e.GetAttribute("activationMode"); if (r.Mode.Length == 0 && e.GetAttribute("multiTap") == "2") r.Mode = "double_tap";
                yield return r;
            }
        }
        // The press type by the game's name for it; null = the action's own
        public string ModeIn(BindGame g) { return Mode.Length == 0 ? null : g.Modes.ContainsKey(Mode) ? Mode : BindText.UnknownMode; }
    }

    // One thing one input does right now: a bind the player made, or a game default they never changed
    public class LiveBind { public BindAction Action; public BindInput In; public bool IsDefault; }

    // The player's actionmaps.xml on top of the game's defaults
    public class PlayerBinds {
        public List<LiveBind> Binds = new List<LiveBind>();
        public List<string[]> Sticks = new List<string[]>();     // instance, product
        public List<string[]> Dead = new List<string[]>();       // section, action, input: this version has no such action there
        public bool HasFile;

        const int MaxDead = 500;
        // xml null = the player has no file yet, so everything is at the game's defaults
        public static PlayerBinds Read(string xml, BindGame g) {
            PlayerBinds p = new PlayerBinds();
            Dictionary<BindAction, Dictionary<string, int>> own = new Dictionary<BindAction, Dictionary<string, int>>();   // the device types the player set per action, and where in Binds (-1 = nowhere)
            if (xml != null) {
                p.HasFile = true; XmlDocument doc = BindsCheck.Load(xml);
                HashSet<int> listed = new HashSet<int>(); HashSet<string> dead = new HashSet<string>();
                foreach (KeyValuePair<int, string> o in Products(doc)) {
                    string prod = BindText.Stick(o.Value);
                    if (prod.Length > 0 && listed.Add(o.Key)) p.Sticks.Add(new[] { o.Key.ToString(CultureInfo.InvariantCulture), prod });
                }
                foreach (Rebind rb in Rebind.All(doc)) {
                    string dev = rb.In.Dev, mode; BindAction a = g.Find(rb.Section, rb.Action);
                    if (a == null) { if (rb.In.Input.Length > 0 && p.Dead.Count < MaxDead && dead.Add(rb.Section + ":" + rb.Action + ":" + rb.In.Show)) p.Dead.Add(new[] { rb.Section, rb.Action, rb.In.Show }); continue; }
                    Dictionary<string, int> devs; int at; if (!own.TryGetValue(a, out devs)) own[a] = devs = new Dictionary<string, int>();
                    // the last entry per device type counts, and a blank one means "cleared"
                    if (devs.TryGetValue(dev, out at) && at >= 0) p.Binds[at] = null;
                    devs[dev] = -1; if ((dev == "kb" || dev == "mo") && !devs.ContainsKey(dev == "kb" ? "mo" : "kb")) devs[dev == "kb" ? "mo" : "kb"] = -1;   // the game's menu has one keyboard / mouse slot per action
                    if (rb.In.Input.Length == 0) continue;
                    LiveBind lb = new LiveBind(); lb.Action = a; lb.In = rb.In; lb.In.Mode = rb.ModeIn(g) ?? (a.DevModes.TryGetValue(dev, out mode) ? mode : null);
                    devs[dev] = p.Binds.Count; p.Binds.Add(lb);
                }
                p.Binds.RemoveAll(delegate (LiveBind o) { return o == null; });
            }
            foreach (BindAction a in g.Actions) {
                Dictionary<string, int> devs; own.TryGetValue(a, out devs);
                foreach (BindInput d in a.Defaults) {
                    if (devs != null && devs.ContainsKey(d.Dev)) continue;
                    LiveBind lb = new LiveBind(); lb.Action = a; lb.In = d; lb.IsDefault = true; p.Binds.Add(lb);
                }
            }
            return p;
        }
        // The sticks a file lists: number, and the product name with the USB id in it
        public static IEnumerable<KeyValuePair<int, string>> Products(XmlDocument doc) {
            foreach (XmlElement o in doc.SelectNodes("//options[@type='joystick']")) {
                int n; string prod = o.GetAttribute("Product");
                if (prod.Length <= 300 && int.TryParse(o.GetAttribute("instance"), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n >= 1 && n <= 99) yield return new KeyValuePair<int, string>(n, prod);
            }
        }
        Dictionary<BindAction, List<LiveBind>> of;
        public List<LiveBind> Of(BindAction a) {
            if (of == null) { of = new Dictionary<BindAction, List<LiveBind>>(); foreach (LiveBind b in Binds) { List<LiveBind> n; if (!of.TryGetValue(b.Action, out n)) of[b.Action] = n = new List<LiveBind>(); n.Add(b); } }
            List<LiveBind> l; return of.TryGetValue(a, out l) ? l : new List<LiveBind>();
        }
    }

    // Which binds really clash: one press doing two different things at the same time
    public static class BindRules {
        // Where a section listens (S ship, T turret, G ground vehicle, F on foot, E EVA, Z holding on in zero g) and, after ":", the operator mode
        // it needs, by the game's names: NAV has QTM, FLT and SCN, SCM has GUN, MSL and SCN ("SCN" = either, "NAV" = all three). Sections that aren't here (menus, map, emotes, cameras ...) are never judged, and the tools say so.
        static readonly Dictionary<string, string> Where = new Dictionary<string, string> {
            { "seat_general", "STG" }, { "vehicle_mfd", "STG" }, { "spaceship_general", "S" }, { "spaceship_view", "S" }, { "spaceship_movement", "S" },
            { "spaceship_docking", "S" }, { "spaceship_quantum", "S:NAV QTM" }, { "spaceship_targeting", "ST" }, { "spaceship_targeting_advanced", "ST" },
            { "spaceship_target_hailing", "S" }, { "spaceship_radar", "ST" }, { "spaceship_defensive", "S" }, { "spaceship_power", "S" }, { "spaceship_hud", "S" },
            { "spaceship_weapons", "ST:SCM GUN" }, { "spaceship_missiles", "ST:SCM MSL" }, { "spaceship_scanning", "ST:SCN" }, { "spaceship_mining", "ST:mining" },
            { "spaceship_salvage", "ST:salvage" }, { "turret_movement", "T" }, { "turret_advanced", "T" }, { "vehicle_general", "G" }, { "vehicle_driver", "G" },
            { "player", "F" }, { "prone", "F" }, { "tractor_beam", "F:tractor beam" }, { "zero_gravity_eva", "E" }, { "zero_gravity_traversal", "Z" } };

        // Far more than any real file has: past this, clashes are no longer counted
        public const int MaxClashes = 2000;

        public static string Places(string section) { string x; return Where.TryGetValue(section, out x) ? x.Split(':')[0] : ""; }
        public static bool Judged(string section) { return Where.ContainsKey(section); }

        // The jump request sits with the flight controls, but only does something in NAV mode
        static string Listens(BindAction a) { string x; return a.Name == "v_toggle_jump_request" ? "S:NAV" : Where.TryGetValue(a.Section, out x) ? x : null; }

        // The mode an action needs, "" = any, null = not known
        public static string ModeOf(BindAction a) { string x = Listens(a); return x == null ? null : (x + ":").Split(':')[1]; }

        // null = never active together; "" = whenever they are; else the operator mode it takes
        static string Together(BindAction a, BindAction b) {
            string x = Listens(a), y = Listens(b); if (x == null || y == null) return null;
            string[] p = (x + ":").Split(':'), q = (y + ":").Split(':');
            if (p[0].IndexOfAny(q[0].ToCharArray()) < 0) return null;
            return Meet(p[1], q[1]);
        }
        static string Meet(string a, string b) {
            if (a.Length == 0 || a == b) return b; if (b.Length == 0) return a;
            if (b == "NAV") { string t = a; a = b; b = t; }
            return a != "NAV" ? null : b == "SCN" ? "NAV SCN" : b.StartsWith("NAV ", StringComparison.Ordinal) ? b : null;
        }

        static BindMode Timing(BindGame g, LiveBind b) { return Timing(g, b.Action, b.In); }
        static BindMode Timing(BindGame g, BindAction a, BindInput i) {
            string mode = i.Mode ?? (string.IsNullOrEmpty(a.Mode) ? "press" : a.Mode);
            BindMode m; return g.Modes.TryGetValue(mode, out m) ? m : new BindMode();
        }
        static bool Same(BindMode a, BindMode b) { return a.Short == b.Short && a.Long == b.Long && a.Taps == b.Taps && a.OnPress == b.OnPress; }
        static bool IsTap(BindMode m) { return m.Short > 0 && !m.OnPress; }
        public static string How(BindGame g, LiveBind b) {
            BindMode m = Timing(g, b);
            return m.Taps > 1 ? "double tap" : m.Long > 0 ? "hold" : IsTap(m) ? "tap" : "press";
        }

        // The game names a few pairs "(tap)" and "(hold)" itself (the speed limiter), without a timing in its data
        static bool Named(LiveBind b, string how) { return (b.Action.Label ?? "").IndexOf("(" + how + ")", StringComparison.OrdinalIgnoreCase) >= 0; }

        // null = no clash; otherwise the operator mode it needs ("" = always)
        public static string Clash(BindGame g, LiveBind a, LiveBind b) {
            if (a.In.Key != b.In.Key || a.Action.Name == b.Action.Name) return null;   // the same action in two sections is not two things
            string mode = Together(a.Action, b.Action); if (mode == null) return null;
            BindMode x = Timing(g, a), y = Timing(g, b);
            if (x.Taps != y.Taps || IsTap(x) && y.Long >= x.Short || IsTap(y) && x.Long >= y.Short) return null;   // never from the same press
            if (Named(a, "tap") && Named(b, "hold") || Named(a, "hold") && Named(b, "tap")) return null;
            // the game puts this pair on one input itself, and both still fire the way they do there
            foreach (BindInput p in a.Action.Defaults) foreach (BindInput q in b.Action.Defaults)
                if (p.Key == q.Key && Same(x, Timing(g, a.Action, p)) && Same(y, Timing(g, b.Action, q))) return null;
            return mode;
        }
    }
}
