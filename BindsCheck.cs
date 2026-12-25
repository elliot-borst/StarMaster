using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace StarMaster {
    // The check the binding editor runs before Deploy (issue #135): are the six flight axes on a
    // stick, and does every bound action sit in a section where each installed channel still has it?
    //
    // What a channel has is read from the game itself: Data\Libs\Config\defaultProfile.xml inside
    // its Data.p4k lists every section and action of that build. So there is no table to keep up to
    // date, and channels on different versions are each judged by their own file. Anything that
    // cannot be read is reported as "not checked", never as fine. Read-only throughout.
    static class BindsCheck {
        // confirmed in defaultProfile.xml (4.8 and 5.0)
        public const string FlightSection = "spaceship_movement";
        static readonly string[][] Axes = {
            new[] { "v_pitch", "pitch" }, new[] { "v_yaw", "yaw" }, new[] { "v_roll", "roll" },
            new[] { "v_strafe_lateral", "strafe left/right" }, new[] { "v_strafe_vertical", "strafe up/down" },
            new[] { "v_strafe_longitudinal", "strafe forward/back" }
        };
        static readonly Regex StickAxis = new Regex(@"^js\d+_(.+\+)?(x|y|z|rotx|roty|rotz|slider\d|throttle\w*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // One installed channel. Sections: section -> its actions; null when Error says why it could not be read.
        public class Game {
            public string Name, Error;
            public Version Version;     // null when unknown
            public Dictionary<string, HashSet<string>> Sections;
            public bool Has(string section, string action) { HashSet<string> a; return Sections.TryGetValue(section, out a) && a.Contains(action); }
            public string Label { get { return Version == null ? Name : Name + " (" + Version.Major + "." + Version.Minor + ")"; } }
        }
        public class Report {
            public List<string> Warnings = new List<string>();    // problems in the profile
            public List<string> NotChecked = new List<string>();  // what could not be established, and why
        }

        // ---- the check itself -----------------------------------------------------------------
        // Throws when the profile is not XML; the caller reports that as "could not check".
        public static Report Check(string profileXml, List<Game> games) {
            Report r = new Report();
            XmlDocument doc = Load(profileXml);
            Dictionary<string, Dictionary<string, List<string>>> bound = Bound(doc);

            List<string> missing = new List<string>();
            foreach (string[] ax in Axes) if (!HasStickAxis(doc, ax[0])) missing.Add(ax[1] + " (" + ax[0] + ")");
            if (missing.Count > 0)
                r.Warnings.Add("No stick axis is bound for " + string.Join(", ", missing.ToArray()) + ". In game, "
                    + (missing.Count == 1 ? "it" : "they") + " will use the game's default, which can be the wrong stick, or not work at all.");

            foreach (Game g in games) {
                if (g.Sections == null) { r.NotChecked.Add(g.Label + ": " + g.Error + ", so moved or removed actions were not checked."); continue; }
                foreach (KeyValuePair<string, Dictionary<string, List<string>>> b in bound) {
                    if (r.Warnings.Count >= MaxWarnings) break;
                    string action = b.Key;
                    List<string> dead = new List<string>(), now = new List<string>(), inputs = new List<string>();
                    foreach (KeyValuePair<string, List<string>> s in b.Value) if (!g.Has(s.Key, action)) { Few(dead, s.Key); foreach (string i in s.Value) Few(inputs, i); }
                    if (dead.Count == 0) continue;
                    bool alsoBound = false;   // an old entry kept for another channel is fine when the current one is there too
                    foreach (string s in g.Sections.Keys) if (g.Has(s, action)) { now.Add(s); if (b.Value.ContainsKey(s)) alsoBound = true; }
                    if (alsoBound) continue;
                    if (now.Count == 0 && NewerHas(games, g, b.Value.Keys, action)) continue;   // not in this older version yet: nothing to fix
                    r.Warnings.Add(g.Label + ": " + action + " (" + string.Join(", ", inputs.ToArray()) + ") will not work. The profile has it in "
                        + string.Join(" and ", dead.ToArray()) + ", but this version of the game "
                        + (now.Count == 0 ? "does not have that action." : "has it in " + string.Join(" and ", now.ToArray()) + "."));
                }
            }
            return r;
        }
        const int MaxWarnings = 200;
        static void Few(List<string> l, string s) { if (l.Count <= 8 && !l.Contains(s)) l.Add(l.Count == 8 ? "..." : s); }
        static bool NewerHas(List<Game> games, Game g, IEnumerable<string> sections, string action) {
            if (g.Version == null) return false;
            foreach (Game o in games) {
                if (o.Sections == null || o.Version == null || o.Version <= g.Version) continue;
                foreach (string s in sections) if (o.Has(s, action)) return true;
            }
            return false;
        }

        // Every XML file StarMaster reads comes through here: no DTD, nothing fetched, and no more in it than a real one could have
        // (the game's own hold a few thousand elements), as .NET's document gets very slow, or crashes, on odd ones.
        const int MaxElements = 50000, MaxDepth = 50, MaxAttributes = 200;
        const string TooMuch = "it holds more than a Star Citizen file can";
        public static XmlDocument Load(string xml, bool keepSpaces = false) {
            string t = (xml ?? "").TrimStart('\uFEFF'); int n = 0;
            using (XmlReader rd = Reader(t)) while (rd.Read()) if (rd.NodeType == XmlNodeType.Element && (++n > MaxElements || rd.Depth > MaxDepth || rd.AttributeCount > MaxAttributes)) throw new XmlException(TooMuch);
            XmlDocument d = new XmlDocument(); d.XmlResolver = null; d.PreserveWhitespace = keepSpaces;
            using (XmlReader rd = Reader(t)) d.Load(rd);
            return d;
        }
        static XmlReader Reader(string t) { XmlReaderSettings st = new XmlReaderSettings(); st.DtdProcessing = DtdProcessing.Prohibit; st.XmlResolver = null; return XmlReader.Create(new StringReader(t), st); }
        // What is wrong, without the file's own text that .NET puts in its message
        public static string Damage(XmlException ex) { return ex.Message == TooMuch ? TooMuch : "it is not valid XML" + (ex.LineNumber > 0 ? ", line " + ex.LineNumber : ""); }
        // action -> section -> its inputs, for everything that is really bound
        static Dictionary<string, Dictionary<string, List<string>>> Bound(XmlDocument doc) {
            Dictionary<string, Dictionary<string, List<string>>> all = new Dictionary<string, Dictionary<string, List<string>>>();
            foreach (Rebind rb in Rebind.All(doc)) {
                if (rb.In.Input.Length == 0) continue;
                Dictionary<string, List<string>> per; if (!all.TryGetValue(rb.Action, out per)) all[rb.Action] = per = new Dictionary<string, List<string>>();
                List<string> l; if (!per.TryGetValue(rb.Section, out l)) per[rb.Section] = l = new List<string>(); Few(l, rb.In.Show);
            }
            return all;
        }
        // The import keeps only the last <rebind>, so a blank stick bind after an axis clears it.
        static bool HasStickAxis(XmlDocument doc, string action) {
            string last = "";
            foreach (Rebind rb in Rebind.All(doc)) if (rb.Section == FlightSection && rb.Action == action && rb.In.Dev == "js") last = rb.In.Show;
            return StickAxis.IsMatch(last);
        }

        // ---- the endpoint ---------------------------------------------------------------------
        // GET /api/binds/check. ok:false = nothing could be checked (msg says why).
        public static string Json() {
            try {
                string xml = BindsServer.ReadFile(BindsServer.ProfilePath());
                if (xml == null) return Fail("the saved profile could not be read");
                Report r;
                try { r = Check(xml, InstalledGames()); }
                catch (XmlException) { return Fail("the saved profile is not valid XML"); }
                return "{\"ok\":true,\"warnings\":" + Arr(r.Warnings) + ",\"notChecked\":" + Arr(r.NotChecked) + "}";
            } catch (Exception ex) { return Fail(ex.Message); }
        }
        static string Fail(string why) { return "{\"ok\":false,\"msg\":" + BindsServer.JStr(why) + "}"; }
        static string Arr(List<string> l) {
            StringBuilder sb = new StringBuilder("[");
            for (int i = 0; i < l.Count; i++) { if (i > 0) sb.Append(','); sb.Append(BindsServer.JStr(l[i])); }
            return sb.Append(']').ToString();
        }

        // ---- what each installed channel has ----------------------------------------------------
        // The channels Deploy writes to.
        public static List<Game> InstalledGames() {
            List<Game> l = new List<Game>(); string sc = BindsServer.Sc();
            foreach (string[] t in BindsServer.DeployTargets()) if (t[0] != "iCloud") l.Add(ReadGame(t[0], Path.Combine(sc, t[0])));
            if (l.Count == 0) { Game none = new Game(); none.Name = "Star Citizen"; none.Error = "no installed channel was found"; l.Add(none); }
            return l;
        }

        static readonly object cacheLock = new object();
        static readonly Dictionary<string, Dictionary<string, HashSet<string>>> cache = new Dictionary<string, Dictionary<string, HashSet<string>>>();
        static readonly Failures failed = new Failures();

        // Files that could not be read, by the same key as the cache. Reading one takes seconds, so it is not tried again on every
        // request; but it may only have been locked for a moment, so it is tried again after a while.
        internal class Failures {
            internal static TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
            readonly Dictionary<string, KeyValuePair<DateTime, string>> l = new Dictionary<string, KeyValuePair<DateTime, string>>();
            public string Get(string key) { KeyValuePair<DateTime, string> f; if (!l.TryGetValue(key, out f)) return null; TimeSpan ago = DateTime.UtcNow - f.Key; return ago >= TimeSpan.Zero && ago < RetryAfter ? f.Value : null; }
            public string Add(string key, Exception ex) { string why = ex.Message.TrimEnd('.'); if (l.Count > 100) l.Clear(); l[key] = new KeyValuePair<DateTime, string>(DateTime.UtcNow, why); return why; }
        }

        // null when unknown: the version is only a label and a tie-break
        public static Version VersionOf(string dir) {
            try {
                string id = Path.Combine(dir, "build_manifest.id");
                Match m = File.Exists(id) ? Regex.Match(File.ReadAllText(id), "\"Version\"\\s*:\\s*\"([0-9.]+)\"") : Match.Empty;
                Version v; if (m.Success && Version.TryParse(m.Groups[1].Value, out v)) return v;
            } catch { }
            return null;
        }

        public static Game ReadGame(string name, string dir) {
            Game g = new Game(); g.Name = name;
            g.Version = VersionOf(dir);
            try {
                FileInfo f = new FileInfo(Path.Combine(dir, "Data.p4k"));
                if (!f.Exists) { g.Error = "it has no Data.p4k"; return g; }
                string key = f.FullName + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks;   // a patch changes it
                lock (cacheLock) {
                    Dictionary<string, HashSet<string>> s;
                    if (!cache.TryGetValue(key, out s)) {
                        string why = failed.Get(key); if (why != null) throw new InvalidDataException(why);
                        try { s = Sections(Unpack(f.FullName)); } catch (Exception ex) { failed.Add(key, ex); throw; }
                        cache[key] = s;
                    }
                    g.Sections = s;
                }
            } catch (Exception ex) { g.Error = "the game's action list could not be read (" + ex.Message.TrimEnd('.') + ")"; }
            return g;
        }

        public const string Wanted = @"Data\Libs\Config\defaultProfile.xml";

        static byte[] Unpack(string p4k) { return UnpackAll(p4k, new[] { Wanted })[Wanted]; }

        // Files out of the p4k, a zip64 archive (about 1.4 million entries, so its directory is streamed, not loaded).
        public static Dictionary<string, byte[]> UnpackAll(string p4k, string[] wanted) {
            Dictionary<string, byte[]> got = new Dictionary<string, byte[]>();
            using (FileStream fs = new FileStream(p4k, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
            using (BinaryReader br = new BinaryReader(fs)) {
                int tail = (int)Math.Min(fs.Length, 65536 + 42); fs.Seek(-tail, SeekOrigin.End); byte[] t = br.ReadBytes(tail);
                int loc = tail - 20; while (loc >= 0 && BitConverter.ToUInt32(t, loc) != 0x07064b50) loc--;
                if (loc < 0) throw new InvalidDataException("Data.p4k has no zip64 directory");
                fs.Seek(BitConverter.ToInt64(t, loc + 8) + 32, SeekOrigin.Begin);
                long count = br.ReadInt64(); br.ReadInt64(); fs.Seek(br.ReadInt64(), SeekOrigin.Begin);
                for (long k = 0; k < count; k++) {
                    byte[] h = br.ReadBytes(46);
                    if (h.Length < 46 || BitConverter.ToUInt32(h, 0) != 0x02014b50) throw new InvalidDataException("the Data.p4k directory is damaged");
                    int nl = BitConverter.ToUInt16(h, 28), xl = BitConverter.ToUInt16(h, 30), cl = BitConverter.ToUInt16(h, 32);
                    byte[] v = br.ReadBytes(nl + xl + cl);
                    string want = null;
                    foreach (string w in wanted) if (nl == w.Length && string.Equals(Encoding.ASCII.GetString(v, 0, nl).Replace('/', '\\'), w, StringComparison.OrdinalIgnoreCase)) want = w;
                    if (want == null) continue;
                    string file = Path.GetFileName(want); long next = fs.Position;
                    long csize = BitConverter.ToUInt32(h, 20), usize = BitConverter.ToUInt32(h, 24), off = BitConverter.ToUInt32(h, 42);
                    for (int x = nl; x + 4 <= nl + xl; x += 4 + BitConverter.ToUInt16(v, x + 2)) {
                        if (BitConverter.ToUInt16(v, x) != 1) continue;   // 1 = the zip64 sizes
                        int q = x + 4;
                        if (usize == uint.MaxValue) { usize = BitConverter.ToInt64(v, q); q += 8; }
                        if (csize == uint.MaxValue) { csize = BitConverter.ToInt64(v, q); q += 8; }
                        if (off == uint.MaxValue) off = BitConverter.ToInt64(v, q);
                    }
                    if (csize <= 0 || csize > (16 << 20) || usize <= 0 || usize > (64 << 20)) throw new InvalidDataException(file + " has an unexpected size");
                    fs.Seek(off + 26, SeekOrigin.Begin); int skip = br.ReadUInt16() + br.ReadUInt16(); fs.Seek(skip, SeekOrigin.Current);
                    byte[] raw = br.ReadBytes((int)csize);
                    if (raw.Length != csize) throw new InvalidDataException("Data.p4k ends too early");
                    if (BitConverter.ToUInt16(h, 10) != 0) raw = Zstd(raw, (int)usize, file);
                    if (raw.Length != usize || Crc32C(raw) != BitConverter.ToUInt32(h, 16)) throw new InvalidDataException(file + " did not unpack correctly");
                    got[want] = raw; if (got.Count == wanted.Length) return got;
                    fs.Seek(next, SeekOrigin.Begin);
                }
            }
            foreach (string w in wanted) if (!got.ContainsKey(w)) throw new InvalidDataException("Data.p4k has no " + Path.GetFileName(w));
            return got;
        }

        // .NET Framework has no zstd, but the tar.exe that ships with Windows 11 does. zstd frames can be joined, so
        // the packed file goes between two small uncompressed ones, a tar header and the tar's end, and tar prints
        // the file inside. A Windows whose tar can't do it = "not checked".
        static byte[] Zstd(byte[] data, int usize, string file) {
            byte[] head = new byte[512];
            Encoding.ASCII.GetBytes("a").CopyTo(head, 0);
            Encoding.ASCII.GetBytes("0000644").CopyTo(head, 100);
            Encoding.ASCII.GetBytes(Convert.ToString(usize, 8).PadLeft(11, '0')).CopyTo(head, 124);
            Encoding.ASCII.GetBytes("00000000000").CopyTo(head, 136);
            Encoding.ASCII.GetBytes("        0").CopyTo(head, 148);   // the checksum counts as spaces; '0' = a plain file
            Encoding.ASCII.GetBytes("ustar\00000").CopyTo(head, 257);
            int sum = 0; foreach (byte b in head) sum += b;
            Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0").CopyTo(head, 148);

            string tmp = Path.Combine(Path.GetTempPath(), "sm-binds-" + Guid.NewGuid().ToString("N") + ".tar.zst");
            try {
                using (BinaryWriter w = new BinaryWriter(File.Create(tmp))) {
                    PlainFrame(w, head); w.Write(data); PlainFrame(w, new byte[(512 - usize % 512) % 512 + 1024]);
                }
                using (Process p = Process.Start(Tar(tmp)))
                using (new Timer(delegate { try { p.Kill(); } catch { } }, null, 20000, Timeout.Infinite))
                using (MemoryStream o = new MemoryStream()) {
                    p.StandardOutput.BaseStream.CopyTo(o); p.WaitForExit();
                    if (p.ExitCode != 0) throw new InvalidDataException("Windows could not unpack " + file);
                    return o.ToArray();
                }
            } finally { try { File.Delete(tmp); } catch { } }
        }
        // A tar without zstd of its own looks for a zstd program: only Windows' own folder is searched
        internal static ProcessStartInfo Tar(string file) {
            string sys = Environment.SystemDirectory; ProcessStartInfo si = new ProcessStartInfo(Path.Combine(sys, "tar.exe"), "-xOf \"" + file + "\"");
            si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.WorkingDirectory = sys; si.EnvironmentVariables["PATH"] = sys;
            return si;
        }
        static void PlainFrame(BinaryWriter w, byte[] b) {
            w.Write(0xFD2FB528u); w.Write((byte)0xA0); w.Write(b.Length);   // magic, "one segment, 4-byte size", size
            w.Write((byte)(b.Length << 3 | 1)); w.Write((byte)(b.Length >> 5)); w.Write((byte)(b.Length >> 13)); w.Write(b);   // one last, raw block
        }
        // the p4k's checksum is CRC-32C, not the usual zip CRC-32
        public static uint Crc32C(byte[] b) {
            uint c = 0xFFFFFFFF;
            foreach (byte x in b) { c ^= x; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0x82F63B78 : c >> 1; }
            return ~c;
        }

        // CryXmlB: "CryXmlB\0", then (offset, count) of the nodes, attributes, child list and strings.
        // Only <actionmap name> and the <action name> directly inside one matter here.
        static Dictionary<string, HashSet<string>> Sections(byte[] b) {
            if (b.Length < 44 || Encoding.ASCII.GetString(b, 0, 7) != "CryXmlB") throw new InvalidDataException("defaultProfile.xml is in an unknown format");
            int nodes = BitConverter.ToInt32(b, 12), count = BitConverter.ToInt32(b, 16), attrs = BitConverter.ToInt32(b, 20), str = BitConverter.ToInt32(b, 36);
            Dictionary<int, string> maps = new Dictionary<int, string>();
            Dictionary<string, HashSet<string>> all = new Dictionary<string, HashSet<string>>();
            for (int i = 0; i < count; i++) {   // a parent always comes before its children
                int p = nodes + i * 28; string tag = Str(b, str + BitConverter.ToInt32(b, p));
                bool map = tag == "actionmap"; string section = null;
                if (!map && (tag != "action" || !maps.TryGetValue(BitConverter.ToInt32(b, p + 12), out section))) continue;
                string name = null; int n = BitConverter.ToInt16(b, p + 8), first = BitConverter.ToInt32(b, p + 16);
                for (int k = 0; k < n; k++) { int a = attrs + (first + k) * 8; if (Str(b, str + BitConverter.ToInt32(b, a)) == "name") name = Str(b, str + BitConverter.ToInt32(b, a + 4)); }
                if (name == null) continue;
                if (map) { maps[i] = name; if (!all.ContainsKey(name)) all[name] = new HashSet<string>(); }
                else all[section].Add(name);
            }
            // an empty or strange list would make every bind look dead
            HashSet<string> flight;
            if (!all.TryGetValue(FlightSection, out flight) || !flight.Contains("v_pitch")) throw new InvalidDataException("defaultProfile.xml has no flight controls in it");
            return all;
        }
        static string Str(byte[] b, int at) { int e = at; while (b[e] != 0) e++; return Encoding.UTF8.GetString(b, at, e - at); }
    }
}
