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
    // NB (v97): the value -> label mappings below are EDUCATED GUESSES, not yet checked against the in-game menu.
    // The user will change settings one at a time in-game so we can record what each number means; fix the
    // Labels arrays here when that's done (the file keys themselves were read from a real LIVE profile).
    public enum GsKind { Seg, Choice, Toggle, Slider, Resolution }

    public class GsSetting {
        public string Key, Label, Tab, Group;
        public GsKind Kind;
        public string[] Values, Labels;          // Seg / Choice: file value -> shown label
        public double Min, Max, Step;            // Slider
        public string Unit;                      // Slider readout suffix
        public bool Quality;                     // part of the quality preset
    }

    public static class GameSettings {
        public const string Rel = @"user\client\0\Profiles\default\attributes.xml";
        public static readonly string[] Tabs = { "Display", "Upscaling", "Quality", "Effects" };
        static readonly string[] LevelVals = { "1", "2", "3", "4", "5" };
        public static readonly string[] LevelLabels = { "Low", "Medium", "High", "Very High", "Ultra" };

        static GsSetting Lvl(string key, string label, string tab, string group) {
            return new GsSetting { Key = key, Label = label, Tab = tab, Group = group, Kind = GsKind.Seg, Values = LevelVals, Labels = LevelLabels, Quality = true };
        }
        static List<GsSetting> catalog;
        public static List<GsSetting> Catalog() {
            if (catalog != null) return catalog;
            List<GsSetting> c = new List<GsSetting>();
            c.Add(new GsSetting { Key = "WindowMode", Label = "Window mode", Tab = "Display", Group = "Window", Kind = GsKind.Seg, Values = new[] { "0", "1", "2" }, Labels = new[] { "Windowed", "Fullscreen", "Borderless" } });
            c.Add(new GsSetting { Key = "Resolution", Label = "Resolution", Tab = "Display", Group = "Window", Kind = GsKind.Resolution });
            c.Add(new GsSetting { Key = "VSync", Label = "Vertical sync", Tab = "Display", Group = "Window", Kind = GsKind.Toggle });
            c.Add(new GsSetting { Key = "FOV", Label = "Field of view", Tab = "Display", Group = "View", Kind = GsKind.Slider, Min = 55, Max = 120, Step = 1, Unit = "°" });
            c.Add(new GsSetting { Key = "UpscalingTechnique", Label = "Technique", Tab = "Upscaling", Group = "Upscaler", Kind = GsKind.Seg, Values = new[] { "0", "1", "2" }, Labels = new[] { "Off", "FSR", "DLSS" } });
            c.Add(new GsSetting { Key = "UpscalingModel", Label = "DLSS model", Tab = "Upscaling", Group = "Upscaler", Kind = GsKind.Seg, Values = new[] { "0", "1" }, Labels = new[] { "CNN", "Transformer" } });
            c.Add(new GsSetting { Key = "Upscaling", Label = "Mode", Tab = "Upscaling", Group = "Upscaler", Kind = GsKind.Choice, Values = new[] { "0", "1", "2", "3", "4" }, Labels = new[] { "Ultra Performance", "Performance", "Balanced", "Quality", "DLAA (native)" } });
            c.Add(new GsSetting { Key = "Sharpening", Label = "Sharpening", Tab = "Upscaling", Group = "Image", Kind = GsKind.Slider, Min = 0, Max = 1, Step = 0.05, Unit = "" });
            c.Add(Lvl("SysSpec_ObjectDetail", "Object detail", "Quality", "World"));
            c.Add(Lvl("SysSpec_ObjectViewDistance", "View distance", "Quality", "World"));
            c.Add(Lvl("SysSpec_Shading", "Shading", "Quality", "World"));
            c.Add(Lvl("SysSpec_ShadowMaps", "Shadows", "Quality", "World"));
            c.Add(Lvl("SysSpec_ShadowScreenSpace", "Contact shadows", "Quality", "World"));
            c.Add(Lvl("SysSpec_PlanetVolumetricClouds", "Planet clouds", "Quality", "World"));
            c.Add(Lvl("SysSpec_GasCloud", "Gas clouds", "Quality", "World"));
            c.Add(Lvl("SysSpec_Fog", "Fog", "Quality", "World"));
            c.Add(Lvl("SysSpec_TextureQuality", "Texture quality", "Quality", "Textures"));
            c.Add(Lvl("SysSpec_TextureDetail", "Texture detail", "Quality", "Textures"));
            c.Add(Lvl("SysSpec_TextureFiltering", "Texture filtering", "Quality", "Textures"));
            c.Add(Lvl("SysSpec_TextureGround", "Ground textures", "Quality", "Textures"));
            c.Add(new GsSetting { Key = "MotionBlur", Label = "Motion blur", Tab = "Effects", Group = "Camera effects", Kind = GsKind.Toggle });
            c.Add(new GsSetting { Key = "FilmGrain", Label = "Film grain", Tab = "Effects", Group = "Camera effects", Kind = GsKind.Toggle });
            c.Add(new GsSetting { Key = "ChromaticAberration", Label = "Chromatic aberration", Tab = "Effects", Group = "Camera effects", Kind = GsKind.Toggle });
            c.Add(Lvl("SysSpec_Particles", "Particles", "Effects", "Effect quality"));
            c.Add(Lvl("SysSpec_PostProcessing", "Post-processing", "Effects", "Effect quality"));
            c.Add(Lvl("SysSpec_WaterSim", "Water simulation", "Effects", "Effect quality"));
            c.Add(Lvl("SysSpec_WaterCaustics", "Water caustics", "Effects", "Effect quality"));
            catalog = c; return c;
        }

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
        public static string Apply(string text, IDictionary<string, string> changes) {
            if (text == null) text = "";
            foreach (KeyValuePair<string, string> kv in changes) {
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
}
