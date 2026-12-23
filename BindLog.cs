using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace StarMaster {
    // bind-changes.log in the bindings folder: one row for every bind that changed, whoever changed it, so a player or their Claude can
    // see what a button used to do and put it back.
    //   2026-12-23 21:40:12 | LIVE | Landing System (Toggle) (Flight) | js1_button5 [tap] -> js1_button9 [tap] | by Claude | spaceship_movement:v_toggle_landing_system
    // It compares the game's file with the copy it kept from last time (.applied\seen-<channel>.xml), so binds changed in the game's own
    // menu are found too. Logging never stops a save: when it fails, the next Note catches up.
    public static class BindLog {
        public const string FileName = "bind-changes.log", InGame = "in the game or by hand", ByEditor = "in the editor", ByClaude = "by Claude", ByStarMaster = "by StarMaster", Restored = "backup restored";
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
                        for (int i = 0; i < old.Count; i++) { string a = BindsServer.ReadFile(old[i].Path), b = i + 1 < old.Count ? BindsServer.ReadFile(old[i + 1].Path) : now; if (a != null && b != null && a != b) try { Rows(rows, g, channel, a, b, old[i].When, "from an old backup"); } catch (Exception) { } }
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
                rows.Add(when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " | " + where + " | " + BindTools.Name(g, a).Replace("|", "/") + " | " + p + " -> " + q + " | " + who + " | " + a.Section + ":" + a.Name);
            }
        }
        static void Append(List<string> rows) {
            if (rows.Count == 0) return; string f = PathOf(); Directory.CreateDirectory(Path.GetDirectoryName(f));
            using (FileStream s = new FileStream(f, FileMode.Append, FileAccess.Write, FileShare.Read)) { byte[] b = new UTF8Encoding(false).GetBytes(string.Join("\r\n", rows.ToArray()) + "\r\n"); s.Write(b, 0, b.Length); }
        }

        // For Claude: newest first, rows with every word
        public static string Find(string query, string channel, int max) {
            NoteAll(); string f = PathOf(); if (f == null || !File.Exists(f)) return "No bind changes are logged yet. The log starts with the next change.";
            string[] words = (query ?? "").ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries), all; if (max < 1 || max > 200) max = 40;
            using (StreamReader r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8)) all = r.ReadToEnd().Split('\n');
            int[] at = new int[all.Length]; for (int i = 0; i < at.Length; i++) at[i] = i;   // by time: the first run writes one version's old rows after the other's
            Array.Sort(at, delegate (int x, int y) { int c = string.CompareOrdinal(all[x], 0, all[y], 0, 19); return c != 0 ? c : x.CompareTo(y); });
            List<string> hit = new List<string>(); int more = 0;
            for (int i = all.Length - 1; i >= 0; i--) {
                string l = all[at[i]].TrimEnd('\r'), low = l.ToLowerInvariant(); if (l.Length == 0) continue; bool ok = string.IsNullOrEmpty(channel) || low.IndexOf("| " + channel.Trim().ToLowerInvariant() + " |", StringComparison.Ordinal) >= 0;
                foreach (string w in words) if (low.IndexOf(w, StringComparison.Ordinal) < 0) ok = false;
                if (ok && hit.Count < max) hit.Add(l); else if (ok) more++;
            }
            if (hit.Count == 0) return "No logged change matches. Try fewer words, e.g. just \"button5\" or \"gear\".";
            return "Newest first: when | version | action | before -> after | who | id for change_binds\n" + string.Join("\n", hit.ToArray()) + "\n" + (more > 0 ? "... and " + more + " older ones. Use more words or a higher limit.\n" : "");
        }
    }
}
