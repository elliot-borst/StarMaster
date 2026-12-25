using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace StarMaster {
    // bind-changes.log in the bindings folder: one row for every bind that changed, whoever changed it, so a player or their Claude can
    // see what a button used to do and put it back.
    //   2026-12-23 21:40:12 | LIVE | Landing System (Toggle) (Flight) | js1_button5 [tap] -> js1_button9 [tap] | by Claude | spaceship_movement:v_toggle_landing_system
    // It compares the game's file with the copy it kept from last time (.applied\seen-<channel>.xml), so binds changed in the game's own
    // menu are found too. Logging never stops a save: when it fails, the next Note catches up.
    public static class BindLog {
        public const string FileName = "bind-changes.log", InGame = "in the game or by hand", ByEditor = "in the editor", ByClaude = "by Claude", ByStarMaster = "by StarMaster", Restored = "backup restored";
        const string OldBackup = "from an old backup", OldName = "bind-changes.old.log";
        internal static int MaxLog = 2 * 1024 * 1024;   // about 10,000 rows; then it becomes the old log, replacing the one before
        const int MaxRow = 2000;
        static readonly Regex When = new Regex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}\z", RegexOptions.CultureInvariant);
        static readonly object gate = new object();
        public static string PathOf() { string h = BindsServer.Home(); return h == null ? null : Path.Combine(h, FileName); }

        // Call before writing a channel's binds (who = InGame) and again after (who = whoever wrote).
        public static void Note(string channel, string who) {
            try {
                lock (gate) {
                    string f = Path.Combine(BindTools.FolderOf(channel), BindsServer.ActionMapsRel), seen = Path.Combine(BindsServer.Home(), ".applied", "seen-" + channel + ".xml"); if (!File.Exists(f)) return;
                    string now = BindsServer.ReadFile(f), was = File.Exists(seen) ? BindsServer.ReadFile(seen) : null; if (string.IsNullOrEmpty(now) || now == was) return;
                    BindGame g = BindTools.Game(channel); List<string> rows = new List<string>();
                    PlayerBinds.Read(now, g);   // a half-written file throws here and is never kept
                    if (was != null) try { PlayerBinds.Read(was, g); } catch (Exception) { BindsServer.WriteProfileAtomic(seen, now); return; }
                    if (was != null) Rows(rows, g, channel, was, now, File.GetLastWriteTime(f), who);
                    else if (!File.Exists(seen)) {   // the first time: what the backups still know
                        List<BindBackups.Item> old = BindBackups.List().FindAll(delegate (BindBackups.Item i) { return i.Kind == BindBackups.Binds && string.Equals(i.Where, channel, StringComparison.OrdinalIgnoreCase); }); old.Reverse();
                        for (int i = 0; i < old.Count; i++) { string a = BindsServer.ReadFile(old[i].Path), b = i + 1 < old.Count ? BindsServer.ReadFile(old[i + 1].Path) : now; if (a != null && b != null && a != b) try { Rows(rows, g, channel, a, b, old[i].When, OldBackup); } catch (Exception) { } }
                    } else return;
                    if (BindsServer.WriteProfileAtomic(seen, now) != null) return;   // else the same rows would be added again every minute
                    try { Append(rows); } catch (Exception) { if (was != null) BindsServer.WriteProfileAtomic(seen, was); else File.Delete(seen); }
                }
            } catch (Exception) { }
        }
        public static void NoteAll() { try { foreach (string c in BindTools.Channels()) lock (BindsServer.SaveLock) Note(c, InGame); } catch (Exception) { } }
        // A change that only reached the profile, because the game was open
        public static void Profile(BindGame g, string was, string now, string who) {
            try { lock (gate) { List<string> rows = new List<string>(); Rows(rows, g, "profile", was, now, DateTime.Now, who); Append(rows); } } catch (Exception) { }
        }

        static void Rows(List<string> rows, BindGame g, string where, string was, string now, DateTime when, string who) {
            PlayerBinds x = PlayerBinds.Read(was, g), y = PlayerBinds.Read(now, g);
            foreach (BindAction a in g.Actions) {
                string p = BindTools.Ways(g, x, a), q = BindTools.Ways(g, y, a); if (p == q) continue;
                rows.Add(string.Join(" | ", new[] { when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), BindText.Clean(where, 40), BindText.Clean(BindTools.Name(g, a), 200), BindText.Clean(p, 500) + " -> " + BindText.Clean(q, 500), who, BindText.Clean(a.Section + ":" + a.Name, 170) }));
            }
        }
        static void Append(List<string> rows) {
            if (rows.Count == 0) return; string f = PathOf(); Directory.CreateDirectory(Path.GetDirectoryName(f));
            string old = Path.Combine(Path.GetDirectoryName(f), OldName); Links.Check(f); Links.Check(old);
            if (File.Exists(f) && new FileInfo(f).Length > MaxLog) { File.Delete(old); File.Move(f, old); }
            using (FileStream s = new FileStream(f, FileMode.Append, FileAccess.Write, FileShare.Read)) { byte[] b = new UTF8Encoding(false).GetBytes(string.Join("\r\n", rows.ToArray()) + "\r\n"); s.Write(b, 0, b.Length); }
        }

        // The rows of one file, at most its last MaxLog bytes and a bit. Only what Rows could have written: the file can be edited, and older versions let more into it
        static void Load(List<string> rows, string f) {
            if (!File.Exists(f)) return; string text;
            using (FileStream s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                long max = MaxLog + 1024 * 1024; bool cut = s.Length > max; if (cut) s.Seek(-max, SeekOrigin.End);
                using (StreamReader r = new StreamReader(s, Encoding.UTF8)) { if (cut) r.ReadLine(); text = r.ReadToEnd(); }
            }
            string latest = DateTime.Now.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            foreach (string line in text.Split('\n')) {
                string l = line.TrimEnd('\r'); if (l.Length > MaxRow) continue; string[] p = l.Split(new[] { " | " }, StringSplitOptions.None);
                if (p.Length != 6 || !When.IsMatch(p[0]) || string.CompareOrdinal(p[0], latest) > 0 || Array.IndexOf(Who, p[4]) < 0) continue;
                for (int i = 0; i < p.Length; i++) p[i] = BindText.Clean(p[i], 1100); rows.Add(string.Join(" | ", p));
            }
        }
        static readonly string[] Who = { InGame, ByEditor, ByClaude, ByStarMaster, Restored, OldBackup };

        // For Claude: newest first, rows with every word
        public static string Find(string query, string channel, int max) {
            NoteAll(); string f = PathOf(); if (f == null || !File.Exists(f)) return "No bind changes are logged yet. The log starts with the next change.";
            string[] words = (query ?? "").ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries); if (max < 1 || max > 200) max = 40;
            List<string> all = new List<string>(); lock (gate) { Load(all, Path.Combine(Path.GetDirectoryName(f), OldName)); Load(all, f); }
            int[] at = new int[all.Count]; for (int i = 0; i < at.Length; i++) at[i] = i;   // by time: the first run writes one version's old rows after the other's
            Array.Sort(at, delegate (int x, int y) { int c = string.CompareOrdinal(all[x], 0, all[y], 0, 19); return c != 0 ? c : x.CompareTo(y); });
            List<string> hit = new List<string>(); int more = 0;
            for (int i = all.Count - 1; i >= 0; i--) {
                string l = all[at[i]], low = l.ToLowerInvariant(); bool ok = string.IsNullOrEmpty(channel) || low.IndexOf("| " + channel.Trim().ToLowerInvariant() + " |", StringComparison.Ordinal) >= 0;
                foreach (string w in words) if (low.IndexOf(w, StringComparison.Ordinal) < 0) ok = false;
                if (ok && hit.Count < max) hit.Add(l); else if (ok) more++;
            }
            if (hit.Count == 0) return "No logged change matches. Try fewer words, e.g. just \"button5\" or \"gear\".";
            return "Newest first: when | version | action | before -> after | who | id for change_binds\n" + string.Join("\n", hit.ToArray()) + "\n" + (more > 0 ? "... and " + more + " older ones. Use more words or a higher limit.\n" : "");
        }
    }
}
