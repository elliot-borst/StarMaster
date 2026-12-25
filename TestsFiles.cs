// Tests for backup and restore, Claude link, voice playback. Part of StarMaster.Tests.exe (see build-installer.ps1), not of the app.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace StarMaster {
    static class FilesTests {
        static Action<bool, string> Check;

        public static void Run(Action<bool, string> check) {
            Check = check;
            InTemp(CopyTests); InTemp(PartCopyTests); InTemp(BackupListTests); InTemp(ClaudeTests);
            DecodeTests(); InTemp(ClipTests); InTemp(MixTests); InTemp(HostTests); EngineTests();
            KeyTests(); InTemp(BindsTests); InTemp(LinkTests); InTemp(PruneTests); InTemp(P4kTests); SmallTests();
        }

        // ---- helpers
        static void InTemp(Action<string> test) {
            string d = Path.Combine(Path.GetTempPath(), "sm-files-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d);
            try { test(d); } finally { try { Directory.Delete(d, true); } catch { } }
        }
        static string Put(string text, params string[] path) {
            string f = Path.Combine(path); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, text); return f;
        }
        static string Get(params string[] path) { string f = Path.Combine(path); return File.Exists(f) ? File.ReadAllText(f) : null; }
        // every file below a folder with its content, to show that nothing else changed
        static string Tree(string dir) {
            return string.Join("\n", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).Select(f => f.Substring(dir.Length) + "=" + File.ReadAllText(f)).ToArray());
        }
        static FileStream Lock(string f) { return new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        // a folder that is there but can't be listed
        static void Unlistable(string dir, Action body) {
            FileSystemAccessRule no = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory, AccessControlType.Deny);
            DirectorySecurity s = Directory.GetAccessControl(dir, AccessControlSections.Access); s.AddAccessRule(no); Directory.SetAccessControl(dir, s);
            try { body(); } finally { s.RemoveAccessRule(no); Directory.SetAccessControl(dir, s); }
        }

        // ---- backup / restore (BackupForm.cs)
        static void CopyTests(string d) {
            string src = Path.Combine(d, "LIVE"), dst = Path.Combine(d, "HOTFIX"); List<string> said = new List<string>(); Action<string> log = said.Add;
            Put("maps", src, "user", "client", "0", "Profiles", "default", "actionmaps.xml"); Put("top", src, "user", "top.txt"); Directory.CreateDirectory(Path.Combine(src, "user", "empty"));
            Put("names", src, "data", "Localization", "english", "global.ini"); Put("other data", src, "data", "other.txt"); Put("cfg", src, "user.cfg"); Put("huge", src, "Data.p4k");
            string before = Tree(src);
            Put("old", dst, "user", "client", "0", "Profiles", "default", "actionmaps.xml"); Put("only here", dst, "user", "client", "mine.xml"); Put("their game", dst, "Data.p4k");

            int n = BackupOps.Backup(src, dst, true, true, true, log).Copied;
            Check(n == 4 && Get(dst, "user", "client", "0", "Profiles", "default", "actionmaps.xml") == "maps" && Get(dst, "user", "top.txt") == "top" && Get(dst, "data", "Localization", "english", "global.ini") == "names" && Get(dst, "user.cfg") == "cfg", "backup: copies the user folder, localization and user.cfg, replacing older ones (" + n + ")");
            Check(Get(dst, "user", "client", "mine.xml") == "only here", "backup: a file only the target has is kept");
            Check(Get(dst, "Data.p4k") == "their game" && !File.Exists(Path.Combine(dst, "data", "other.txt")), "backup: nothing else of the game is copied");
            Check(Directory.Exists(Path.Combine(dst, "user", "empty")), "backup: empty folders come along");
            Check(Tree(src) == before, "backup: the source is untouched");
            Check(said.SequenceEqual(new[] { "  user\\ (2 file(s))", "  data\\Localization\\ (1 file(s))", "  user.cfg (1 file(s))" }), "backup: says what was copied (" + string.Join("|", said.ToArray()) + ")");

            // the three tick boxes
            Func<bool, bool, bool, string> only = delegate (bool u, bool l, bool c) { string t = Path.Combine(d, "only"); BackupOps.Backup(src, t, u, l, c, log); string r = string.Join(",", Directory.GetFileSystemEntries(t).Select(p => Path.GetFileName(p)).OrderBy(p => p, StringComparer.Ordinal).ToArray()); Directory.Delete(t, true); return r; };
            Check(only(true, false, false) == "user" && only(false, true, false) == "data" && only(false, false, true) == "user.cfg", "backup: only the ticked items are copied, into a new folder");
            Check(BackupOps.Backup(src, Path.Combine(d, "none"), false, false, false, log).Copied == 0 && !Directory.Exists(Path.Combine(d, "none")), "backup: nothing ticked = nothing made");

            // a source without them
            string bare = Path.Combine(d, "bare"); Directory.CreateDirectory(bare); said.Clear(); string had = Tree(dst);
            Check(BackupOps.Backup(bare, dst, true, true, true, log).Copied == 0 && Tree(dst) == had && said.Count == 3 && said.All(m => m.StartsWith("  (no ") && m.EndsWith(" in source)")), "backup: an empty source changes nothing and says so");

            // files the game holds open
            Put("maps 2", src, "user", "client", "0", "Profiles", "default", "actionmaps.xml"); Put("top 2", src, "user", "top.txt"); Put("cfg 2", src, "user.cfg"); said.Clear();
            using (Lock(Path.Combine(src, "user", "top.txt"))) using (Lock(Path.Combine(src, "user.cfg"))) n = BackupOps.Backup(src, dst, true, false, true, log).Copied;
            Check(n == 1 && Get(dst, "user", "client", "0", "Profiles", "default", "actionmaps.xml") == "maps 2" && Get(dst, "user", "top.txt") == "top" && Get(dst, "user.cfg") == "cfg", "backup: a locked file is skipped, the rest is copied, the old copy stays");
            using (Lock(Path.Combine(dst, "user", "top.txt"))) n = BackupOps.Backup(src, dst, true, false, false, log).Copied;
            Check(n == 1 && Get(dst, "user", "top.txt") == "top", "backup: a file locked in the target keeps its content");
            Check(BackupOps.Backup(src, dst, true, false, true, log).Copied == 3 && Get(dst, "user", "top.txt") == "top 2" && Get(dst, "user.cfg") == "cfg 2", "backup: once they are free, a second run gets them");

            // copying a folder onto itself must never empty its files (the screen refuses it earlier)
            before = Tree(src);
            Check(BackupOps.Backup(src, src, true, true, true, log).Copied == 0 && Tree(src) == before, "backup: onto itself does nothing");
            // a folder where the target can't have one
            Put("a file", d, "blocked", "user"); said.Clear();
            Check(BackupOps.Backup(src, Path.Combine(d, "blocked"), true, false, true, log).Copied == 1 && Get(d, "blocked", "user") == "a file" && Get(d, "blocked", "user.cfg") == "cfg 2", "backup: one item failing is reported and doesn't stop the next");
        }

        // a copy that can't get everything: the rest is still copied, and the line on the screen says so
        static void PartCopyTests(string d) {
            Action<string> log = delegate { }; Func<string, bool, CopyResult> back = delegate (string from, bool withCfg) { return BackupOps.Backup(Path.Combine(d, from), Path.Combine(d, "LIVE-20261225-101010"), true, false, withCfg, log); };
            Func<string, string, CopyResult> put = delegate (string from, string to) { return BackupOps.Restore(Path.Combine(d, from), Path.Combine(d, to), true, false, true, log); };
            Put("1", d, "src", "user", "a", "1.txt"); Put("2", d, "src", "user", "b", "2.txt"); Put("3", d, "src", "user", "c", "3.txt"); Put("top", d, "src", "user", "top.txt"); Put("cfg", d, "src", "user.cfg");
            CopyResult r = back("src", true); Check(r.Copied == 5 && r.Skipped == 0 && !r.Warn && r.Text == "backup complete (5 files) \u2192 LIVE-20261225-101010", "backup text: complete (" + r.Text + ")");
            r = put("src", "HOTFIX"); Check(r.Copied == 5 && !r.Warn && r.Text == "done - copied 5 files into HOTFIX. Restart Star Citizen.", "restore text: complete (" + r.Text + ")");
            r = back("nowhere", true); Check(r.Copied == 0 && r.Skipped == 0 && r.Warn && r.Text == "nothing copied - check the tickboxes/channel", "backup text: nothing to copy (" + r.Text + ")");
            Directory.Delete(Path.Combine(d, "LIVE-20261225-101010"), true);

            Unlistable(Path.Combine(d, "src", "user", "b"), delegate { r = back("src", true); });
            Check(r.Copied == 4 && r.Skipped == 1 && Get(d, "LIVE-20261225-101010", "user", "a", "1.txt") == "1" && Get(d, "LIVE-20261225-101010", "user", "c", "3.txt") == "3", "backup: a folder that can't be read doesn't stop the others (" + r.Copied + ")");
            Check(r.Warn && r.Text == "backup NOT complete: 4 files copied, 1 skipped \u2192 LIVE-20261225-101010. b: Windows refused access.", "backup text: refused, and Star Citizen isn't blamed (" + r.Text + ")");
            Unlistable(Path.Combine(d, "src", "user"), delegate { r = BackupOps.Backup(Path.Combine(d, "src"), Path.Combine(d, "x"), true, false, false, log); });
            Check(r.Copied == 0 && r.Skipped == 1 && r.Warn && r.Text == "nothing backed up, 1 skipped. user: Windows refused access.", "backup text: nothing could be read (" + r.Text + ")");

            using (Lock(Path.Combine(d, "src", "user", "a", "1.txt"))) using (Lock(Path.Combine(d, "src", "user.cfg"))) r = put("src", "HOTFIX");
            Check(r.Copied == 3 && r.Skipped == 2 && r.Warn && r.Text == "NOT complete: 3 files copied into HOTFIX, 2 skipped. 1.txt: in use by another program. Close Star Citizen and try again.", "restore text: files in use (" + r.Text + ")");
            using (Lock(Path.Combine(d, "src", "user.cfg"))) r = BackupOps.Restore(Path.Combine(d, "src"), Path.Combine(d, "HOTFIX"), false, false, true, log);
            Check(r.Copied == 0 && r.Warn && r.Text == "nothing copied, 1 skipped. user.cfg: in use by another program. Close Star Citizen and try again.", "restore text: only a file in use (" + r.Text + ")");

            // a copy that breaks off half way must not cost the player the file that was there
            string big = Put(new string('x', 300000), d, "src2", "user", "big.txt"), kept = Put("the old one", d, "T3", "user", "big.txt");
            using (FileStream part = new FileStream(big, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) { part.Lock(200000, 100000); r = put("src2", "T3"); part.Unlock(200000, 100000); }
            Check(r.Skipped == 1 && File.Exists(kept) && File.ReadAllText(kept) == "the old one" && Directory.GetFiles(Path.GetDirectoryName(kept)).Length == 1, "restore: a copy that breaks off leaves the old file (" + r.Text + ")");
            r = put("src2", "T3"); Check(r.Copied == 1 && new FileInfo(kept).Length == 300000 && File.GetLastWriteTimeUtc(kept) == File.GetLastWriteTimeUtc(big) && Directory.GetFiles(Path.GetDirectoryName(kept)).Length == 1, "restore: and works once it can be read");

            // something else has the name
            Put("mine", d, "T1", "user", "b"); Put("mine too", d, "T1", "user", "top.txt", "x.txt"); r = put("src", "T1");
            Check(r.Copied == 3 && r.Skipped == 2 && Get(d, "T1", "user", "a", "1.txt") == "1" && Get(d, "T1", "user", "c", "3.txt") == "3" && Get(d, "T1", "user", "b") == "mine" && Get(d, "T1", "user", "top.txt", "x.txt") == "mine too", "restore: a file or folder in the way stays, the rest is copied (" + r.Text + ")");
            Check(r.Warn && r.Text.EndsWith("2 skipped. top.txt: a folder with that name is in the way."), "restore text: something in the way (" + r.Text + ")");

            // the target path is too long for Windows
            string deep = ""; while (Path.Combine(d, "long", "user", deep).Length < 225) deep = Path.Combine(deep, "abcdefghi");
            Put("deep", d, "long", "user", deep, "f.txt"); Put("z", d, "long", "user", "z", "z.txt"); r = put("long", "a-target-with-a-much-longer-name-than-its-source");
            Check(r.Copied == 1 && r.Skipped == 1 && Get(d, "a-target-with-a-much-longer-name-than-its-source", "user", "z", "z.txt") == "z" && r.Text.EndsWith(": the path is too long for Windows."), "restore: a path that is too long doesn't stop the others (" + r.Text + ")");

            // read-only (many players set it on user.cfg): replaced, and read-only again afterwards; the same for hidden
            string cfg = Put("old", d, "T2", "user.cfg"), top = Put("old", d, "T2", "user", "top.txt"); File.SetAttributes(cfg, FileAttributes.ReadOnly); File.SetAttributes(top, FileAttributes.Hidden | FileAttributes.ReadOnly);
            try {
                r = put("src", "T2"); Check(r.Copied == 5 && !r.Warn && File.ReadAllText(cfg) == "cfg" && File.ReadAllText(top) == "top", "restore: read-only files are replaced (" + r.Text + ")");
                Check((File.GetAttributes(cfg) & FileAttributes.ReadOnly) != 0 && (File.GetAttributes(top) & (FileAttributes.ReadOnly | FileAttributes.Hidden)) == (FileAttributes.ReadOnly | FileAttributes.Hidden), "restore: and are read-only again");
                File.WriteAllText(Path.Combine(d, "src", "user.cfg"), "cfg 2"); using (Lock(Path.Combine(d, "src", "user.cfg"))) r = put("src", "T2");
                Check(r.Skipped == 1 && File.ReadAllText(cfg) == "cfg" && (File.GetAttributes(cfg) & FileAttributes.ReadOnly) != 0, "restore: a read-only file that can't be replaced stays as it was");
                File.SetAttributes(cfg, FileAttributes.Normal); File.SetAttributes(Path.Combine(d, "src", "user.cfg"), FileAttributes.ReadOnly); put("src", "T2");
                Check(File.ReadAllText(cfg) == "cfg 2" && (File.GetAttributes(cfg) & FileAttributes.ReadOnly) != 0, "restore: a file that was read-only in the backup is read-only again");
            } finally { File.SetAttributes(Path.Combine(d, "src", "user.cfg"), FileAttributes.Normal); File.SetAttributes(cfg, FileAttributes.Normal); File.SetAttributes(top, FileAttributes.Normal); }
        }

        static void BackupListTests(string d) {
            string sc = Path.Combine(d, "sc");
            Check(BackupOps.DetectChannels(sc).Length == 0 && BackupOps.DetectChannels("").Length == 0 && BackupOps.DetectChannels("bad|\"path").Length == 0, "channels: a folder that isn't there or isn't a path has none");
            foreach (string p in new[] { @"LIVE\user", @"HOTFIX\data", @"PTU\Bin64", "logs" }) Directory.CreateDirectory(Path.Combine(sc, p));
            Check(BackupOps.DetectChannels(sc).OrderBy(c => c).SequenceEqual(new[] { "HOTFIX", "LIVE" }), "channels: folders with a user or data folder");
            Unlistable(sc, delegate { Check(BackupOps.DetectChannels(sc).Length == 0, "channels: a folder that can't be listed has none"); });
            Check(BackupOps.BackupsRoot.EndsWith(@"\StarMaster\Backups"), "snapshots: kept in StarMaster's own folder");
            BackupOps.Root = Path.Combine(d, "Backups");
            try {
                Check(BackupOps.Snapshots().Length == 0, "snapshots: none yet");
                foreach (string s in new[] { "LIVE-20260101-100000", "LIVE-20261201-100000", "Bindings", "LIVE-20260601-100000" }) Directory.CreateDirectory(Path.Combine(BackupOps.Root, s));
                File.WriteAllText(Path.Combine(BackupOps.Root, "a file.txt"), "x");
                Check(BackupOps.Snapshots().SequenceEqual(new[] { "LIVE-20261201-100000", "LIVE-20260601-100000", "LIVE-20260101-100000" }), "snapshots: newest first, without the binds backups");
                foreach (string s in new[] { "HOTFIX-20261225-093000", "TECH-PREVIEW-20260901-080000", "before the patch", "LIVE-20261399-100000", "another" }) Directory.CreateDirectory(Path.Combine(BackupOps.Root, s));
                string order = string.Join("|", BackupOps.Snapshots());
                Check(order == "HOTFIX-20261225-093000|LIVE-20261201-100000|TECH-PREVIEW-20260901-080000|LIVE-20260601-100000|LIVE-20260101-100000|another|before the patch|LIVE-20261399-100000", "snapshots: newest first whatever the channel, other folders after those (" + order + ")");
                Unlistable(BackupOps.Root, delegate { Check(BackupOps.Snapshots().Length == 0, "snapshots: a folder that can't be listed shows none"); });
            } finally { BackupOps.Root = null; }
        }

        // ---- is StarMaster added to the Claude apps (ClaudeLink.cs)
        static void ClaudeTests(string d) {
            string roam = Path.Combine(d, "roam"), local = Path.Combine(d, "local"), home = Path.Combine(d, "home"), was = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            string id = "local.mcpb.someone.starmaster", ours = "{\"mcpServers\":{\"a\":5,\"b\":{\"args\":[]},\"c\":{\"command\":7},\"sm\":{\"command\":\"C:\\\\x\\\\STARMASTERMCP.EXE\"}}}";
            ClaudeLink.Folder = delegate (Environment.SpecialFolder f) { return f == Environment.SpecialFolder.ApplicationData ? roam : f == Environment.SpecialFolder.LocalApplicationData ? local : home; };
            try {
                Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", null);
                Check(ClaudeLink.Desktop() == ClaudeLink.State.No && ClaudeLink.Code() == ClaudeLink.State.No && ClaudeLink.DesktopExe() == null, "claude: no Claude on this PC");
                string store = Path.Combine(local, "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude"), hand = Path.Combine(roam, "Claude", "claude_desktop_config.json");
                Put("{}", store, "Claude Extensions", id, "manifest.json"); Put("{ \"isEnabled\" : false }", store, "Claude Extensions Settings", id + ".json");
                Check(ClaudeLink.Desktop() == ClaudeLink.State.Off, "claude: the Store app's own folder is looked at too");
                Put("{\"mcpServers\":", hand); Check(ClaudeLink.Desktop() == ClaudeLink.State.Off, "claude: a half-written file doesn't hide what the other folder says");
                Put(ours, hand); Check(ClaudeLink.Desktop() == ClaudeLink.State.Yes, "claude: added in one place wins over switched off in the other");
                File.Delete(hand); Directory.Delete(store, true); Put("{\"mcpServers\":", hand); Check(ClaudeLink.Desktop() == ClaudeLink.State.Unknown, "claude: only a half-written file = couldn't check");
                foreach (string odd in new[] { "[]", "{}", "{\"mcpServers\":[]}", "null" }) { Put(odd, hand); Check(ClaudeLink.Desktop() == ClaudeLink.State.No, "claude: settings without servers (" + odd + ") = not added"); }

                Put(ours, home, ".claude.json"); Check(ClaudeLink.Code() == ClaudeLink.State.Yes, "claude: Claude Code's file in the user folder");
                Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(d, "moved")); Check(ClaudeLink.Code() == ClaudeLink.State.No, "claude: CLAUDE_CONFIG_DIR is where Claude Code looks instead");
                Put(ours, d, "moved", ".claude.json"); Check(ClaudeLink.Code() == ClaudeLink.State.Yes, "claude: found in CLAUDE_CONFIG_DIR");
                using (Lock(Path.Combine(d, "moved", ".claude.json"))) Check(ClaudeLink.Code() == ClaudeLink.State.Unknown, "claude: a locked file = couldn't check");

                string old = Put("", local, "AnthropicClaude", "claude.exe"); Check(ClaudeLink.DesktopExe() == old, "claude: the desktop app's older install");
                string alias = Put("", local, "Microsoft", "WindowsApps", "claude-desktop.exe"); Check(ClaudeLink.DesktopExe() == alias, "claude: the Store app comes first");
            } finally { ClaudeLink.Folder = Environment.GetFolderPath; Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", was); }
        }

        // ---- sound files (VoiceAudio.cs)
        static byte[] Wav(int fmt, int ch, int rate, int bits, params byte[] data) { return Wav(fmt, ch, rate, bits, false, data.Length, data); }
        static byte[] Wav(int fmt, int ch, int rate, int bits, bool extensible, int saysLen, byte[] data) {
            MemoryStream m = new MemoryStream(); BinaryWriter w = new BinaryWriter(m); Action<string> id = delegate (string s) { w.Write(Encoding.ASCII.GetBytes(s)); };
            id("RIFF"); w.Write(0); id("WAVE"); id("LIST"); w.Write(3); w.Write(new byte[4]);   // an odd-sized chunk before the format, with its padding byte
            id("fmt "); w.Write(extensible ? 40 : 16); w.Write((ushort)(extensible ? 0xFFFE : fmt)); w.Write((ushort)ch); w.Write(rate); w.Write(rate * ch * bits / 8); w.Write((ushort)(ch * bits / 8)); w.Write((ushort)bits);
            if (extensible) { w.Write((ushort)22); w.Write((ushort)bits); w.Write(3); w.Write((ushort)fmt); w.Write(new byte[14]); }
            id("data"); w.Write(saysLen); w.Write(data); return m.ToArray();
        }
        static byte[] S16(params short[] v) { return v.SelectMany(x => BitConverter.GetBytes(x)).ToArray(); }
        static bool Same(float[] got, params double[] want) { return got != null && got.Length == want.Length && got.Zip(want, (a, b) => Math.Abs(a - b) < 0.0001).All(x => x); }

        static void DecodeTests() {
            const int R = 48000; Func<byte[], float[]> dec = delegate (byte[] b) { return VoiceAudio.Decode(b, R); };
            Check(Same(dec(Wav(1, 1, R, 8, 128, 192, 0)), 0, 0, 0.5, 0.5, -1, -1), "sound: 8-bit, one channel plays on both sides");
            Check(Same(dec(Wav(1, 2, R, 16, S16(16384, -32768))), 0.5, -1), "sound: 16-bit stereo keeps its sides");
            Check(Same(dec(Wav(1, 1, R, 24, 0, 0, 0x40, 0, 0, 0xC0)), 0.5, 0.5, -0.5, -0.5), "sound: 24-bit, with its sign");
            Check(Same(dec(Wav(1, 1, R, 32, BitConverter.GetBytes(-1073741824))), -0.5, -0.5) && Same(dec(Wav(3, 1, R, 32, BitConverter.GetBytes(0.25f))), 0.25, 0.25), "sound: 32-bit whole numbers and floats");
            Check(Same(dec(Wav(1, 3, R, 16, S16(8192, 16384, 32767))), 0.25, 0.5), "sound: more than two channels = the first two");
            Check(Same(dec(Wav(3, 1, R, 32, true, 4, BitConverter.GetBytes(0.25f))), 0.25, 0.25), "sound: the extensible format's own type is used");
            Check(Same(dec(Wav(1, 1, R, 16, false, 5000, S16(16384))), 0.5, 0.5), "sound: a file cut short plays what is there");
            Check(Same(dec(Wav(1, 1, R, 16)), new double[0]), "sound: no samples = silence, not an error");
            float[] up = dec(Wav(1, 1, R / 2, 16, S16(0, 16384, 0, -16384)));
            Check(up.Length == 16 && up[0] == 0 && Math.Abs(up[14] + 0.5) < 0.0001 && Enumerable.Range(0, 8).All(i => up[i * 2] == up[i * 2 + 1]) && Math.Abs(up[2] - 0.5 * 3 / 7) < 0.0001, "sound: half the rate is stretched to twice the samples, in straight lines");
            byte[] ok = Wav(1, 1, R, 16, S16(1)), notWav = (byte[])ok.Clone(); notWav[8] = (byte)'A'; byte[] neg = (byte[])ok.Clone(); neg[19] = 0xFF;
            Check(dec(new byte[4]) == null && dec(notWav) == null && dec(neg) == null && dec(ok.Take(48).ToArray()) == null, "sound: not a WAV, a broken size or no data = refused");
            Check(dec(Wav(2, 1, R, 16, S16(1))) == null && dec(Wav(1, 0, R, 16, S16(1))) == null && dec(Wav(1, 1, 0, 16, S16(1))) == null && dec(Wav(1, 1, R, 64, new byte[8])) == null && dec(Wav(1, 1, R, 4, 1)) == null && dec(Wav(3, 1, R, 16, S16(1))) == null, "sound: compressed or impossible formats are refused");
        }

        static VoiceAudio Player(string folder) { return new VoiceAudio(folder) { Silent = true }; }
        static List<string> L(params string[] s) { return new List<string>(s); }
        static string Mono(string folder, string name, params short[] v) { string f = Path.Combine(folder, name.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllBytes(f, Wav(1, 1, VoiceAudio.Rate, 16, S16(v))); return name; }
        // the next frames as they would go to the sound device, left side only, in 1/1000 of full volume
        static string Next(VoiceAudio a, int frames) { bool any; return Next(a, frames, out any); }
        static string Next(VoiceAudio a, int frames, out bool any) {
            short[] b = new short[frames * 2]; any = a.Render(b);
            return string.Join(" ", Enumerable.Range(0, frames).Select(i => ((int)Math.Round(b[i * 2] / 32.767)).ToString()).ToArray());
        }

        static void ClipTests(string d) {
            VoiceAudio a = Player(d); Mono(d, "sub/one.wav", 16384); File.WriteAllText(Path.Combine(d, "broken.wav"), "RIFF, but not really");
            float[] one = a.Clip("sub/one.wav");
            Check(Same(one, 0.5, 0.5) && ReferenceEquals(a.Clip("SUB/ONE.wav"), one) && a.MissingFiles.Length == 0, "sound: a clip is read once");
            float[] beep = a.Clip("nope.wav");
            Check(beep.Length > VoiceAudio.Rate / 2 && beep.Max() > 0.3 && ReferenceEquals(a.Clip("broken.wav"), beep) && ReferenceEquals(a.Clip("nope.wav"), beep), "sound: a missing or broken file is a beep, not silence");
            Check(a.MissingFiles.OrderBy(f => f).SequenceEqual(new[] { "broken.wav", "nope.wav" }), "sound: and each is listed once");
        }

        static void MixTests(string d) {
            Mono(d, "tone.wav", 3277, 6554, 9830); Mono(d, "say.wav", 16384, 16384); Mono(d, "loud.wav", 32767, -32768); Mono(d, "a.wav", 3277); Mono(d, "b.wav", 6554);
            foreach (string w in new[] { "weapons/size_5.wav", "weapons/m7a.wav", "weapons/inop.wav" }) Mono(d, w, 16384);
            VoiceAudio a = Player(d); bool any;
            Check(Next(a, 3, out any) == "0 0 0" && !any, "mix: nothing playing is silence");
            a.Loop("missile", "tone.wav", 0);
            Check(a.LoopName == "missile" && Next(a, 5) == "100 200 300 100 200" && Next(a, 2) == "300 100", "mix: the warning tone repeats without a gap");
            a.PlayOnce("chaff", L("say.wav"), 10);
            Check(a.VoiceName == "chaff" && a.VoiceBusy(10) && !a.VoiceBusy(10.001) && Next(a, 4) == "700 800 100 200", "mix: a callout plays over the tone, once");
            a.SetVolume("missile", 0.5); Check(Next(a, 3) == "150 50 100", "mix: each alert has its own volume");
            a.Master = 2; Check(Next(a, 3) == "300 100 200", "mix: the master volume counts for all"); a.Master = 1;
            a.SetMute("missile", true); Check(Next(a, 3, out any) == "0 0 0" && any, "mix: a muted tone is silent"); a.SetMute("missile", false);
            a.StopLoop(); Check(a.LoopName == null && Next(a, 2, out any) == "0 0" && !any, "mix: the tone stops");
            a.Master = 4; a.PlayOnce("chaff", L("loud.wav"), 0); a.Loop("lock", "loud.wav", 0); Check(Next(a, 2) == "1000 -1000", "mix: too loud is cut off, never wrapped round"); a.Master = 1;
            a.PlayOnce("chaff", L("say.wav"), 0); a.Stop(); Check(a.LoopName == null && a.VoiceName == null && Next(a, 2, out any) == "0 0" && !any, "mix: stop ends both");

            a.SetMute("chaff", true); a.PlayOnce("chaff", L("say.wav"), 0); Check(a.VoiceName == null && Next(a, 1) == "0", "mix: a muted callout isn't started");
            a.SetVolume("chaff", 0.5); a.Test(new VAlert { Name = "chaff", Sound = "say.wav" });
            Check(a.VoiceName == "chaff" && Next(a, 3) == "250 250 0", "mix: the Test button plays a muted alert, at its volume");
            a.SetMute("chaff", false); a.SetVolume("chaff", 1); a.PlayOnce("chaff", L("say.wav"), 0); Check(Next(a, 1) == "500", "mix: the test volume is gone afterwards");
            a.SetVolume("chaff", -3); Check(a.Volume("chaff") == 0 && a.Volume("never set") == 1, "mix: no volume below zero, full when never set");

            // several clips in a row: 80 ms apart
            const int Gap = 3840; short[] b = new short[(Gap + 3) * 2]; a.PlayOnce("systems", L("a.wav", "b.wav"), 5); double until = a.VoiceUntil; a.Render(b);
            Check(Math.Round(b[0] / 32.767) == 100 && Math.Round(b[(Gap + 1) * 2] / 32.767) == 200 && b.Count(x => x != 0) == 4 && Math.Abs(until - 5 - (Gap + 2) / 48000.0) < 1e-9, "mix: a sentence is its clips with a short pause between");
            a.Test(new VAlert { Name = "weapon_inop", Sound = "x.wav" }); b = new short[(2 * Gap + 3) * 2]; a.Render(b);
            Check(b.Count(x => x != 0) == 6 && a.MissingFiles.Length == 0, "mix: testing the weapon alert says a whole example sentence");
        }

        // ---- the voice alerts' background part
        static Dictionary<string, object> Frame(params object[] pathValue) {
            Dictionary<string, object> root = new Dictionary<string, object>();
            for (int i = 0; i < pathValue.Length; i += 2) {
                string[] p = ((string)pathValue[i]).Split('.'); Dictionary<string, object> at = root; object next;
                for (int k = 0; k < p.Length - 1; k++) { if (!at.TryGetValue(p[k], out next)) at[p[k]] = next = new Dictionary<string, object>(); at = (Dictionary<string, object>)next; }
                at[p[p.Length - 1]] = pathValue[i + 1];
            }
            return root;
        }
        const string St = "vehicle.state.", In = St + "flight.instruments.", An = St + "annunciators.", Se = St + "flight.settings.";
        static bool Wait(Func<bool> done) { DateTime end = DateTime.UtcNow.AddSeconds(5); while (!done()) { if (DateTime.UtcNow > end) return false; Thread.Sleep(10); } return true; }

        static void HostTests(string d) {
            string ship, cls, off; List<string> active; Func<bool> live = delegate { return VoiceHost.Snapshot(out ship, out cls, out off, out active); };
            Mono(d, "missile.wav", 3277); Put("", d, "ships.txt"); Put("", d, "weapons.txt");
            VoiceHost.SetOn(true); Check(!VoiceHost.On, "voice host: can't be switched on before the sounds are loaded");
            try {
                VoiceHost.Init(d); VoiceHost.Audio.Silent = true; VoiceHost.OnFrame(Frame()); Check(!VoiceHost.On && !live(), "voice host: off until switched on, frames are ignored");
                VoiceHost.SetOn(true); VoiceHost.SetOn(true); Check(VoiceHost.On && !live(), "voice host: on, no game data yet");
                VoiceHost.OnFrame(Frame(St + "class_name", "DRAK_Corsair", An + "misl", 1L));
                Check(VoiceHost.Snapshot(out ship, out cls, out off, out active) && ship == "DRAK_Corsair" && cls == ShipClasses.Standard(null).Info("DRAK_Corsair").Cls && active.Count == 0, "voice host: shows the ship and its class");
                // one frame only: the alert has to hold for a moment, and the ticker counts it down without new frames
                VoiceHost.OnFrame(Frame(St + "class_name", "DRAK_Corsair", An + "misl", 6L));
                Check(Wait(delegate { return VoiceHost.Audio.LoopName == "missile"; }), "voice host: a missile warning starts between frames");
                VoiceHost.Snapshot(out ship, out cls, out off, out active); Check(active.Contains("missile") && off == "no flight frame", "voice host: shows the active alert and why ground alerts are off");
                VoiceHost.LastError = null; VoiceHost.OnFrame(null); Check(VoiceHost.LastError != null && VoiceHost.On, "voice host: a bad frame is noted and doesn't end it");
                VoiceHost.SetOn(false); Check(!VoiceHost.On && VoiceHost.Audio.LoopName == null && !VoiceHost.Snapshot(out ship, out cls, out off, out active) && ship == null && active.Count == 0, "voice host: switching off stops the sound");
                VoiceHost.SetOn(true); Check(!VoiceHost.Snapshot(out ship, out cls, out off, out active) && ship == null, "voice host: switched on again, it starts afresh");
            } finally { VoiceHost.SetOn(false); VoiceHost.Audio = null; VoiceHost.LastError = null; }
        }

        // ---- alert rules the recordings don't reach (VoiceAlerts.cs)
        static void EngineTests() {
            const double Step = 0.0625;
            Func<Func<int, Dictionary<string, object>>, int, Action<FakePlayer>, FakePlayer> fly = delegate (Func<int, Dictionary<string, object>> frame, int n, Action<FakePlayer> set) {
                FakePlayer p = new FakePlayer(0.1); if (set != null) set(p);
                VGameState s = new VGameState(ShipClasses.WingGuns, null) { ProtoZeros = true }; VEngine e = new VEngine(p, ShipClasses.Standard(null), VAlerts.Catalog());
                for (int i = 0; i < n; i++) { s.Update(frame(i), 100 + i * Step); e.Tick(s, 100 + i * Step); }
                return p;
            };
            // straight down at 200 m/s, 300 m up; the second pilot is braking hard enough to stop in time
            Func<double, Func<int, Dictionary<string, object>>> dive = delegate (double brake) { return delegate (int i) {
                double t = i * Step, v = -200 + brake * t; return Frame(St + "power.engines", true, In + "radar_altitude", 300 - 200 * t + brake * t * t / 2, In + "altitude", 1000.0, In + "vertical_speed_indicator", v, In + "speed", -v); }; };
            Check(fly(dive(0), 10, null).Calls.Contains("play pull_up pull_up.wav"), "voice rules: diving at the ground = pull up");
            Check(!fly(dive(100), 10, null).Calls.Any(c => c.Contains("pull_up") || c.Contains("sink_rate")), "voice rules: no pull up while the ship is already braking out of it");
            Check(!fly(dive(0), 10, delegate (FakePlayer p) { p.SetMute("pull_up", true); }).Calls.Any(c => c.Contains("pull_up")), "voice rules: a muted alert isn't played");

            // both assists off: only the thruster lamp tells a quantum jump
            Func<int, Dictionary<string, object>> jump = delegate (int i) { double t = i * Step; bool on = t >= 4 && t < 7;
                return Frame(An + "qdrv", t >= 4 ? 1L : 2L, An + "thr", on ? 5L : 1L, Se + "ifcs_g_safe.enabled", false, Se + "ifcs_esp.enabled", false); };
            List<string> said = fly(jump, 140, null).Calls; int start = said.IndexOf("play quantum_jump quantum_jump.wav"), end = said.IndexOf("play quantum_complete quantum_complete.wav");
            Check(start >= 0 && end > start, "voice rules: with the flight assists off a quantum jump is still noticed (" + string.Join("; ", said.ToArray()) + ")");

            // the two layers: a tone starts and stops, whatever else is said
            said = fly(delegate (int i) { return Frame(An + "misl", i < 20 ? 6L : 1L, "weapons.missing", 1L); }, 60, null).Calls;
            Check(said.IndexOf("loop missile") >= 0 && said.IndexOf("stop missile") > said.IndexOf("loop missile") && said.Count(c => c.StartsWith("play chaff ")) == 1, "voice rules: the missile tone stops when the missile is gone (" + string.Join("; ", said.ToArray()) + ")");
        }

        // ---- the last gaps
        static void KeyTests() {
            foreach (string k in new[] { "lshift|L Shift|A0", "rshift|R Shift|A1", "lctrl|L Ctrl|A2", "rctrl|R Ctrl|A3" }) {
                string[] p = k.Split('|'); byte[] b = RemoteKeys.Parse(p[0] + "+a");
                Check(RemoteKeys.Pretty(p[0]) == p[1] && b.Length == 2 && b[0].ToString("X2") == p[2] && b[1] == 0x41, "keys: " + p[1]);
            }
            // name|shown as|Windows' virtual key
            foreach (string k in new[] { "lbracket|[|DB", "rbracket|]|DD", "np_add|Num +|6B", "np_subtract|Num -|6D", "np_multiply|Num *|6A", "np_divide|Num /|6F", "np_period|Num .|6E", "space|Space|20", "enter|Enter|0D", "tab|TAB|09", "backspace|Backspace|08",
                "minus|Minus|BD", "equals|Equals|BB", "comma|Comma|BC", "period|Period|BE", "slash|Slash|BF", "semicolon|Semicolon|BA", "apostrophe|Apostrophe|DE", "backslash|Backslash|DC", "grave|Grave|C0" }) {
                string[] p = k.Split('|'); byte[] b = RemoteKeys.Parse(p[0]);
                Check(RemoteKeys.Pretty(p[0]) == p[1] && b != null && b.Length == 1 && b[0].ToString("X2") == p[2], "keys: " + p[0] + " is shown and pressed right");
            }
            Check(RemoteKeys.Pretty("np_enter") == "Num Enter" && RemoteKeys.Parse("np_enter") == null, "keys: the numpad's Enter is shown but not pressed as the other one");
        }

        static void SmallTests() {
            GsSetting high = new GsSetting { Values = new[] { null, null, "3", "4" } };
            Check(GameSettings.PresetValue(high, 1) == "3" && GameSettings.PresetValue(high, 5) == "4" && GameSettings.PresetValue(new GsSetting { Values = new string[2] }, 1) == null, "game settings: a preset below a setting's lowest level gives its lowest");
            Check(GameSettings.IndexOf(high, "4") == 3 && GameSettings.IndexOf(high, "9") == -1 && GameSettings.IndexOf(new GsSetting(), "1") == -1, "game settings: an unknown value has no level");
            foreach (string bad in new[] { "{\"a\":[1 2]}", "{\"a\":\"open", "{\"a\":1", "{\"a\" 1}", "{a:1}", "{\"a\":\"\\x\"}", "{\"a\":01}", "{\"a\":\u0663}", "{\"a\":1\u0660}", "{\"a\":1.\u0661}", "{\"a\":1e\uFF11}", "{\"a\":1.}", "{\"a\":1e}", "{\"a\":tru}", "{\"a\":1,}", "{} {}", "[]", "" }) Check(!JsonCheck.IsObject(bad), "json: refuses " + bad);
            Check(JsonCheck.IsObject(" {\"a\":[1,-2.5e+3,true,null,\"\\u00e9\\n\",{}]}\r\n"), "json: accepts every kind of value");
            Check(!LocOverrides.InGroup("Weapons", "vehicle_NameX") && LocOverrides.List("vehicle_NameX=Y", "Weapons").Count == 0, "overrides: a group we don't have is empty");
        }

        static void BindsTests(string d) {
            foreach (string t in new[] { "html|text/html; charset=utf-8", "json|application/json; charset=utf-8", "xml|application/xml; charset=utf-8", "SVG|image/svg+xml", "png|image/png", "jpg|image/jpeg", "jpeg|image/jpeg", "gif|image/gif", "webp|image/webp", "ico|image/x-icon", "woff|font/woff", "ttf|font/ttf", "otf|font/otf", "txt|text/plain; charset=utf-8", "md|text/plain; charset=utf-8" })
                Check(BindsServer.ContentType("x/y." + t.Split('|')[0]) == t.Split('|')[1], "binds: content type of ." + t.Split('|')[0]);
            Check(BindsServer.JStr("a\r\t\u0001") == "\"a\\r\\t\\u0001\"", "binds: JStr escapes control characters");
            string sc = Path.Combine(d, "sc"), home = Path.Combine(d, "home"), prof = Put("<a><rebind/></a>", home, BindsServer.ProfileName);
            Put("<a><rebind/></a>\n", sc, "LIVE", BindsServer.ProfileRel); string maps = Put("<maps/>", sc, "LIVE", BindsServer.ActionMapsRel); Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(sc, "PTU", BindsServer.ProfileRel)));
            File.SetLastWriteTimeUtc(maps, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            BindsServer.HomeRoot = delegate { return home; }; BindsServer.ScRoot = delegate { return sc; }; BindsServer.ICloudRoot = delegate { return Path.Combine(d, "none"); };
            try {
                string j = BindsServer.StatusJson(); int ptu = j.IndexOf("\"name\":\"PTU\"");
                Check(JsonCheck.IsObject(j) && j.Contains("\"actionmaps\":" + BindsServer.JStr(maps) + ",\"actionmapsBytes\":7,\"actionmapsModified\":\"2026-01-02 03:04:05\"}") && j.IndexOf("\"actionmaps\"", ptu) < 0, "binds: status shows the game's own binds where there are any (" + j + ")");
                using (Lock(prof)) Check(BindsServer.WriteProfileAtomic(prof, "<b/>") != null, "binds: a locked profile is an error");
                Check(File.ReadAllText(prof) == "<a><rebind/></a>", "binds: and keeps its content");
                Unlistable(sc, delegate { string why; Check(BindsServer.DeployTargets(out why).Count == 0 && why.StartsWith("the Star Citizen folder " + sc + " could not be listed: "), "binds: a Star Citizen folder that can't be listed is said (" + why + ")"); });
                string photos = Path.GetDirectoryName(Put("x", home, "photos", "k.png"));
                Unlistable(photos, delegate { Check((BindsServer.DeletePhoto("k") ?? "").StartsWith("the photos folder could not be listed: "), "photos: a folder that can't be listed is not a successful delete"); });
                Check(File.Exists(Path.Combine(photos, "k.png")), "photos: the photo is still there");
                // a save or deploy only takes a binding profile
                string live = Path.Combine(sc, "LIVE", BindsServer.ProfileRel), good = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ActionMaps version=\"1\" profileName=\"X\">\n <options type=\"joystick\" instance=\"1\" Product=\" VKB &amp; co   {0201231D-0000}\"/>\n <actionmap name=\"a\"/>\n</ActionMaps>\n", bad;
                BindBackups.Root = delegate { return Path.Combine(d, "bk"); };
                File.WriteAllText(prof, good); string liveWas = File.ReadAllText(live);
                foreach (string x in new[] { "|empty", "  \r\n|empty", "nonsense|damaged", "<ActionMaps>|damaged", good.Substring(0, good.Length / 2) + "|damaged", good + good + "|damaged", "<html></html>|not a Star Citizen", "<Attributes/>|not a Star Citizen", "<x><ActionMaps/></x>|not a Star Citizen", "<!DOCTYPE ActionMaps [<!ENTITY e \"x\">]><ActionMaps>&e;</ActionMaps>|damaged" }) {
                    int cut = x.LastIndexOf('|'); bad = x.Substring(0, cut); string why = BindsServer.SaveProfile(bad);
                    Check(why != null && why.StartsWith("the profile is ") && why.Contains(x.Substring(cut + 1)) && why.EndsWith(", so nothing was saved") && File.ReadAllText(prof) == good && !Directory.Exists(Path.Combine(d, "bk")), "binds: a save that isn't a profile is refused, the old one stays (" + why + ")");
                    File.WriteAllText(prof, bad); why = BindsServer.Deploy(true, null);
                    Check(why != null && why.StartsWith("the profile is ") && why.EndsWith(", so nothing was deployed") && File.ReadAllText(live) == liveWas, "binds: a damaged profile isn't deployed (" + why + ")");
                    File.WriteAllText(prof, good);
                }
                // what the game and the editors make: with or without a header, a BOM, the ActionProfiles wrapper or any binds; also over a damaged file
                File.WriteAllText(prof, "");
                foreach (string x in new[] { good, "\uFEFF" + good, "<ActionMaps/>", "<ActionMaps><ActionProfiles version=\"1\"><actionmap name=\"a\"><action name=\"b\"><rebind input=\"js1_ \"/></action></actionmap></ActionProfiles></ActionMaps>", "<!-- mine -->\n<ActionMaps profileName=\"X\"><CustomisationUIHeader label=\"\u00e9 \u65e5\"/><modifiers /></ActionMaps>" }) {
                    string why = BindsServer.SaveProfile(x); Check(why == null && BindsServer.ReadFile(prof).TrimStart('\uFEFF') == x.TrimStart('\uFEFF').Replace("\n", BindsServer.DetectEol(BindsServer.ReadFile(prof))), "binds: a real profile is saved (" + why + ")");
                }
                Check(BindsServer.Deploy(false, null) == null && File.ReadAllText(live) == File.ReadAllText(prof), "binds: and deployed");
                BindBackups.Root = null;

                // only what is really inside web\ and photos\ is served
                Put("page", home, "web", "js", "a.js"); Put("no", home, "web-old", "a.txt"); Put("no", home, "photos-old", "k.png"); string at = home.Replace('\\', '/');
                Func<string, bool> web = delegate (string p) { try { return BindsServer.ServeWeb(p) != null; } catch (Exception e) { Check(false, "binds: web threw for " + p + ": " + e.Message); return true; } }, photo = delegate (string p) { try { return BindsServer.ServePhoto(p) != null; } catch (Exception e) { Check(false, "photos: threw for " + p + ": " + e.Message); return true; } };
                Check(web("js/a.js") && web("/js\\a.js") && photo("/k.png"), "binds: files inside are served");
                foreach (string p in new[] { at + "/web-old/a.txt", at + "/web/js/a.js", at + "/" + BindsServer.ProfileName, "\\js\\a.js", "c:js/a.js", "../web-old/a.txt", "a:b:c", "js/a:b:c", "a|b", "a*", "js/a.js/", "js", "con", new string('x', 400) }) Check(!web(p) && !photo(p), "binds: not served: " + p);
                Check(!photo(at + "/photos-old/k.png") && !photo(at + "/photos/k.png") && !photo("") && !photo(null), "photos: not served from anywhere else");
                BindsServer.HomeRoot = delegate { return "bad|folder"; }; Check(BindsCheck.Json().StartsWith("{\"ok\":false,\"msg\":"), "check: an impossible folder = could not check");
            } finally { BindsServer.HomeRoot = null; BindsServer.ScRoot = null; BindsServer.ICloudRoot = null; BindBackups.Root = null; }

            // an action neither installed version has: both are told, the older one isn't excused
            Func<string, BindsCheck.Game> g = delegate (string v) { BindsCheck.Game x = new BindsCheck.Game { Name = "V" + v, Version = new Version(v), Sections = new Dictionary<string, HashSet<string>>() }; x.Sections["spaceship_general"] = new HashSet<string> { "v_other" }; return x; };
            BindsCheck.Report r = BindsCheck.Check("<ActionMaps><actionmap name=\"spaceship_general\"><action name=\"v_gone\"><rebind input=\"js1_button1\"/></action></actionmap></ActionMaps>", new List<BindsCheck.Game> { g("4.8"), g("5.0") });
            Check(r.Warnings.Count(w => w.Contains("v_gone") && w.EndsWith("does not have that action.")) == 2, "check: an action no version has is reported for each");
        }

        // ---- links (junctions need no rights; a symlink does)
        internal static void Link(string at, string to) {
            System.Diagnostics.ProcessStartInfo s = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /J \"" + at + "\" \"" + to + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(s)) p.WaitForExit(); if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) == 0) throw new IOException("no junction at " + at);
        }
        // the folder a player picks may be a link; one further down is left alone, and what it points to stays as it is
        static void LinkTests(string d) {
            string outside = Path.Combine(d, "outside"), home = Path.Combine(d, "home"), bk = Path.Combine(d, "bk"); List<string> links = new List<string>(); Action<string, string> link = delegate (string at, string to) { Directory.CreateDirectory(Path.GetDirectoryName(at)); Link(at, to); links.Add(at); };
            Put("mine", outside, "k.png"); Put("mine", outside, "LIVE.xml"); Put("<a/>", outside, "saves", "actionmaps.LIVE.20260101-000000.xml"); Put("mine", outside, "sub", "x.txt"); string before = Tree(outside);
            Directory.CreateDirectory(Path.Combine(d, "real home")); Directory.CreateDirectory(Path.Combine(d, "real bk"));
            try {
                link(home, Path.Combine(d, "real home")); link(bk, Path.Combine(d, "real bk")); BindsServer.HomeRoot = delegate { return home; }; BindBackups.Root = delegate { return bk; };
                Check(Links.IsLink(home) && !Links.IsLink(Path.Combine(d, "real home")) && !Links.IsLink(Path.Combine(d, "nowhere")) && Links.Between(home, Path.Combine(home, "a", "b")) == null, "links: told apart from folders");
                string apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");   // like OneDrive's files, these have the attribute but are no links
                if (Directory.Exists(apps)) foreach (string f in Directory.GetFiles(apps, "*.exe")) if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) Check(!Links.IsLink(f), "links: another kind of reparse point is not one");

                string prof = Path.Combine(home, BindsServer.ProfileName), saved; Check(BindsServer.WriteProfileAtomic(prof, "<ActionMaps/>") == null && File.Exists(Path.Combine(d, "real home", BindsServer.ProfileName)) && File.Exists(BindBackups.Add(prof, BindBackups.Profile, "")), "links: the bindings and backup folders themselves may be links");
                Check(BindsServer.SavePhoto("a", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 }, "image/png", out saved) == null && BindsServer.ServePhoto(saved) != null, "links: and photos work there");
                Directory.Delete(Path.Combine(home, "photos"), true);

                link(Path.Combine(home, "photos"), outside); link(Path.Combine(home, "web"), outside); link(Path.Combine(home, ".applied"), outside); link(Path.Combine(home, ".backups"), outside);
                string why = BindsServer.WriteProfileAtomic(Path.Combine(home, ".applied", "LIVE.xml"), "<x/>"); Check(why != null && why.Contains("is a link to another place"), "links: nothing is written through one (" + why + ")");
                Check(BindsServer.SavePhoto("b", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 }, "image/png", out saved) != null && BindsServer.DeletePhoto("k") != null, "links: no photo is saved or deleted through one");
                Check(BindsServer.ServePhoto("k.png") == null && !BindsServer.PhotosJson().Contains("k.png") && BindsServer.ServeWeb("k.png") == null, "links: nor shown");
                int moved, failed = BindBackups.Collect(new string[0], out moved); Check(moved == 0 && failed == 1, "links: old backups are not gathered through one");
                link(Path.Combine(bk, BindBackups.OldName), outside); string bk2 = Path.Combine(d, "bk2"); failed = BindBackups.MoveTo(bk, bk2, out moved); Check(moved == 1 && failed == 1 && !Directory.Exists(Path.Combine(bk2, BindBackups.OldName)), "links: choosing another backup folder leaves one behind");
                BindBackups.Root = delegate { return bk2; }; link(Path.Combine(bk2, BindBackups.OldName, "editor"), outside); Directory.Delete(Path.Combine(home, ".backups")); links.Remove(Path.Combine(home, ".backups")); Put("old", home, ".backups", "20260101", "note.txt");
                failed = BindBackups.Collect(new string[0], out moved); Check(moved == 0 && failed == 1 && Get(home, ".backups", "20260101", "note.txt") == "old", "links: nor are they put into one");
                Check(Tree(outside) == before, "links: what they point to is untouched");

                // backup and restore: the game's own top folders may be links, nothing below them is followed
                string live = Path.Combine(d, "LIVE"), hot = Path.Combine(d, "HOTFIX"); Put("1", d, "real user", "a.txt"); link(Path.Combine(live, "user"), Path.Combine(d, "real user")); link(Path.Combine(d, "real user", "mod"), outside); BackupOps.Root = Path.Combine(d, "snaps");
                CopyResult r = BackupOps.Backup(live, Path.Combine(d, "snaps", "LIVE-1"), true, false, false, delegate { }); Check(r.Copied == 1 && r.Skipped == 1 && r.Text.Contains("mod: it is a link to another place") && !Directory.Exists(Path.Combine(d, "snaps", "LIVE-1", "user", "mod")), "links: a backup leaves one out and says so (" + r.Text + ")");
                Put("new", d, "snaps", "LIVE-1", "user", "sub", "x.txt"); link(Path.Combine(hot, "user", "sub"), Path.Combine(outside, "sub")); r = BackupOps.Restore(Path.Combine(d, "snaps", "LIVE-1"), hot, true, false, false, delegate { }); Check(r.Copied == 1 && r.Skipped == 1 && Get(hot, "user", "a.txt") == "1" && Tree(outside) == before, "links: a restore doesn't write through one (" + r.Text + ")");
                link(Path.Combine(d, "snaps", "LIVE-2"), outside); Put("2", outside, "user", "y.txt"); before = Tree(outside); r = BackupOps.Restore(Path.Combine(d, "snaps", "LIVE-2"), hot, true, false, false, delegate { }); Check(r.Copied == 0 && Get(hot, "user", "y.txt") == null, "links: a snapshot that is one isn't restored (" + r.Text + ")");
                r = BackupOps.Backup(live, Path.Combine(d, "snaps", "LIVE-2"), true, false, false, delegate { }); Check(r.Copied == 0 && Tree(outside) == before, "links: or written to");

                // the shader cache, itself on another drive
                string cache = Path.Combine(d, "cache"); Put("s", d, "real cache", "sc_1", "shaders", "a.bin"); Put("s", d, "real cache", "sc_2", Renderer.Folder, "GraphicsSettings.json"); link(cache, Path.Combine(d, "real cache")); link(Path.Combine(cache, "sc_3"), outside); link(Path.Combine(cache, "sc_2", "x"), outside);
                why = null; try { Renderer.ClearCache(cache); } catch (IOException ex) { why = ex.Message; } Check((why ?? "").Contains("is a link to another place") && !Directory.Exists(Path.Combine(cache, "sc_1")) && Tree(outside) == before && Links.IsLink(Path.Combine(cache, "sc_3")) && Links.IsLink(Path.Combine(cache, "sc_2", "x")), "links: clearing the shader cache goes round them (" + why + ")");
            } finally { BindsServer.HomeRoot = null; BindBackups.Root = null; BackupOps.Root = null; links.Reverse(); foreach (string l in links) try { Directory.Delete(l); } catch { } }
        }
        // which backups stay
        static void PruneTests(string d) {
            string bk = Path.Combine(d, "bk"), f = Put("<ActionMaps/>", d, "a.xml"); int maxFiles = BindBackups.MaxFiles; long maxBytes = BindBackups.MaxBytes; BindBackups.Root = delegate { return bk; };
            Func<DateTime, int, string> old = delegate (DateTime t, int size) { return Path.GetFileName(Put(new string('x', size), bk, "actionmaps.LIVE." + t.ToString("yyyyMMdd-HHmmss") + ".xml")); }; Func<string, bool> has = delegate (string n) { return File.Exists(Path.Combine(bk, n)); };
            Func<int> count = delegate { return Directory.GetFiles(bk).Length; }; Action start = delegate { if (Directory.Exists(bk)) Directory.Delete(bk, true); Directory.CreateDirectory(bk); };
            try {
                start(); DateTime today = DateTime.Today, week = today.AddDays(-7), then = today.AddDays(-60); List<string> recent = new List<string>();
                for (int i = 0; i < 70; i++) recent.Add(old(week.AddMinutes(i), 1)); string morning = old(then.AddHours(8), 1), noon = old(then.AddHours(12), 1), evening = old(then.AddHours(20), 1), other = old(then.AddDays(-3), 1);
                BindBackups.Add(f, BindBackups.Binds, "LIVE"); Check(recent.All(has), "backups: many saves in a day don't push out one from last week"); Check(!has(morning) && !has(noon) && has(evening) && has(other) && count() == 73, "backups: of the older ones, each day's last is kept (" + count() + ")");

                BindBackups.MaxFiles = 40; start(); recent.Clear(); string oldest = old(week.AddDays(-2), 1); for (int i = 0; i < 100; i++) recent.Add(old(week.AddMinutes(i), 1));
                BindBackups.Add(f, BindBackups.Binds, "LIVE"); Check(count() == 40 && has(oldest) && has(recent[0]) && has(recent[99]) && !has(recent[1]), "backups: never more than the most allowed, and one busy day doesn't cost the days before it (" + count() + ")");
                BindBackups.MaxFiles = 1000; BindBackups.MaxBytes = 20000; start(); for (int i = 0; i < 60; i++) old(week.AddMinutes(i), 1000);
                BindBackups.Add(f, BindBackups.Binds, "LIVE"); Check(count() == 20, "backups: nor more room (" + count() + ")");
                BindBackups.MaxBytes = 1; for (int i = 0; i < 60; i++) old(week.AddMinutes(i), 1000); BindBackups.Add(f, BindBackups.Binds, "LIVE"); Check(count() == 10, "backups: the newest ten always stay (" + count() + ")");
            } finally { BindBackups.Root = null; BindBackups.MaxFiles = maxFiles; BindBackups.MaxBytes = maxBytes; }

            // photos: one per stick is plenty
            string home = Path.Combine(d, "home"), name; Directory.CreateDirectory(home); BindsServer.HomeRoot = delegate { return home; }; byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 };
            try {
                bool all = true; for (int i = 0; i < BindsServer.MaxPhotos; i++) all &= BindsServer.SavePhoto("p" + i, png, "image/png", out name) == null; string why = BindsServer.SavePhoto("more", png, "image/png", out name);
                Check(all && (why ?? "").Contains("already " + BindsServer.MaxPhotos + " photos") && Directory.GetFiles(Path.Combine(home, "photos")).Length == BindsServer.MaxPhotos, "photos: no more than " + BindsServer.MaxPhotos + " (" + why + ")");
                Check(BindsServer.SavePhoto("p3", png, "image/png", out name) == null && BindsServer.DeletePhoto("p4") == null && BindsServer.SavePhoto("more", png, "image/png", out name) == null, "photos: one can still be replaced, and there is room again after a delete");
            } finally { BindsServer.HomeRoot = null; }
        }

        // a small zip64 archive like Data.p4k, files stored as they are
        static byte[] Zip64(params string[] nameText) {
            MemoryStream o = new MemoryStream(), cd = new MemoryStream(); BinaryWriter w = new BinaryWriter(o), c = new BinaryWriter(cd);
            for (int i = 0; i < nameText.Length; i += 2) {
                byte[] n = Encoding.ASCII.GetBytes(nameText[i]), b = Encoding.ASCII.GetBytes(nameText[i + 1]); int at = (int)o.Position;
                w.Write(0x04034b50); w.Write(new byte[22]); w.Write((short)n.Length); w.Write((short)0); w.Write(n); w.Write(b);
                c.Write(0x02014b50); c.Write(new byte[12]); c.Write(BindsCheck.Crc32C(b)); c.Write(b.Length); c.Write(b.Length); c.Write((short)n.Length); c.Write(new byte[12]); c.Write(at); c.Write(n);
            }
            long dir = o.Position; w.Write(cd.ToArray()); long end = o.Position;
            w.Write(0x06064b50); w.Write(44L); w.Write(new byte[12]); w.Write((long)(nameText.Length / 2)); w.Write((long)(nameText.Length / 2)); w.Write(cd.Length); w.Write(dir);
            w.Write(0x07064b50); w.Write(0); w.Write(end); w.Write(1); w.Write(0x06054b50); w.Write(new byte[18]); return o.ToArray();
        }
        static void P4kTests(string d) {
            string f = Path.Combine(d, "Data.p4k"); File.WriteAllBytes(f, Zip64("Data\\a.xml", "first", "Data\\skip.xml", "no", "Data/B.xml", "second"));
            Dictionary<string, byte[]> got = BindsCheck.UnpackAll(f, new[] { "Data\\a.xml", "Data\\b.xml" });
            Check(Encoding.ASCII.GetString(got["Data\\a.xml"]) == "first" && Encoding.ASCII.GetString(got["Data\\b.xml"]) == "second", "p4k: reads several files in one go");
            string why = null; try { BindsCheck.UnpackAll(f, new[] { "Data\\a.xml", "Data\\gone.xml" }); } catch (InvalidDataException e) { why = e.Message; }
            Check(why == "Data.p4k has no gone.xml", "p4k: a file that isn't there is said (" + why + ")");
        }
    }
}
