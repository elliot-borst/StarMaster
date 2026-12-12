using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace StarMaster {
    // Star Citizen's in-game settings live in <root>\<channel>\user\client\0\Profiles\default\attributes.xml as
    // one <Attr name="X" value="Y"/> line each. Kept UI-free (like CVars.cs) so Tests.cs can cover it.
    //
    // v98: every mapping below was VERIFIED in-game with the user (2026-11-30) - they changed each setting in the
    // game's menu and we read the file. Labels and order follow the game's own Graphics menu. Facts that matter:
    //  - the game REMOVES a line when the value is its default (Default below), so a missing key = Default and
    //    StarMaster writes a default by removing the line too;
    //  - SysSpec levels are 1..5 = Low..Ultra, but not every setting has all five (MaxLevel);
    //  - FOV is stored as the VERTICAL angle; the menu shows the horizontal one (85..116 in the game).
    public enum GsKind { Seg, Toggle, Slider, Resolution, Fov }

    public class GsSetting {
        public string Key, Label, Tab, Group;
        public GsKind Kind;
        public string[] Values, Labels;          // Seg: file value -> shown label (a null value = not offered by the game)
        public double Min, Max, Step;            // Slider: SHOWN range (FOV: horizontal degrees)
        public double Scale = 1;                 // Slider: shown = stored * Scale (e.g. 0..1 shown as 0..100)
        public string Unit = "";
        public string Default;                   // the game's default value (line absent); null = unknown
        public bool Quality;                     // part of the quality preset
        public int MaxLevel;                     // quality levels the game offers (3, 4 or 5)
        public string OnlyIfKey, OnlyIfValue;    // row only shown when another setting has this value
    }

    // v101: keyboard binds in <root>\<channel>\user\client\0\Profiles\default\actionmaps.xml. That file only holds the
    // player's CHANGES from the game's default binds (the defaults live inside Data.p4k), as
    // <actionmap name=M><action name=A><rebind input="kb1_left"/></action></actionmap>. A blank input ("js2_ ") means
    // "unbound on that device". The game rewrites the file on exit, so only write it while the game is closed.
    public static class Keybinds {
        public const string Rel = @"user\client\0\Profiles\default\actionmaps.xml";
        public const string VisorMap = "player_input_optical_tracking", VisorAction = "hmd_lens_display_toggle";
        public const string VisorDefault = "left";   // the user's pick (2026-12-03)
        // v120: "Toggle all doors" has no default key; Insert is unbound everywhere in the game's defaultProfile.xml.
        // The action lives in two action maps (ships, ground vehicles) - bind both.
        public static readonly string[][] DoorsBinds = { new[] { "spaceship_general", "v_toggle_all_doors", "insert" }, new[] { "vehicle_general", "v_toggle_all_doors", "insert" } };
        // SC key names (kb1_<name>) and how we show them
        public static readonly string[] Keys = { "left", "up", "down", "insert", "home", "end", "pgup", "pgdn", "delete",
            "np_0", "np_1", "np_2", "np_3", "np_4", "np_5", "np_6", "np_7", "np_8", "np_9" };
        public static readonly string[] Labels = { "Left Arrow", "Up Arrow", "Down Arrow", "Insert", "Home", "End", "Page Up", "Page Down", "Delete",
            "Numpad 0", "Numpad 1", "Numpad 2", "Numpad 3", "Numpad 4", "Numpad 5", "Numpad 6", "Numpad 7", "Numpad 8", "Numpad 9" };
        public static string Label(string key) { int i = Array.IndexOf(Keys, key); return i >= 0 ? Labels[i] : key; }

        static System.Xml.XmlElement FindAction(System.Xml.XmlDocument doc, string map, string action, bool create) {
            System.Xml.XmlElement prof = doc.SelectSingleNode("/ActionMaps/ActionProfiles[@profileName='default']") as System.Xml.XmlElement;
            if (prof == null) prof = doc.SelectSingleNode("/ActionMaps/ActionProfiles") as System.Xml.XmlElement;
            if (prof == null) return null;
            System.Xml.XmlElement am = prof.SelectSingleNode("actionmap[@name='" + map + "']") as System.Xml.XmlElement;
            if (am == null) { if (!create) return null; am = doc.CreateElement("actionmap"); am.SetAttribute("name", map); prof.AppendChild(am); }
            System.Xml.XmlElement ac = am.SelectSingleNode("action[@name='" + action + "']") as System.Xml.XmlElement;
            if (ac == null) { if (!create) return null; ac = doc.CreateElement("action"); ac.SetAttribute("name", action); am.AppendChild(ac); }
            return ac;
        }
        static System.Xml.XmlDocument Load(string xml) { System.Xml.XmlDocument d = new System.Xml.XmlDocument { PreserveWhitespace = true }; d.LoadXml(xml); return d; }

        // the keyboard key bound in the file (null = none written there, i.e. the game's default applies)
        public static string GetKb(string xml, string map, string action) {
            System.Xml.XmlElement ac = FindAction(Load(xml), map, action, false);
            if (ac == null) return null;
            foreach (System.Xml.XmlNode n in ac.SelectNodes("rebind")) {
                string inp = ((System.Xml.XmlElement)n).GetAttribute("input");
                if (inp.StartsWith("kb", StringComparison.OrdinalIgnoreCase)) { int u = inp.IndexOf('_'); string k = u >= 0 ? inp.Substring(u + 1).Trim() : ""; return k.Length > 0 ? k : null; }
            }
            return null;
        }
        // binds (or with key == null, removes) the keyboard key for an action; every other byte of the file is kept
        public static string SetKb(string xml, string map, string action, string key) {
            System.Xml.XmlDocument doc = Load(xml);
            System.Xml.XmlElement ac = FindAction(doc, map, action, key != null);
            if (ac == null) return xml;
            System.Xml.XmlElement kb = null;
            foreach (System.Xml.XmlNode n in ac.SelectNodes("rebind")) if (((System.Xml.XmlElement)n).GetAttribute("input").StartsWith("kb", StringComparison.OrdinalIgnoreCase)) { kb = (System.Xml.XmlElement)n; break; }
            if (key == null) { if (kb != null) ac.RemoveChild(kb); }
            else if (kb != null) kb.SetAttribute("input", "kb1_" + key);
            else { kb = doc.CreateElement("rebind"); kb.SetAttribute("input", "kb1_" + key); ac.AppendChild(kb); }
            return doc.OuterXml;
        }
    }

    // v103: the game's local telemetry service (gRPC, off by default) - what live HUD / second-screen tools read.
    // Needs BOTH user.cfg CVars (per channel) AND the per-user environment variable GRPC_CLIENT_SERVER_ENABLED=true,
    // and the RSI Launcher fully restarted so the game inherits the variable. (Source: the AuxHUD README, 2026-12.)
    public static class Telemetry {
        public static readonly string[] CVarNames = { "grpc.client.server.enabled", "server.game.telemetry.enabled" };
        public const string EnvVar = "GRPC_CLIENT_SERVER_ENABLED";
        public static bool CfgOn(string cfgText) {
            foreach (string n in CVarNames) { int v; if (!CVars.TryRead(cfgText, n, out v) || v != 1) return false; }
            return true;
        }
        public static string SetCfg(string cfgText, bool on) {
            foreach (string n in CVarNames) cfgText = CVars.Merge(cfgText, n, on ? 1 : 0);
            return cfgText;
        }
        public static bool EnvOn() {
            try { string v = Environment.GetEnvironmentVariable(EnvVar, EnvironmentVariableTarget.User); return v != null && v.Trim().ToLowerInvariant() == "true"; } catch { return false; }
        }
        // off removes the variable rather than writing "false"
        public static void SetEnv(bool on) { Environment.SetEnvironmentVariable(EnvVar, on ? "true" : null, EnvironmentVariableTarget.User); }
    }

    public static class GameSettings {
        public const string Rel = @"user\client\0\Profiles\default\attributes.xml";
        public static readonly string[] Tabs = { "Display", "Upscaling", "Quality", "Effects" };
        public static readonly string[] LevelLabels = { "Low", "Medium", "High", "Very High", "Ultra" };

        static GsSetting Lvl(string key, string label, string tab, string group, int max) {
            string[] vals = new string[5]; string[] lbls = (string[])LevelLabels.Clone();
            for (int i = 0; i < 5; i++) vals[i] = i < max ? (i + 1).ToString() : null;
            return new GsSetting { Key = key, Label = label, Tab = tab, Group = group, Kind = GsKind.Seg, Values = vals, Labels = lbls, Quality = true, MaxLevel = max };
        }
        static List<GsSetting> catalog;
        public static List<GsSetting> Catalog() {
            if (catalog != null) return catalog;
            List<GsSetting> c = new List<GsSetting>();
            c.Add(new GsSetting { Key = "Resolution", Label = "Resolution", Tab = "Display", Group = "Window", Kind = GsKind.Resolution });
            c.Add(new GsSetting { Key = "WindowMode", Label = "Window Mode", Tab = "Display", Group = "Window", Kind = GsKind.Seg, Values = new[] { "0", "1", "2" }, Labels = new[] { "Windowed", "Borderless", "Fullscreen" }, Default = "0" });
            c.Add(new GsSetting { Key = "VSync", Label = "VSync", Tab = "Display", Group = "Window", Kind = GsKind.Toggle, Default = "1" });
            c.Add(new GsSetting { Key = "FOV", Label = "Field Of View", Tab = "Display", Group = "View", Kind = GsKind.Fov, Min = 85, Max = 116, Step = 1 });
            c.Add(new GsSetting { Key = "AspectModifier", Label = "Visor and Lens Aspect Modifier", Tab = "Display", Group = "View", Kind = GsKind.Slider, Min = 0, Max = 100, Step = 1, Scale = 100 });
            c.Add(new GsSetting { Key = "Upscaling", Label = "Upscaling", Tab = "Upscaling", Group = "Upscaler", Kind = GsKind.Seg, Values = new[] { "0", "2", "3", "4" }, Labels = new[] { "Native AA", "Quality (66%)", "Balanced (57%)", "Performance (50%)" }, Default = "0" });
            c.Add(new GsSetting { Key = "UpscalingTechnique", Label = "Upscaling Technique", Tab = "Upscaling", Group = "Upscaler", Kind = GsKind.Seg, Values = new[] { "0", "1", "2" }, Labels = new[] { "CIG TSR", "AMD FSR", "NVidia DLSS/DLAA" }, Default = "0" });
            c.Add(new GsSetting { Key = "UpscalingModel", Label = "Upscaling Model", Tab = "Upscaling", Group = "Upscaler", Kind = GsKind.Seg, Values = new[] { "0", "1" }, Labels = new[] { "Convolutional Neural Network", "Transformer" }, Default = "0", OnlyIfKey = "UpscalingTechnique", OnlyIfValue = "2" });
            c.Add(Lvl("SysSpec_ObjectDetail", "Object Detail", "Quality", "World", 5));
            c.Add(Lvl("SysSpec_ObjectViewDistance", "Object View Distance", "Quality", "World", 5));
            c.Add(Lvl("SysSpec_ShadowMaps", "Shadow Maps", "Quality", "World", 5));
            c.Add(Lvl("SysSpec_ShadowScreenSpace", "Screen Space Shadows", "Quality", "World", 4));
            GsSetting clouds = Lvl("SysSpec_PlanetVolumetricClouds", "Planet Volumetric Clouds", "Quality", "World", 5);
            clouds.Labels[4] = "Photo Mode"; c.Add(clouds);
            c.Add(Lvl("SysSpec_GasCloud", "Gas Clouds", "Quality", "World", 4));
            c.Add(Lvl("SysSpec_Fog", "Fog", "Quality", "World", 5));
            c.Add(Lvl("SysSpec_TextureQuality", "Textures Quality", "Quality", "Textures & shaders", 5));
            c.Add(Lvl("SysSpec_TextureDetail", "Detail Textures", "Quality", "Textures & shaders", 3));
            GsSetting ground = Lvl("SysSpec_TextureGround", "Ground Textures", "Quality", "Textures & shaders", 3);
            ground.Values[1] = null; c.Add(ground);   // the game offers only Low (1) and High (3) - no Medium
            c.Add(Lvl("SysSpec_TextureFiltering", "Texture Filtering", "Quality", "Textures & shaders", 3));
            c.Add(Lvl("SysSpec_Shading", "Shader Quality", "Quality", "Textures & shaders", 4));
            c.Add(new GsSetting { Key = "MotionBlur", Label = "Motion Blur", Tab = "Effects", Group = "Camera effects", Kind = GsKind.Toggle });
            c.Add(new GsSetting { Key = "Sharpening", Label = "Sharpening", Tab = "Effects", Group = "Camera effects", Kind = GsKind.Slider, Min = 0, Max = 100, Step = 1, Scale = 100 });   // v99: with the image effects, as in the game menu
            c.Add(new GsSetting { Key = "ChromaticAberration", Label = "Chromatic Aberration", Tab = "Effects", Group = "Camera effects", Kind = GsKind.Slider, Min = 0, Max = 100, Step = 1, Scale = 100 });
            c.Add(new GsSetting { Key = "FilmGrain", Label = "Film Grain", Tab = "Effects", Group = "Camera effects", Kind = GsKind.Toggle });
            c.Add(Lvl("SysSpec_WaterCaustics", "Water Caustics", "Effects", "Effect quality", 4));
            c.Add(Lvl("SysSpec_WaterSim", "Water Simulation", "Effects", "Effect quality", 4));
            c.Add(Lvl("SysSpec_PostProcessing", "Post Effects", "Effects", "Effect quality", 4));
            c.Add(Lvl("SysSpec_VideoComms", "Video Comms", "Effects", "Effect quality", 4));
            catalog = c; return c;
        }
        // the value a quality preset gives a setting: the preset's level, or the nearest lower level the game offers
        // for it (Shader Quality tops out at Very High; Ground Textures has no Medium), else its lowest
        public static string PresetValue(GsSetting s, int level) {
            for (int i = Math.Min(level, s.Values.Length); i >= 1; i--) if (s.Values[i - 1] != null) return s.Values[i - 1];
            foreach (string v in s.Values) if (v != null) return v;
            return null;
        }
        public static GsSetting Find(string key) { foreach (GsSetting s in Catalog()) if (string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)) return s; return null; }

        // FOV: the file holds the vertical angle; the game's slider shows the horizontal one for the window's aspect
        public static double FovHorizontal(double vertical, double aspect) { return 2 * Math.Atan(Math.Tan(vertical / 2 * Math.PI / 180) * aspect) * 180 / Math.PI; }
        public static double FovVertical(double horizontal, double aspect) { return 2 * Math.Atan(Math.Tan(horizontal / 2 * Math.PI / 180) / aspect) * 180 / Math.PI; }

        // ---- attributes.xml line ops ----
        static Regex AttrRx(string name) {
            return new Regex("<Attr\\s+name=\"" + Regex.Escape(name) + "\"\\s+value=\"([^\"]*)\"", RegexOptions.IgnoreCase);
        }
        // every <Attr name value> pair in the file
        public static Dictionary<string, string> ReadAll(string text) {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (text == null) return d;
            foreach (Match m in Regex.Matches(text, "<Attr\\s+name=\"([^\"]+)\"\\s+value=\"([^\"]*)\"", RegexOptions.IgnoreCase))
                d[m.Groups[1].Value] = Unescape(m.Groups[2].Value);
            return d;
        }
        // Writes each change: replaces the value in place (every other byte of the file kept), or adds a new
        // <Attr> line before </Attributes> when the key isn't in the file yet. Returns the new text.
        // A null value REMOVES the line - that's how the game itself stores a default.
        public static string Apply(string text, IDictionary<string, string> changes) {
            if (text == null) text = "";
            foreach (KeyValuePair<string, string> kv in changes) {
                if (kv.Value == null) {
                    text = new Regex("[ \\t]*<Attr\\s+name=\"" + Regex.Escape(kv.Key) + "\"\\s+value=\"[^\"]*\"\\s*/>[ \\t]*\\r?\\n?", RegexOptions.IgnoreCase).Replace(text, "", 1);
                    continue;
                }
                string val = Escape(kv.Value);
                Regex rx = AttrRx(kv.Key);
                if (rx.IsMatch(text)) {
                    text = rx.Replace(text, delegate (Match m) {
                        Group g = m.Groups[1];
                        return m.Value.Substring(0, g.Index - m.Index) + val + m.Value.Substring(g.Index - m.Index + g.Length);
                    }, 1);
                } else {
                    string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                    string line = " <Attr name=\"" + kv.Key + "\" value=\"" + val + "\"/>" + nl;
                    int end = text.LastIndexOf("</Attributes>", StringComparison.OrdinalIgnoreCase);
                    text = end >= 0 ? text.Substring(0, end) + line + text.Substring(end) : text + line;
                }
            }
            return text;
        }
        static string Escape(string v) { return (v ?? "").Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;"); }
        static string Unescape(string v) { return v.Replace("&quot;", "\"").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&"); }

        // numbers as the game writes them: invariant culture, no trailing zeros
        public static string Num(double v) { return Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture); }
        public static double ParseNum(string s, double fallback) {
            double d; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
        }
        // index of a file value in a setting's Values (-1 if unknown, e.g. a level we have no label for)
        public static int IndexOf(GsSetting s, string v) {
            if (s.Values == null) return -1;
            for (int i = 0; i < s.Values.Length; i++) if (s.Values[i] == v) return i;
            return -1;
        }
        // keeps the newest `keep` backups next to the file
        public static string Backup(string path, int keep) {
            string dir = Path.GetDirectoryName(path);
            string bak = Path.Combine(dir, "attributes.starmaster-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".xml");
            File.Copy(path, bak, true);
            try {
                string[] old = Directory.GetFiles(dir, "attributes.starmaster-*.xml");
                Array.Sort(old, StringComparer.Ordinal);
                for (int i = 0; i < old.Length - keep; i++) File.Delete(old[i]);
            } catch { }
            return bak;
        }
    }

    // v141: real weapon / missile names for the second screen. The telemetry only sends the item's class + instance id
    // (ESPR_BallisticCannon_S4_974832380122); the game's own name is the item_Name<class> line in
    // <channel>\data\Localization\english\global.ini (ESPR_BallisticCannon_S4 = "Deadbolt IV Cannon").
    public static class ItemNames {
        static readonly Regex Inst = new Regex(@"_\d{6,}$");
        public static string ClassOf(string name) { return name == null ? "" : Inst.Replace(name.Trim(), ""); }
        // item_Name<class>=<name> lines -> class -> name (case-insensitive; a ",P" key suffix is ignored; first wins)
        public static Dictionary<string, string> Parse(string ini) {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (ini == null) return d;
            foreach (string raw in ini.Split('\n')) {
                string l = raw.TrimEnd('\r');
                if (!l.StartsWith("item_Name", StringComparison.Ordinal)) continue;
                int eq = l.IndexOf('='); if (eq < 10) continue;
                string k = l.Substring(9, eq - 9).Trim(); int c = k.IndexOf(','); if (c >= 0) k = k.Substring(0, c);
                string v = l.Substring(eq + 1).Trim();
                if (k.Length == 0 || v.Length == 0 || d.ContainsKey(k)) continue;
                d[k] = v;
            }
            return d;
        }
        public static string Find(Dictionary<string, string> d, string name) {
            string v; return d != null && d.TryGetValue(ClassOf(name), out v) ? v : null;
        }
    }

    // v119: the second screen's Controls buttons. Each one is a game action; the key comes from the player's
    // actionmaps.xml (their rebinds) or, if they never rebound it, the game's default. Defaults + action-map names were
    // read from Data\Libs\Config\defaultProfile.xml inside LIVE's Data.p4k (4.x, 2026-12-08).
    public class RemoteAction {
        public string Id, Label, Map, Action, Default; public int HoldMs;
        public RemoteAction(string id, string label, string map, string action, string def, int holdMs) { Id = id; Label = label; Map = map; Action = action; Default = def; HoldMs = holdMs; }
    }
    public static class RemoteKeys {
        // tap = released within 0.25 s, press = on press, delayed_press = held > 0.25 s (the game's ActivationModes)
        public static readonly RemoteAction[] Catalog = {
            new RemoteAction("gear", "Landing gear", "spaceship_movement", "v_toggle_landing_system", "n", 80),          // tap
            new RemoteAction("vtol", "VTOL", VtolTrack.Map, "v_vtol_toggle", "k", 80),                                  // v151
            new RemoteAction("lights", "Lights", "lights_controller", "v_lights", "l", 80),                               // press
            new RemoteAction("doors", "Doors", "spaceship_general", "v_toggle_all_doors", "", 80),                        // press, no default key
            new RemoteAction("mode", "NAV / SCM mode", "spaceship_movement", "v_master_mode_cycle_long", "b", 500),       // delayed_press
            new RemoteAction("lamp", "Light amplification", "seat_general", "v_light_amplification_toggle", "ralt+l", 80), // tap
            new RemoteAction("decoy", "Decoy", "spaceship_defensive", "v_weapon_countermeasure_decoy_launch", "h", 80),   // short press = one decoy
            new RemoteAction("noise", "Noise", "spaceship_defensive", "v_weapon_countermeasure_noise_launch", "j", 80),   // press
            new RemoteAction("visor", "Visor HUD", Keybinds.VisorMap, Keybinds.VisorAction, "", 80),                     // press, no default key
            new RemoteAction("flashlight", "Flashlight", "player", "toggle_flashlight", "t", 80),                         // press
            new RemoteAction("helmet", "Helmet on / off", "player", "toggleEquipHelmet", "ralt+h", 80),                    // tap
        };
        public static RemoteAction Find(string id) { foreach (RemoteAction a in Catalog) if (a.Id == id) return a; return null; }

        // the key the game will react to: the player's rebind if any ("" = they cleared it), else the default
        public static string KeyFor(RemoteAction a, string actionmapsXml) {
            if (!string.IsNullOrEmpty(actionmapsXml)) {
                try {
                    System.Xml.XmlDocument d = new System.Xml.XmlDocument(); d.LoadXml(actionmapsXml);
                    System.Xml.XmlElement prof = d.SelectSingleNode("/ActionMaps/ActionProfiles[@profileName='default']") as System.Xml.XmlElement;
                    if (prof == null) prof = d.SelectSingleNode("/ActionMaps/ActionProfiles") as System.Xml.XmlElement;
                    System.Xml.XmlElement ac = prof == null ? null : prof.SelectSingleNode("actionmap[@name='" + a.Map + "']/action[@name='" + a.Action + "']") as System.Xml.XmlElement;
                    if (ac != null) foreach (System.Xml.XmlNode n in ac.SelectNodes("rebind")) {
                        string inp = ((System.Xml.XmlElement)n).GetAttribute("input");
                        if (inp.StartsWith("kb", StringComparison.OrdinalIgnoreCase)) { int u = inp.IndexOf('_'); return u >= 0 ? inp.Substring(u + 1).Trim() : ""; }
                    }
                } catch { }
            }
            return a.Default;
        }

        // v130: a Star Citizen key name as a person reads it: "ralt+l" -> "R Alt + L", "np_4" -> "Num 4", "pgup" -> "Page Up"
        public static string Pretty(string sc) {
            if (string.IsNullOrEmpty(sc) || sc.Trim().Length == 0) return "";
            List<string> o = new List<string>();
            foreach (string raw in sc.Trim().ToLowerInvariant().Split('+')) {
                string k = raw.Trim(), t;
                switch (k) {
                    case "lalt": t = "L Alt"; break; case "ralt": t = "R Alt"; break;
                    case "lshift": t = "L Shift"; break; case "rshift": t = "R Shift"; break;
                    case "lctrl": t = "L Ctrl"; break; case "rctrl": t = "R Ctrl"; break;
                    case "pgup": t = "Page Up"; break; case "pgdn": t = "Page Down"; break;
                    case "lbracket": t = "["; break; case "rbracket": t = "]"; break;
                    case "np_add": t = "Num +"; break; case "np_subtract": t = "Num -"; break; case "np_multiply": t = "Num *"; break;
                    case "np_divide": t = "Num /"; break; case "np_period": t = "Num ."; break; case "np_enter": t = "Num Enter"; break;
                    default:
                        if (k.StartsWith("np_")) t = "Num " + k.Substring(3);
                        else if (k.Length <= 3) t = k.ToUpperInvariant();
                        else t = char.ToUpperInvariant(k[0]) + k.Substring(1);
                        break;
                }
                o.Add(t);
            }
            return string.Join(" + ", o.ToArray());
        }

        // a Star Citizen key name ("n", "ralt+l", "lalt+x", "left", "np_4", "f5") -> virtual keys: modifiers..., key.
        // null = nothing we can press (unbound, a mouse button, an unknown name)
        public static byte[] Parse(string sc) {
            if (string.IsNullOrEmpty(sc)) return null;
            string[] parts = sc.Trim().ToLowerInvariant().Split('+');
            List<byte> keys = new List<byte>();
            for (int i = 0; i < parts.Length; i++) {
                string k = parts[i].Trim(); byte v = 0;
                switch (k) {
                    case "lalt": v = 0xA4; break; case "ralt": v = 0xA5; break;
                    case "lshift": v = 0xA0; break; case "rshift": v = 0xA1; break;
                    case "lctrl": v = 0xA2; break; case "rctrl": v = 0xA3; break;
                    case "left": v = 0x25; break; case "up": v = 0x26; break; case "right": v = 0x27; break; case "down": v = 0x28; break;
                    case "insert": v = 0x2D; break; case "delete": v = 0x2E; break; case "home": v = 0x24; break; case "end": v = 0x23; break;
                    case "pgup": v = 0x21; break; case "pgdn": v = 0x22; break;
                    case "space": v = 0x20; break; case "enter": v = 0x0D; break; case "tab": v = 0x09; break; case "backspace": v = 0x08; break;
                    case "minus": v = 0xBD; break; case "equals": v = 0xBB; break; case "comma": v = 0xBC; break; case "period": v = 0xBE; break;
                    case "slash": v = 0xBF; break; case "semicolon": v = 0xBA; break; case "apostrophe": v = 0xDE; break; case "backslash": v = 0xDC; break;
                    case "lbracket": v = 0xDB; break; case "rbracket": v = 0xDD; break; case "grave": v = 0xC0; break;
                    case "np_multiply": v = 0x6A; break; case "np_add": v = 0x6B; break; case "np_subtract": v = 0x6D; break; case "np_period": v = 0x6E; break; case "np_divide": v = 0x6F; break;
                    default:
                        if (k.Length == 1 && ((k[0] >= 'a' && k[0] <= 'z') || (k[0] >= '0' && k[0] <= '9'))) v = (byte)char.ToUpperInvariant(k[0]);
                        else if (k.StartsWith("np_") && k.Length == 4 && char.IsDigit(k[3])) v = (byte)(0x60 + (k[3] - '0'));
                        else if (k.Length >= 2 && k.Length <= 3 && k[0] == 'f') { int f; if (int.TryParse(k.Substring(1), out f) && f >= 1 && f <= 12) v = (byte)(0x6F + f); }
                        break;
                }
                if (v == 0) return null;
                keys.Add(v);
            }
            // the last part is the key; everything before it must be a modifier
            for (int i = 0; i < keys.Count - 1; i++) if (keys[i] < 0xA0 || keys[i] > 0xA5) return null;
            return keys.ToArray();
        }
    }

    // v151: the game sends no usable VTOL state for some ships (the RSI Galaxy always reports DEPLOYED), so StarMaster
    // follows the player's own VTOL binds instead: keyboard key and joystick buttons from actionmaps.xml.
    public sealed class VtolBind {
        public string Action;   // v_vtol_toggle / v_vtol_on / v_vtol_off
        public string Key;      // keyboard combo in SC form ("k", "lalt+k"), or null
        public int Stick;       // SC joystick instance (js1 = 1), 0 when this is a keyboard bind
        public int Button;      // 1-based joystick button
    }
    public static class VtolTrack {
        public const string Map = "spaceship_movement";
        public static readonly string[] Actions = { "v_vtol_toggle", "v_vtol_on", "v_vtol_off" };
        // the game's default keyboard binds (from defaultProfile.xml): only the toggle has one
        public static string DefaultKey(string action) { return action == "v_vtol_toggle" ? "k" : ""; }

        public static List<VtolBind> Binds(string actionmapsXml) {
            List<VtolBind> o = new List<VtolBind>();
            System.Xml.XmlElement prof = null;
            if (!string.IsNullOrEmpty(actionmapsXml)) {
                try {
                    System.Xml.XmlDocument d = new System.Xml.XmlDocument(); d.LoadXml(actionmapsXml);
                    prof = d.SelectSingleNode("/ActionMaps/ActionProfiles[@profileName='default']") as System.Xml.XmlElement;
                    if (prof == null) prof = d.SelectSingleNode("/ActionMaps/ActionProfiles") as System.Xml.XmlElement;
                } catch { prof = null; }
            }
            foreach (string act in Actions) {
                string key = null; bool kbSeen = false;
                System.Xml.XmlElement ac = prof == null ? null : prof.SelectSingleNode("actionmap[@name='" + Map + "']/action[@name='" + act + "']") as System.Xml.XmlElement;
                if (ac != null) foreach (System.Xml.XmlNode n in ac.SelectNodes("rebind")) {
                    string inp = ((System.Xml.XmlElement)n).GetAttribute("input").Trim();
                    int u = inp.IndexOf('_'); if (u < 0) continue;
                    string dev = inp.Substring(0, u).ToLowerInvariant(), rest = inp.Substring(u + 1).Trim().ToLowerInvariant();
                    if (dev.StartsWith("kb")) { if (!kbSeen) { kbSeen = true; key = rest; } }
                    else if (dev.StartsWith("js") && rest.StartsWith("button")) {
                        int js, b;
                        if (int.TryParse(dev.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out js) &&
                            int.TryParse(rest.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out b) && js > 0 && b > 0)
                            o.Add(new VtolBind { Action = act, Stick = js, Button = b });
                    }
                }
                if (!kbSeen) key = DefaultKey(act);
                if (!string.IsNullOrEmpty(key)) o.Add(new VtolBind { Action = act, Key = key });
            }
            return o;
        }

        // SC joystick instance -> {vendor id, product id}, from <options type="joystick" instance="1" Product="... {02011D23-...}">
        // (the GUID's first group is PID (high 4 hex) + VID (low 4 hex))
        public static Dictionary<int, int[]> Sticks(string actionmapsXml) {
            Dictionary<int, int[]> o = new Dictionary<int, int[]>();
            if (string.IsNullOrEmpty(actionmapsXml)) return o;
            foreach (Match m in Regex.Matches(actionmapsXml, "<options\\s+type=\"joystick\"\\s+instance=\"(\\d+)\"\\s+Product=\"[^\"]*\\{([0-9A-Fa-f]{8})-")) {
                int inst = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                uint g = uint.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (!o.ContainsKey(inst)) o[inst] = new[] { (int)(g & 0xFFFF), (int)(g >> 16) };
            }
            return o;
        }

        public static bool Apply(bool on, string action) {
            if (action == "v_vtol_on") return true;
            if (action == "v_vtol_off") return false;
            return !on;
        }
    }
}