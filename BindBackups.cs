using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace StarMaster {
    // Every backup StarMaster makes of a binds or game settings file, in one folder the player can choose (the Bindings tab >
    // Keybinds). Nothing is left beside the game's own files any more.
    //   layout_ShadowHound.<time>.xml            the profile, before a save
    //   layout_ShadowHound.<where>.<time>.xml    a channel's or iCloud's copy of it, before it was replaced
    //   actionmaps.<channel>.<time>.xml          the binds the game uses
    //   attributes.<channel>.<time>.xml          the game's settings
    //   GraphicsSettings.<channel>.<time>.json   the renderer choice; not in the Restore list
    // The newest 50 of each kind are kept, and older ones for 30 days, then one per day, as far as there is room (Prune). "Older StarMaster backups" holds what was moved here
    // from elsewhere and is never cleaned up; its name is ours alone, since MoveTo takes that whole folder along.
    public static class BindBackups {
        public const int Keep = 50, KeepDays = 30;
        internal static int MaxFiles = 300; internal static long MaxBytes = 200L * 1024 * 1024;   // per kind and place
        public const string Profile = "layout_ShadowHound", Binds = "actionmaps", Settings = "attributes", Render = "GraphicsSettings", OldName = "Older StarMaster backups";
        public static Func<string> Root;   // the player's choice; null or empty = the default
        static readonly Regex Rx = new Regex(@"^(layout_ShadowHound|actionmaps|attributes|(?<json>GraphicsSettings))(?:\.([A-Za-z][\w-]*))?\.(\d{8}-\d{6})(-\d{3})?(-\d+)?(?(json)\.json|\.xml)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex GameSide = new Regex(@"^(actionmaps|attributes)\.starmaster-(\d{8}-\d{6})\.xml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public class Item { public string Path, Kind, Where; public DateTime When; }

        // Documents\StarMaster\Backups\Bindings
        public static string DefaultDir() { string h = BindsServer.Home(); return h == null ? null : Path.Combine(Path.GetDirectoryName(h.TrimEnd('\\')) ?? h, "Backups", "Bindings"); }
        public static string Dir() { string r = null; try { r = Root == null ? null : Root(); } catch { } return string.IsNullOrEmpty(r) ? DefaultDir() : r.Trim(); }

        // Copies a file here before it is changed and returns the copy. Throws when it can't: then the caller must not write.
        public static string Add(string path, string kind, string where) {
            string dir = Dir(); if (dir == null) throw new IOException("there is no backup folder");
            Directory.CreateDirectory(dir);
            string head = kind + (string.IsNullOrEmpty(where) ? "" : "." + where);
            Links.Check(dir); string bak = Free(Path.Combine(dir, head + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + (kind == Render ? ".json" : ".xml")));
            Links.Check(bak); File.Copy(path, bak, false);
            try { Prune(kind, where); } catch { }   // tidying up never fails a save
            return bak;
        }
        static string Free(string path) {
            string stem = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path)), ext = Path.GetExtension(path), p = path;
            for (int i = 2; File.Exists(p); i++) p = stem + "-" + i.ToString(CultureInfo.InvariantCulture) + ext;
            return p;
        }
        static void Prune(string kind, string where) {
            List<Item> l = All().FindAll(delegate (Item i) { return i.Kind == kind && string.Equals(i.Where, where ?? "", StringComparison.OrdinalIgnoreCase); });   // newest first
            Func<int, bool> last = delegate (int n) { return n == 0 || l[n - 1].When.Date != l[n].When.Date; }, first = delegate (int n) { return n == l.Count - 1 || l[n + 1].When.Date != l[n].When.Date; };   // of its day
            DateTime old = DateTime.Now.AddDays(-KeepDays); bool[] gone = new bool[l.Count], edge = new bool[l.Count]; long[] size = new long[l.Count]; long bytes = 0; int count = 0;
            for (int n = 0; n < l.Count; n++) {
                edge[n] = first(n) || last(n); gone[n] = n >= Keep && l[n].When < old && !last(n);
                if (!gone[n]) { size[n] = new FileInfo(l[n].Path).Length; bytes += size[n]; count++; }
            }
            // no room: many saves on one day must not push out what was there before them, so each day's first and last go after the rest
            foreach (bool edges in new[] { false, true }) for (int n = l.Count - 1; n >= 10 && (count > MaxFiles || bytes > MaxBytes); n--) if (!gone[n] && edge[n] == edges) { gone[n] = true; bytes -= size[n]; count--; }
            for (int n = 0; n < l.Count; n++) if (gone[n]) try { File.Delete(l[n].Path); } catch (Exception) { }   // the others still go
        }

        // what can be restored, newest first
        public static List<Item> List() { return All().FindAll(delegate (Item i) { return i.Kind != Render; }); }
        static List<Item> All() {
            List<Item> l = new List<Item>(); string dir = Dir(); if (dir == null || !Directory.Exists(dir)) return l;
            foreach (string f in Directory.GetFiles(dir)) {
                Match m = Rx.Match(Path.GetFileName(f)); if (!m.Success) continue;
                Item i = new Item(); i.Path = f; i.Where = m.Groups[2].Value;
                foreach (string k in new[] { Profile, Binds, Settings, Render }) if (string.Equals(k, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) i.Kind = k;
                if (!DateTime.TryParseExact(m.Groups[3].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out i.When)) continue;
                l.Add(i);
            }
            l.Sort(delegate (Item a, Item b) { int c = b.When.CompareTo(a.When); return c != 0 ? c : string.CompareOrdinal(Path.GetFileNameWithoutExtension(b.Path), Path.GetFileNameWithoutExtension(a.Path)); });
            return l;
        }

        // ---- choosing another folder ---------------------------------------------------------------
        static string Full(string p) { return Path.GetFullPath(p).TrimEnd('\\') + "\\"; }
        static bool Inside(string p, string dir) { return Full(p).StartsWith(Full(dir), StringComparison.OrdinalIgnoreCase); }
        // null = the folder can be used
        public static string Refuse(string dir, string scRoot) {
            try {
                if (!string.IsNullOrEmpty(scRoot) && Inside(dir, scRoot)) return "That folder is inside Star Citizen, where a repair or reinstall could delete it. Pick one somewhere else.";
                if (Inside(dir, Path.Combine(Dir(), OldName))) return "That folder is inside the current backup folder. Pick one somewhere else.";
                Directory.CreateDirectory(dir);
                string t = Path.Combine(dir, "starmaster-" + Guid.NewGuid().ToString("N") + ".tmp"); File.WriteAllText(t, ""); File.Delete(t);
                return null;
            } catch (Exception ex) { return "StarMaster can't write there: " + ex.Message; }
        }
        // Moves the backups, and only those, to another folder. Returns how many files could not be moved; they stay where they are.
        public static int MoveTo(string from, string to, out int moved) {
            moved = 0; int failed = 0; if (from == null || !Directory.Exists(from) || Full(from) == Full(to)) return 0;
            foreach (string f in Directory.GetFiles(from)) if (Rx.IsMatch(Path.GetFileName(f))) MoveFile(f, to, null, ref moved, ref failed);
            MoveTree(Path.Combine(from, OldName), Path.Combine(to, OldName), ref moved, ref failed);
            return failed;
        }
        static void MoveFile(string f, string dir, string name, ref int moved, ref int failed) {
            try { Links.Check(f); Links.Check(dir); Directory.CreateDirectory(dir); File.Move(f, Free(Path.Combine(dir, name ?? Path.GetFileName(f)))); moved++; } catch { failed++; }
        }
        static void MoveTree(string from, string to, ref int moved, ref int failed) {   // file by file: a folder can't be moved to another drive in one go
            if (!Directory.Exists(from)) return; if (Links.IsLink(from) || Links.IsLink(to)) { failed++; return; }
            foreach (string f in Directory.GetFiles(from)) MoveFile(f, to, null, ref moved, ref failed);
            foreach (string d in Directory.GetDirectories(from)) MoveTree(d, Path.Combine(to, Path.GetFileName(d)), ref moved, ref failed);
            try { if (Directory.GetFileSystemEntries(from).Length == 0) Directory.Delete(from); } catch { }
        }

        // ---- backups made before this folder existed (v204 and older) --------------------------------
        // Beside the game's files (<channel>\user\...\Profiles\default\*.starmaster-*.xml) and in the bindings folder's .backups\.
        public static int Collect(IEnumerable<string> channelDirs, out int moved) {
            moved = 0; int failed = 0; string dir = Dir(); if (dir == null) return 0;
            foreach (string c in channelDirs) {
                string p = Path.GetDirectoryName(Path.Combine(c, BindsServer.ActionMapsRel)); if (!Directory.Exists(p)) continue;
                foreach (string f in Directory.GetFiles(p, "*.starmaster-*.xml")) {
                    Match m = GameSide.Match(Path.GetFileName(f)); if (m.Success) MoveFile(f, dir, m.Groups[1].Value.ToLowerInvariant() + "." + Path.GetFileName(c) + "." + m.Groups[2].Value + ".xml", ref moved, ref failed);
                }
            }
            string old = Path.Combine(BindsServer.Home(), ".backups"), saves = Path.Combine(old, "saves");
            if (Directory.Exists(saves) && Links.Between(BindsServer.Home(), saves) == null) foreach (string f in Directory.GetFiles(saves)) if (Rx.IsMatch(Path.GetFileName(f))) MoveFile(f, dir, null, ref moved, ref failed);
            MoveTree(old, Path.Combine(dir, OldName, "editor"), ref moved, ref failed);
            return failed;
        }
    }
}
