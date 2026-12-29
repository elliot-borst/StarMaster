using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace StarMaster {
    // One edit from the editor page: what one action does on one kind of device
    public class BindChange {
        public string Section, Action, Dev;   // Dev: kb, mo, gp, js
        public string Input;                  // "js1_button3"; "" = bound to nothing; null = back to the game's default
        public string Mode;                   // activation mode, null = the action's own
    }

    // StarMaster's own binding editor (web\editor.html, /editor/ and /api/editor/*). The page only shows and collects changes;
    // reading the game, applying changes, finding clashes and writing files all happen here, on the same rules as the MCP server.
    //
    // Two places to edit: the profile in the bindings folder (when there is one), or the game's own actionmaps.xml.
    public static partial class BindsEdit {
        public static Func<bool> GameRunning = delegate { return System.Diagnostics.Process.GetProcessesByName("StarCitizen").Length > 0; };
        public const int MaxBody = 1024 * 1024;
        // The page with the stick drawings (web\sticks\*.svg) in it; the page takes them apart
        public static string Page(string html, string left, string right, string virpilLeft, string virpilRight) {
            string all = ""; string[] art = { "left", left, "right", right, "virpil-left", virpilLeft, "virpil-right", virpilRight };
            for (int i = 0; i < art.Length; i += 2) all += "<template data-art=\"" + art[i] + "\">" + art[i + 1] + "</template>";
            return html.Replace("<!--STICKS-->", all);
        }
        const string DevicesName = "editor-devices.json";
        const int MaxChanges = 1000, MaxDevices = 64, MaxDevicesSize = 1024 * 1024;

        // ---- the file being edited ----------------------------------------------------------------
        static bool HasProfile() { string p = BindsServer.ProfilePath(); return p != null && File.Exists(p); }
        static bool UseProfile(string source) {
            if (source == "game") return false;
            if (source == "profile" && !HasProfile()) throw new ToolError("There is no profile in the bindings folder.");
            return HasProfile();
        }
        static string FilePath(bool profile, BindGame g) { return profile ? BindsServer.ProfilePath() : Path.Combine(g.Dir, BindsServer.ActionMapsRel); }
        static string ReadXml(string path) {
            if (!File.Exists(path)) return null;
            string x = BindsServer.ReadFile(path); if (x == null) throw new ToolError(path + " could not be read. Try again in a moment.");
            return x;
        }
        public static string Hash(string xml) {
            using (SHA256 s = SHA256.Create()) return xml == null ? "none" : BitConverter.ToString(s.ComputeHash(Encoding.UTF8.GetBytes(xml))).Replace("-", "").Substring(0, 24).ToLowerInvariant();
        }

        // ---- applying changes ----------------------------------------------------------------------
        // Rewrites only the actions that changed; everything else in the file keeps its exact text.
        // single = the file holds one rebind per action (a profile: the game's import keeps only the last one).
        public static string Apply(string xml, List<BindChange> changes, BindGame g, bool single) {
            if (changes.Count == 0) return xml;
            XmlDocument d = BindsCheck.Load(xml, true);
            XmlElement root = d.SelectSingleNode("//ActionProfiles") as XmlElement ?? d.DocumentElement;   // the game's file wraps its maps, a profile doesn't
            // the sections each action is in that this version has no use for
            Dictionary<string, List<string>> old = new Dictionary<string, List<string>>();
            foreach (XmlElement m in Kids(root, "actionmap")) foreach (XmlElement e in Kids(m, "action")) {
                string s = m.GetAttribute("name"), n = e.GetAttribute("name"); if (!BindText.IsId(s) || !BindText.IsId(n) || g.Find(s, n) != null) continue;
                List<string> l; if (!old.TryGetValue(n, out l)) old[n] = l = new List<string>(); l.Add(s);
            }
            foreach (BindChange c0 in changes) {
                BindChange c = c0; BindAction a = g.Find(c.Section, c.Action); List<string> also;
                if (!string.IsNullOrEmpty(c.Mode) && !g.Modes.ContainsKey(c.Mode)) { c = Copy(c0); c.Mode = null; }   // no press type of this game: the action's own
                if (a == null && c.Input == null && Has(root, c)) { Set(d, root, c, null, single, false); continue; }   // clearing out an entry this version has no use for
                if (a == null) throw new ToolError("This version of the game has no action " + c.Section + ":" + c.Action + ".");
                Set(d, root, c, a, single, true);
                // the same action kept in a section only another game version uses follows along
                if (old.TryGetValue(c.Action, out also)) foreach (string s in also) { BindChange o = Copy(c); o.Section = s; Set(d, root, o, a, single, false); }
            }
            string t = d.OuterXml;
            return xml.Contains("\"/>") ? t.Replace("\" />", "\"/>") : t;   // .NET adds a space the game doesn't write
        }
        static List<XmlElement> Kids(XmlElement p, string tag) { List<XmlElement> l = new List<XmlElement>(); foreach (XmlNode n in p.ChildNodes) { XmlElement e = n as XmlElement; if (e != null && e.Name == tag) l.Add(e); } return l; }
        static XmlElement Child(XmlElement p, string tag, string name) { foreach (XmlNode n in p.ChildNodes) { XmlElement e = n as XmlElement; if (e != null && e.Name == tag && e.GetAttribute("name") == name) return e; } return null; }
        static BindChange Copy(BindChange c) { BindChange o = new BindChange(); o.Section = c.Section; o.Action = c.Action; o.Dev = c.Dev; o.Input = c.Input; o.Mode = c.Mode; return o; }
        static bool Has(XmlElement root, BindChange c) { XmlElement m = Child(root, "actionmap", c.Section); return m != null && Child(m, "action", c.Action) != null; }
        static bool Same(string dev, string other) { return dev == other || (dev == "kb" || dev == "mo") && (other == "kb" || other == "mo"); }   // keyboard and mouse share one slot

        static void Set(XmlDocument d, XmlElement root, BindChange c, BindAction a, bool single, bool create) {
            XmlElement map = Child(root, "actionmap", c.Section), act = map == null ? null : Child(map, "action", c.Action);
            if (act != null) foreach (XmlElement r in Kids(act, "rebind")) {
                string i = r.GetAttribute("input").Trim();
                if (i.Length < 2 || Same(c.Dev, i.Substring(0, 2).ToLowerInvariant()) || single && !string.IsNullOrEmpty(c.Input)) Drop(act, r);
            }
            if (c.Input == null) {   // the game's default = no entry at all
                if (act != null && Kids(act, "rebind").Count == 0) { Drop(map, act); if (Kids(map, "action").Count == 0) Drop(root, map); }
                return;
            }
            if (act != null && single && c.Input.Length == 0 && Kids(act, "rebind").Count > 0) {   // its one entry is for another device
                if (create) throw new ToolError("A profile holds one bind per action, and this action's is on another device. Clear or move that one instead.");
                return;
            }
            if (map == null) { if (!create) return; map = d.CreateElement("actionmap"); map.SetAttribute("name", c.Section); Add(d, root, map, 1); }
            if (act == null) { if (!create) return; act = d.CreateElement("action"); act.SetAttribute("name", c.Action); Add(d, map, act, 2); }
            XmlElement n = d.CreateElement("rebind");
            string input = c.Input;
            if (input.Length == 0) {
                BindInput def = a.Defaults.Find(delegate (BindInput x) { return Same(c.Dev, x.Dev); });
                input = (def == null ? c.Dev + "1" : def.Dev + def.Inst) + "_ ";   // how the game writes "cleared"
            }
            n.SetAttribute("input", input);
            if (!string.IsNullOrEmpty(c.Mode) && c.Input.Length > 0) { if (c.Mode == "double_tap") n.SetAttribute("multiTap", "2"); n.SetAttribute("activationMode", c.Mode); }
            Add(d, act, n, 3);
        }
        static int Depth(XmlNode n) { int k = 0; while ((n = n.ParentNode) is XmlElement) k++; return k; }
        static void Add(XmlDocument d, XmlElement parent, XmlElement e, int level) {
            string pad = "\n" + new string(' ', Depth(parent));
            XmlNode last = parent.LastChild;
            if (last is XmlWhitespace || last is XmlSignificantWhitespace) parent.RemoveChild(last);
            parent.AppendChild(d.CreateWhitespace(pad + " ")); parent.AppendChild(e); parent.AppendChild(d.CreateWhitespace(pad));
        }
        static void Drop(XmlElement parent, XmlElement e) {
            XmlNode before = e.PreviousSibling; if (before is XmlWhitespace || before is XmlSignificantWhitespace) parent.RemoveChild(before);
            parent.RemoveChild(e);
        }

        // ---- what the page asks for ---------------------------------------------------------------
        static Dictionary<string, object> Body(string json) {
            try { Dictionary<string, object> d = Js().DeserializeObject(json) as Dictionary<string, object>; if (d != null) return d; } catch (ArgumentException) { } catch (InvalidOperationException) { }
            throw new ToolError("The page sent something StarMaster can't read.");
        }
        static JavaScriptSerializer Js() { JavaScriptSerializer j = new JavaScriptSerializer(); j.MaxJsonLength = 16 * MaxBody; return j; }
        static string S(IDictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string : null; }
        public static List<BindChange> Changes(Dictionary<string, object> body, BindGame g) {
            List<BindChange> l = new List<BindChange>(); object v; IEnumerable list = body.TryGetValue("changes", out v) ? v as IEnumerable : null;
            if (list == null || v is string) return l;
            HashSet<string> seen = new HashSet<string>();
            foreach (object o in list) {
                Dictionary<string, object> e = o as Dictionary<string, object>; if (e == null) throw new ToolError("A change is not in the right form.");
                BindChange c = new BindChange(); c.Section = S(e, "section"); c.Action = S(e, "action"); c.Dev = S(e, "dev"); c.Input = S(e, "input"); c.Mode = S(e, "mode");
                if (l.Count == MaxChanges) throw new ToolError("That is more than " + MaxChanges + " changes at once. Save what you have first, then go on.");
                if (c.Section == null || c.Action == null || !BindText.IsId(c.Section) || !BindText.IsId(c.Action) || Array.IndexOf(new[] { "kb", "mo", "gp", "js" }, c.Dev) < 0) throw new ToolError("A change is not in the right form.");
                if (!string.IsNullOrEmpty(c.Input)) { BindInput i = BindInput.Read(c.Input); if (i == null || i.Input.Length == 0 || i.Show != c.Input || c.Input != c.Input.ToLowerInvariant() || c.Input.IndexOf(' ') >= 0 || !Same(c.Dev, i.Dev)) throw new ToolError("\"" + BindText.Clean(c.Input, 60) + "\" is not an input the game knows."); }
                if (c.Mode == BindText.UnknownMode) c.Mode = null;   // moving a bind the page got with one
                if (!string.IsNullOrEmpty(c.Mode) && !g.Modes.ContainsKey(c.Mode)) throw new ToolError("This version of the game has no \"" + BindText.Clean(c.Mode, 40) + "\" press type.");
                if (!seen.Add(c.Section + ":" + c.Action + ":" + SlotOf(c.Dev))) throw new ToolError(c.Section + ":" + c.Action + " is in the changes twice for the same device.");
                l.Add(c);
            }
            return l;
        }

        public static string OpenJson(string channel, string source) {
            BindGame g = BindTools.Game(BindTools.Channel(channel)); bool prof = UseProfile(source);
            string path = FilePath(prof, g), xml = ReadXml(path);
            Dictionary<string, object> r = new Dictionary<string, object>();
            List<object> chans = new List<object>(); foreach (string c in BindTools.Channels()) { Version v = BindsCheck.VersionOf(Path.Combine(Path.GetDirectoryName(g.Dir), c)); chans.Add(new[] { c, v == null ? "" : v.Major + "." + v.Minor }); }
            r["ok"] = true; r["channels"] = chans; r["channel"] = g.Channel; r["source"] = prof ? "profile" : "game"; r["hasProfile"] = HasProfile(); r["file"] = path; r["fileExists"] = xml != null;
            r["hash"] = Hash(xml); r["running"] = GameRunning();
            List<string> secs = new List<string>(); List<object> so = new List<object>(), acts = new List<object>();
            foreach (BindAction a in g.Actions) {
                int s = secs.IndexOf(a.Section); if (s < 0) { s = secs.Count; secs.Add(a.Section); so.Add(new[] { a.Section, g.SectionLabel(a.Section), BindRules.Places(a.Section) }); }
                List<string> defs = new List<string>(); foreach (BindInput d in a.Defaults) defs.Add(d.Show);
                acts.Add(new object[] { s, a.Name, a.Label ?? "", a.Desc ?? "", string.IsNullOrEmpty(a.Mode) ? "press" : a.Mode, defs, BindRules.ModeOf(a) });
            }
            List<string> modes = new List<string>(); foreach (string m in new[] { "press", "tap", "delayed_press", "double_tap" }) if (g.Modes.ContainsKey(m)) modes.Add(m);
            r["sections"] = so; r["actions"] = acts; r["modes"] = modes;
            r["sticks"] = Sticks(xml, g);
            View(r, xml, g); if (prof) Pending(r, xml, g);
            return Big(r);
        }
        static string Big(object o) { JavaScriptSerializer j = new JavaScriptSerializer(); j.MaxJsonLength = 32 * 1024 * 1024; return j.Serialize(o); }

        // instance, name, USB vendor:product. The profile can predate a new stick, so the game's own file fills the gaps.
        static List<object> Sticks(string xml, BindGame g) {
            SortedDictionary<int, object> l = new SortedDictionary<int, object>(); string game = ReadXml(FilePath(false, g)); Dictionary<int, int> toGame, back = null;
            try { StickMaps(xml, game, out toGame, out back); } catch (XmlException) { }
            foreach (string x in new[] { xml, game }) {
                if (x == null) continue; XmlDocument d;
                try { d = BindsCheck.Load(x); } catch (XmlException) { continue; }
                foreach (KeyValuePair<int, string> o in PlayerBinds.Products(d)) {
                    string prod = o.Value; int n = o.Key, to; if (prod.Trim().Length == 0) continue;
                    if (x != xml && back != null && back.TryGetValue(n, out to)) n = to;
                    if (l.ContainsKey(n)) continue;
                    Match m = Regex.Match(prod, @"\{([0-9A-Fa-f]{4})([0-9A-Fa-f]{4})-");
                    l[n] = new object[] { n, BindText.Stick(prod), m.Success ? (m.Groups[2].Value + ":" + m.Groups[1].Value).ToLowerInvariant() : "" };
                }
            }
            return new List<object>(l.Values);
        }

        // binds: [action number, input, how it fires, mode or null, 1 = game default]; clashes: [bind number, bind number, operator mode]
        static void View(Dictionary<string, object> r, string xml, BindGame g) {
            PlayerBinds p;
            try { p = PlayerBinds.Read(xml, g); } catch (XmlException ex) { throw new ToolError("The binds file is damaged: " + BindsCheck.Damage(ex) + "."); }
            Dictionary<BindAction, int> at = new Dictionary<BindAction, int>(); for (int i = 0; i < g.Actions.Count; i++) at[g.Actions[i]] = i;
            List<object> binds = new List<object>(), clashes = new List<object>(), dead = new List<object>(); Dictionary<string, List<int>> by = new Dictionary<string, List<int>>();
            for (int i = 0; i < p.Binds.Count; i++) {
                LiveBind b = p.Binds[i]; binds.Add(new object[] { at[b.Action], b.In.Show, BindRules.How(g, b), b.IsDefault ? null : b.In.Mode, b.IsDefault ? 1 : 0 });
                List<int> l; if (!by.TryGetValue(b.In.Key, out l)) by[b.In.Key] = l = new List<int>(); l.Add(i);
            }
            foreach (List<int> l in by.Values) for (int i = 0; i < l.Count; i++) for (int j = i + 1; j < l.Count && clashes.Count < BindRules.MaxClashes; j++) {
                string m = BindRules.Clash(g, p.Binds[l[i]], p.Binds[l[j]]); if (m != null) clashes.Add(new object[] { l[i], l[j], m });
            }
            Dictionary<string, BindGame> others = p.Dead.Count > 0 ? Others(g) : null;
            foreach (string[] x in p.Dead) dead.Add(new[] { x[0], x[1], x[2], UsedBy(x[0], x[1], others) });
            r["binds"] = binds; r["clashes"] = clashes; r["dead"] = dead;
        }

        // Which other installed versions still have this action in this section, e.g. "HOTFIX 4.8"
        static string UsedBy(string section, string action, Dictionary<string, BindGame> others) {
            List<string> l = new List<string>();
            foreach (KeyValuePair<string, BindGame> c in others) {
                BindGame o = c.Value; if (o == null) l.Add(c.Key + " (could not be checked)");
                else if (o.Find(section, action) != null) l.Add(c.Key + (o.Version == null ? "" : " " + o.Version.Major + "." + o.Version.Minor));
            }
            return string.Join(" and ", l.ToArray());
        }
        static Dictionary<string, BindGame> Others(BindGame g) {   // null = could not be read
            Dictionary<string, BindGame> l = new Dictionary<string, BindGame>();
            foreach (string c in BindTools.Channels()) if (c != g.Channel) try { l[c] = BindTools.Game(c); } catch (ToolError) { l[c] = null; }
            return l;
        }

        // The binds as they would be with these changes; nothing is written
        public static string ViewJson(string json) {
            Dictionary<string, object> b = Body(json); BindGame g = BindTools.Game(BindTools.Channel(S(b, "channel"))); bool prof = UseProfile(S(b, "source"));
            string xml = ReadXml(FilePath(prof, g)); Dictionary<string, object> r = new Dictionary<string, object>(); r["ok"] = true; r["changed"] = Hash(xml) != S(b, "hash"); r["running"] = GameRunning();
            string next = Apply(xml ?? Empty, Changes(b, g), g, prof); View(r, next, g); if (prof) Pending(r, next, g); return Big(r);
        }
        const string Empty = "<ActionMaps>\n <ActionProfiles version=\"1\" optionsVersion=\"2\" rebindVersion=\"2\" profileName=\"default\">\n </ActionProfiles>\n</ActionMaps>\n";

        public static string SaveJson(string json) {
            Dictionary<string, object> b = Body(json);
            lock (BindsServer.SaveLock) {
                BindGame g = BindTools.Game(BindTools.Channel(S(b, "channel"))); bool prof = UseProfile(S(b, "source")); string path = FilePath(prof, g);
                if (!prof && GameRunning()) throw new ToolError("Close Star Citizen first: it writes its binds file when it exits and would undo this.");
                string xml = ReadXml(path); if (xml == null) throw new ToolError("The game hasn't saved a binds file yet. Start it once, then try again.");
                if (Hash(xml) != S(b, "hash")) throw new ToolError("The binds changed outside this page since it was opened, so nothing was saved. Reload to see them.");
                string next = Apply(xml, Changes(b, g), g, prof); if (prof) next = ListSticks(next, ReadXml(FilePath(false, g))); string why = prof ? BindsServer.SaveProfile(next) : SaveGame(path, g.Channel, next, BindLog.ByEditor);
                if (why != null) throw new ToolError(why);
                Dictionary<string, object> r = new Dictionary<string, object>(); r["ok"] = true; r["hash"] = Hash(ReadXml(path)); return Js().Serialize(r);
            }
        }
        static string SaveGame(string path, string channel, string xml, string who) {
            BindLog.Note(channel, BindLog.InGame);
            try { BindBackups.Add(path, BindBackups.Binds, channel); } catch (Exception ex) { return "The old binds could not be backed up, so nothing was saved: " + ex.Message; }
            string why = BindsServer.WriteProfileAtomic(path, xml); if (why == null) BindLog.Note(channel, who); return why;
        }

        // ---- the profile into the game ------------------------------------------------------------
        // The game only ever reads actionmaps.xml. Loading a profile in its menu replaces everything there, including binds made
        // in the game, so instead the profile's binds are merged in: what the profile says wins, and what it doesn't mention stays.
        class Slot { public string Input = "", Mode; }   // Input "" = cleared; js inputs in the profile's stick numbers
        class Diff { public BindAction A; public BindChange To; public string Slot, From, Now; }   // From / Now: "" = nothing, null = the game's default
        class Merge { public string Xml; public List<Diff> Diffs = new List<Diff>(); public List<string[]> Kept = new List<string[]>(); }
        static string SlotOf(string dev) { return dev == "mo" ? "kb" : dev; }

        // The number a stick has in one file -> its number in the other, by USB id: each channel numbers the sticks itself
        // (the same two sticks can be js1/js2 in LIVE and js2/js1 in HOTFIX).
        static Dictionary<int, int> StickMap(string from, string to) {
            Dictionary<int, int> map = new Dictionary<int, int>(); SortedDictionary<int, string> a = StickIds(from), b = StickIds(to); HashSet<int> used = new HashSet<int>();
            foreach (KeyValuePair<int, string> x in a) foreach (KeyValuePair<int, string> y in b) if (x.Value == y.Value && used.Add(y.Key)) { map[x.Key] = y.Key; break; }
            return map;
        }
        // The same both ways round, with a number of its own in the profile for every stick only the game has, so that its binds
        // are never taken for another stick's.
        static void StickMaps(string profile, string game, out Dictionary<int, int> toGame, out Dictionary<int, int> back) {
            toGame = StickMap(profile, game); back = new Dictionary<int, int>(); foreach (KeyValuePair<int, int> x in toGame) back[x.Value] = x.Key;
            HashSet<int> taken = new HashSet<int>(StickIds(profile).Keys);
            foreach (int y in StickIds(game).Keys) { if (back.ContainsKey(y)) continue; int n = y; while (!taken.Add(n)) n++; toGame[n] = y; back[y] = n; }
        }
        // A profile that now has binds on a stick it doesn't list gets that stick listed, so other versions can find it by its USB id
        static string ListSticks(string profile, string game) {
            Dictionary<int, int> toGame, back; if (game == null) return profile; StickMaps(profile, game, out toGame, out back); SortedDictionary<int, string> known = StickIds(profile); XmlDocument from = null, d = null;
            HashSet<int> used = new HashSet<int>(); foreach (Rebind r in Rebind.All(BindsCheck.Load(profile))) if (r.In.Dev == "js" && r.In.Input.Length > 0) used.Add(r.In.Inst);
            foreach (KeyValuePair<int, int> x in toGame) {
                if (known.ContainsKey(x.Key) || !used.Contains(x.Key)) continue;
                if (d == null) { from = BindsCheck.Load(game); d = BindsCheck.Load(profile, true); }
                string inst = x.Key.ToString(CultureInfo.InvariantCulture); XmlElement root = d.SelectSingleNode("//ActionProfiles") as XmlElement ?? d.DocumentElement, o = d.SelectSingleNode("//options[@type='joystick'][@instance='" + inst + "']") as XmlElement;
                if (o == null) {
                    o = d.CreateElement("options"); o.SetAttribute("type", "joystick"); o.SetAttribute("instance", inst);
                    XmlNode after = d.SelectSingleNode("(//options)[last()]") ?? Child(root, "CustomisationUIHeader", ""); XmlNode pad = d.CreateWhitespace("\n" + new string(' ', Depth(root) + 1));
                    if (after != null) { after.ParentNode.InsertAfter(o, after); after.ParentNode.InsertAfter(pad, after); } else { root.PrependChild(o); root.PrependChild(pad); }
                }
                o.SetAttribute("Product", ((XmlElement)from.SelectSingleNode("//options[@type='joystick'][@instance='" + x.Value + "']")).GetAttribute("Product"));
            }
            if (d == null) return profile;
            string t = d.OuterXml; return profile.Contains("\"/>") ? t.Replace("\" />", "\"/>") : t;
        }
        static SortedDictionary<int, string> StickIds(string xml) {
            SortedDictionary<int, string> l = new SortedDictionary<int, string>(); if (xml == null) return l;
            foreach (KeyValuePair<int, string> o in PlayerBinds.Products(BindsCheck.Load(xml))) {
                Match m = Regex.Match(o.Value, @"\{([0-9A-Fa-f]{8})-"); if (m.Success) l[o.Key] = m.Groups[1].Value.ToUpperInvariant();
            }
            return l;
        }

        // action -> device slot -> its bind. map: this file's stick numbers -> the profile's (null = already the profile's)
        static Dictionary<BindAction, Dictionary<string, Slot>> Slots(string xml, BindGame g, Dictionary<int, int> map) {
            Dictionary<BindAction, Dictionary<string, Slot>> r = new Dictionary<BindAction, Dictionary<string, Slot>>(); if (xml == null) return r;
            foreach (Rebind rb in Rebind.All(BindsCheck.Load(xml))) {
                BindAction a = g.Find(rb.Section, rb.Action); if (a == null) continue;
                string dev = rb.In.Dev; int n = rb.In.Inst, to; Slot s = new Slot();
                if (rb.In.Input.Length > 0) { s.Input = dev + (dev == "js" && map != null && map.TryGetValue(n, out to) ? to : n) + "_" + rb.In.Input; s.Mode = rb.ModeIn(g); }
                Dictionary<string, Slot> d; if (!r.TryGetValue(a, out d)) r[a] = d = new Dictionary<string, Slot>(); d[SlotOf(dev)] = s;   // the last one counts
            }
            return r;
        }
        internal static string ModeOf(BindAction a, string dev, string mode) { string m; return string.IsNullOrEmpty(mode) ? a.DevModes.TryGetValue(dev, out m) ? m : string.IsNullOrEmpty(a.Mode) ? "press" : a.Mode : mode; }
        static string KeyOf(string input) { int dev = 2, at = input.IndexOf('_'); return BindInput.KeyOf(input.Substring(0, dev), int.Parse(input.Substring(dev, at - dev), CultureInfo.InvariantCulture), input.Substring(at + 1)); }
        // Do these two do the same? null = no entry, so the game's default counts
        static bool Equal(BindAction a, string slot, Slot x, Slot y, Dictionary<int, int> back) {
            List<string> p = Does(a, slot, x, back), q = Does(a, slot, y, back); if (p.Count != q.Count) return false;
            foreach (string s in p) if (!q.Contains(s)) return false;
            return true;
        }
        static List<string> Does(BindAction a, string slot, Slot s, Dictionary<int, int> back) {   // back: the game counts its default sticks by its own numbers
            List<string> l = new List<string>(); int to;
            if (s == null) { foreach (BindInput d in a.Defaults) if (SlotOf(d.Dev) == slot) l.Add((d.Dev == "js" && back.TryGetValue(d.Inst, out to) ? BindInput.KeyOf("js", to, d.Input) : d.Key) + "|" + ModeOf(a, d.Dev, d.Mode)); }
            else if (s.Input.Length > 0) l.Add(KeyOf(s.Input) + "|" + ModeOf(a, s.Input.Substring(0, 2), s.Mode));
            return l;
        }
        static string Text(BindAction a, Slot s) { return s == null ? null : s.Input.Length == 0 ? "" : s.Input + "|" + ModeOf(a, s.Input.Substring(0, 2), s.Mode); }

        // applied = the profile as it last went into this game, so binds the profile has since dropped can be told from binds made in the game
        static Merge IntoGame(string game, string profile, string applied, BindGame g) {
            Merge r = new Merge(); Dictionary<int, int> toGame, back, wasBack, unused; StickMaps(profile, game, out toGame, out back); StickMaps(profile, applied, out unused, out wasBack);
            Dictionary<BindAction, Dictionary<string, Slot>> p = Slots(profile, g, null), now = Slots(game, g, back), was = Slots(applied, g, wasBack);
            foreach (Dictionary<string, Slot> l in p.Values) foreach (Slot s in l.Values) if (s.Mode == BindText.UnknownMode) s.Mode = null;   // never put in the game
            Dictionary<string, Slot> none = new Dictionary<string, Slot>(); SortedDictionary<int, string> known = StickIds(profile), there = StickIds(game); List<BindChange> todo = new List<BindChange>();
            foreach (BindAction a in g.Actions) {
                Dictionary<string, Slot> pa, na, wa; if (!p.TryGetValue(a, out pa)) pa = none; if (!now.TryGetValue(a, out na)) na = none; if (!was.TryGetValue(a, out wa)) wa = none;
                foreach (string slot in new[] { "kb", "gp", "js" }) {
                    Slot x, y, z; pa.TryGetValue(slot, out x); na.TryGetValue(slot, out y); wa.TryGetValue(slot, out z);
                    if (x == null) {
                        if (y == null) continue;
                        if (z == null || Text(a, z) != Text(a, y)) { if (y.Input.Length > 0) r.Kept.Add(new[] { a.Section, a.Name, Text(a, y) }); continue; }
                    }
                    if (Equal(a, slot, x, y, back)) continue;
                    BindChange c = new BindChange(); c.Section = a.Section; c.Action = a.Name; c.Dev = slot; c.Input = x == null ? null : x.Input; c.Mode = x == null ? null : x.Mode;
                    if (!string.IsNullOrEmpty(c.Input)) {
                        c.Dev = c.Input.Substring(0, 2);
                        if (slot == "js") {
                            BindInput m = BindInput.Read(c.Input); int n = m.Inst, to; string id;
                            if (toGame.TryGetValue(n, out to)) c.Input = "js" + to + "_" + m.Input;
                            else if (known.TryGetValue(n, out id) || there.ContainsKey(n)) throw new ToolError(g.Channel + " doesn't know stick " + n + " of your profile yet, so nothing was put in the game. Plug it in, start " + g.Channel + " once, close it, and try again.");
                        }
                    }
                    Diff d = new Diff(); d.A = a; d.Slot = slot; d.To = c; d.From = Text(a, y); d.Now = Text(a, x); r.Diffs.Add(d); todo.Add(c);
                }
            }
            r.Xml = Apply(game, todo, g, false);
            return r;
        }
        static Merge ForGame(BindGame g, string profile) {
            string game = ReadXml(FilePath(false, g)); if (game == null) throw new ToolError(g.Channel + " hasn't saved a binds file yet. Start it once, close it, then try again.");
            string applied = ReadXml(BindsServer.AppliedPath(g.Channel)) ?? ReadXml(Path.Combine(g.Dir, BindsServer.ProfileRel));   // before v205: the copy Deploy left for the game's menu
            try { return IntoGame(game, profile, applied, g); } catch (XmlException ex) { throw new ToolError("The binds file is damaged: " + BindsCheck.Damage(ex) + "."); }
        }

        // "Save to game". Saves the changes to the profile, then puts the profile into the chosen version of the game. First it writes
        // nothing and says what will happen (this page's changes, what else changes in the game, what stays), until it is sent again with ok.
        public static string GameJson(string json) {
            Dictionary<string, object> b = Body(json);
            lock (BindsServer.SaveLock) {
                BindGame g = BindTools.Game(BindTools.Channel(S(b, "channel"))); if (!UseProfile("profile")) throw new ToolError("There is no profile in the bindings folder.");
                string path = FilePath(true, g), xml = ReadXml(path); Dictionary<string, object> r = new Dictionary<string, object>(); r["ok"] = true;
                if (Hash(xml) != S(b, "hash")) throw new ToolError("The binds changed outside this page since it was opened, so nothing was saved. Reload to see them.");
                List<BindChange> mine = Changes(b, g); string next = ListSticks(Apply(xml, mine, g, true), ReadXml(FilePath(false, g))), why;
                if (GameRunning()) {
                    if ((why = BindsServer.SaveProfile(next)) != null) throw new ToolError(why);
                    BindLog.Profile(g, xml, next, BindLog.ByEditor); r["hash"] = Hash(ReadXml(path)); r["running"] = true; return Big(r);
                }
                Merge m;
                try { m = ForGame(g, next); } catch (ToolError ex) {   // the game can't take them now; the changes still go to the profile
                    if (mine.Count == 0) throw;
                    if ((why = BindsServer.SaveProfile(next)) != null) throw new ToolError(why);
                    BindLog.Profile(g, xml, next, BindLog.ByEditor); r["hash"] = Hash(ReadXml(path)); r["cant"] = ex.Message; return Big(r);
                }
                string token = Hash(m.Xml);
                if (S(b, "ok") != token) {
                    Dictionary<BindAction, int> at = new Dictionary<BindAction, int>(); for (int i = 0; i < g.Actions.Count; i++) at[g.Actions[i]] = i;
                    List<object> other = new List<object>(), kept = new List<object>();
                    foreach (Diff d in m.Diffs) if (!mine.Exists(delegate (BindChange c) { return c.Section == d.A.Section && c.Action == d.A.Name && SlotOf(c.Dev) == d.Slot; })) other.Add(new object[] { at[d.A], Plain(d.A, d.Slot, d.From), Plain(d.A, d.Slot, d.Now) });
                    foreach (string[] k in m.Kept) kept.Add(new object[] { at[g.Find(k[0], k[1])], k[2] });
                    List<string> warn = new List<string>(); foreach (BindsCheck.Game x in BindsCheck.InstalledGames()) if (x.Name == g.Channel) { List<BindsCheck.Game> one = new List<BindsCheck.Game>(); one.Add(x); warn = BindsCheck.Check(next, one).Warnings; }
                    List<object> own = Own(xml, next, mine, g, at);
                    if (mine.Count > 0 || other.Count > 0 || warn.Count > 0) { r["ask"] = token; r["mine"] = own; r["other"] = other; r["kept"] = kept; r["warnings"] = warn; return Big(r); }
                }
                List<string> notes = new List<string>(); Put(g, next, m, notes, BindLog.ByEditor);
                r["hash"] = Hash(ReadXml(path)); r["changed"] = m.Diffs.Count; r["notes"] = notes; return Big(r);
            }
        }
        // The game's default, when there is one: null. When there isn't, no entry is simply nothing
        static string Plain(BindAction a, string slot, string text) { return text != null || a.Defaults.Exists(delegate (BindInput d) { return SlotOf(d.Dev) == slot; }) ? text : ""; }
        // This page's changes as { action, before, after } in the profile. It holds one bind per action, so a new one can replace another device's
        static List<object> Own(string was, string next, List<BindChange> mine, BindGame g, Dictionary<BindAction, int> at) {
            Dictionary<BindAction, Dictionary<string, Slot>> a = Slots(was, g, null), b = Slots(next, g, null); Dictionary<string, Slot> none = new Dictionary<string, Slot>(), x, y; List<object> l = new List<object>(); HashSet<string> done = new HashSet<string>();
            foreach (BindChange c in mine) {
                BindAction act = g.Find(c.Section, c.Action); string slot = SlotOf(c.Dev); Slot from, to; if (act == null || !done.Add(c.Section + ":" + c.Action + ":" + slot)) continue;
                if (!a.TryGetValue(act, out x)) x = none; if (!b.TryGetValue(act, out y)) y = none; x.TryGetValue(slot, out from); y.TryGetValue(slot, out to);
                string f = Plain(act, slot, Text(act, from)), t = Plain(act, slot, Text(act, to));
                if (from == null && !string.IsNullOrEmpty(t)) foreach (KeyValuePair<string, Slot> o in x) if (o.Value.Input.Length > 0 && !y.ContainsKey(o.Key)) f = Text(act, o.Value);
                if (f != t) l.Add(new object[] { at[act], f, t });
            }
            return l;
        }
        // The game is closed: the profile first, then the game
        static void Put(BindGame g, string next, Merge m, List<string> notes, string who) {
            string why = BindsServer.SaveProfile(next); if (why != null) throw new ToolError(why);
            if (m.Xml != ReadXml(FilePath(false, g)) && (why = SaveGame(FilePath(false, g), g.Channel, m.Xml, who)) != null) throw new ToolError("Your profile is saved, but the game's binds are not changed: " + why);
            // from here on the game has them; the rest is for next time
            if ((why = BindsServer.WriteProfileAtomic(BindsServer.AppliedPath(g.Channel), next)) != null) notes.Add("StarMaster couldn't note what it put in the game: " + why);
            if ((why = BindsServer.Deploy(true)) != null) notes.Add("The copies of your profile were not all updated: " + why);
        }
        // How many binds the game still has differently from the profile
        static void Pending(Dictionary<string, object> r, string profile, BindGame g) {
            try { r["pending"] = ForGame(g, profile).Diffs.Count; } catch (ToolError ex) { r["pending"] = 0; r["cantReach"] = ex.Message; }
        }

        // Puts a backup back; what is there now is backed up first. null = done
        public static string Restore(BindBackups.Item i, string scRoot) {
            lock (BindsServer.SaveLock) {
                try {
                    if (i.Kind == BindBackups.Profile) { Links.Check(i.Path); string x = BindsServer.ReadFile(i.Path); return x == null ? "The backup could not be read." : BindsServer.SaveProfile(x); }
                    if (GameRunning()) return "Close Star Citizen first: it writes this file when it exits and would undo this.";
                    string rel = i.Kind == BindBackups.Binds ? BindsServer.ActionMapsRel : Path.Combine(Path.GetDirectoryName(BindsServer.ActionMapsRel), "attributes.xml"), dir = Path.Combine(scRoot, i.Where), path = Path.Combine(dir, rel);
                    if (!Directory.Exists(Path.GetDirectoryName(path))) return i.Where + " is not installed here.";
                    Links.Check(i.Path); byte[] bytes = File.ReadAllBytes(i.Path); string t = System.Text.Encoding.UTF8.GetString(bytes), bad = i.Kind == BindBackups.Binds ? BindsServer.NotAProfile(t) : null;   // never put a damaged file in the game
                    if (bad != null) return "Nothing was restored: " + bad.Replace("the profile", "the backup") + ".";
                    BindsCheck.Load(t);
                    if (i.Kind == BindBackups.Binds) BindLog.Note(i.Where, BindLog.InGame);
                    if (File.Exists(path)) BindBackups.Add(path, i.Kind, i.Where);
                    string tmp = path + ".tmp"; File.WriteAllBytes(tmp, bytes); if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                    if (i.Kind == BindBackups.Binds) BindLog.Note(i.Where, BindLog.Restored);
                    return null;
                } catch (Exception ex) { return "Nothing was restored: " + ex.Message; }
            }
        }

        // Where the buttons are on the player's own stick pictures; the page owns the content
        public static string DevicesJson() {
            string h = BindsServer.Home(), f = h == null ? null : Path.Combine(h, DevicesName);
            if (f == null || !File.Exists(f)) return "{}";
            string t = BindsServer.ReadFile(f); if (t == null || !JsonCheck.IsObject(t)) throw new ToolError("The saved button positions (" + f + ") can't be read.");
            return t;
        }
        // Takes only the devices that changed (null = forget one), so two open pages don't undo each other
        public static string SaveDevices(string json) {
            if (!JsonCheck.IsObject(json)) throw new ToolError("The page sent something StarMaster can't read.");
            string h = BindsServer.Home(); if (h == null) throw new ToolError("There is no bindings folder.");
            lock (BindsServer.SaveLock) {
                string was = DevicesJson(); Dictionary<string, object> all = Body(was);
                foreach (KeyValuePair<string, object> k in Body(json)) if (k.Value == null) all.Remove(k.Key); else if (k.Key.Length <= 40 && k.Value is Dictionary<string, object>) all[k.Key] = k.Value; else throw new ToolError("The page sent something StarMaster can't read.");
                string now = Js().Serialize(all); if ((all.Count > MaxDevices || now.Length > MaxDevicesSize) && now.Length >= was.Length) throw new ToolError("There is no room for more button positions. Put some sticks back to how they were first.");
                string why = BindsServer.WriteProfileAtomic(Path.Combine(h, DevicesName), now); if (why != null) throw new ToolError(why);
            }
            return "{\"ok\":true}";
        }
    }
}
