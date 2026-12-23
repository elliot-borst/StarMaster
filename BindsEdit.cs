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
    public static class BindsEdit {
        public static Func<bool> GameRunning = delegate { return System.Diagnostics.Process.GetProcessesByName("StarCitizen").Length > 0; };
        public const int MaxBody = 1024 * 1024;
        const string DevicesName = "editor-devices.json";
        static readonly Regex InputRx = new Regex(@"^(kb|mo|gp|js)([1-9]\d?)_([a-z0-9_+\[\]]{1,60})$", RegexOptions.CultureInvariant);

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
            XmlReaderSettings st = new XmlReaderSettings(); st.DtdProcessing = DtdProcessing.Prohibit; st.XmlResolver = null;
            XmlDocument d = new XmlDocument(); d.XmlResolver = null; d.PreserveWhitespace = true;
            using (XmlReader rd = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), st)) d.Load(rd);
            XmlElement root = d.SelectSingleNode("//ActionProfiles") as XmlElement ?? d.DocumentElement;   // the game's file wraps its maps, a profile doesn't
            foreach (BindChange c in changes) {
                BindAction a = g.Find(c.Section, c.Action); if (a == null) throw new ToolError("This version of the game has no action " + c.Section + ":" + c.Action + ".");
                Set(d, root, c, a, single, true);
                // the same action kept in a section only another game version uses follows along
                foreach (XmlElement m in Kids(root, "actionmap")) {
                    string s = m.GetAttribute("name"); if (s == c.Section || g.Find(s, c.Action) != null) continue;
                    BindChange o = new BindChange(); o.Section = s; o.Action = c.Action; o.Dev = c.Dev; o.Input = c.Input; o.Mode = c.Mode;
                    if (Child(m, "action", c.Action) != null) Set(d, root, o, a, single, false);
                }
            }
            string t = d.OuterXml;
            return xml.Contains("\"/>") ? t.Replace("\" />", "\"/>") : t;   // .NET adds a space the game doesn't write
        }
        static List<XmlElement> Kids(XmlElement p, string tag) { List<XmlElement> l = new List<XmlElement>(); foreach (XmlNode n in p.ChildNodes) { XmlElement e = n as XmlElement; if (e != null && e.Name == tag) l.Add(e); } return l; }
        static XmlElement Child(XmlElement p, string tag, string name) { foreach (XmlElement e in Kids(p, tag)) if (e.GetAttribute("name") == name) return e; return null; }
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
        static JavaScriptSerializer Js() { JavaScriptSerializer j = new JavaScriptSerializer(); j.MaxJsonLength = MaxBody; return j; }
        static string S(IDictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string : null; }
        public static List<BindChange> Changes(Dictionary<string, object> body, BindGame g) {
            List<BindChange> l = new List<BindChange>(); object v; IEnumerable list = body.TryGetValue("changes", out v) ? v as IEnumerable : null;
            if (list == null || v is string) return l;
            foreach (object o in list) {
                Dictionary<string, object> e = o as Dictionary<string, object>; if (e == null) throw new ToolError("A change is not in the right form.");
                BindChange c = new BindChange(); c.Section = S(e, "section"); c.Action = S(e, "action"); c.Dev = S(e, "dev"); c.Input = S(e, "input"); c.Mode = S(e, "mode");
                if (c.Section == null || c.Action == null || Array.IndexOf(new[] { "kb", "mo", "gp", "js" }, c.Dev) < 0) throw new ToolError("A change is not in the right form.");
                if (!string.IsNullOrEmpty(c.Input)) { Match m = InputRx.Match(c.Input); if (!m.Success || !Same(c.Dev, m.Groups[1].Value)) throw new ToolError("\"" + c.Input + "\" is not an input the game knows."); }
                if (!string.IsNullOrEmpty(c.Mode) && !g.Modes.ContainsKey(c.Mode)) throw new ToolError("This version of the game has no \"" + c.Mode + "\" press type.");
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
                acts.Add(new object[] { s, a.Name, a.Label ?? "", a.Desc ?? "", string.IsNullOrEmpty(a.Mode) ? "press" : a.Mode, defs });
            }
            List<string> modes = new List<string>(); foreach (string m in new[] { "press", "tap", "delayed_press", "double_tap" }) if (g.Modes.ContainsKey(m)) modes.Add(m);
            r["sections"] = so; r["actions"] = acts; r["modes"] = modes;
            r["sticks"] = Sticks(xml, g);
            View(r, xml, g);
            return Big(r);
        }
        static string Big(object o) { JavaScriptSerializer j = new JavaScriptSerializer(); j.MaxJsonLength = 32 * 1024 * 1024; return j.Serialize(o); }

        // instance, name, USB vendor:product. The profile can predate a new stick, so the game's own file fills the gaps.
        static List<object> Sticks(string xml, BindGame g) {
            SortedDictionary<int, object> l = new SortedDictionary<int, object>();
            foreach (string x in new[] { xml, ReadXml(FilePath(false, g)) }) {
                if (x == null) continue; XmlDocument d;
                try { d = BindsCheck.Load(x); } catch (XmlException) { continue; }
                foreach (XmlElement o in d.SelectNodes("//options[@type='joystick']")) {
                    string prod = o.GetAttribute("Product"); int n; if (prod.Trim().Length == 0 || !int.TryParse(o.GetAttribute("instance"), out n) || l.ContainsKey(n)) continue;
                    Match m = Regex.Match(prod, @"\{([0-9A-Fa-f]{4})([0-9A-Fa-f]{4})-");
                    l[n] = new object[] { n, Regex.Replace(Regex.Replace(prod, @"\{[^}]*\}\s*$", ""), @"\s+", " ").Trim(), m.Success ? (m.Groups[2].Value + ":" + m.Groups[1].Value).ToLowerInvariant() : "" };
                }
            }
            return new List<object>(l.Values);
        }

        // binds: [action number, input, how it fires, mode or null, 1 = game default]; clashes: [bind number, bind number, operator mode]
        static void View(Dictionary<string, object> r, string xml, BindGame g) {
            PlayerBinds p;
            try { p = PlayerBinds.Read(xml, g); } catch (XmlException ex) { throw new ToolError("The binds file is damaged: " + ex.Message); }
            Dictionary<BindAction, int> at = new Dictionary<BindAction, int>(); for (int i = 0; i < g.Actions.Count; i++) at[g.Actions[i]] = i;
            List<object> binds = new List<object>(), clashes = new List<object>(), dead = new List<object>(); Dictionary<string, List<int>> by = new Dictionary<string, List<int>>();
            for (int i = 0; i < p.Binds.Count; i++) {
                LiveBind b = p.Binds[i]; binds.Add(new object[] { at[b.Action], b.In.Show, BindRules.How(g, b), b.IsDefault ? null : b.In.Mode, b.IsDefault ? 1 : 0 });
                List<int> l; if (!by.TryGetValue(b.In.Key, out l)) by[b.In.Key] = l = new List<int>(); l.Add(i);
            }
            foreach (List<int> l in by.Values) for (int i = 0; i < l.Count; i++) for (int j = i + 1; j < l.Count; j++) {
                string m = BindRules.Clash(g, p.Binds[l[i]], p.Binds[l[j]]); if (m != null) clashes.Add(new object[] { l[i], l[j], m });
            }
            foreach (string[] x in p.Dead) dead.Add(x);
            r["binds"] = binds; r["clashes"] = clashes; r["dead"] = dead;
        }

        // The binds as they would be with these changes; nothing is written
        public static string ViewJson(string json) {
            Dictionary<string, object> b = Body(json); BindGame g = BindTools.Game(BindTools.Channel(S(b, "channel"))); bool prof = UseProfile(S(b, "source"));
            string xml = ReadXml(FilePath(prof, g)); Dictionary<string, object> r = new Dictionary<string, object>(); r["ok"] = true; r["changed"] = Hash(xml) != S(b, "hash"); r["running"] = GameRunning();
            View(r, Apply(xml ?? Empty, Changes(b, g), g, prof), g); return Big(r);
        }
        const string Empty = "<ActionMaps>\n <ActionProfiles version=\"1\" optionsVersion=\"2\" rebindVersion=\"2\" profileName=\"default\">\n </ActionProfiles>\n</ActionMaps>\n";

        public static string SaveJson(string json) {
            Dictionary<string, object> b = Body(json);
            lock (BindsServer.SaveLock) {
                BindGame g = BindTools.Game(BindTools.Channel(S(b, "channel"))); bool prof = UseProfile(S(b, "source")); string path = FilePath(prof, g);
                if (!prof && GameRunning()) throw new ToolError("Close Star Citizen first: it writes its binds file when it exits and would undo this.");
                string xml = ReadXml(path); if (xml == null) throw new ToolError("The game hasn't saved a binds file yet. Start it once, then try again.");
                if (Hash(xml) != S(b, "hash")) throw new ToolError("The binds changed outside this page since it was opened, so nothing was saved. Reload to see them.");
                string next = Apply(xml, Changes(b, g), g, prof), why = prof ? BindsServer.SaveProfile(next) : SaveGame(path, g.Channel, next);
                if (why != null) throw new ToolError(why);
                Dictionary<string, object> r = new Dictionary<string, object>(); r["ok"] = true; r["hash"] = Hash(ReadXml(path)); return Js().Serialize(r);
            }
        }
        static string SaveGame(string path, string channel, string xml) {
            try {
                string dir = Path.Combine(BindsServer.Home(), ".backups", "saves"); Directory.CreateDirectory(dir);
                File.Copy(path, Path.Combine(dir, "actionmaps." + channel + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".xml"), false);
            } catch (Exception ex) { return "The old binds could not be backed up, so nothing was saved: " + ex.Message; }
            return BindsServer.WriteProfileAtomic(path, xml);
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
                Dictionary<string, object> all = Body(DevicesJson());
                foreach (KeyValuePair<string, object> k in Body(json)) if (k.Value == null) all.Remove(k.Key); else all[k.Key] = k.Value;
                string why = BindsServer.WriteProfileAtomic(Path.Combine(h, DevicesName), Js().Serialize(all)); if (why != null) throw new ToolError(why);
            }
            return "{\"ok\":true}";
        }
    }
}
