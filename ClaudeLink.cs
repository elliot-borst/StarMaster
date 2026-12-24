using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace StarMaster {
    // v218: is StarMaster's MCP server added to the player's Claude apps? Only reads the apps' own files.
    // Desktop app: <data>\Claude Extensions\local.mcpb.<author>.starmaster\ (checked in its app.asar, 19.56994),
    // switched on or off in <data>\Claude Extensions Settings\<id>.json. Claude Code: mcpServers in .claude.json.
    public static class ClaudeLink {
        public enum State { No, Yes, Off, Unknown }
        public const string Exe = "StarMasterMcp.exe";

        internal static Func<Environment.SpecialFolder, string> Folder = Environment.GetFolderPath;   // the tests point it at a temp folder

        public static State Desktop() { return Desktop(DataDirs()); }
        public static State Code() {
            string home = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(home)) home = Folder(Environment.SpecialFolder.UserProfile);
            return Code(Path.Combine(home, ".claude.json"));
        }

        // The Store build's files can sit in its package folder instead of %APPDATA%
        static List<string> DataDirs() {
            List<string> d = new List<string>(); d.Add(Path.Combine(Folder(Environment.SpecialFolder.ApplicationData), "Claude"));
            try { foreach (string p in Directory.GetDirectories(Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Packages"), "Claude_*")) d.Add(Path.Combine(p, @"LocalCache\Roaming\Claude")); } catch { }
            return d;
        }
        public static State Desktop(IEnumerable<string> dataDirs) {
            State best = State.No;
            foreach (string d in dataDirs) {
                try {
                    string ext = Path.Combine(d, "Claude Extensions");
                    if (Directory.Exists(ext)) foreach (string e in Directory.GetDirectories(ext, "local.*.starmaster")) {
                        if (!File.Exists(Path.Combine(e, "manifest.json"))) continue;
                        string set = Path.Combine(d, "Claude Extensions Settings", Path.GetFileName(e) + ".json");
                        if (File.Exists(set) && Regex.IsMatch(Read(set), "\"isEnabled\"\\s*:\\s*false")) { if (best != State.Yes) best = State.Off; } else best = State.Yes;
                    }
                    string cfg = Path.Combine(d, "claude_desktop_config.json");   // added by hand
                    if (File.Exists(cfg) && Has(Parse(Read(cfg)))) best = State.Yes;
                } catch { if (best == State.No) best = State.Unknown; }
            }
            return best;
        }
        // Added for the whole user, which is what our command does. One project only doesn't count: it isn't there in the others
        public static State Code(string claudeJson) {
            try { return File.Exists(claudeJson) && Has(Parse(Read(claudeJson))) ? State.Yes : State.No; } catch { return State.Unknown; }
        }
        static bool Has(IDictionary<string, object> root) {
            object v; IDictionary<string, object> servers = root != null && root.TryGetValue("mcpServers", out v) ? v as IDictionary<string, object> : null;
            if (servers != null) foreach (object s in servers.Values) {
                IDictionary<string, object> one = s as IDictionary<string, object>; object c;
                if (one != null && one.TryGetValue("command", out c) && c is string && ((string)c).EndsWith(Exe, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        static IDictionary<string, object> Parse(string json) { JavaScriptSerializer j = new JavaScriptSerializer(); j.MaxJsonLength = int.MaxValue; j.RecursionLimit = 500; return j.DeserializeObject(json) as IDictionary<string, object>; }
        static string Read(string f) { using (FileStream s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (StreamReader r = new StreamReader(s)) return r.ReadToEnd(); }

        // The desktop app itself; null when it isn't installed (or is too old to have the alias)
        public static string DesktopExe() {
            string l = Folder(Environment.SpecialFolder.LocalApplicationData);
            foreach (string f in new[] { Path.Combine(l, @"Microsoft\WindowsApps\claude-desktop.exe"), Path.Combine(l, @"AnthropicClaude\claude.exe") })
                try { File.GetAttributes(f); return f; } catch { }   // File.Exists says no to a Store alias on some builds
            return null;
        }
    }
}
