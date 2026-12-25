using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace StarMaster {
    // The Star Citizen binding editor. Serves the bindings folder's web\ from disk at /binds and
    // exposes /api/binds/* so the page can read, save and deploy the real config files.
    //
    // Two rules this file exists to honour:
    //   1. The layout_ShadowHound.xml in StarMaster's own bindings folder (v198:
    //      Documents\StarMaster\Bindings) is the SOURCE OF TRUTH. The editor reads and
    //      writes that file in place; deploying is a separate, explicit step that pushes it out to
    //      every channel and iCloud. Editing a channel's copy directly would be thrown away.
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

        // v198: StarMaster's own folder, beside its Backups. Holds the profile, web\ (the editor page),
        // and photos\. No other project's folder is ever read.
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

        // Counts, for the status view. Never guesses an action name - it only counts what is there.
        public static string CountOf(string xml, string tag) {
            if (string.IsNullOrEmpty(xml)) return "0";
            int n = 0, i = 0;
            while ((i = xml.IndexOf("<" + tag, i, StringComparison.OrdinalIgnoreCase)) >= 0) { n++; i += tag.Length + 1; }
            return n.ToString(CultureInfo.InvariantCulture);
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
        public static readonly object SaveLock = new object();   // both editors save through here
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
        public static string Deploy(bool makeBackups, Action<string> log) {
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
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) {
                    if (log != null) log("SKIP " + name + ": no folder " + dir);
                    continue;
                }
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
                    if (log != null) log("deployed -> " + path + "  [" + name + "]");
                    updated.Add(name);
                } catch (Exception ex) {
                    string reason = (backingUp ? "its old profile could not be backed up: " : "") + ex.Message;
                    if (log != null) log("ERROR " + name + ": " + reason);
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

        // ---- status -----------------------------------------------------------------------
        // What the page shows before it touches anything: the bindings folder's copy, and for every channel
        // how the profile and the live actionmaps.xml compare. The profile only reaches the game
        // through "Load"; in-game rebinds land in actionmaps.xml and never flow back, so a
        // difference here is expected rather than an error.
        public static string StatusJson() {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":true,");
            string repo = Home();   // the JSON keys "repo" / "sameAsRepo" are what the page reads; they mean this folder
            string src = ProfilePath();
            string content = src != null && File.Exists(src) ? ReadFile(src) : null;

            sb.Append("\"repo\":");
            if (repo == null) sb.Append("null");
            else sb.Append(JStr(repo));

            sb.Append(",\"profile\":");
            if (content == null) sb.Append("null");
            else {
                sb.Append("{\"path\":").Append(JStr(src))
                  .Append(",\"bytes\":").Append(Bytes(src))
                  .Append(",\"eol\":\"").Append(DetectEol(content) == "\r\n" ? "crlf" : "lf")
                  .Append("\",\"rebinds\":").Append(CountOf(content, "rebind"))
                  .Append(",\"modified\":").Append(Mtime(src)).Append('}');
            }

            sb.Append(",\"targets\":[");
            List<string[]> ts = DeployTargets();
            for (int i = 0; i < ts.Count; i++) {
                if (i > 0) sb.Append(',');
                string name = ts[i][0], p = ts[i][1];
                string am = null;
                // actionmaps.xml only exists for real channels, not for iCloud
                string sc = Sc();
                if (!string.IsNullOrEmpty(sc) && name != "iCloud") {
                    string cand = Path.Combine(Path.GetDirectoryName(p) != null
                        ? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.Combine(sc, name, "user"))) ?? sc, name)
                        : sc, ActionMapsRel);
                    if (File.Exists(cand)) am = cand;
                }
                sb.Append("{\"name\":").Append(JStr(name))
                  .Append(",\"path\":").Append(JStr(p))
                  .Append(",\"exists\":").Append(File.Exists(p) ? "true" : "false")
                  .Append(",\"bytes\":").Append(Bytes(p))
                  .Append(",\"modified\":").Append(Mtime(p))
                  .Append(",\"sameAsRepo\":").Append(SameAsRepo(content, p) ? "true" : "false");
                if (am != null)
                    sb.Append(",\"actionmaps\":").Append(JStr(am))
                      .Append(",\"actionmapsBytes\":").Append(Bytes(am))
                      .Append(",\"actionmapsModified\":").Append(Mtime(am));
                sb.Append('}');
            }
            sb.Append("],\"inGameStep\":\"Options > Keybindings > Advanced Controls Customization > Control Profiles > ShadowHound > Load\"}");
            return sb.ToString();
        }

        static bool SameAsRepo(string repoContent, string path) {
            if (repoContent == null) return false;
            string other = ReadFile(path);
            if (other == null) return false;
            // compare on normalised endings: copies can differ only in LF / CRLF, and that
            // difference is a checkout artefact, not a real divergence
            return string.Equals(ToEol(repoContent, "\n"), ToEol(other, "\n"), StringComparison.Ordinal);
        }
        static long Bytes(string p) {
            try { return File.Exists(p) ? new FileInfo(p).Length : 0L; } catch { return 0L; }
        }
        static string Mtime(string p) {
            try {
                if (!File.Exists(p)) return "null";
                // LastWriteTimeUtc is already a DateTime; FromFileTimeUtc wants a long
                return JStr(new FileInfo(p).LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            } catch { return "null"; }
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

        // ---- serving web\ from disk --------------------------------------------------------
        // Served from disk rather than embedded so editing the page needs no rebuild-and-release.
        // v201: two roots. StarMaster's own folder (Documents\StarMaster\Bindings\web) wins when
        // it has a web\ - that is where a rebuilt page is copied. A fresh install has the folder
        // but no page in it, so fall back to the bundle the installer placed under
        // {app}\web-bundle; a friend without a StarBinding checkout still gets the page.
        static string AppDir() {
            return AppDomain.CurrentDomain.BaseDirectory;
        }
        public static string BundledWebDir() {
            return Path.Combine(AppDir(), "web-bundle");
        }
        public static string WebDir() {
            string r = Home();
            if (r != null) {
                string w = Path.Combine(r, "web");
                if (Directory.Exists(w)) return w;
            }
            string b = BundledWebDir();
            return Directory.Exists(b) ? b : null;
        }

        // Shown at /binds/ when no web root exists at all: the installer was built without a
        // bundle (no StarBinding checkout beside the repo at build time) and the folder has no
        // page in it. Plain HTML, no JS - there is no page here to run the editor's scripts.
        public static byte[] MissingPage() {
            string html =
                "<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\" />" +
                "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />" +
                "<title>StarBinding - page not installed</title></head>" +
                "<body style=\"margin:0;background:#0d0a18;color:#e8e2f2;font-family:'Segoe UI',system-ui,sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;\">" +
                "<div style=\"max-width:34rem;padding:2rem;text-align:center;\">" +
                "<h1 style=\"font-size:1.4rem;margin:0 0 .8rem;\">The binding editor page is not installed</h1>" +
                "<p style=\"opacity:.75;line-height:1.55;margin:0 0 1rem;\">StarMaster could not find the binding editor page. It looks in <code>Documents\\StarMaster\\Bindings\\web</code>, then in <code>web-bundle\\</code> next to StarMaster.exe - neither has one.</p>" +
                "<p style=\"opacity:.75;line-height:1.55;margin:0;\">To fix: copy a built <code>web\\</code> folder from the StarBinding repo into <code>Documents\\StarMaster\\Bindings</code>, or drop it into <code>web-bundle\\</code> next to StarMaster.exe. (An installer built without a StarBinding checkout carries no bundle.)</p>" +
                "</div></body></html>";
            return System.Text.Encoding.UTF8.GetBytes(html);
        }

        public static string ContentType(string path) {
            string e = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            // an extensionless path or a bare "/" is the page itself, not an unknown type
            if (e.Length == 0) return "text/html; charset=utf-8";
            switch (e) {
                case ".html": return "text/html; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".json": return "application/json; charset=utf-8";
                case ".xml": return "application/xml; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".ico": return "image/x-icon";
                case ".woff2": return "font/woff2";
                case ".woff": return "font/woff";
                case ".ttf": return "font/ttf";
                case ".otf": return "font/otf";
                case ".txt": case ".md": return "text/plain; charset=utf-8";
                default: return "application/octet-stream";
            }
        }

        // Returns the bytes to serve, or null. A request may not walk out of web\ - "/binds/../../"
        // has to stop at the web root, and the server is reachable from the whole tailnet.
        public static byte[] ServeWeb(string relative) {
            string web = WebDir();
            if (web == null) return null;
            relative = (relative ?? "").TrimStart('/').Replace('\\', '/');
            if (relative.Length == 0 || relative == "index.html") relative = "index.html";
            return FileUnder(web, relative);
        }

        // A file inside root, or null: relative may not have a drive, start at a root or go up, and what it comes to must be inside.
        static byte[] FileUnder(string root, string relative) {
            try {
                if (Path.IsPathRooted(relative) || Array.IndexOf(relative.Split('/'), "..") >= 0) return null;
                string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!full.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
                if (Links.Between(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd('\\')), full) != null) return null;
                return File.ReadAllBytes(full);
            } catch { return null; }   // a name Windows can't have, or a locked file
        }

        // ---- custom photos -------------------------------------------------------------------
        // Per-device photographs the user attaches in the editor: a real photo of their VKB
        // stick instead of the blueprint line art. Stored in photos\ next to the
        // profile, so they travel with it and survive a reload - which is the whole
        // point, since before this they lived only in memory and vanished on refresh.
        //
        // The page keys each photo by the device's VID/PID (falling back to the slot number),
        // so a photo follows the physical stick even if the game renumbers the slots - the
        // js1/js2 renumber of 2026-12-22 is exactly why slot-only keying would be wrong. Only
        // the page knows the device data, so the keying is its job; StarMaster just stores,
        // lists and serves named files under photos\ and never interprets the name.
        public const string PhotosDirName = "photos";
        public const int MaxPhotoBytes = 12 * 1024 * 1024;   // a phone photo; generous
        public const int MaxPhotos = 32;                     // one per stick

        public static string PhotosDir() {
            string r = Home();
            return r == null ? null : Path.Combine(r, PhotosDirName);
        }

        // The page sends a device key (e.g. "231d-0201" or "slot-2"). Sanitise it so it can
        // never carry a path separator or walk out of photos\. Returns null if nothing usable
        // is left. Dots are kept (a key may contain one); everything else non-alphanumeric
        // becomes an underscore.
        public static string SafePhotoName(string name) {
            if (string.IsNullOrEmpty(name)) return null;
            StringBuilder sb = new StringBuilder();
            foreach (char ch in name) {
                bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')
                          || ch == '-' || ch == '_' || ch == '.';
                sb.Append(ok ? ch : '_');
            }
            string s = sb.ToString().Trim('.');
            if (s.Length == 0) return null;
            if (s.Length > 80) s = s.Substring(0, 80);
            return s;
        }

        // The extension to store a photo under, from the content type the browser sent for the
        // file. Anything unrecognised is stored as webp, the format the device images use.
        public static string PhotoExt(string contentType) {
            string ct = (contentType ?? "").ToLowerInvariant();
            if (ct.Contains("png")) return "png";
            if (ct.Contains("jpeg") || ct.Contains("jpg")) return "jpg";
            if (ct.Contains("gif")) return "gif";
            return "webp";
        }

        // Requests run on pool threads: without this, two uploads for one key could each remove
        // the other's new file as "the old one".
        static readonly object photoLock = new object();

        // Save a photo under the device key. Replaces any existing file with the same stem but
        // a different extension, so re-uploading as webp does not leave a stale .jpg behind.
        // The new file is written in full and swapped in before anything old is removed, so a
        // failed upload keeps the old photo. An old file that then cannot be removed (locked)
        // does not fail the upload: PhotosJson lists only the newest file per key, and the next
        // upload or delete tries again.
        // Returns null on success, else why it failed; savedFile gets the stored file name.
        public static string SavePhoto(string name, byte[] bytes, string contentType, out string savedFile) {
            savedFile = null;
            string safe = SafePhotoName(name);
            if (safe == null) return "bad photo name";
            if (bytes == null || bytes.Length == 0) return "empty photo";
            if (bytes.Length > MaxPhotoBytes) return "photo too large";
            string dir = PhotosDir();
            if (dir == null) return "no bindings folder";
            // the page sends a bare key (no extension), so the sanitised name is the stem
            string file = safe + "." + PhotoExt(contentType);
            string path = Path.Combine(dir, file);
            string tmp = path + ".tmp";
            lock (photoLock) {
                bool had = false;
                try {
                    Links.Check(path); Links.Check(tmp);
                    HashSet<string> stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (Directory.Exists(dir)) foreach (string f in Directory.GetFiles(dir)) stems.Add(Stem(f));
                    if (stems.Count >= MaxPhotos && !stems.Contains(Stem(file))) return "there are already " + MaxPhotos + " photos. Remove one first";
                    Directory.CreateDirectory(dir);
                    had = File.Exists(path);
                    File.WriteAllBytes(tmp, bytes);
                    if (had) File.Replace(tmp, path, null); else File.Move(tmp, path);
                } catch (Exception ex) {
                    // File.Replace can, rarely, fail after the old file is gone; the temp file is
                    // then the only copy left, so put it in place instead of deleting it
                    try { if (had && !File.Exists(path)) File.Move(tmp, path); else File.Delete(tmp); } catch { }
                    return ex.Message;
                }
                DeletePhotoFiles(dir, safe, file);
            }
            savedFile = file;
            return null;
        }

        static string Stem(string f) {
            string fn = Path.GetFileName(f); if (fn.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) fn = fn.Substring(0, fn.Length - 4);
            return Path.GetFileNameWithoutExtension(fn);
        }

        // Delete every file under dir whose stem is stem (any extension), except the one named
        // keep (null = none). A "<stem>.<ext>.tmp" left by a crash counts as that stem's file.
        // One file that cannot be deleted does not stop the others.
        // Deletes every file of that stem except keep. null when all went, else which did not and why (#139).
        static string DeletePhotoFiles(string dir, string stem, string keep) {
            StringBuilder failed = new StringBuilder();
            try {
                Links.Check(dir);
                foreach (string f in Directory.GetFiles(dir)) {
                    if (string.Equals(Path.GetFileName(f), keep, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(Stem(f), stem, StringComparison.OrdinalIgnoreCase)) {
                        try { File.Delete(f); }
                        catch (Exception ex) { failed.Append(Path.GetFileName(f)).Append(" could not be deleted: ").Append(ex.Message.TrimEnd('.', ' ')).Append(". "); }
                    }
                }
            } catch (Exception ex) {
                failed.Append("the photos folder could not be listed: ").Append(ex.Message.TrimEnd('.', ' ')).Append(". ");
            }
            return failed.Length == 0 ? null : failed.ToString().TrimEnd();
        }

        // Delete a photo by device key. Deleting a key that is not stored is not an error.
        // Returns null on success, else why it failed (#139: a file another program holds open is a failure).
        public static string DeletePhoto(string name) {
            string safe = SafePhotoName(name);
            if (safe == null) return "bad photo name";
            string dir = PhotosDir();
            if (dir == null || !Directory.Exists(dir)) return null;
            lock (photoLock) return DeletePhotoFiles(dir, safe, null);
        }

        // The stored photos as JSON: {ok:true, photos:[{name,url,bytes},...]}. name is the file
        // stem (the device key), url is what the page puts in an <img src>. Sorted by name so
        // the list is stable. One entry per key: if an old file could not be removed after a
        // re-upload, the newest one is listed.
        public static string PhotosJson() {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":true,\"photos\":[");
            string dir = PhotosDir();
            List<string[]> files = new List<string[]>();   // [stem, url, bytes]
            Dictionary<string, DateTime> newest = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            if (dir != null && Directory.Exists(dir)) {
                try {
                    Links.Check(dir);
                    foreach (string f in Directory.GetFiles(dir)) {
                        string fn = Path.GetFileName(f);
                        string ext = (Path.GetExtension(fn) ?? "").ToLowerInvariant();
                        if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".gif" && ext != ".webp") continue;
                        string stem = Path.GetFileNameWithoutExtension(fn);
                        DateTime at = File.GetLastWriteTimeUtc(f), seen;
                        if (newest.TryGetValue(stem, out seen)) {
                            if (at <= seen) continue;
                            files.RemoveAll(delegate(string[] x) { return string.Equals(x[0], stem, StringComparison.OrdinalIgnoreCase); });
                        }
                        newest[stem] = at;
                        files.Add(new string[] {
                            stem,
                            "/binds/" + PhotosDirName + "/" + fn,
                            Bytes(f).ToString(CultureInfo.InvariantCulture)
                        });
                    }
                } catch { }
            }
            files.Sort(delegate(string[] a, string[] b) {
                return string.Compare(a[0], b[0], StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < files.Count; i++) {
                if (i > 0) sb.Append(',');
                sb.Append("{\"name\":").Append(JStr(files[i][0]))
                  .Append(",\"url\":").Append(JStr(files[i][1]))
                  .Append(",\"bytes\":").Append(files[i][2])
                  .Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        // Serve the bytes of photos\<relative>, or null. Same walk-out guard as ServeWeb.
        public static byte[] ServePhoto(string relative) {
            string dir = PhotosDir();
            if (dir == null) return null;
            relative = (relative ?? "").TrimStart('/').Replace('\\', '/');
            if (relative.Length == 0) return null;
            return FileUnder(dir, relative);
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
