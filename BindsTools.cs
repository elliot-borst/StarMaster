using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace StarMaster {
    // A problem the caller can act on; its message goes to Claude as the tool's error.
    public class ToolError : Exception { public ToolError(string m) : base(m) { } }

    // What the MCP server (McpServer.cs) can tell Claude about a player's binds: arguments in, plain text out.
    // Nothing here writes a file.
    public static class BindTools {
        public static Func<string> ScRoot;   // where Star Citizen is; the server reads it from StarMaster's config

        static readonly object cacheLock = new object();
        static readonly Dictionary<string, BindGame> cache = new Dictionary<string, BindGame>();
        static readonly BindsCheck.Failures failed = new BindsCheck.Failures();

        // ---- files --------------------------------------------------------------------------
        static string Root() {
            string r = ScRoot == null ? null : ScRoot();
            if (string.IsNullOrEmpty(r)) r = BindsServer.DefaultScRoot;
            if (!Directory.Exists(r)) throw new ToolError("The Star Citizen folder " + r + " doesn't exist. Set the right one in StarMaster (Settings, top right > Star Citizen folder).");
            return r;
        }
        // LIVE first, then by name
        public static List<string> Channels() {
            List<string> l = new List<string>();
            foreach (string d in Directory.GetDirectories(Root())) if (File.Exists(Path.Combine(d, "Data.p4k"))) l.Add(Path.GetFileName(d));
            l.Sort(StringComparer.OrdinalIgnoreCase);
            if (l.Remove("LIVE")) l.Insert(0, "LIVE");
            return l;
        }
        internal static string Channel(string want) {
            List<string> l = Channels();
            if (l.Count == 0) throw new ToolError("No installed Star Citizen version was found in " + Root() + ".");
            if (string.IsNullOrEmpty(want)) return l[0];
            foreach (string c in l) if (string.Equals(c, want.Trim(), StringComparison.OrdinalIgnoreCase)) return c;
            throw new ToolError("\"" + want + "\" is not installed. Installed: " + string.Join(", ", l.ToArray()) + ".");
        }
        internal static string FolderOf(string channel) { return Path.Combine(Root(), channel); }
        internal static BindGame Game(string channel) {
            string dir = Path.Combine(Root(), channel); FileInfo f = new FileInfo(Path.Combine(dir, "Data.p4k"));
            string loose = Path.Combine(dir, Names); bool own = File.Exists(loose);   // the one StarStrings installs, which the game then uses
            string key = f.FullName + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks + "|" + (own ? File.GetLastWriteTimeUtc(loose).Ticks : 0);
            lock (cacheLock) {
                BindGame g; if (cache.TryGetValue(key, out g)) return g;
                string why = failed.Get(key);
                g = new BindGame(); g.Channel = channel; g.Dir = dir; g.Version = BindsCheck.VersionOf(dir);
                if (why == null) try {
                    Dictionary<string, byte[]> got = BindsCheck.UnpackAll(f.FullName, own ? new[] { BindsCheck.Wanted } : new[] { BindsCheck.Wanted, Names });
                    g.ReadProfile(got[BindsCheck.Wanted]);
                    g.ReadNames(own ? File.ReadAllText(loose) : Encoding.UTF8.GetString(got[Names]));
                } catch (Exception ex) { why = failed.Add(key, ex); }
                if (why != null) throw new ToolError(channel + ": the game's action list could not be read (" + why + ").");
                cache[key] = g; return g;
            }
        }
        const string Names = @"Data\Localization\english\global.ini";
        static PlayerBinds Player(BindGame g) {
            string f = Path.Combine(g.Dir, BindsServer.ActionMapsRel); if (!File.Exists(f)) return PlayerBinds.Read(null, g);
            string xml = BindsServer.ReadFile(f); if (xml == null) throw new ToolError(f + " could not be read.");
            return Read(xml, g, f);
        }
        internal static PlayerBinds Read(string xml, BindGame g, string from) { try { return PlayerBinds.Read(xml, g); } catch (XmlException ex) { throw new ToolError(from + " is damaged: " + BindsCheck.Damage(ex) + "."); } }

        // ---- for changing binds (BindsChange.cs)
        internal static string Name(BindGame g, BindAction a) { return Title(a) + " (" + g.SectionLabel(a.Section) + ")"; }
        internal static string Ways(BindGame g, PlayerBinds p, BindAction a) { List<string> l = new List<string>(); foreach (LiveBind b in p.Of(a)) l.Add(FullWay(g, b)); l.Sort(StringComparer.Ordinal); return l.Count == 0 ? "nothing" : string.Join(", ", l.ToArray()); }
        // Way, with the game's own name for the press type where the plain word covers several ("press" is also hold, smart_toggle, ...)
        static string FullWay(BindGame g, LiveBind b) {
            string how = BindRules.How(g, b), mode = BindsEdit.ModeOf(b.Action, b.In.Dev, b.In.Mode);
            return b.In.Show + " [" + (mode == how.Replace(' ', '_') ? how : how + ": " + mode) + (b.IsDefault ? ", game default" : "") + "]";
        }
        internal static List<string> NewClashes(BindGame g, PlayerBinds before, PlayerBinds after) { HashSet<string> had = new HashSet<string>(AllClashes(g, before)); List<string> l = AllClashes(g, after); l.RemoveAll(had.Contains); return l; }
        static List<string> AllClashes(BindGame g, PlayerBinds p) {
            Dictionary<string, List<LiveBind>> by = new Dictionary<string, List<LiveBind>>(); foreach (LiveBind b in p.Binds) { List<LiveBind> l; if (!by.TryGetValue(b.In.Key, out l)) by[b.In.Key] = l = new List<LiveBind>(); l.Add(b); }
            List<string> all = new List<string>(); foreach (List<LiveBind> l in by.Values) if (all.Count < BindRules.MaxClashes) all.AddRange(Clashes(g, l)); return all;
        }
        // One exact input as the game writes it, or an error: a bind is never saved on a guess
        internal static string Exact(BindGame g, PlayerBinds p, string text) {
            string dev; int inst; string[] parts; Split(text, out dev, out inst, out parts); KnownInput(g, p, text, true);
            foreach (string x in parts) if (x == "alt" || x == "ctrl" || x == "shift") throw new ToolError("Left or right " + x + "? Write l" + x + " or r" + x + ".");
            if (dev == "js") {
                if (inst == 0) throw new ToolError("Which stick for \"" + text + "\"? Write js1 or js2 in front; star_citizen_status says which is which.");
                if (!p.Sticks.Exists(delegate (string[] s) { return s[0] == inst.ToString(System.Globalization.CultureInfo.InvariantCulture); })) throw new ToolError(g.Channel + " has no stick js" + inst + ". star_citizen_status lists them.");
            } else if (inst > 1) throw new ToolError("There is only one " + (dev == "gp" ? "gamepad: gp1." : "keyboard and mouse: kb1 and mo1.")); else inst = 1;
            if (dev == "kb") foreach (string x in parts) if (Regex.IsMatch(x, "^(mouse\\d|mwheel|maxis)")) dev = "mo";
            return dev + inst + "_" + string.Join("+", parts);
        }

        // ---- wording --------------------------------------------------------------------------
        static string Title(BindAction a) { return string.IsNullOrEmpty(a.Label) ? a.Name : a.Label; }
        static string Id(BindAction a) { return a.Section + ":" + a.Name; }
        static string Way(BindGame g, LiveBind b) { return b.In.Show + " [" + BindRules.How(g, b) + (b.IsDefault ? ", game default" : "") + "]"; }
        static string Line(BindGame g, LiveBind b) { string m = BindRules.ModeOf(b.Action); return Way(g, b) + " " + Title(b.Action) + " (" + g.SectionLabel(b.Action.Section) + (string.IsNullOrEmpty(m) ? "" : ", only in " + m + " mode") + ") - " + Id(b.Action); }
        static string Head(BindGame g, PlayerBinds p) {
            return "Star Citizen " + g.Channel + (g.Version == null ? "" : " " + g.Version.Major + "." + g.Version.Minor) + (p.HasFile ? "" : ". The player has no saved binds here yet, so these are the game's defaults") + ".\n";
        }
        internal static string Cap(List<string> l, int max, string hint) {
            StringBuilder sb = new StringBuilder(); for (int i = 0; i < l.Count && i < max; i++) sb.Append(l[i]).Append('\n');
            if (l.Count > max) sb.Append("... and " + (l.Count - max) + " more. " + hint + "\n");
            return sb.ToString();
        }

        // ---- the tools --------------------------------------------------------------------------
        public static string Status() {
            StringBuilder sb = new StringBuilder("Star Citizen folder: " + Root() + "\n");
            foreach (string c in Channels()) {
                string dir = Path.Combine(Root(), c), f = Path.Combine(dir, BindsServer.ActionMapsRel); Version v = BindsCheck.VersionOf(dir);
                sb.Append("\n" + c + (v == null ? "" : " " + v) + "\n");
                if (!File.Exists(f)) { sb.Append("  No saved binds yet (game defaults).\n"); continue; }
                sb.Append("  Binds last saved: " + File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm") + "\n");
                try {
                    PlayerBinds p = Player(Game(c));
                    foreach (string[] s in p.Sticks) sb.Append("  js" + s[0] + " = " + s[1] + "\n");
                    if (p.Sticks.Count == 0) sb.Append("  No joysticks recorded.\n");
                } catch (ToolError ex) { sb.Append("  " + ex.Message + "\n"); }
            }
            bool on = System.Diagnostics.Process.GetProcessesByName("StarCitizen").Length > 0;
            return sb.Append("\nThe game is " + (on ? "running. Binds changed in its menu show here once it has saved them." : "not running.") + "\n").ToString();
        }

        public static string FindActions(string channel, string query) {
            string[] words = (query ?? "").ToLowerInvariant().Split(new[] { ' ', '_', '-', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) throw new ToolError("Give some words to search for, e.g. \"landing gear\".");
            BindGame g = Game(Channel(channel)); PlayerBinds p = Player(g);
            List<string> hits = new List<string>(), wider = new List<string>(), some = new List<string>();   // every word in its name; in its description or section too; only some words in its name
            foreach (BindAction a in g.Actions) {
                string name = (a.Label + " " + a.Name).ToLowerInvariant(), all = name + " " + (a.Desc + " " + a.Section + " " + g.SectionLabel(a.Section)).ToLowerInvariant();
                bool inName = true, inAll = true, any = false;
                foreach (string w in words) { if (name.IndexOf(w, StringComparison.Ordinal) < 0) inName = false; else if (w.Length > 2) any = true; if (all.IndexOf(w, StringComparison.Ordinal) < 0) inAll = false; }
                if (!inAll && !any) continue;
                List<string> on = new List<string>(); foreach (LiveBind b in p.Of(a)) on.Add(Way(g, b));
                (inName ? hits : inAll ? wider : some).Add(Title(a) + " (" + g.SectionLabel(a.Section) + ") - " + Id(a) + "\n    bound to: " + (on.Count == 0 ? "nothing" : string.Join(", ", on.ToArray()))
                    + (string.IsNullOrEmpty(a.Desc) ? "" : "\n    " + a.Desc));
            }
            hits.AddRange(wider);
            if (hits.Count == 0 && some.Count > 0) return Head(g, p) + "Nothing matches every word of \"" + query + "\". These match some of them:\n" + Cap(some, 25, "Try other words.");
            return Head(g, p) + (hits.Count == 0 ? "No action matches \"" + query + "\". Try fewer or different words." : hits.Count + " found:\n" + Cap(hits, 40, "Use more specific words."));
        }

        static readonly Dictionary<string, string> KeyNames = new Dictionary<string, string> {
            { "leftalt", "lalt" }, { "rightalt", "ralt" }, { "leftctrl", "lctrl" }, { "rightctrl", "rctrl" }, { "leftcontrol", "lctrl" }, { "rightcontrol", "rctrl" }, { "leftshift", "lshift" }, { "rightshift", "rshift" },
            { "leftarrow", "left" }, { "rightarrow", "right" }, { "uparrow", "up" }, { "downarrow", "down" }, { "pageup", "pgup" }, { "pagedown", "pgdn" }, { "del", "delete" }, { "ins", "insert" }, { "esc", "escape" }, { "spacebar", "space" },
            { ",", "comma" }, { ".", "period" }, { "/", "slash" }, { "[", "lbracket" }, { "]", "rbracket" }, { "-", "minus" }, { "=", "equals" }, { ";", "semicolon" }, { "'", "apostrophe" }, { "\\", "backslash" }, { "`", "tilde" } };

        // "js2 button 3", "JS2_BTN_3", "button 3 on joystick 2", "left alt + t", "alt+t" (either side), "mouse wheel up"; without a device "button3" means any stick
        static void Split(string text, out string dev, out int inst, out string[] parts) {
            if ((text ?? "").Length > 200) throw new ToolError("That is too long to be an input. " + Examples);
            string s = Regex.Replace((text ?? "").Trim().ToLowerInvariant(), @"\s+", " ");
            s = Regex.Replace(s, @"^(.+?) on (?:the )?(?:js|joystick|stick) ?(\d+)$", "js$2 $1");
            Match m = Regex.Match(s, @"^(?:(joystick|stick|js|keyboard|kb|mo|gamepad|gp)\s*(\d+)?(?:[\s_:]+|$|(?=button|btn|hat)))?(.*)$");
            dev = m.Groups[1].Value; dev = dev == "joystick" || dev == "stick" ? "js" : dev == "keyboard" || dev == "mo" ? "kb" : dev == "gamepad" ? "gp" : dev;
            int.TryParse(m.Groups[2].Value, out inst);
            parts = m.Groups[3].Value.Split('+');
            for (int i = 0; i < parts.Length; i++) {
                string p = Regex.Replace(parts[i].Trim(), @"^(button|btn)[\s_]*(\d+)$", "button$2");
                p = Regex.Replace(p, @"^hat[\s_]*(\d+)[\s_]*(up|down|left|right)$", "hat$1_$2");
                p = Regex.Replace(p, @"^mouse[\s_]*(?:button|btn)?[\s_]*(\d)$", "mouse$1");
                p = Regex.Replace(p, @"^(?:mouse |m)?(?:scroll|wheel|scroll wheel)[\s_]*(up|down)$", "mwheel_$1");
                p = Regex.Replace(p, @"^(left|right|middle) (?:mouse|click|mouse button|mouse click)$", delegate (Match c) { return c.Groups[1].Value == "left" ? "mouse1" : c.Groups[1].Value == "right" ? "mouse2" : "mouse3"; });
                p = Regex.Replace(p, @"^(numpad|np)[\s_]*(\w+)$", "np_$2").Replace(" ", "");
                string named; parts[i] = KeyNames.TryGetValue(p, out named) ? named : p;
            }
            string input = string.Join("+", parts); if (input.Length == 0) throw new ToolError("Which input? " + Examples);
            if (dev.Length == 0) dev = Regex.IsMatch(input, @"(^|\+)(button\d+|hat\d+_|slider\d|rot[xyz]$)") ? "js" : "kb";
        }
        const string Examples = "Examples: \"js2 button 3\", \"js1 hat1_up\", \"lalt+t\", \"mouse2\", \"mwheel_up\".";
        static bool SamePart(string asked, string bound) { return asked == bound || (asked == "alt" || asked == "ctrl" || asked == "shift") && (bound == "l" + asked || bound == "r" + asked); }

        // combined: match the binds that use this input together with others, instead of the ones on exactly this input
        public static Func<BindInput, bool> ParseInput(string text, bool combined = false) {
            string dev; int inst; string[] parts; Split(text, out dev, out inst, out parts);
            return delegate (BindInput b) {
                if (dev != (b.Dev == "mo" ? "kb" : b.Dev) || inst != 0 && b.Inst != inst) return false;
                List<string> left = new List<string>(b.Input.ToLowerInvariant().Split('+'));
                foreach (string p in parts) { int at = left.FindIndex(delegate (string x) { return SamePart(p, x.Trim()); }); if (at < 0) return false; left.RemoveAt(at); }
                return combined == left.Count > 0;
            };
        }
        // "nothing is bound" would be a wrong answer to an input we only failed to understand
        // strict: only what this very device can have, for an input that is going to be saved
        static void KnownInput(BindGame g, PlayerBinds p, string text, bool strict = false) {
            string dev; int inst; string[] parts; Split(text, out dev, out inst, out parts); Func<string, bool> mine = delegate (string d) { return !strict || (d == "mo" ? "kb" : d) == dev; };
            HashSet<string> known = strict && dev != "kb" ? new HashSet<string>() : new HashSet<string>(KeyNames.Values) { "alt", "ctrl", "shift", "tab", "enter", "backspace", "capslock", "home", "end", "pause", "print", "scrolllock", "numlock", "np_add", "np_subtract", "np_multiply", "np_divide", "np_period", "np_enter" };
            foreach (BindAction a in g.Actions) foreach (BindInput d in a.Defaults) if (mine(d.Dev)) foreach (string x in d.Input.ToLowerInvariant().Split('+')) known.Add(x.Trim());
            foreach (LiveBind b in p.Binds) if (mine(b.In.Dev)) foreach (string x in b.In.Input.ToLowerInvariant().Split('+')) known.Add(x.Trim());
            int no; if (strict && dev == "js") foreach (string x in parts) if (x.StartsWith("button", StringComparison.Ordinal) && (!int.TryParse(x.Substring(6), out no) || no < 1 || no > 128)) throw new ToolError("A stick has buttons 1 to 128, not \"" + x + "\".");
            foreach (string x in parts) if (!known.Contains(x) && !Regex.IsMatch(x, dev == "js" ? @"^(button\d+|hat\d+_(up|down|left|right)|slider\d|(rot)?[xyz])$" : strict && dev == "gp" ? @"^[abxy]$" : @"^([a-z0-9]|f\d+|np_\d|mouse\d)$"))
                throw new ToolError("\"" + text + "\" isn't an input StarMaster knows (\"" + x + "\"). " + Examples);
        }
        public static string WhatDoes(string channel, string input) {
            Func<BindInput, bool> match = ParseInput(input), within = ParseInput(input, true);
            BindGame g = Game(Channel(channel)); PlayerBinds p = Player(g); List<LiveBind> on = new List<LiveBind>(); List<string> combos = new List<string>();
            foreach (LiveBind b in p.Binds) if (match(b.In)) on.Add(b); else if (within(b.In)) combos.Add(Line(g, b));
            string also = combos.Count == 0 ? "" : "\nUsed together with other buttons or keys:\n" + Cap(combos, 40, "") + "\n";
            if (on.Count == 0) { KnownInput(g, p, input); return Head(g, p) + "Nothing is bound to \"" + input + "\"" + (also.Length > 0 ? " on its own.\n" : ".") + also; }
            StringBuilder sb = new StringBuilder(Head(g, p)); foreach (LiveBind b in on) sb.Append(Line(g, b)).Append('\n');
            List<string> c = Clashes(g, on);
            if (c.Count > 0) sb.Append("\nOne press does two different things:\n" + string.Join("\n", c.ToArray()) + "\n");
            else if (on.Count > 1) sb.Append("\nNo clash found among these.\n");
            return sb.Append(Unjudged(g, on)).Append(also).ToString();
        }

        static List<string> Clashes(BindGame g, List<LiveBind> binds) {
            List<string> l = new List<string>(); HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < binds.Count; i++) for (int j = i + 1; j < binds.Count && l.Count < BindRules.MaxClashes; j++) {
                LiveBind x = binds[i], y = binds[j]; string mode = BindRules.Clash(g, x, y); if (mode == null) continue;
                string a = x.Action.Name, b = y.Action.Name;
                if (!seen.Add(x.In.Key + "|" + (string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a))) continue;   // the same pair again in another section
                l.Add("- " + x.In.Show + ": \"" + Title(x.Action) + "\" [" + BindRules.How(g, x) + "] and \"" + Title(y.Action) + "\" [" + BindRules.How(g, y) + "]"
                    + (mode.Length > 0 ? ", only in " + mode + " mode" : "") + " (" + Id(x.Action) + ", " + Id(y.Action) + ")");
            }
            return l;
        }
        static string Unjudged(BindGame g, List<LiveBind> binds) {
            List<string> s = new List<string>();
            foreach (LiveBind b in binds) if (!BindRules.Judged(b.Action.Section) && !s.Contains(g.SectionLabel(b.Action.Section))) s.Add(g.SectionLabel(b.Action.Section));
            return s.Count == 0 ? "" : "Not checked for clashes, because StarMaster doesn't know when they are active: " + string.Join(", ", s.ToArray()) + ".\n";
        }

        public static string Problems(string channel) {
            BindGame g = Game(Channel(channel)); PlayerBinds p = Player(g);
            Dictionary<string, List<LiveBind>> by = new Dictionary<string, List<LiveBind>>(); List<string> order = new List<string>(); List<LiveBind> own = new List<LiveBind>();
            foreach (LiveBind b in p.Binds) {
                List<LiveBind> l; if (!by.TryGetValue(b.In.Key, out l)) { by[b.In.Key] = l = new List<LiveBind>(); order.Add(b.In.Key); }
                l.Add(b); if (!b.IsDefault) own.Add(b);
            }
            List<string> clash = new List<string>(), dead = new List<string>();
            int inputs = 0; foreach (string k in order) { if (clash.Count >= BindRules.MaxClashes) break; List<string> c = Clashes(g, by[k]); if (c.Count > 0) inputs++; clash.AddRange(c); }
            HashSet<string> set = new HashSet<string>(); foreach (LiveBind b in own) set.Add(b.Action.Name);
            Dictionary<string, List<string>> where = new Dictionary<string, List<string>>(); foreach (BindAction a in g.Actions) { List<string> l; if (!where.TryGetValue(a.Name, out l)) where[a.Name] = l = new List<string>(); l.Add(a.Section); }
            foreach (string[] d in p.Dead) {
                List<string> now; if (!where.TryGetValue(d[1], out now)) now = new List<string>(); bool bound = set.Contains(d[1]);   // an old entry is fine when the current one is bound too
                if (!bound) dead.Add("- " + d[2] + ": " + d[1] + " is saved in " + d[0] + ", but this version " + (now.Count == 0 ? "has no such action." : "has it in " + string.Join(" and ", now.ToArray()) + "."));
            }
            return Head(g, p) + (clash.Count == 0 ? "No clashes found: no press does two different things at once.\n" : clash.Count + (clash.Count == 1 ? " clash" : " clashes") + " on " + inputs + (inputs == 1 ? " input" : " inputs") + ", where one press does two different things:\n" + Cap(clash, 80, "Ask about one input with what_does_input_do."))
                + "Left out as harmless: a tap and a hold on one button, a press and a double tap on one button (the double tap may also set off the press), the same action in two sections, and pairs the game itself puts on one input.\n"
                + (dead.Count == 0 ? "" : "\nBinds that do nothing in this version:\n" + Cap(dead, 40, "")) + Unjudged(g, own);
        }

        public static string List(string channel, string device, string section, bool changedOnly) {
            string dev = null, want = (section ?? "").Trim(); int inst = 0;
            if (!string.IsNullOrEmpty(device)) {
                Match m = Regex.Match(device.Trim().ToLowerInvariant(), @"^(js|kb|mo|gp)(\d*)$"); if (!m.Success) throw new ToolError("device must be js1, js2, kb, mo or gp.");
                dev = m.Groups[1].Value; int.TryParse(m.Groups[2].Value, out inst);
            }
            BindGame g = Game(Channel(channel)); PlayerBinds p = Player(g);
            List<LiveBind> sorted = new List<LiveBind>(p.Binds);
            sorted.Sort(delegate (LiveBind a, LiveBind b) { int c = string.CompareOrdinal(SortKey(a.In), SortKey(b.In)); return c != 0 ? c : string.CompareOrdinal(Id(a.Action), Id(b.Action)); });
            List<string> l = new List<string>();
            foreach (LiveBind b in sorted) {
                if (dev != null && b.In.Dev != dev || inst > 0 && b.In.Inst != inst || changedOnly && b.IsDefault) continue;
                if ((b.Action.Section + " " + g.SectionLabel(b.Action.Section)).IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) l.Add(Line(g, b));
            }
            return Head(g, p) + (l.Count == 0 ? "Nothing matches." : l.Count + (l.Count == 1 ? " bind:\n" : " binds:\n") + Cap(l, 250, "Narrow it with device or section."));
        }
        static string SortKey(BindInput b) { return b.Dev + b.Inst.ToString("D2") + Regex.Replace(b.Input, @"\d+", delegate (Match m) { return m.Value.PadLeft(4, '0'); }); }

        public static string FreeButtons(string channel, int stick) {
            BindGame g = Game(Channel(channel)); PlayerBinds p = Player(g);
            SortedDictionary<int, HashSet<int>> used = new SortedDictionary<int, HashSet<int>>(); Dictionary<int, string> product = new Dictionary<int, string>();
            foreach (string[] s in p.Sticks) { int n; if (int.TryParse(s[0], out n)) { used[n] = new HashSet<int>(); product[n] = " (" + s[1] + ")"; } }
            foreach (LiveBind b in p.Binds) {
                if (b.In.Dev != "js") continue;
                HashSet<int> u; if (!used.TryGetValue(b.In.Inst, out u)) { if (b.IsDefault) continue; used[b.In.Inst] = u = new HashSet<int>(); }   // js1 defaults alone don't mean there is a stick
                int no; foreach (Match m in Regex.Matches(b.In.Input, @"button(\d+)")) if (int.TryParse(m.Groups[1].Value, out no) && no >= 1 && no <= 128) u.Add(no);
            }
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<int, HashSet<int>> kv in used) {
                if (stick > 0 && kv.Key != stick) continue;
                int max = 0; foreach (int n in kv.Value) max = Math.Max(max, n);
                List<string> free = new List<string>(); for (int n = 1; n <= max; n++) if (!kv.Value.Contains(n)) free.Add("button" + n);
                string prod; product.TryGetValue(kv.Key, out prod);
                sb.Append("js" + kv.Key + prod + ": " + (max == 0 ? "no buttons in use" : (free.Count == 0 ? "none unused" : "unused: " + string.Join(", ", free.ToArray())) + ". Highest in use: button" + max) + ".\n");
            }
            if (sb.Length == 0) return Head(g, p) + "No joystick" + (stick > 0 ? " " + stick : "") + " is recorded in the player's binds.";
            return Head(g, p) + sb + "The game's files don't say how many buttons a stick has: an unused number may not exist on it, and there may be free buttons above the highest one.\n";
        }
    }
}
