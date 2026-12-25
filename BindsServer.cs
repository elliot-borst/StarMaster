using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace StarMaster {
    // The binding profile and where it goes: reading and saving it, and copying it to every channel. The editor is
    // BindsEdit.cs.
    //
    // Two rules this file exists to honour:
    //   1. The layout_ShadowHound.xml in StarMaster's own bindings folder (v198:
    //      Documents\StarMaster\Bindings) is the SOURCE OF TRUTH. The editor writes
    //      that file in place, and Deploy copies it to every channel and iCloud. Editing a channel's copy directly would be thrown away.
    //   2. Line endings must survive a round trip, so a saved profile differs from its backup only
    //      where a bind changed. Every write preserves the ending the file already had.
    //
    // UI-free: it compiles into the MCP program and the tests too.
    static class BindsServer {
        public const string ProfileName = "layout_ShadowHound.xml";
        // relative to a channel directory
        public const string ProfileRel = @"user\client\0\controls\mappings\" + ProfileName;
        public const string ActionMapsRel = @"user\client\0\Profiles\default\actionmaps.xml";
        public const int MaxSaveBytes = 4 * 1024 * 1024;   // a profile is ~26 KB; this is generous

        // Set by the UI (GameSettingsUi), the same hook pattern SecondScreen already uses for
        // Press/Keys/Names. Tests set them directly.
        public static Func<string> HomeRoot;    // overrides Home() - used by the tests
        public static Func<string> ScRoot;      // the Star Citizen install
        public static Func<string> ICloudRoot;  // the iCloud Controls folder

        // Fallbacks for when the UI has not supplied one: the default iCloud and Star Citizen folders.
        public const string DefaultICloud = @"C:\Users\Egbor\iCloudDrive\Documents\Star Citizen\Controls";
        public const string DefaultScRoot = @"C:\Program Files\Roberts Space Industries\StarCitizen";

        // ---- paths ------------------------------------------------------------------------
        static string Call(Func<string> f) { try { return f == null ? null : (f() ?? null); } catch { return null; } }

        // v198: StarMaster's own folder, beside its Backups. Holds the profile,
        // the change log and the editor's stick layouts. No other project's folder is ever read.
        public static string DefaultHome() {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return string.IsNullOrEmpty(docs) ? null : Path.Combine(docs, "StarMaster", "Bindings");
        }
        public static string Home() {
            string r = Call(HomeRoot);
            return string.IsNullOrEmpty(r) ? DefaultHome() : r.Trim();
        }
        public static string Sc() {
            string r = Call(ScRoot);
            if (!string.IsNullOrEmpty(r)) return r.Trim();
            // The UI field can be empty before the window is built, or when StarMaster was started
            // headless. Without a fallback here the editor silently finds no channels and deploys
            // to iCloud only, which looks like success but is not.
            return Directory.Exists(DefaultScRoot) ? DefaultScRoot : null;
        }
        public static string ICloud() {
            string r = Call(ICloudRoot);
            if (!string.IsNullOrEmpty(r)) return r.Trim();
            return Directory.Exists(DefaultICloud) ? DefaultICloud : null;
        }

        public static string ProfilePath() {
            string r = Home();
            return r == null ? null : Path.Combine(r, ProfileName);
        }

        // Every channel directory that actually has a mappings folder, plus iCloud. Enumerated
        // rather than hardcoded so a new channel is picked up without a code change - the same
        // behaviour as Deploy-Bindings.ps1.
        public static List<string[]> DeployTargets() {
            string noChannel;
            return DeployTargets(out noChannel);
        }

        // noChannel: why no Star Citizen channel is among the targets (#138), or null when at least one is.
        // Without it a missing or unlistable folder left only iCloud, and a deploy there looked like success.
        public static List<string[]> DeployTargets(out string noChannel) {
            List<string[]> t = new List<string[]>();
            string sc = Sc();
            noChannel = null;
            if (sc == null) noChannel = "the Star Citizen folder isn't set and " + DefaultScRoot + " doesn't exist";
            else if (!Directory.Exists(sc)) noChannel = "the Star Citizen folder " + sc + " doesn't exist";
            else {
                try {
                    foreach (string d in Directory.GetDirectories(sc)) {
                        string m = Path.Combine(d, @"user\client\0\controls\mappings");
                        if (Directory.Exists(m)) t.Add(new string[] { Path.GetFileName(d), Path.Combine(m, ProfileName) });
                    }
                    if (t.Count == 0) noChannel = "no channel in " + sc + " has a controls mappings folder";
                } catch (Exception ex) {
                    noChannel = "the Star Citizen folder " + sc + " could not be listed: " + ex.Message.TrimEnd('.', ' ');
                }
            }
            string ic = ICloud();
            if (!string.IsNullOrEmpty(ic)) {
                try { if (Directory.Exists(ic)) t.Add(new string[] { "iCloud", Path.Combine(ic, ProfileName) }); } catch { }
            }
            return t;
        }

        // ---- line endings ------------------------------------------------------------------
        // The ending already in the file wins. Detected from the first newline seen, which is
        // what the file's own convention is; a lone stray LF in a CRLF file does not flip it.
        public static string DetectEol(string s) {
            if (s == null) return "\r\n";
            int crlf = s.IndexOf("\r\n", StringComparison.Ordinal);
            int lf = s.IndexOf('\n');
            if (lf < 0) return "\r\n";
            if (crlf >= 0 && crlf <= lf + 1) return "\r\n";
            return "\n";
        }
        public static string ToEol(string s, string eol) {
            if (s == null) return null;
            string t = s.Replace("\r\n", "\n").Replace('\r', '\n');   // normalise first
            if (eol == "\r\n") t = t.Replace("\n", "\r\n");
            return t;
        }

        // ---- reading ----------------------------------------------------------------------
        public static string ReadFile(string path) {
            try {
                if (path == null || !File.Exists(path)) return null;
                byte[] b = File.ReadAllBytes(path);
                return new UTF8Encoding(false).GetString(b);   // strips a BOM if present
            } catch { return null; }
        }

        // ---- writing ----------------------------------------------------------------------
        // Atomic: a temp file then File.Replace, so a crash cannot leave half a profile.
        // Returns null on success, else why it failed.
        public static string WriteProfileAtomic(string path, string xml) {
            if (path == null) return "no bindings folder";
            if (xml == null) return "nothing to write";
            if (xml.Length > MaxSaveBytes) return "profile too large";
            try {
                Links.Check(path); Links.Check(path + ".tmp");
                string existing = ReadFile(path);
                string eol = existing == null ? "\r\n" : DetectEol(existing);
                string outText = ToEol(xml, eol);
                // a UTF8Encoding(false) write would add a BOM the original may not have had
                byte[] b = new UTF8Encoding(false).GetBytes(outText);
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllBytes(tmp, b);
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                return null;
            } catch (Exception ex) { return ex.Message; }
        }

        // null when this is a Star Citizen binding profile: well-formed XML with ActionMaps at the top (the game's export and both
        // editors write that; everything inside is optional). Otherwise what is wrong with it. BindsCheck.Load takes no DTD.
        public static string NotAProfile(string xml) {
            if (string.IsNullOrWhiteSpace(xml)) return "the profile is empty";
            try { return BindsCheck.Load(xml).DocumentElement.Name == "ActionMaps" ? null : "the profile is not a Star Citizen binding profile"; }
            catch (System.Xml.XmlException ex) { return "the profile is damaged (" + BindsCheck.Damage(ex) + ")"; }
        }

        // Save from the editor: keep the version being replaced, then write. The folder is not a git
        // repo, so its backup (BindBackups.cs) is the only way back from a bad save - if the copy fails, nothing is written.
        public static readonly object SaveLock = new object();   // the editor, the MCP program and StarMaster itself save through here
        public static string SaveProfile(string xml) { lock (SaveLock) return SaveProfileLocked(xml); }
        static string SaveProfileLocked(string xml) {
            string path = ProfilePath();
            if (path == null) return "no bindings folder";
            if (xml == null) return "nothing to write";
            if (xml.Length > MaxSaveBytes) return "profile too large";
            string bad = NotAProfile(xml); if (bad != null) return bad + ", so nothing was saved";
            try {
                if (File.Exists(path)) {
                    string old = ReadFile(path);   // null here = the file is there but locked or unreadable
                    if (old == null) return "the current profile could not be read, so nothing was saved - try again";
                    if (ToEol(old, "\n") == ToEol(xml, "\n")) return null;   // nothing changed
                    BindBackups.Add(path, BindBackups.Profile, null);
                }
            } catch (Exception ex) { return "could not back up the old profile, so nothing was saved: " + ex.Message; }
            return WriteProfileAtomic(path, xml);
        }

        // ---- deploying --------------------------------------------------------------------
        // the bindings folder -> every channel + iCloud, backing up anything overwritten first.
        // null only when no target failed; otherwise which ones failed and why, and which were
        // updated. A target whose old profile can't be backed up is a failure: it is left alone.
        public static string Deploy(bool makeBackups) {
            string src = ProfilePath();
            if (src == null || !File.Exists(src)) return "the bindings folder has no " + ProfileName;
            string content = ReadFile(src);
            if (content == null) return "could not read " + src;
            string bad = NotAProfile(content); if (bad != null) return bad + ", so nothing was deployed";

            string noChannel;
            List<string[]> targets = DeployTargets(out noChannel);
            if (targets.Count == 0) return "No Star Citizen channel was found (" + noChannel + "), so nothing was deployed.";

            List<string> updated = new List<string>();
            StringBuilder failed = new StringBuilder();
            // #138: iCloud alone is still updated, but the game got nothing, so it is not a success
            if (noChannel != null) failed.Append("No Star Citizen channel was found (").Append(noChannel).Append("). ");
            foreach (string[] t in targets) {
                string name = t[0], path = t[1];
                string dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                bool backingUp = false;
                if (ReadFile(path) == content) { updated.Add(name); continue; }   // already this version
                try {
                    if (File.Exists(path)) NoteApplied(name, path);
                    if (makeBackups && File.Exists(path)) {
                        backingUp = true;
                        BindBackups.Add(path, BindBackups.Profile, name);
                        backingUp = false;
                    }
                    File.Copy(src, path, true);
                    updated.Add(name);
                } catch (Exception ex) {
                    string reason = (backingUp ? "its old profile could not be backed up: " : "") + ex.Message;
                    failed.Append(name).Append(" was not updated: ").Append(reason.TrimEnd('.', ' ')).Append(". ");
                }
            }
            if (updated.Count == 0) return failed + "Nothing was deployed.";
            if (failed.Length > 0) return failed + "Updated: " + string.Join(", ", updated.ToArray()) + ".";
            return null;
        }

        // What a channel last got from the profile (BindsEdit.IntoGame needs it to tell a bind the profile dropped from one made in the
        // game). Before v205 that was only known from the copy Deploy left there, so keep it before the first time it is replaced.
        public static string AppliedPath(string channel) { return Path.Combine(Home(), ".applied", channel + ".xml"); }
        static void NoteApplied(string channel, string copy) {
            string f = AppliedPath(channel); if (channel == "iCloud" || File.Exists(f)) return;
            Links.Check(f); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.Copy(copy, f, false);
        }

        // Minimal JSON string writer. No System.Web and no System.Text.Json on this target, and
        // the codebase already hand-rolls its JSON, so this stays in house.
        public static string JStr(string s) {
            if (s == null) return "null";
            StringBuilder sb = new StringBuilder("\"");
            foreach (char ch in s) {
                switch (ch) {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

    }

    // Junctions and symlinks. The folders a player picks (bindings, backups, Star Citizen) and everything above them may be links;
    // inside the bindings and backups folders StarMaster makes everything itself, so a link there could only send its files elsewhere.
    static class Links {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        struct FindData {
            public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow, Tag, Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Short;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFileW(string name, out FindData d);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);

        // OneDrive's files are reparse points too, but not links: only the tag tells them apart
        public static bool IsLink(string path) {
            FindData d; IntPtr h = FindFirstFileW(path.TrimEnd('\\'), out d); if (h == new IntPtr(-1)) return false; FindClose(h);
            return (d.Attributes & (uint)FileAttributes.ReparsePoint) != 0 && (d.Tag == 0xA0000003 || d.Tag == 0xA000000C);   // mount point, symlink
        }
        // The first link below root on the way to path (path included), or null
        public static string Between(string root, string path) {
            string r = Full(root), p = Full(path); if (!p.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return null;
            string at = r; foreach (string part in p.Substring(r.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)) { at = Path.Combine(at, part); if (IsLink(at)) return at; }
            return null;
        }
        static string Full(string p) { return Path.GetFullPath(p).TrimEnd('\\') + "\\"; }
        // Throws when path is in the bindings or backups folder, but behind a link
        public static void Check(string path) {
            string root = null; foreach (string r in new[] { BindsServer.Home(), BindBackups.Dir() }) if (!string.IsNullOrEmpty(r) && Full(path).StartsWith(Full(r), StringComparison.OrdinalIgnoreCase) && (root == null || r.Length > root.Length)) root = r;
            string l = root == null ? null : Between(root, path); if (l != null) throw new IOException(Say(l));
        }
        public static string Say(string link) { return link + " is a link to another place, so StarMaster leaves it alone"; }
    }
}
