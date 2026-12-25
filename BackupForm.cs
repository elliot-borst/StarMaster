using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace StarMaster {

    // What a copy did. Text / Warn = the line for the screen.
    class CopyResult {
        public int Copied, Skipped;   // files copied; files or folders that could not be
        public string First;          // the first of those, and why
        public string Text; public bool Warn;
        internal void Skip(string name, string why) { Skipped++; if (First == null) First = name + ": " + why; }
    }

    // Backup/restore file operations (UI-agnostic). Copies the 3 things a patch/channel-switch wipes:
    //   user\  ·  data\Localization\  ·  user.cfg  — overwrites, never deletes. What can't be copied is skipped, counted and said.
    static class BackupOps {
        internal static string Root;   // overrides BackupsRoot - used by the tests
        public static string BackupsRoot {
            get { return Root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "StarMaster", "Backups"); }
        }

        public static string[] DetectChannels(string root) {
            List<string> ch = new List<string>();
            try {
                if (Directory.Exists(root))
                    foreach (string d in Directory.GetDirectories(root))
                        if (Directory.Exists(Path.Combine(d, "user")) || Directory.Exists(Path.Combine(d, "data")))
                            ch.Add(Path.GetFileName(d));
            } catch { }
            return ch.ToArray();
        }

        public static string[] Snapshots() {
            List<string> s = new List<string>();
            try {
                if (Directory.Exists(BackupsRoot))
                    foreach (string d in Directory.GetDirectories(BackupsRoot))
                        if (Path.GetFileName(d) != "Bindings") s.Add(Path.GetFileName(d));   // binds and settings backups (BindBackups.cs), not a snapshot
            } catch { }
            s.Sort(delegate (string a, string b) { int c = When(b).CompareTo(When(a)); return c != 0 ? c : string.Compare(a, b, StringComparison.OrdinalIgnoreCase); });
            return s.ToArray();
        }
        // <channel>-yyyyMMdd-HHmmss; any other name counts as the oldest
        static DateTime When(string name) {
            DateTime t; const string F = "yyyyMMdd-HHmmss"; int at = name.Length - F.Length;
            return at > 1 && name[at - 1] == '-' && DateTime.TryParseExact(name.Substring(at), F, CultureInfo.InvariantCulture, DateTimeStyles.None, out t) ? t : DateTime.MinValue;
        }

        public static CopyResult Backup(string src, string dst, bool user, bool loc, bool cfg, Action<string> log) {
            CopyResult r = CopyItems(src, dst, user, loc, cfg, log); string to = " → " + Path.GetFileName(dst);
            if (r.Copied == 0) r.Text = r.Skipped > 0 ? "nothing backed up" + Problem(r) : "nothing copied - check the tickboxes/channel";
            else r.Text = r.Skipped > 0 ? "backup NOT complete: " + Files(r.Copied) + " copied, " + r.Skipped + " skipped" + to + ". " + r.First + "." : "backup complete (" + Files(r.Copied) + ")" + to;
            return r;
        }
        public static CopyResult Restore(string src, string dst, bool user, bool loc, bool cfg, Action<string> log) {
            CopyResult r = CopyItems(src, dst, user, loc, cfg, log); string to = Path.GetFileName(dst);
            if (r.Copied == 0) r.Text = "nothing copied" + (r.Skipped > 0 ? Problem(r) : "");
            else r.Text = r.Skipped > 0 ? "NOT complete: " + Files(r.Copied) + " copied into " + to + Problem(r) : "done - copied " + Files(r.Copied) + " into " + to + ". Restart Star Citizen.";
            return r;
        }
        static string Files(int n) { return n + (n == 1 ? " file" : " files"); }
        static string Problem(CopyResult r) { return ", " + r.Skipped + " skipped. " + r.First + "."; }

        static CopyResult CopyItems(string srcBase, string dstBase, bool user, bool loc, bool cfg, Action<string> log) {
            CopyResult r = new CopyResult();
            if (string.Equals(Path.GetFullPath(srcBase).TrimEnd('\\'), Path.GetFullPath(dstBase).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { r.Warn = true; return r; }   // onto itself: nothing to do
            if (user) CopyItem(Path.Combine(srcBase, "user"), Path.Combine(dstBase, "user"), "user\\", log, r);
            if (loc)  CopyItem(Path.Combine(srcBase, "data", "Localization"), Path.Combine(dstBase, "data", "Localization"), "data\\Localization\\", log, r);
            if (cfg)  CopyItem(Path.Combine(srcBase, "user.cfg"), Path.Combine(dstBase, "user.cfg"), "user.cfg", log, r);
            r.Warn = r.Copied == 0 || r.Skipped > 0;
            return r;
        }

        static void CopyItem(string src, string dst, string label, Action<string> log, CopyResult r) {
            if (Missing(src)) { log("  (no " + label + " in source)"); return; }
            string link = LinkIn(src) ?? LinkIn(dst); if (link != null) { r.Skip(Path.GetFileName(link), LinkWhy); log("  " + label + " (skipped)"); return; }
            int copied = r.Copied, skipped = r.Skipped;
            if (!label.EndsWith("\\")) CopyFile(src, dst, r); else CopyTree(src, dst, r);
            copied = r.Copied - copied; skipped = r.Skipped - skipped;
            log("  " + label + " (" + copied + " file(s)" + (skipped > 0 ? ", " + skipped + " skipped" : "") + ")");
        }
        // really not there; one that is there but can't be looked at goes on and is counted as skipped
        static bool Missing(string p) {
            try { File.GetAttributes(p); return false; } catch (FileNotFoundException) { return true; } catch (DirectoryNotFoundException) { return true; } catch (Exception) { return false; }
        }

        // A player may keep a game folder such as LIVE\user somewhere else, behind a link. A snapshot is all StarMaster's own, and further down nothing is followed on either side.
        const string LinkWhy = "it is a link to another place";
        static string LinkIn(string item) { return Links.Between(BackupsRoot, item); }

        static void CopyTree(string src, string dst, CopyResult r) {
            string[] files, subs;
            try {
                files = Directory.GetFiles(src); subs = Directory.GetDirectories(src);
                if (File.Exists(dst)) { r.Skip(Path.GetFileName(src), "a file with that name is in the way"); return; }
                Directory.CreateDirectory(dst);
            } catch (Exception ex) { r.Skip(Path.GetFileName(src), Why(ex)); return; }
            foreach (string f in files) { string to = Path.Combine(dst, Path.GetFileName(f)); if (Links.IsLink(f) || Links.IsLink(to)) r.Skip(Path.GetFileName(f), LinkWhy); else CopyFile(f, to, r); }
            foreach (string sub in subs) { string to = Path.Combine(dst, Path.GetFileName(sub)); if (Links.IsLink(sub) || Links.IsLink(to)) r.Skip(Path.GetFileName(sub), LinkWhy); else CopyTree(sub, to, r); }
        }

        // Windows won't replace a read-only or hidden file, so those flags come off for the copy and go back on afterwards
        static void CopyFile(string src, string dst, CopyResult r) {
            const FileAttributes Flags = FileAttributes.ReadOnly | FileAttributes.Hidden;
            string name = Path.GetFileName(src);
            try {
                if (Directory.Exists(dst)) { r.Skip(name, "a folder with that name is in the way"); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                FileAttributes had = File.Exists(dst) ? File.GetAttributes(dst) & Flags : 0;
                if (had != 0) File.SetAttributes(dst, File.GetAttributes(dst) & ~Flags);
                try { if (File.Exists(dst)) Replace(src, dst); else File.Copy(src, dst); had |= File.GetAttributes(src) & Flags; }
                finally { if (had != 0) File.SetAttributes(dst, File.GetAttributes(dst) | had); }
                r.Copied++;
            } catch (Exception ex) { r.Skip(name, Why(ex)); }
        }

        // Copied beside the old file first: Windows deletes the target when a copy breaks off half way
        static void Replace(string src, string dst) {
            string tmp = Path.Combine(Path.GetDirectoryName(dst), "~sm.tmp");
            try { if (Links.IsLink(tmp)) File.Delete(tmp); File.Copy(src, tmp, true); File.SetAttributes(tmp, FileAttributes.Normal); File.Replace(tmp, dst, null, true); }
            finally { if (File.Exists(tmp)) try { File.Delete(tmp); } catch (Exception) { } }
        }

        static string Why(Exception ex) {
            int code = ex.HResult & 0xFFFF;
            if (ex is PathTooLongException) return "the path is too long for Windows";
            if (ex is UnauthorizedAccessException) return "Windows refused access";
            if (code == 32 || code == 33) return "in use by another program. Close Star Citizen and try again";   // sharing / lock violation
            if (code == 112 || code == 39) return "the disk is full";
            return ex.Message.TrimEnd('.', ' ');
        }
    }
}
