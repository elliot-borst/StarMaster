using System;
using System.Collections.Generic;
using System.Text;
using System.IO;

namespace StarMaster {

    // Dependency-free console test runner (no NuGet / no test framework by design).
    // NOT part of the app build - compiled with WholeVersion.cs + CVars.cs into dist\StarMaster.Tests.exe
    // and run by build-installer.ps1, which fails the release build on a non-zero exit code.
    static class Tests {
        // #135 helpers: a profile, a game's section list, and the smallest Data.p4k that holds one defaultProfile.xml
        static string Act(string name, string input) { return "<action name=\"" + name + "\"><rebind input=\"" + input + "\"/></action>"; }
        static readonly string SixAxes = Act("v_pitch", "js2_y") + Act("v_yaw", "js2_x") + Act("v_roll", "js2_rotz")
            + Act("v_strafe_lateral", "js1_x") + Act("v_strafe_vertical", "js1_rotz") + Act("v_strafe_longitudinal", "js1_y");
        static string Prof(params string[] mapThenActions) {
            string s = "<ActionMaps>";
            for (int i = 0; i < mapThenActions.Length; i += 2) s += "<actionmap name=\"" + mapThenActions[i] + "\">" + mapThenActions[i + 1] + "</actionmap>";
            return s + "</ActionMaps>";
        }
        static BindsCheck.Game G(string name, string version, params string[] maps) {
            BindsCheck.Game g = new BindsCheck.Game(); g.Name = name; g.Version = new Version(version); g.Sections = new Dictionary<string, HashSet<string>>();
            foreach (string m in maps) { string[] p = m.Split(':'); g.Sections[p[0]] = new HashSet<string>(p[1].Split(',')); g.Sections[p[0]].UnionWith(new[] { "v_yaw", "v_roll", "v_strafe_lateral", "v_strafe_vertical", "v_strafe_longitudinal" }); }
            return g;
        }
        static byte[] CryXml(params string[] maps) {
            List<int[]> nodes = new List<int[]>(), attrs = new List<int[]>(); MemoryStream text = new MemoryStream();
            Func<string, int> S = delegate(string x) { int at = (int)text.Position; byte[] b = System.Text.Encoding.UTF8.GetBytes(x + "\0"); text.Write(b, 0, b.Length); return at; };
            Action<string, string, int> node = delegate(string tag, string name, int parent) { nodes.Add(new[] { S(tag), S(""), name == null ? 0 : 1, parent, attrs.Count, 0, 0 }); if (name != null) attrs.Add(new[] { S("name"), S(name) }); };
            node("profile", null, -1);
            foreach (string m in maps) {
                string[] p = m.Split(':'); int parent = nodes.Count; node("actionmap", p[0], 0);
                foreach (string a in (p[1] + (p[0] == "spaceship_movement" ? ",v_yaw,v_roll,v_strafe_lateral,v_strafe_vertical,v_strafe_longitudinal" : "")).Split(',')) node("action", a, parent);
            }
            MemoryStream o = new MemoryStream(); BinaryWriter w = new BinaryWriter(o); int np = 44, ap = np + nodes.Count * 28, sp = ap + attrs.Count * 8;
            w.Write(System.Text.Encoding.ASCII.GetBytes("CryXmlB\0"));
            foreach (int v in new[] { sp + (int)text.Length, np, nodes.Count, ap, attrs.Count, sp, 0, sp, (int)text.Length }) w.Write(v);
            foreach (int[] n in nodes) foreach (int v in n) w.Write(v);
            foreach (int[] a in attrs) foreach (int v in a) w.Write(v);
            w.Write(text.ToArray()); return o.ToArray();
        }
        static byte[] P4k(byte[] file, bool zstd) {
            byte[] data = file;
            if (zstd) {   // a valid zstd frame with one uncompressed block
                MemoryStream z = new MemoryStream(); BinaryWriter zw = new BinaryWriter(z); int bh = file.Length << 3 | 1;
                zw.Write(0xFD2FB528); zw.Write((byte)0xA0); zw.Write(file.Length); zw.Write((byte)bh); zw.Write((byte)(bh >> 8)); zw.Write((byte)(bh >> 16)); zw.Write(file); data = z.ToArray();
            }
            byte[] other = System.Text.Encoding.ASCII.GetBytes("Data\\Readme.txt"), name = System.Text.Encoding.ASCII.GetBytes("Data\\Libs\\Config\\defaultProfile.xml");
            MemoryStream o = new MemoryStream(); BinaryWriter w = new BinaryWriter(o);
            w.Write(new byte[100]); w.Write(0x04034b50); w.Write(new byte[22]); w.Write((short)name.Length); w.Write((short)7); w.Write(name); w.Write(new byte[7]); w.Write(data);
            long cd = o.Position;
            w.Write(0x02014b50); w.Write(new byte[24]); w.Write((short)other.Length); w.Write(new byte[16]); w.Write(other);
            w.Write(0x02014b50); w.Write(new byte[6]); w.Write((short)(zstd ? 100 : 0)); w.Write(0); w.Write(BindsCheck.Crc32C(file)); w.Write(0xFFFFFFFF); w.Write(0xFFFFFFFF); w.Write((short)name.Length); w.Write((short)28); w.Write(new byte[10]); w.Write(0xFFFFFFFF);
            w.Write(name); w.Write((short)1); w.Write((short)24); w.Write((long)file.Length); w.Write((long)data.Length); w.Write(100L);
            long end = o.Position;
            w.Write(0x06064b50); w.Write(44L); w.Write(new byte[12]); w.Write(2L); w.Write(2L); w.Write(end - cd); w.Write(cd);
            w.Write(0x07064b50); w.Write(0); w.Write(end); w.Write(1);
            w.Write(0x06054b50); w.Write(new byte[18]); return o.ToArray();
        }
        static int failed = 0, passed = 0;

        static void RendererTests() {   // v219
            string d = Path.Combine(Path.GetTempPath(), "sm-rend-" + Guid.NewGuid().ToString("N")), live = Path.Combine(d, "LIVE"), cache = Path.Combine(d, "cache");
            string v5 = Path.Combine(cache, "starcitizen_(sc-alpha-5.0.0)_ab_0"), v4 = Path.Combine(cache, "starcitizen_(sc-alpha-4.8.0)_ab_0"), old = Path.Combine(cache, "old");
            string j = "{\n  \"GraphicsSettings\": {\n    \"SettingsVersion\": 1,\n    \"GraphicsRenderer\": 1\n  }\n}\n";
            try {
                foreach (string p in new[] { live, Path.Combine(v5, "GraphicsSettings"), Path.Combine(v5, "shaders", "x"), v4, old }) Directory.CreateDirectory(p);
                Renderer.Root = cache; Check(Renderer.FileOf(live) == null, "renderer: no build_manifest = no file");
                File.WriteAllText(Path.Combine(live, "build_manifest.id"), "{ \"Data\": { \"Branch\": \"sc-alpha-5.0.0\" } }"); Check(Renderer.FileOf(live) == null, "renderer: version not started yet = no file");
                string f = Path.Combine(v5, "GraphicsSettings", "GraphicsSettings.json"); File.WriteAllText(f, j); Check(Renderer.FileOf(live) == f, "renderer: finds this version's file");
                File.WriteAllText(Path.Combine(live, "build_manifest.id"), "{\"Branch\":\"sc-alpha-4.8.0\"}"); Check(Renderer.FileOf(live) == null, "renderer: never another version's file");
                Check(Renderer.Get(j) == "1" && Renderer.Get("{}") == null, "renderer: reads the number");
                Check(Renderer.Set(j, "0") == j.Replace("Renderer\": 1", "Renderer\": 0"), "renderer: changes only that number");
                File.WriteAllText(Path.Combine(v5, "shaders", "x", "a.sca"), "x"); File.WriteAllText(Path.Combine(v5, "b"), "x"); File.WriteAllText(Path.Combine(old, "c"), "x"); File.WriteAllText(Path.Combine(cache, "d"), "x");
                Renderer.ClearCache(cache); Check(File.ReadAllText(f) == j && Directory.GetFileSystemEntries(cache, "*", SearchOption.AllDirectories).Length == 3, "renderer: clearing the shader cache keeps only the renderer choice");
            } finally { Renderer.Root = null; try { Directory.Delete(d, true); } catch { } }
        }
        static void ClaudeLinkTests() {   // v218
            string d = Path.Combine(Path.GetTempPath(), "sm-claude-" + Guid.NewGuid().ToString("N")), id = "local.mcpb.elliot-borst.starmaster", ext = Path.Combine(d, "Claude Extensions", id), set = Path.Combine(d, "Claude Extensions Settings"), cc = Path.Combine(d, ".claude.json"), cfg = Path.Combine(d, "claude_desktop_config.json");
            Func<ClaudeLink.State> desk = delegate { return ClaudeLink.Desktop(new[] { Path.Combine(d, "nowhere"), d }); };
            string ours = "{\"mcpServers\":{\"x\":{\"command\":\"C:\\\\a b\\\\StarMasterMcp.exe\"}}}";
            try {
                Directory.CreateDirectory(d); Check(desk() == ClaudeLink.State.No && ClaudeLink.Code(cc) == ClaudeLink.State.No, "claude: nothing there = not added");
                Directory.CreateDirectory(ext); Check(desk() == ClaudeLink.State.No, "claude: an empty folder left behind = not added");
                File.WriteAllText(Path.Combine(ext, "manifest.json"), "{}"); Check(desk() == ClaudeLink.State.Yes, "claude: extension installed = added");
                Directory.CreateDirectory(set); File.WriteAllText(Path.Combine(set, id + ".json"), "{\n  \"isEnabled\": false\n}"); Check(desk() == ClaudeLink.State.Off, "claude: extension switched off");
                File.WriteAllText(Path.Combine(set, id + ".json"), "{\"isEnabled\":true}"); Check(desk() == ClaudeLink.State.Yes, "claude: extension switched on");
                Directory.Delete(ext, true); Check(desk() == ClaudeLink.State.No, "claude: extension removed");
                File.WriteAllText(cfg, ours); Check(desk() == ClaudeLink.State.Yes, "claude: added to the desktop app by hand");
                File.WriteAllText(cc, "{\"mcpServers\":{\"starmaster\":{\"command\":\"other.exe\"}},\"projects\":{\"C:/p\":" + ours + "}}"); Check(ClaudeLink.Code(cc) == ClaudeLink.State.No, "claude: another server, or one project only = not added");
                File.WriteAllText(cc, ours); Check(ClaudeLink.Code(cc) == ClaudeLink.State.Yes, "claude: command run = added");
                File.WriteAllText(cc, "{\"mcpServers\":"); Check(ClaudeLink.Code(cc) == ClaudeLink.State.Unknown, "claude: half-written file = couldn't check");
            } finally { try { Directory.Delete(d, true); } catch { } }
        }
        static void Check(bool ok, string name) {
            if (ok) { passed++; return; }
            failed++; Console.WriteLine("FAIL  " + name);
        }
        static string Fmt(int[] v) {
            string[] s = new string[v.Length];
            for (int i = 0; i < v.Length; i++) s[i] = v[i].ToString();
            return "[" + string.Join(",", s) + "]";
        }
        static void ParseIs(string tag, int[] expected) {
            int[] got = WholeVersion.Parse(tag);
            bool ok = got.Length == expected.Length;
            if (ok) for (int i = 0; i < got.Length; i++) if (got[i] != expected[i]) { ok = false; break; }
            Check(ok, "Parse(" + (tag == null ? "null" : "\"" + tag + "\"") + ") = " + Fmt(got) + ", expected " + Fmt(expected));
        }
        static void CompareIs(string a, string b, int expected) {
            int got = WholeVersion.Compare(WholeVersion.Parse(a), WholeVersion.Parse(b));
            Check(got == expected, "Compare(\"" + a + "\", \"" + b + "\") = " + got + ", expected " + expected);
        }

        static int Main() {
            // Parse: whole-number tags, v-prefix, multi-segment, junk, empty
            ParseIs("v56", new int[] { 56 });
            ParseIs("56", new int[] { 56 });
            ParseIs("v2.1", new int[] { 2, 1 });
            ParseIs("release-3-hotfix-2", new int[] { 3, 2 });
            ParseIs("", new int[0]);
            ParseIs(null, new int[0]);
            ParseIs("vNext", new int[0]);

            // Compare: numeric (not lexicographic), missing segments count as zero
            CompareIs("v2", "v1", 1);
            CompareIs("v1", "v2", -1);
            CompareIs("v2", "v2", 0);
            CompareIs("v10", "v9", 1);      // "10" < "9" as strings - must compare numerically
            CompareIs("v56", "v100", -1);
            CompareIs("v2.1", "v2", 1);
            CompareIs("v2", "v2.0", 0);
            CompareIs("v2", "v2.1", -1);
            CompareIs("", "v1", -1);        // an unparseable tag never wins

            // ----- GameSettings: attributes.xml line ops (v97) -----
            {
                string x = "<Attributes Version=\"35\">\r\n <Attr name=\"FOV\" value=\"83.9863\"/>\r\n <Attr name=\"SysSpec_Fog\" value=\"5\"/>\r\n <Attr name=\"Preset0\" value=\"%savedata%/a.xml\"/>\r\n</Attributes>\r\n";
                Dictionary<string, string> all = GameSettings.ReadAll(x);
                Check(all.Count == 3 && all["FOV"] == "83.9863" && all["sysspec_fog"] == "5", "gs: ReadAll reads every Attr, keys case-insensitive");
                Dictionary<string, string> ch = new Dictionary<string, string>(); ch["SysSpec_Fog"] = "3";
                string y = GameSettings.Apply(x, ch);
                Check(y == x.Replace("\"SysSpec_Fog\" value=\"5\"", "\"SysSpec_Fog\" value=\"3\""), "gs: Apply changes only that value, every other byte kept");
                ch = new Dictionary<string, string>(); ch["VSync"] = "1";
                y = GameSettings.Apply(x, ch);
                Check(y.EndsWith(" <Attr name=\"VSync\" value=\"1\"/>\r\n</Attributes>\r\n") && GameSettings.ReadAll(y)["VSync"] == "1", "gs: Apply adds a missing key before </Attributes> with the file's CRLF");
                ch = new Dictionary<string, string>(); ch["FOV"] = "90";
                Check(GameSettings.ReadAll(GameSettings.Apply(x, ch))["FOV"] == "90" && GameSettings.ReadAll(GameSettings.Apply(x, ch))["SysSpec_Fog"] == "5", "gs: Apply leaves other keys alone");
                ch = new Dictionary<string, string>(); ch["Fog"] = "1";
                Check(GameSettings.ReadAll(GameSettings.Apply(x, ch))["SysSpec_Fog"] == "5", "gs: a key that is a suffix of another doesn't match it");
                Check(GameSettings.Num(83.98631) == "83.9863" && GameSettings.Num(1.0) == "1" && GameSettings.Num(0.25) == "0.25", "gs: Num writes invariant, no trailing zeros");
                Check(GameSettings.ParseNum("83.9863", 0) == 83.9863 && GameSettings.ParseNum("x", 7) == 7, "gs: ParseNum invariant + fallback");
                Check(GameSettings.Catalog().Count > 20 && GameSettings.IndexOf(GameSettings.Find("WindowMode"), "2") == 2, "gs: catalog present, IndexOf maps file values");
                // v98: verified in-game facts
                ch = new Dictionary<string, string>(); ch["SysSpec_Fog"] = null;
                y = GameSettings.Apply(x, ch);
                Check(!GameSettings.ReadAll(y).ContainsKey("SysSpec_Fog") && y == x.Replace(" <Attr name=\"SysSpec_Fog\" value=\"5\"/>\r\n", ""), "gs: a null value removes the whole line (how the game stores a default)");
                Check(Math.Abs(GameSettings.FovHorizontal(54.5364, 2560.0 / 1440) - 85) < 0.01 && Math.Abs(GameSettings.FovHorizontal(83.9863, 3840.0 / 2160) - 116) < 0.01, "gs: FOV vertical 54.5364 / 83.9863 = the game's 85 / 116 at 16:9");
                Check(Math.Abs(GameSettings.FovVertical(85, 16.0 / 9) - 54.5364) < 0.001, "gs: FOV horizontal -> vertical round-trips");
                Check(GameSettings.Find("SysSpec_Shading").MaxLevel == 4 && GameSettings.Find("SysSpec_Shading").Values[4] == null && GameSettings.Find("SysSpec_TextureDetail").MaxLevel == 3, "gs: levels the game doesn't offer have no value");
                Check(GameSettings.Find("SysSpec_Particles") == null && GameSettings.Find("SysSpec_VideoComms") != null, "gs: catalog matches the game menu (Particles hidden, Video Comms shown)");
                GsSetting gr = GameSettings.Find("SysSpec_TextureGround"), sh = GameSettings.Find("SysSpec_Shading");
                Check(GameSettings.PresetValue(gr, 2) == "1" && GameSettings.PresetValue(gr, 5) == "3" && GameSettings.PresetValue(gr, 1) == "1", "gs: Ground Textures (Low/High only) - Medium preset rounds down to Low, Ultra to High");
                Check(GameSettings.PresetValue(sh, 5) == "4" && GameSettings.PresetValue(sh, 3) == "3", "gs: Shader Quality caps at Very High");
                Check(GameSettings.Find("Sharpening").Tab == "Effects", "gs: Sharpening lives on Effects (v99)");
                Check(GameSettings.Find("SysSpec_WaterSim").Tab == "Quality" && GameSettings.Find("SysSpec_WaterSim").Quality && !GameSettings.Find(Renderer.Key).Quality, "gs: effect quality is on Quality; presets leave the renderer alone");
                // v101: keybinds (actionmaps.xml)
                string am = "<ActionMaps>\n <ActionProfiles version=\"1\" profileName=\"default\">\n  <actionmap name=\"player_input_optical_tracking\">\n   <action name=\"hmd_lens_display_toggle\">\n    <rebind input=\"js2_ \"/>\n   </action>\n  </actionmap>\n </ActionProfiles>\n</ActionMaps>";
                Check(Keybinds.GetKb(am, Keybinds.VisorMap, Keybinds.VisorAction) == null, "kb: no keyboard bind in the file -> null");
                string am2 = Keybinds.SetKb(am, Keybinds.VisorMap, Keybinds.VisorAction, "left");
                Check(Keybinds.GetKb(am2, Keybinds.VisorMap, Keybinds.VisorAction) == "left" && (am2.Contains("<rebind input=\"js2_ \" />") || am2.Contains("<rebind input=\"js2_ \"/>")),"kb: SetKb adds kb1_left and keeps the joystick rebind");
                Check(Keybinds.GetKb(Keybinds.SetKb(am2, Keybinds.VisorMap, Keybinds.VisorAction, "np_5"), Keybinds.VisorMap, Keybinds.VisorAction) == "np_5", "kb: SetKb replaces an existing keyboard bind");
                Check(Keybinds.GetKb(Keybinds.SetKb(am2, Keybinds.VisorMap, Keybinds.VisorAction, null), Keybinds.VisorMap, Keybinds.VisorAction) == null, "kb: SetKb(null) removes the keyboard bind");
                string bare = "<ActionMaps>\n <ActionProfiles version=\"1\" profileName=\"default\">\n </ActionProfiles>\n</ActionMaps>";
                Check(Keybinds.GetKb(Keybinds.SetKb(bare, Keybinds.VisorMap, Keybinds.VisorAction, "left"), Keybinds.VisorMap, Keybinds.VisorAction) == "left", "kb: SetKb creates the actionmap + action when absent");
                Check(Keybinds.Label("left") == "Left Arrow" && Keybinds.Label("np_3") == "Numpad 3", "kb: key labels");
                // v106: telemetry stream decoding (bytes from the live game: actor frame, then a ship frame)
                byte[] actorMsg = { 0x32, 0x13, 0x0A, 0x11, 0x0A, 0x0A, 0x0D, 0, 0, 0xC8, 0x42, 0x15, 0, 0, 0xC8, 0x42, 0x3D, 0, 0, 0x74, 0x42 };
                Dictionary<string, object> am1 = TelemetrySchema.Decode(actorMsg, 0, actorMsg.Length, "TelemetryStreamResponse");
                Dictionary<string, object> vit = (Dictionary<string, object>)((Dictionary<string, object>)am1["actor"])["vitals"];
                Check((double)((Dictionary<string, object>)vit["health"])["current"] == 100 && (double)vit["heart_rate"] == 61, "live: actor vitals decode (health 100/100, heart rate 61)");
                byte[] shipMsg = { 0x1A, 0x0C, 0x12, 0x0A, 0x0A, 0x02, 0x46, 0x37, 0x20, 0x01, 0x3A, 0x02, 0x20, 0x04 };
                Dictionary<string, object> sm1 = TelemetrySchema.Decode(shipMsg, 0, shipMsg.Length, "TelemetryStreamResponse");
                Dictionary<string, object> vst = (Dictionary<string, object>)((Dictionary<string, object>)sm1["vehicle"])["state"];
                Check((string)vst["name"] == "F7" && (long)vst["type"] == 1 && (long)((Dictionary<string, object>)vst["annunciators"])["shld"] == 4, "live: vehicle name/type/shield lamp decode");
                Check(TelemetrySchema.Decode(new byte[] { 0xF8, 0x07, 0x05 }, 0, 3, "TelemetryStreamResponse").Count == 0, "live: unknown fields are skipped");
                // v182 (5.0): packed repeated floats - VehicleShields.faces
                {
                    Dictionary<string, string> g5 = new Dictionary<string, string>();
                    g5["TelemetryStreamResponse"] = "3:vehicle:m:VehicleFrame"; g5["VehicleFrame"] = "2:state:m:VehicleState";
                    g5["VehicleState"] = "1:name:s,10:shields:m:VehicleShields,14:dist:d"; g5["VehicleShields"] = "1:level:f,2:faces:f*";
                    Check(TelemetrySchema.UseGame(g5, "test"), "live: synthetic 5.0 layouts adopted");
                    List<byte> shb = new List<byte>(); shb.Add(0x0D); shb.AddRange(BitConverter.GetBytes(0.5f));
                    shb.Add(0x12); shb.Add(16); foreach (float fx in new[] { 1f, 0.75f, 0.5f, 0.25f }) shb.AddRange(BitConverter.GetBytes(fx));
                    List<byte> vs = new List<byte>(); vs.Add(0x52); vs.Add((byte)shb.Count); vs.AddRange(shb);
                    vs.Add(0x71); vs.AddRange(BitConverter.GetBytes(1234.5));   // field 14, double
                    List<byte> vf = new List<byte>(); vf.Add(0x12); vf.Add((byte)vs.Count); vf.AddRange(vs);
                    List<byte> rs = new List<byte>(); rs.Add(0x1A); rs.Add((byte)vf.Count); rs.AddRange(vf);
                    byte[] rb = rs.ToArray(); Dictionary<string, object> d5 = TelemetrySchema.Decode(rb, 0, rb.Length, "TelemetryStreamResponse");
                    Dictionary<string, object> st5 = (Dictionary<string, object>)((Dictionary<string, object>)d5["vehicle"])["state"];
                    Dictionary<string, object> sh5 = (Dictionary<string, object>)st5["shields"]; List<object> fc = (List<object>)sh5["faces"];
                    Check(fc.Count == 4 && (double)fc[0] == 1.0 && (double)fc[3] == 0.25 && (double)sh5["level"] == 0.5, "live: packed shield faces decode (4 floats)");
                    Check((double)st5["dist"] == 1234.5, "live: a double field decodes");
                    TelemetrySchema.ResetBuiltIn();
                }
                {   // v224: the main objective from Game.log (lines as the game writes them)
                    string A = "MissionId: [m1], ObjectiveId: [", T = "<2026-12-24T02:35:35.121Z> [Notice] <SHUDEvent_OnNotification> Added notification \"", Z = "] [Team_CoreGameplayFeatures][Missions][Comms]";
                    ContractLog.Reset(); Check(ContractLog.MainGoal("k1", "End Hostile Takeover [100 Rep]", "Hostiles Remaining") == "", "contract log: nothing known, nothing shown");
                    ContractLog.Line("<x> [Notice] <CLocalMissionPhaseMarker::CreateMarker> Creating objective marker: missionId [m1], generator name [E], contract [C], contractDefinitionId[k1], objectiveId [o0]");
                    ContractLog.Line(T + "Contract Accepted:  End Hostile Takeover <EM4>[100 Rep]</EM4>: \" [4] to queue. New queue size: 2, " + A + Z);
                    ContractLog.Line(T + "New Objective: Go to Site FWO-717: \" [10] to queue. New queue size: 2, " + A + "o1" + Z);
                    ContractLog.Line(T + "New Objective: Eliminate Hostiles at Center PAS-429: \" [11] to queue. New queue size: 3, " + A + "o2" + Z);
                    Check(ContractLog.MainGoal("k1", "", "Hostiles Remaining") == "Eliminate Hostiles at Center PAS-429", "contract log: the newest open objective");
                    Check(ContractLog.MainGoal("", "End Hostile Takeover [100 Rep]", "Hostiles Remaining") == "Eliminate Hostiles at Center PAS-429", "contract log: matched by title without an id");
                    Check(ContractLog.MainGoal("k1", "", "eliminate hostiles at center pas-429") == "Go to Site FWO-717", "contract log: never repeats the current objective");
                    Check(ContractLog.MainGoal("k9", "Another Contract", "") == "", "contract log: another contract's objectives stay out");
                    ContractLog.Line("<x> [Notice] <ObjectiveUpserted> Received ObjectiveUpserted push message for: mission_id m1 - objective_id o2 - state MISSION_OBJECTIVE_STATE_INPROGRESS - created 0 - flags=ShowInLog|");
                    Check(ContractLog.MainGoal("k1", "", "") == "Eliminate Hostiles at Center PAS-429", "contract log: an update leaves it open");
                    ContractLog.Line("<x> [Notice] <ObjectiveUpserted> Received ObjectiveUpserted push message for: mission_id m1 - objective_id o2 - state MISSION_OBJECTIVE_STATE_COMPLETED - created 0 - flags=ShowInLog|");
                    Check(ContractLog.MainGoal("k1", "", "") == "Go to Site FWO-717", "contract log: a finished objective drops out");
                    ContractLog.Line(T + "Objective Complete: Go to Site FWO-717"); ContractLog.Line("<2026-12-24T02:55:45.502Z> : \" [15] to queue. New queue size: 1, " + A + "o1" + Z);
                    Check(ContractLog.MainGoal("k1", "", "") == "", "contract log: a two-line completion counts");
                    ContractLog.Line(T + "New Objective: OPTIONAL: Investigate Ace Pilot: \" [18] to queue. New queue size: 1, " + A + "o4" + Z); Check(ContractLog.MainGoal("k1", "", "") == "", "contract log: optional objectives are not the main one");
                    ContractLog.Line(T + "New Objective: Go to Belding's Mill: \" [19] to queue. New queue size: 1, " + A + "o5" + Z); Check(ContractLog.MainGoal("k1", "", "") == "Go to Belding's Mill", "contract log: the next objective");
                    ContractLog.Line(T + "Contract Failed: End Hostile Takeover <EM4>[100 Rep]</EM4>: \" [20] to queue. New queue size: 1, " + A + Z); Check(ContractLog.MainGoal("k1", "", "") == "", "contract log: a finished contract shows nothing");
                    string lf = Path.Combine(Path.GetTempPath(), "sm-contractlog-" + Guid.NewGuid().ToString("N") + ".log"), pad = new string('=', 200) + "\n";
                    try {
                        File.WriteAllText(lf, "one " + pad + T + "Contract Accepted:  Job A: \" [1] to queue. " + A + Z + "\n" + T + "New Objective: First: \" [2] to queue. " + A + "o1" + Z + "\n" + T + "New Objective: Sec");
                        ContractLog.Poll(lf); Check(ContractLog.MainGoal("", "Job A", "") == "First", "contract log: a half-written line waits");
                        File.AppendAllText(lf, "ond: \" [3] to queue. " + A + "o2" + Z + "\n"); ContractLog.Poll(lf); Check(ContractLog.MainGoal("", "Job A", "") == "Second", "contract log: and is read once complete");
                        File.WriteAllText(lf, "two " + pad + pad + pad + pad + pad + "\n"); ContractLog.Poll(lf); Check(ContractLog.MainGoal("", "Job A", "") == "", "contract log: a new game session starts over");
                    } finally { File.Delete(lf); ContractLog.Reset(); }
                }
                {   // v225: hostiles down / left from Game.log
                    string mis = "7b2b", goalId = "484f", knd = "k1"; int dn, lf2;
                    Action<string, string, string> up = (o, st, fl) => ContractLog.Line("<x> [Notice] <ObjectiveUpserted> Received ObjectiveUpserted push message for: mission_id " + mis + " - objective_id " + o + " - state MISSION_OBJECTIVE_STATE_" + st + " - flags=" + fl + " [Team_GameServices][Missions]");
                    Action<string> text = o => ContractLog.Line("<x> [Notice] <CMissionLogEntry::UpdateActiveObjective> Objective updated id=" + o + ", flags=x|, hidden=0, uiDisplay[Priority=1][Text=Hostiles Remaining] [Team_MissionFeatures][Missions]");
                    Action<string, string> mark = (verb, id) => ContractLog.Line("<x> [Notice] <CObjectiveMarkerComponent::" + verb + "PlayerDataBank> MissionObjectiveMarker_" + id + "[" + id + "] - DataBank of Player: P[2], missionId[" + mis + "], objectiveId[" + goalId + "] [Team_MissionFeatures][Missions]");
                    Func<string> h = () => ContractLog.Hostiles(knd, "", "Hostiles Remaining", out dn, out lf2) ? dn + "/" + lf2 : "none";
                    ContractLog.Reset(); ContractLog.Line("<x> missionId [" + mis + "], contractDefinitionId[" + knd + "], objectiveId [o0]"); Check(h() == "none", "hostiles: nothing known, nothing shown");
                    string flg = "SilentUpdates|ShowProgress|", dmk = "SilentUpdates|DisplayMarkerDistance|AutoAddNewPlayers|ShowProgress|";
                    up(goalId, "INPROGRESS - created 1", "SilentUpdates|"); text(goalId); up(goalId, "INPROGRESS - created 0", flg); Check(h() == "0/-1", "hostiles: the setup update is not a kill");
                    up(goalId, "INPROGRESS - created 0", "MarkerHidden|" + flg); up(goalId, "INPROGRESS - created 0", flg); Check(h() == "0/-1", "hostiles: a flag change is not a kill");
                    for (int i = 0; i < 8; i++) up(goalId, "INPROGRESS - created 0", flg); Check(h() == "8/-1", "hostiles: one update per kill");
                    Check(!ContractLog.Hostiles(knd, "", "Collect the cargo", out dn, out lf2), "hostiles: only for a hostiles objective");
                    Check(!ContractLog.Hostiles("k9", "Other", "Hostiles Remaining", out dn, out lf2), "hostiles: another contract's stay out");
                    up(goalId, "INPROGRESS - created 0", dmk); foreach (string id in new[] { "28", "30", "30", "28", "29" }) mark("AddTo", id); Check(h() == "8/3", "hostiles: marked ones are counted once each");
                    mark("RemoveFrom", "29"); up(goalId, "INPROGRESS - created 0", dmk); Check(h() == "9/2", "hostiles: a kill takes one off");
                    up(goalId, "COMPLETED - created 0", dmk); Check(h() == "none", "hostiles: gone when the objective is done");
                    up("p2", "INPROGRESS - created 0", flg); text("p2"); up("p2", "INPROGRESS - created 0", flg); Check(h() == "none", "hostiles: no count when the start wasn't read");
                    up("p3", "INPROGRESS - created 1", "HiddenInUI|" + flg); text("p3"); Check(h() == "none", "hostiles: a hidden objective is not shown"); ContractLog.Reset();
                }
                {   // v223: contract details arrive once per change and are kept for the frames after it
                    Func<string, Dictionary<string, object>> actorWith = title => {
                        Dictionary<string, object> tc = new Dictionary<string, object>(); tc["revision"] = 7L;
                        if (title != null) { Dictionary<string, object> de = new Dictionary<string, object>(); de["title"] = title; de["ends_at_unix_ms"] = 1798080000000L; tc["details"] = de; }
                        Dictionary<string, object> s7 = new Dictionary<string, object>(); s7["tracked_contract"] = tc; Dictionary<string, object> a7 = new Dictionary<string, object>(); a7["state"] = s7; return a7; };
                    Func<Dictionary<string, object>, string> json7 = a7 => { StringBuilder b7 = new StringBuilder(); TelemetrySchema.Json(b7, a7); return b7.ToString(); };
                    Dictionary<string, object> kept = null;
                    Dictionary<string, object> f1 = actorWith(null); LiveState.KeepContract(f1, ref kept); Check(kept == null && json7(f1).IndexOf("details") < 0, "live: no contract details until the game sends them");
                    LiveState.KeepContract(actorWith("Haul A"), ref kept); Dictionary<string, object> f2 = actorWith(null); LiveState.KeepContract(f2, ref kept);
                    Check(json7(f2).IndexOf("\"title\":\"Haul A\"") > 0 && json7(f2).IndexOf("1798080000000") > 0, "live: later frames keep the contract's details and end time");
                    LiveState.KeepContract(actorWith("Haul B"), ref kept); Dictionary<string, object> f3 = actorWith(null); LiveState.KeepContract(f3, ref kept); Check(json7(f3).IndexOf("Haul B") > 0, "live: a new contract replaces the old one");
                    Dictionary<string, object> f4 = new Dictionary<string, object>(); f4["state"] = new Dictionary<string, object>(); LiveState.KeepContract(f4, ref kept); Check(json7(f4) == "{\"state\":{}}", "live: nothing is shown when no contract is tracked");
                }
                StringBuilder js = new StringBuilder(); Dictionary<string, object> jo = new Dictionary<string, object>(); jo["a"] = "x\"<"; jo["n"] = 1.5; jo["big"] = 3.4e38; jo["b"] = true;
                TelemetrySchema.Json(js, jo);
                Check(js.ToString() == "{\"a\":\"x\\\"\\u003c\",\"n\":1.5,\"big\":null,\"b\":true}", "live: JSON escapes quotes/<, writes huge floats as null");
                // v115: the second screen only serves loopback / LAN / Tailscale peers
                string[] okIps = { "127.0.0.1", "10.1.2.3", "172.16.0.1", "172.31.255.1", "192.168.1.20", "169.254.3.4", "100.64.0.1", "100.75.142.31", "100.127.255.255", "::1", "fe80::1", "fd7a:115c:a1e0::1", "::ffff:192.168.1.5" };
                string[] badIps = { "8.8.8.8", "172.32.0.1", "172.15.0.1", "100.63.0.1", "100.128.0.1", "192.169.0.1", "2001:4860::8888", "::ffff:8.8.8.8" };
                foreach (string ip in okIps) Check(SecondScreen.LocalPeer(System.Net.IPAddress.Parse(ip)), "screen: " + ip + " is allowed");
                foreach (string ip in badIps) Check(!SecondScreen.LocalPeer(System.Net.IPAddress.Parse(ip)), "screen: " + ip + " is refused");

                // v119: Controls buttons - key names, rebinds, allowed Host headers
                Func<string, string> pk = delegate (string k) { byte[] b = RemoteKeys.Parse(k); if (b == null) return "null"; string o = ""; foreach (byte kb in b) o += (o.Length > 0 ? "," : "") + kb.ToString("X2"); return o; };
                Check(pk("n") == "4E" && pk("h") == "48" && pk("4") == "34", "keys: letters and digits");
                Check(pk("ralt+l") == "A5,4C" && pk("lalt+x") == "A4,58" && pk("lshift+rctrl+f5") == "A0,A3,74", "keys: modifiers come first");
                Check(pk("left") == "25" && pk("np_4") == "64" && pk("f12") == "7B" && pk("pgdn") == "22", "keys: arrows, numpad, F keys, nav keys");
                Check(pk("") == "null" && pk(" ") == "null" && pk("mouse1") == "null" && pk("x+n") == "null" && pk("f13") == "null", "keys: unbound / mouse / bad combos -> null");
                Check(RemoteKeys.KeyFor(RemoteKeys.Find("vtol"), null) == "k", "keys: VTOL defaults to K");
                // v155: key-first binds ("f5+lalt") parse with the modifier first; two plain keys still refuse
                { byte[] kf = RemoteKeys.Parse("f5+lalt"); Check(kf != null && kf.Length == 2 && kf[0] == 0xA4 && kf[1] == 0x74, "keys: f5+lalt -> LAlt, F5"); }
                Check(RemoteKeys.Parse("a+b") == null, "keys: two plain keys refused");
                Check(RemoteKeys.Parse("lalt") == null, "keys: a lone modifier refused");
                Check(RemoteKeys.KeyFor(RemoteKeys.Find("pip_wea_dn"), null) == "f5+lalt" && RemoteKeys.Find("pip_wea_max").HoldMs == 500, "keys: weapon pip binds");
                { bool dup = false; HashSet<string> ids = new HashSet<string>(); foreach (RemoteAction ra in RemoteKeys.Catalog) if (!ids.Add(ra.Id)) dup = true; Check(!dup, "keys: catalog ids unique"); }
                RemoteAction chatA = RemoteKeys.Find("chat"); Check(chatA != null && chatA.Map == "default" && chatA.Action == "toggle_chat" && RemoteKeys.KeyFor(chatA, null) == "f12", "v160 chat toggle defaults to F12");
            RemoteAction gear = RemoteKeys.Find("gear");
                Check(gear != null && RemoteKeys.KeyFor(gear, null) == "n", "keys: no actionmaps.xml -> the game's default");
                Check(RemoteKeys.Pretty("ralt+l") == "R Alt + L", "keys pretty: modifier + letter");
                Check(RemoteKeys.Pretty("np_4") == "Num 4" && RemoteKeys.Pretty("pgup") == "Page Up" && RemoteKeys.Pretty("f5") == "F5", "keys pretty: numpad, page up, F-key");
                {
                    var nm = ItemNames.Parse("item_NameESPR_BallisticCannon_S4=Deadbolt IV Cannon\r\nitem_NameESPR_BallisticCannon_S4_short=Deadbolt-4\r\nitem_NameFOO,P=Foo Gun\r\nvehicle_NameX=Ship\r\n");
                    Check(ItemNames.ClassOf("ESPR_BallisticCannon_S4_974832380122") == "ESPR_BallisticCannon_S4" && ItemNames.ClassOf("ESPR_BallisticCannon_S4") == "ESPR_BallisticCannon_S4", "item names: instance id stripped, size kept");
                    Check(ItemNames.Find(nm, "ESPR_BallisticCannon_S4_974832380122") == "Deadbolt IV Cannon" && ItemNames.Find(nm, "foo_123456") == "Foo Gun" && ItemNames.Find(nm, "ESPR_BallisticCannon_S4_short") == "Deadbolt-4", "item names: lookup by instance name, ,P suffix, case-insensitive");
                    Check(ItemNames.Find(nm, "X") == null && !nm.ContainsKey("X"), "item names: only item_Name lines");
                }
                Check(RemoteKeys.Pretty("insert") == "Insert" && RemoteKeys.Pretty("") == "" && RemoteKeys.Pretty(null) == "", "keys pretty: word key, unbound");
                string amx = "<ActionMaps><ActionProfiles profileName=\"default\"><actionmap name=\"spaceship_movement\"><action name=\"v_toggle_landing_system\"><rebind input=\"js1_button3\"/><rebind input=\"kb1_g\"/></action></actionmap><actionmap name=\"spaceship_general\"><action name=\"v_toggle_all_doors\"><rebind input=\"kb1_ \"/></action></actionmap></ActionProfiles></ActionMaps>";
                Check(RemoteKeys.KeyFor(gear, amx) == "g", "keys: the player's keyboard rebind wins, joystick rebinds ignored");
                Check(RemoteKeys.KeyFor(RemoteKeys.Find("lights"), amx) == "l", "keys: an action not in the file keeps its default");
                Check(RemoteKeys.KeyFor(RemoteKeys.Find("doors"), amx) == "", "keys: a cleared bind stays unbound");
                Check(RemoteKeys.KeyFor(gear, "<not xml") == "n", "keys: a broken file falls back to the default");
                // v120: doors auto-bind - both action maps, the player's blank joystick rebinds kept, Doors button then resolves
                string dm = "<ActionMaps><ActionProfiles profileName=\"default\"><actionmap name=\"spaceship_general\"><action name=\"v_toggle_all_doors\"><rebind input=\"js2_ \"/></action></actionmap><actionmap name=\"vehicle_general\"><action name=\"v_toggle_all_doors\"><rebind input=\"js2_ \"/></action></actionmap></ActionProfiles></ActionMaps>";
                foreach (string[] db in Keybinds.DoorsBinds) { Check(Keybinds.GetKb(dm, db[0], db[1]) == null, "doors: unbound in " + db[0]); dm = Keybinds.SetKb(dm, db[0], db[1], db[2]); }
                Check(Keybinds.GetKb(dm, "spaceship_general", "v_toggle_all_doors") == "insert" && Keybinds.GetKb(dm, "vehicle_general", "v_toggle_all_doors") == "insert" && dm.Split(new[] { "js2_ " }, StringSplitOptions.None).Length == 3, "doors: Insert in both maps, joystick rebinds kept");
                Check(RemoteKeys.KeyFor(RemoteKeys.Find("doors"), dm) == "insert" && RemoteKeys.Parse("insert") != null, "doors: the Doors button presses Insert after the auto-bind");
                foreach (RemoteAction ra in RemoteKeys.Catalog) Check(ra.Default.Length == 0 || RemoteKeys.Parse(ra.Default) != null, "keys: default for " + ra.Id + " parses");
                // v173: layouts read from the game's exe (protobuf descriptors) - a synthetic FileDescriptorProto with one message + one enum
                {
                    System.IO.MemoryStream ms = new System.IO.MemoryStream();
                    Action<int, byte[]> ld = delegate(int num, byte[] bv) { ms.WriteByte((byte)(num << 3 | 2)); ms.WriteByte((byte)bv.Length); ms.Write(bv, 0, bv.Length); };
                    Func<string, byte[]> S = delegate(string sx) { return Encoding.ASCII.GetBytes(sx); };
                    Func<byte[][], byte[]> cat = delegate(byte[][] parts) { System.IO.MemoryStream m2 = new System.IO.MemoryStream(); foreach (byte[] p in parts) m2.Write(p, 0, p.Length); return m2.ToArray(); };
                    Func<int, byte[], byte[]> LD = delegate(int num, byte[] bv) { return cat(new[] { new byte[] { (byte)(num << 3 | 2), (byte)bv.Length }, bv }); };
                    Func<int, int, byte[]> VI = delegate(int num, int iv) { return new byte[] { (byte)(num << 3), (byte)iv }; };
                    byte[] f1 = cat(new[] { LD(1, S("mode")), VI(3, 1), VI(4, 1), VI(5, 14), LD(6, S(".sc.game.telemetry.v1.MasterMode")) });
                    byte[] f2 = cat(new[] { LD(1, S("faces")), VI(3, 2), VI(4, 3), VI(5, 2) });
                    byte[] msg = cat(new[] { LD(1, S("VehicleMasterMode")), LD(2, f1), LD(2, f2) });
                    byte[] en = cat(new[] { LD(1, S("MasterMode")), LD(2, cat(new[] { LD(1, S("MASTER_MODE_UNSPECIFIED")), VI(2, 0) })), LD(2, cat(new[] { LD(1, S("MASTER_MODE_SCM")), VI(2, 1) })), LD(2, cat(new[] { LD(1, S("MASTER_MODE_NAVIGATION")), VI(2, 2) })) });
                    ld(1, S("sc/game/telemetry/v1/types.proto")); ld(2, S("sc.game.telemetry.v1")); ld(4, msg); ld(5, en);
                    ld(1, S("sc/game/telemetry/v1/api.proto"));   // the next file's descriptor follows - must stop there
                    byte[] file = ms.ToArray(); string fname;
                    Dictionary<string, string> pgot = ProtoDescriptors.ParseFile(file, file.Length, out fname);
                    Check(fname == "sc/game/telemetry/v1/types.proto" && pgot.ContainsKey("VehicleMasterMode") && pgot["VehicleMasterMode"] == "1:mode:e:MasterMode,2:faces:f*", "proto: a message is read from an embedded descriptor (" + (pgot.ContainsKey("VehicleMasterMode")  ? pgot["VehicleMasterMode"] : "missing") + ")");
                    Check(pgot.ContainsKey("enum:MasterMode") && pgot["enum:MasterMode"] == "0=UNSPECIFIED,1=SCM,2=NAVIGATION", "proto: enum names with the shared prefix stripped");
                    Check(ProtoDescriptors.EnumPrefix(new List<string> { "ON", "OFF" }) == "" && ProtoDescriptors.EnumPrefix(new List<string> { "A_B", "A_C" }) == "A_", "proto: enum prefix is whole words only");
                    string tmp = Path.Combine(Path.GetTempPath(), "sm-proto-" + Guid.NewGuid().ToString("N") + ".bin");
                    try { byte[] pad = new byte[5000]; File.WriteAllBytes(tmp, cat(new[] { pad, file, pad }));
                        Dictionary<string, string> scan = ProtoDescriptors.ScanFile(tmp, ProtoDescriptors.Prefix);
                        Check(scan != null && scan.ContainsKey("VehicleMasterMode"), "proto: ScanFile finds the descriptor inside a binary");
                    } finally { try { File.Delete(tmp); } catch { } }
                }                // v171: Screen Designer layouts are checked as JSON before they're stored
                Check(JsonCheck.IsObject("{}") && JsonCheck.IsObject(" {\"center\":{\"pages\":[{\"id\":\"ship\",\"land\":{\"cols\":4,\"rows\":[1,0.78,1.22e0]}}]},\"x\":[true,false,null,\"a\\\"b\\u00e9\"]}\r\n"), "json: valid layout objects pass");
                Check(!JsonCheck.IsObject("") && !JsonCheck.IsObject("[]") && !JsonCheck.IsObject("{") && !JsonCheck.IsObject("{}x") && !JsonCheck.IsObject("{\"a\":01}") && !JsonCheck.IsObject("{\"a\":[1,]}") && !JsonCheck.IsObject("{'a':1}") && !JsonCheck.IsObject("{\"a\":\"\n\"}") && !JsonCheck.IsObject("{\"a\":tru}"), "json: broken JSON is refused");
                Check(JsonCheck.IsObject(new string('[', 40).Insert(0, "{\"a\":") + new string(']', 40) + "}"), "json: imported panels nest deeper than 32 (v174)");
                Check(!JsonCheck.IsObject(new string('[', 70).Insert(0, "{\"a\":") + new string(']', 70) + "}"), "json: nesting deeper than 64 is refused");
                // v174: enum words by path for imported VerseMFD panels (built-in enums reach the page as numbers)
                {
                    Dictionary<string, string> g = new Dictionary<string, string>();
                    foreach (string mname in new[] { "TelemetryStreamResponse", "VehicleFrame", "VehicleState", "VehicleFlight" }) g[mname] = TelemetrySchema.SpecOf(mname);
                    g["VehicleFlightState"] = "1:is_landed:b,2:gear:e:LandingGear,3:vtol:e:LandingGear,4:transformation:e,9:mode:e:NewMode";
                    g["enum:LandingGear"] = "0=UNSPECIFIED,1=RETRACTED,3=DEPLOYED"; g["enum:NewMode"] = "1=A,2=B";
                    string ej = TelemetrySchema.UseGame(g, "test") ? TelemetrySchema.EnumsJson() : "not adopted";
                    Check(ej.Contains("\"vehicle.state.flight.state.vtol\":{") && ej.Contains("\"3\":\"DEPLOYED\"") && !ej.Contains("vehicle.state.flight.state.mode"), "enums: built-in enum paths get their words, new (named) ones don't (" + ej + ")");
                    TelemetrySchema.ResetBuiltIn();
                }
                { string dir = Path.Combine(Path.GetTempPath(), "sm-layouts-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
                  try { SecondScreen.InitLayouts(Path.Combine(dir, "screens.json")); string st0 = SecondScreen.LayoutsStamp;
                    Check(SecondScreen.ReadLayouts() == "{}", "layouts: no file reads as {}");
                    Check(SecondScreen.SaveLayouts("{\"left\":{\"pages\":[]}}") == null && SecondScreen.ReadLayouts() == "{\"left\":{\"pages\":[]}}" && SecondScreen.LayoutsStamp != st0, "layouts: save, read back, stamp changes");
                    Check(SecondScreen.SaveLayouts("{\"right\":1}") == null && SecondScreen.ReadLayouts() == "{\"right\":1}", "layouts: a second save replaces the file");
                    Check(SecondScreen.SaveLayouts("nope") != null && SecondScreen.SaveLayouts(new string(' ', SecondScreen.MaxLayouts + 1)) != null && SecondScreen.ReadLayouts() == "{\"right\":1}", "layouts: bad or oversized saves are refused and keep the file");
                  } finally { SecondScreen.LayoutsPath = null; try { Directory.Delete(dir, true); } catch { } } }
                Check(SecondScreen.AllowedHost("192.168.86.20:8420", null) && SecondScreen.AllowedHost("[fd7a:115c::1]:8420", null) && SecondScreen.AllowedHost("localhost:8420", null) && SecondScreen.AllowedHost("astralhorizon", null), "host: IPs and single-label names are allowed");
                Check(SecondScreen.AllowedHost("astralhorizon.daggertooth-bebop.ts.net:8420", "astralhorizon.daggertooth-bebop.ts.net"), "host: this PC's MagicDNS name is allowed");
                Check(!SecondScreen.AllowedHost("evil.example.com:8420", "astralhorizon.daggertooth-bebop.ts.net") && !SecondScreen.AllowedHost("other.daggertooth-bebop.ts.net", "astralhorizon.daggertooth-bebop.ts.net") && !SecondScreen.AllowedHost("", null) && !SecondScreen.AllowedHost("x.ts.net", null), "host: other names are refused (DNS rebinding)");

                // the binding editor: line endings, atomic writes, path safety, deploy targets
                { string dir = Path.Combine(Path.GetTempPath(), "sm-binds-" + Guid.NewGuid().ToString("N"));
                  Directory.CreateDirectory(Path.Combine(dir, "web", "js"));
                  Directory.CreateDirectory(Path.Combine(dir, "web", "fonts"));
                  Directory.CreateDirectory(Path.Combine(dir, "sc", "LIVE", "user", "client", "0", "controls", "mappings"));
                  Directory.CreateDirectory(Path.Combine(dir, "sc", "HOTFIX", "user", "client", "0", "controls", "mappings"));
                  File.WriteAllText(Path.Combine(dir, "web", "js", "a.js"), "// js");
                  File.WriteAllText(Path.Combine(dir, "web", "index.html"), "<html></html>");
                  BindsServer.HomeRoot = delegate { return dir; };
                  BindsServer.ScRoot = delegate { return Path.Combine(dir, "sc"); };
                  // point iCloud somewhere that does not exist, or the fallback to the real
                  // C:\Users\...\Controls folder fires and the target count stops being 2
                  BindsServer.ICloudRoot = delegate { return Path.Combine(dir, "no-icloud"); };
                  try {
                    // the whole reason this file exists: a write must not rewrite every line
                    string pp = Path.Combine(dir, BindsServer.ProfileName);
                    string eolText = "<a/>\r\n<b/>\r\n";
                    File.WriteAllText(pp, eolText);
                    Check(BindsServer.DetectEol(eolText) == "\r\n" && BindsServer.DetectEol("<a/>\n<b/>\n") == "\n", "binds: DetectEol tells CRLF from LF");
                    BindsServer.WriteProfileAtomic(pp, eolText.Replace("\r\n", "\n"));   // hand it LF text
                    Check(File.ReadAllText(pp) == eolText, "binds: writing LF text to a CRLF file restores CRLF (git must not see 893 changed lines)");
                    File.WriteAllText(pp, "<a/>\n<b/>\n");
                    BindsServer.WriteProfileAtomic(pp, "<a/>\r\n<b/>\r\n");
                    Check(File.ReadAllText(pp) == "<a/>\n<b/>\n", "binds: writing CRLF text to an LF file restores LF");
                    Check(BindsServer.ToEol("a\r\nb\rc\n", "\n") == "a\nb\nc\n", "binds: ToEol normalises mixed endings");
                    // v198: a save keeps the version it replaces
                    Func<string, string> P = delegate (string tag) { return "<ActionMaps>\n <" + tag + "/>\n</ActionMaps>\n"; }; File.WriteAllText(pp, P("a"));
                    string saves = Path.Combine(dir, "backups"); BindBackups.Root = delegate { return saves; };
                    Check(BindsServer.SaveProfile(P("a").Replace("\n", "\r\n")) == null && !Directory.Exists(saves), "binds: saving an unchanged profile makes no backup");
                    Check(BindsServer.SaveProfile(P("c")) == null && File.ReadAllText(pp) == P("c")
                          && Directory.GetFiles(saves).Length == 1 && File.ReadAllText(Directory.GetFiles(saves)[0]) == P("a"), "binds: a save backs up the old profile first");
                    BindsServer.SaveProfile(P("d")); BindsServer.SaveProfile(P("e"));
                    Check(Directory.GetFiles(saves).Length == 3, "binds: quick saves in a row each keep their own backup");
                    using (FileStream held = new FileStream(pp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        Check(BindsServer.SaveProfile(P("x")) != null, "binds: a locked profile is not saved over without a backup");
                    Check(File.ReadAllText(pp) == P("e") && Directory.GetFiles(saves).Length == 3, "binds: the locked profile is unchanged");
                    Directory.Delete(saves, true); File.WriteAllText(saves, "a file where the folder should be");
                    Check(BindsServer.SaveProfile(P("f")) != null && File.ReadAllText(pp) == P("e"), "binds: if the backup fails, the profile is not touched");
                    File.Delete(saves);
                    Check(BindsServer.DefaultHome().EndsWith(@"StarMaster\Bindings"), "binds: the default folder is StarMaster's own");
                    // a failed write must leave the old file alone, not half a profile
                    string before = File.ReadAllText(pp);
                    Check(BindsServer.WriteProfileAtomic(pp, new string('x', BindsServer.MaxSaveBytes + 1)) != null
                          && File.ReadAllText(pp) == before, "binds: an oversized save is refused and keeps the file");
                    Check(BindsServer.CountOf("<rebind a=\"1\"/><rebind b=\"2\"/>", "rebind") == "2", "binds: CountOf counts rebinds");
                    // path safety: the server is reachable from the whole tailnet
                    Check(BindsServer.ServeWeb("js/a.js") != null, "binds: serves a file under web\\");
                    Check(BindsServer.ServeWeb("../BindsServer.cs") == null && BindsServer.ServeWeb("js/../../LiveTelemetry.cs") == null, "binds: a request cannot walk out of web\\");
                    Check(BindsServer.ServeWeb("js/nope.js") == null, "binds: a missing file is null, not an exception");
                    Check(BindsServer.ContentType("a.woff2") == "font/woff2" && BindsServer.ContentType("a.js").StartsWith("application/javascript")
                          && BindsServer.ContentType("a.css") == "text/css; charset=utf-8" && BindsServer.ContentType("a.unknown") == "application/octet-stream", "binds: content types");
                    Check(BindsServer.ContentType("/") == "text/html; charset=utf-8" && BindsServer.ContentType("") == "text/html; charset=utf-8", "binds: an extensionless path is the page, not octet-stream");
                    // deploy enumerates real channel folders, not a hardcoded pair. Order is not
                    // guaranteed - GetDirectories returns filesystem order, not alphabetical.
                    List<string[]> tg = BindsServer.DeployTargets();
                    bool namesOk = tg.Count == 2;
                    foreach (string[] t in tg) { if (t[0] != "LIVE" && t[0] != "HOTFIX") namesOk = false; }
                    Check(namesOk, "binds: deploy targets are the channels that exist (" + tg.Count + ")");
                    File.WriteAllText(Path.Combine(dir, BindsServer.ProfileName), P("profile"));
                    Check(BindsServer.Deploy(false, null) == null, "binds: deploy pushes the profile out");
                    Check(File.ReadAllText(Path.Combine(dir, "sc", "LIVE", BindsServer.ProfileRel)) == P("profile"), "binds: deployed content lands in the channel");
                    Check(!Directory.Exists(saves), "binds: deploy(false) creates no backup");
                    Check(BindsServer.Deploy(true, null) == null && !Directory.Exists(saves), "binds: a copy that is already right isn't backed up again");
                    // #133: one channel failing is reported, with the ones that worked
                    string liveP = Path.Combine(dir, "sc", "LIVE", BindsServer.ProfileRel), hotP = Path.Combine(dir, "sc", "HOTFIX", BindsServer.ProfileRel);
                    int depCode; string depWhy, depJson;
                    File.WriteAllText(pp, P("v2"));
                    using (FileStream held = new FileStream(hotP, FileMode.Open, FileAccess.Read, FileShare.Read))   // readable, so the backup works and the copy fails
                        depWhy = BindsServer.Deploy(true, null);
                    Check(depWhy != null && depWhy.StartsWith("HOTFIX was not updated: ") && depWhy.EndsWith(". Updated: LIVE.") && !depWhy.Contains("backed up"), "binds: deploy names the locked channel and the updated one (" + depWhy + ")");
                    Check(File.ReadAllText(liveP) == P("v2") && File.ReadAllText(hotP) == P("profile"), "binds: a locked channel doesn't stop the others");
                    File.WriteAllText(pp, P("v3"));
                    using (FileStream held = new FileStream(hotP, FileMode.Open, FileAccess.Read, FileShare.None))   // unreadable, so the backup fails first
                        depJson = SecondScreen.BindsDeployJson(out depCode);
                    Check(depCode == 500 && depJson.StartsWith("{\"ok\":false,\"msg\":\"HOTFIX was not updated: its old profile could not be backed up: ") && depJson.Contains("Updated: LIVE.\",\"log\":["), "binds: a partial deploy is an error response (" + depJson + ")");
                    Check(File.ReadAllText(liveP) == P("v3") && File.ReadAllText(hotP) == P("profile"), "binds: a channel that can't be backed up is not overwritten");
                    using (FileStream held = new FileStream(hotP, FileMode.Open, FileAccess.Read, FileShare.None))
                    using (FileStream held2 = new FileStream(liveP, FileMode.Open, FileAccess.Read, FileShare.None))
                        depWhy = BindsServer.Deploy(true, null);
                    Check(depWhy != null && depWhy.Contains("LIVE was not updated: ") && depWhy.Contains("HOTFIX was not updated: ") && depWhy.EndsWith("Nothing was deployed."), "binds: deploy names every channel when all fail");
                    depJson = SecondScreen.BindsDeployJson(out depCode);
                    Check(depCode == 200 && depJson.StartsWith("{\"ok\":true,\"log\":[") && File.ReadAllText(hotP) == P("v3"), "binds: a full deploy is ok");
                    // #138: no game channel is not a success, even when iCloud was updated
                    string icDir = Path.Combine(dir, "icloud"), noSc = Path.Combine(dir, "no-sc"), emptySc = Path.Combine(dir, "empty-sc");
                    Directory.CreateDirectory(icDir); Directory.CreateDirectory(emptySc);
                    BindsServer.ICloudRoot = delegate { return icDir; };
                    BindsServer.ScRoot = delegate { return noSc; };
                    string noCh;
                    Check(BindsServer.DeployTargets(out noCh).Count == 1 && noCh == "the Star Citizen folder " + noSc + " doesn't exist", "binds: a missing Star Citizen folder is said (" + noCh + ")");
                    depJson = SecondScreen.BindsDeployJson(out depCode);
                    Check(depCode == 500 && depJson.StartsWith("{\"ok\":false,\"msg\":\"No Star Citizen channel was found (the Star Citizen folder ") && depJson.Contains("Updated: iCloud.\""), "binds: iCloud alone is reported, not passed (" + depJson + ")");
                    Check(File.ReadAllText(Path.Combine(icDir, BindsServer.ProfileName)) == P("v3"), "binds: iCloud is still updated without a channel");
                    BindsServer.ScRoot = delegate { return emptySc; };
                    Check(BindsServer.DeployTargets(out noCh).Count == 1 && noCh == "no channel in " + emptySc + " has a controls mappings folder", "binds: a folder without channels is said (" + noCh + ")");
                    BindsServer.ICloudRoot = delegate { return Path.Combine(dir, "no-icloud"); };
                    depWhy = BindsServer.Deploy(false, null);
                    Check(depWhy == "No Star Citizen channel was found (no channel in " + emptySc + " has a controls mappings folder), so nothing was deployed.", "binds: no target at all says why (" + depWhy + ")");
                    BindsServer.ScRoot = delegate { return Path.Combine(dir, "sc"); };
                    Check(BindsServer.DeployTargets(out noCh).Count == 2 && noCh == null, "binds: channels found = no complaint");
                    string st = BindsServer.StatusJson();
                    Check(st.Contains("\"ok\":true") && st.Contains("LIVE") && st.Contains("HOTFIX") && st.Contains("ShadowHound"), "binds: status lists the channels");
                    Check(BindsServer.JStr("a\"b\\c\nd") == "\"a\\\"b\\\\c\\nd\"", "binds: JStr escapes quotes, backslashes and newlines");
                    // custom photos: stored next to the profile, keyed by the device, replaced per key
                    Check(BindsServer.SafePhotoName("../../etc/passwd") == "_.._etc_passwd" && BindsServer.SafePhotoName("...") == null && BindsServer.SafePhotoName("") == null, "photos: names are sanitised and cannot walk out");
                    byte[] png = { 0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
                    byte[] webp = { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 1, 2, 3, 4, (byte)'W', (byte)'E', (byte)'B', (byte)'P', 5, 6 };
                    byte[] jpeg = { 0xFF, 0xD8, 0xFF, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
                    Check(BindsServer.PhotoExt("image/png") == "png" && BindsServer.PhotoExt("image/jpeg") == "jpg" && BindsServer.PhotoExt(null) == "webp", "photos: extension from the content type");
                    string pf;
                    Check(BindsServer.SavePhoto("231d-0201", png, "image/png", out pf) == null && pf == "231d-0201.png", "photos: save writes <key>.<ext>");
                    Check(File.Exists(Path.Combine(dir, "photos", "231d-0201.png")), "photos: the file lands in photos\\ next to the profile");
                    Check(BindsServer.SavePhoto("231d-0201", webp, "image/webp", out pf) == null && pf == "231d-0201.webp"
                          && !File.Exists(Path.Combine(dir, "photos", "231d-0201.png")), "photos: a re-upload replaces the old file whatever its extension");
                    Check(BindsServer.SavePhoto("slot-2", jpeg, "image/jpeg", out pf) == null && pf == "slot-2.jpg", "photos: the slot fallback key stores too");
                    Check(BindsServer.SavePhoto("k", png, "image/png", out pf) == null && BindsServer.SavePhoto("k", new byte[0], "image/png", out pf) != null && File.Exists(Path.Combine(dir, "photos", "k.png")), "photos: an empty image is refused and keeps the old file");
                    Check(BindsServer.SavePhoto("k", new byte[BindsServer.MaxPhotoBytes + 1], "image/webp", out pf) != null, "photos: an oversized image is refused");
                    string pj = BindsServer.PhotosJson();
                    Check(pj.Contains("\"name\":\"231d-0201\"") && pj.Contains("/binds/photos/231d-0201.webp") && pj.Contains("\"name\":\"slot-2\""), "photos: the list reports both keys with their urls");
                    Check(BindsServer.ServePhoto("231d-0201.webp") != null && BindsServer.ServePhoto("../layout_ShadowHound.xml") == null && BindsServer.ServePhoto("nope.webp") == null, "photos: serving is rooted at photos\\ and cannot walk out");
                    Check(BindsServer.DeletePhoto("231d-0201") == null && !File.Exists(Path.Combine(dir, "photos", "231d-0201.webp")) && File.Exists(Path.Combine(dir, "photos", "slot-2.jpg")), "photos: delete removes only that key");
                    Check(BindsServer.DeletePhoto("never-stored") == null, "photos: deleting a key that is not there is not an error");
                    // #139: a photo another program holds open is not deleted, and that is said
                    string heldPhoto = Path.Combine(dir, "photos", "slot-2.jpg"), delWhy;
                    using (FileStream held = new FileStream(heldPhoto, FileMode.Open, FileAccess.Read, FileShare.None))
                        delWhy = BindsServer.DeletePhoto("slot-2");
                    Check(delWhy != null && delWhy.StartsWith("slot-2.jpg could not be deleted: ") && File.Exists(heldPhoto), "photos: a locked photo is reported, not passed (" + delWhy + ")");
                    Check(BindsServer.DeletePhoto("slot-2") == null && !File.Exists(heldPhoto), "photos: once released it deletes");
                    // #134: a failed upload keeps the old photo. Two forced failures: the temp file
                    // cannot be written (a folder has its name), and the finished file cannot be swapped in
                    string pdir = Path.Combine(dir, "photos"), oldPng = Path.Combine(pdir, "f.png");
                    Check(BindsServer.SavePhoto("f", png, "image/png", out pf) == null, "photos: (setup) the old photo is stored");
                    Func<bool> oldKept = delegate { return File.Exists(oldPng) && Convert.ToBase64String(File.ReadAllBytes(oldPng)) == Convert.ToBase64String(png); };
                    Directory.CreateDirectory(oldPng + ".tmp");
                    Check(BindsServer.SavePhoto("f", webp, "image/png", out pf) != null && pf == null && oldKept(), "photos: a failed write keeps the old photo (same extension)");
                    Directory.Delete(oldPng + ".tmp");
                    string newWebp = Path.Combine(pdir, "f.webp");
                    Directory.CreateDirectory(newWebp + ".tmp");
                    Check(BindsServer.SavePhoto("f", webp, "image/webp", out pf) != null && pf == null && oldKept() && !File.Exists(newWebp), "photos: a failed write keeps the old photo (different extension)");
                    Directory.Delete(newWebp + ".tmp");
                    using (new FileStream(oldPng, FileMode.Open, FileAccess.Read, FileShare.Read))
                        Check(BindsServer.SavePhoto("f", webp, "image/png", out pf) != null && oldKept(), "photos: a failed swap keeps the old photo (same extension)");
                    Check(Directory.GetFiles(pdir, "*.tmp").Length == 0, "photos: a failed swap leaves no temp file (same extension)");
                    Directory.CreateDirectory(newWebp);
                    Check(BindsServer.SavePhoto("f", webp, "image/webp", out pf) != null && oldKept(), "photos: a failed swap keeps the old photo (different extension)");
                    Check(Directory.GetFiles(pdir, "*.tmp").Length == 0, "photos: a failed swap leaves no temp file (different extension)");
                    Directory.Delete(newWebp);
                    Check(BindsServer.SavePhoto("F", jpeg, "image/png", out pf) == null && Convert.ToBase64String(File.ReadAllBytes(oldPng)) == Convert.ToBase64String(jpeg), "photos: a same-extension re-upload replaces the bytes and is not cleaned up itself");
                    // the old file cannot be removed: the upload still succeeds and the list shows only the new one
                    File.SetLastWriteTimeUtc(oldPng, DateTime.UtcNow.AddMinutes(-5));
                    using (new FileStream(oldPng, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                        Check(BindsServer.SavePhoto("f", webp, "image/webp", out pf) == null && pf == "f.webp" && File.Exists(oldPng), "photos: a locked old file does not fail the upload");
                        pj = BindsServer.PhotosJson();
                        Check(pj.Contains("/binds/photos/f.webp") && !pj.Contains("/binds/photos/f.png"), "photos: the list shows only the newest file of a key");
                    }
                    File.WriteAllBytes(Path.Combine(pdir, "f.gif.tmp"), png);        // left by a crash
                    File.WriteAllBytes(Path.Combine(pdir, "f.png.webp"), webp);      // another key, "f.png"
                    Check(BindsServer.SavePhoto("f", webp, "image/webp", out pf) == null && !File.Exists(oldPng) && !File.Exists(Path.Combine(pdir, "f.gif.tmp"))
                          && File.Exists(newWebp) && File.Exists(Path.Combine(pdir, "f.png.webp")), "photos: the next upload removes the leftovers and nothing else");
                  } finally {
                    BindsServer.HomeRoot = null; BindsServer.ScRoot = null; BindsServer.ICloudRoot = null;
                    try { Directory.Delete(dir, true); } catch { }
                  } }

                // #135: the check before Deploy
                { BindsCheck.Game live = G("LIVE", "5.0.1", "spaceship_movement:v_pitch,v_gear", "seat_general:v_doors", "spaceship_docking:v_dock"),
                                  hot = G("HOTFIX", "4.8.2", "spaceship_movement:v_pitch,v_gear,v_dock", "spaceship_general:v_doors");
                  List<BindsCheck.Game> both = new List<BindsCheck.Game> { live, hot }, one = new List<BindsCheck.Game> { live };
                  string gearBind = Act("v_gear", "js1_button8");
                  string clean = Prof("spaceship_movement", SixAxes + gearBind);
                  BindsCheck.Report r = BindsCheck.Check("\uFEFF" + clean, both);
                  Check(r.Warnings.Count == 0 && r.NotChecked.Count == 0, "check: a clean profile gives no warning");
                  r = BindsCheck.Check(Prof("spaceship_movement", SixAxes.Replace(Act("v_roll", "js2_rotz"), "") + gearBind), both);
                  Check(r.Warnings.Count == 1 && r.Warnings[0].StartsWith("No stick axis is bound for roll (v_roll). In game, it will"), "check: an axis that is not listed is warned about, once");
                  r = BindsCheck.Check(Prof("spaceship_movement", SixAxes.Replace("js2_y", "js2_ ").Replace("js1_x", "js1_button3")), both);
                  Check(r.Warnings.Count == 1 && r.Warnings[0].Contains("pitch (v_pitch), strafe left/right (v_strafe_lateral). In game, they"), "check: a blank rebind or a button is not a stick axis");
                  r = BindsCheck.Check(Prof("spaceship_movement", SixAxes.Replace("\"js2_y\"/>", "\"js2_y\"/><rebind input=\"js2_ \"/>")), both);
                  Check(r.Warnings.Count == 1, "check: a blank after the axis clears it (the game keeps the last rebind)");
                  r = BindsCheck.Check(Prof("spaceship_movement", ""), both);
                  Check(r.Warnings.Count == 1 && r.Warnings[0].Contains("v_strafe_longitudinal"), "check: all six axes are looked for");
                  r = BindsCheck.Check(Prof("vehicle_general", SixAxes), new List<BindsCheck.Game>());
                  Check(r.Warnings.Count == 1 && r.Warnings[0].Contains("v_yaw"), "check: axes bound in another section don't count");

                  string old = Prof("spaceship_movement", SixAxes, "spaceship_general", Act("v_doors", "js1_button25"));
                  r = BindsCheck.Check(old, both);
                  Check(r.Warnings.Count == 1 && r.Warnings[0] == "LIVE (5.0): v_doors (js1_button25) will not work. The profile has it in spaceship_general, but this version of the game has it in seat_general.", "check: a bind left in a dead section names the channel and the new section");
                  r = BindsCheck.Check(old.Replace("</ActionMaps>", "<actionmap name=\"seat_general\">" + Act("v_doors", "js1_button25") + "</actionmap></ActionMaps>"), both);
                  Check(r.Warnings.Count == 0, "check: old and new section both bound = no warning, on either version");
                  r = BindsCheck.Check(old.Replace("</ActionMaps>", "<actionmap name=\"seat_general\">" + Act("v_doors", "js1_ ") + "</actionmap></ActionMaps>"), both);
                  Check(r.Warnings.Count == 1, "check: a blank bind in the new section doesn't count as bound there");
                  Check(BindsCheck.Check(old.Replace("js1_button25", "js1_ "), both).Warnings.Count == 0, "check: a blank bind in a dead section is not a problem");
                  string docking = Prof("spaceship_movement", SixAxes, "spaceship_docking", Act("v_new", "js1_button1"));
                  live.Sections["spaceship_docking"].Add("v_new");
                  Check(BindsCheck.Check(docking, both).Warnings.Count == 0, "check: an action the older channel doesn't have yet is not a problem");
                  live.Sections["spaceship_docking"].Remove("v_new"); hot.Sections["spaceship_docking"] = new HashSet<string> { "v_new" };
                  r = BindsCheck.Check(docking, both);
                  Check(r.Warnings.Count == 1 && r.Warnings[0].StartsWith("LIVE (5.0): v_new") && r.Warnings[0].EndsWith("does not have that action."), "check: an action the newer channel dropped is warned about");
                  live.Sections = null; live.Error = "no list";
                  r = BindsCheck.Check(old, one);
                  Check(r.Warnings.Count == 0 && r.NotChecked.Count == 1 && r.NotChecked[0].StartsWith("LIVE (5.0): no list, so"), "check: a channel that can't be read is reported as not checked");

                  // end to end through the folders: a small Data.p4k per channel, one stored, one zstd like the real one
                  string dir = Path.Combine(Path.GetTempPath(), "sm-check-" + Guid.NewGuid().ToString("N"));
                  foreach (string chan in new[] { "LIVE", "HOTFIX" }) Directory.CreateDirectory(Path.Combine(dir, "sc", chan, "user", "client", "0", "controls", "mappings"));
                  BindsServer.HomeRoot = delegate { return dir; };
                  BindsServer.ScRoot = delegate { return Path.Combine(dir, "sc"); };
                  BindsServer.ICloudRoot = delegate { return Path.Combine(dir, "no-icloud"); };
                  try {
                    Check(BindsCheck.Json().StartsWith("{\"ok\":false,\"msg\":"), "check: no profile = could not check, not a pass");
                    string pp = Path.Combine(dir, BindsServer.ProfileName), lp = Path.Combine(dir, "sc", "LIVE", "Data.p4k"), hp = Path.Combine(dir, "sc", "HOTFIX", "Data.p4k");
                    File.WriteAllText(pp, "<ActionMaps>"); Check(BindsCheck.Json().Contains("not valid XML"), "check: a broken profile = could not check");
                    File.WriteAllText(pp, old);
                    string j = BindsCheck.Json();
                    Check(j.StartsWith("{\"ok\":true,\"warnings\":[],") && j.Contains("LIVE: it has no Data.p4k") && j.Contains("HOTFIX: it has no Data.p4k"), "check: channels without game data are listed as not checked");
                    File.WriteAllBytes(lp, P4k(CryXml("spaceship_movement:v_pitch", "seat_general:v_doors"), false));
                    File.WriteAllBytes(hp, P4k(CryXml("spaceship_movement:v_pitch", "spaceship_general:v_doors"), true));
                    File.WriteAllText(Path.Combine(dir, "sc", "LIVE", "build_manifest.id"), "{ \"Data\": { \"Version\": \"5.0.205.33738\" } }");
                    j = BindsCheck.Json();
                    Check(j.Contains("LIVE (5.0): v_doors (js1_button25) will not work") && !j.Contains("HOTFIX") && j.EndsWith("\"notChecked\":[]}"), "check: each channel is judged by its own game data (stored + zstd) " + j);
                    Check(BindsCheck.Crc32C(System.Text.Encoding.ASCII.GetBytes("123456789")) == 0xE3069283, "check: CRC-32C");
                    byte[] bad = P4k(CryXml("spaceship_movement:v_pitch", "spaceship_general:v_doors"), true); bad[bad.Length / 3]++; File.WriteAllBytes(hp, bad);
                    Check(BindsCheck.Json().Contains("HOTFIX: the game's action list could not be read ("), "check: damaged game data = not checked");
                    File.WriteAllBytes(lp, P4k(CryXml("something:else"), false)); File.WriteAllBytes(hp, new byte[5000]);
                    j = BindsCheck.Json();
                    Check(j.Contains("\"warnings\":[]") && j.Contains("no flight controls") && j.Contains("no zip64 directory"), "check: unreadable or strange game data = not checked, no made-up warnings");
                    Check(File.ReadAllText(pp) == old && Directory.GetFiles(dir).Length == 1, "check: nothing is written");
                    BindsServer.ScRoot = delegate { return Path.Combine(dir, "none"); };
                    Check(BindsCheck.Json().Contains("no installed channel was found"), "check: no channel at all is said, not passed");
                  } finally {
                    BindsServer.HomeRoot = null; BindsServer.ScRoot = null; BindsServer.ICloudRoot = null;
                    try { Directory.Delete(dir, true); } catch { }
                  } }

                // v201: the installer bundles the editor page under {app}\web-bundle -
                // StarMaster's own folder wins when it has a web\, else the bundle, else
                // null (the app then serves MissingPage() at /binds/ instead of a bare 404)
                {
                    string dir = Path.Combine(Path.GetTempPath(), "sm-binds-webtest-" + Guid.NewGuid().ToString("N"));
                    try {
                        Directory.CreateDirectory(Path.Combine(dir, "web"));
                        BindsServer.HomeRoot = delegate { return dir; };
                        Check(BindsServer.WebDir() == Path.Combine(dir, "web"), "binds: StarMaster's own web\\ wins");
                        Directory.Delete(Path.Combine(dir, "web"), true);
                        string expect = Directory.Exists(BindsServer.BundledWebDir()) ? BindsServer.BundledWebDir() : null;
                        Check(BindsServer.WebDir() == expect, "binds: no web\\ in the folder = the installer's bundle, or null");
                        string mp = System.Text.Encoding.UTF8.GetString(BindsServer.MissingPage());
                        Check(mp.Contains("not installed") && mp.Contains("</html>"), "binds: the missing-page notice is real HTML");
                    } finally {
                        BindsServer.HomeRoot = null;
                        try { Directory.Delete(dir, true); } catch { }
                    } }

                // v103: telemetry CVars (dotted names) in user.cfg
                string cfg = "g_language = english\r\n";
                Check(!Telemetry.CfgOn(cfg), "tel: absent CVars = off");
                string on = Telemetry.SetCfg(cfg, true);
                Check(Telemetry.CfgOn(on) && on.Contains("grpc.client.server.enabled = 1") && on.Contains("server.game.telemetry.enabled = 1") && on.Contains("g_language = english"), "tel: SetCfg(true) writes both CVars, keeps other lines");
                string off = Telemetry.SetCfg(on, false);
                Check(!Telemetry.CfgOn(off) && off.Contains("grpc.client.server.enabled = 0"), "tel: SetCfg(false) switches both to 0");
                Check(!Telemetry.CfgOn("grpc.client.server.enabled = 1\n"), "tel: only one of the two CVars = off");
                // v181 (5.0): the telemetry passphrase
                // v185: game actions switch + TriggerGameAction / ListTriggerableActions replies
                { string d; int g;
                  g = PageFileCfg.Describe(new string[] { "?:\\pagefile.sys" }, out d); Check(g == 0 && d == "", "pf: all drives = Windows managed");
                  g = PageFileCfg.Describe(new string[] { "c:\\pagefile.sys 0 0" }, out d); Check(g == 0 && d == "C:", "pf: 0 0 = managed on C:");
                  g = PageFileCfg.Describe(new string[] { "D:\\pagefile.sys 40960 40960", "" }, out d); Check(g == 40 && d == "D:", "pf: fixed 40 GB on D:");
                  g = PageFileCfg.Describe(new string[0], out d); Check(g == -1, "pf: none");
                  Check(PageFileCfg.Build("C:", 32)[0] == "C:\\pagefile.sys 32768 32768", "pf: Build fixed");
                  Check(PageFileCfg.Build("C:", 0)[0] == "?:\\pagefile.sys", "pf: Build managed");
                  Check(PageFileCfg.Nearest(100) == 128 && PageFileCfg.Nearest(40) == 32 && PageFileCfg.Nearest(0) == 0 && PageFileCfg.Nearest(-1) == 0, "pf: nearest standard size");
                  Check(PageFileCfg.ParseLabel(PageFileCfg.Label(64)) == 64 && PageFileCfg.ParseLabel(PageFileCfg.Label(0)) == 0, "pf: label round trip"); }
                Check(Telemetry.SetTrig("a = 1\n").Contains(Telemetry.TrigVar + " = 1"), "tel: SetTrig adds the game actions CVar");
                Check(Telemetry.SetTrig(Telemetry.TrigVar + " = 0\n") == Telemetry.TrigVar + " = 0\n", "tel: SetTrig keeps the player's own value");
                Check(GameActions.StatusOf(new byte[] { 0x08, 0x01 }) == 1 && GameActions.StatusOf(new byte[] { 0x12, 0x01, 0x41, 0x08, 0x03 }) == 3 && GameActions.StatusOf(new byte[0]) == 0, "act: TriggerGameAction status read");
                byte[] la = { 0x0A, 0x09, 0x0A, 0x02, 0x76, 0x31, 0x12, 0x01, 0x63, 0x18, 0x01, 0x0A, 0x04, 0x0A, 0x02, 0x76, 0x32 };   // [{v1, c, hold}, {v2}]
                List<byte[]> acts = GameActions.Fields(la, 1);
                Check(acts.Count == 2 && Encoding.UTF8.GetString(GameActions.Fields(acts[0], 1)[0]) == "v1" && Encoding.UTF8.GetString(GameActions.Fields(acts[1], 1)[0]) == "v2", "act: ListTriggerableActions names read");
                Check(RemoteKeys.Find("mode").TriggerName == "v_master_mode_cycle" && RemoteKeys.Find("gear").TriggerName == "v_toggle_landing_system", "act: trigger names");
                foreach (string[] b in Keybinds.MfdBinds) Check(RemoteKeys.Parse(b[2]) != null, "act: MFD bind " + b[2] + " can be pressed");
                int left; string prof = "<ActionMaps version=\"1\" profileName=\"P\">\n <actionmap name=\"vehicle_mfd\">\n  <action name=\"v_mfd_soft_select_mfd_1_short\"><rebind input=\"js1_button9\"/></action>\n  <action name=\"v_mfd_soft_select_mfd_2_short\"><rebind input=\"js1_ \"/></action>\n </actionmap>\n</ActionMaps>";
                Check(Keybinds.Missing(prof, Keybinds.MfdBinds).Count == 11, "mfd keys: in a profile any bind counts, a blank one doesn't");
                string full = Keybinds.AddMissing(prof, Keybinds.MfdBinds, "<ActionMaps><ActionProfiles><actionmap name=\"vehicle_mfd\"><action name=\"v_mfd_soft_select_mfd_3_short\"><rebind input=\"kb1_f9\"/></action></actionmap></ActionProfiles></ActionMaps>", out left);
                Check(left == 0 && Keybinds.Missing(full, Keybinds.MfdBinds).Count == 0 && full.Contains("js1_button9") && full.Contains("kb1_f9") && !full.Contains("rctrl+f5") && !full.Contains("rctrl+f7"), "mfd keys: the profile keeps its own binds and takes a key chosen in the game");
                Check(Keybinds.AddMissing(full, Keybinds.MfdBinds, null, out left) == full && left == 0, "mfd keys: nothing to add changes nothing");
                Check(!full.Contains("\" />") && Keybinds.SetKb(prof.Replace("\"/>", "\" />"), "vehicle_mfd", "x", "f9").Contains("js1_button9\" />"), "mfd keys: the rest of the file keeps its own spacing");
                string game = "<ActionMaps><ActionProfiles><actionmap name=\"other\"><action name=\"x\"><rebind input=\"kb1_F5+RCtrl\"/></action></actionmap><actionmap name=\"vehicle_mfd\"><action name=\"v_mfd_soft_select_mfd_2_short\"><rebind input=\"js1_button3\"/></action></actionmap></ActionProfiles></ActionMaps>";
                string put = Keybinds.AddMissing(game, Keybinds.MfdBinds, null, out left);
                Check(left == 1 && Keybinds.GetKb(put, "vehicle_mfd", "v_mfd_soft_select_mfd_1_short") == null && Keybinds.GetKb(put, "vehicle_mfd", "v_mfd_soft_select_mfd_2_short") == "rctrl+f6" && put.Contains("js1_button3"), "mfd keys: a key used for something else isn't taken, whichever way it is written");
                string np = Telemetry.NewPass();
                Check(np.Length == 24 && Telemetry.ValidPass(np) && np != Telemetry.NewPass(), "tel: NewPass makes a valid random passphrase");
                Check(!Telemetry.ValidPass("") && !Telemetry.ValidPass("has space") && !Telemetry.ValidPass(new string((char)97, 129)) && Telemetry.ValidPass(new string((char)97, 128)) && !Telemetry.ValidPass("caf\u00e9"), "tel: ValidPass = 1-128 printable ASCII, no spaces");
                string wp = Telemetry.SetPass(on, "Abc123");
                Check(Telemetry.ReadPass(wp) == "Abc123" && wp.Contains("server.game.telemetry.passphrase = Abc123") && Telemetry.CfgOn(wp), "tel: SetPass writes the passphrase, keeps the rest");
                Check(Telemetry.ReadPass(Telemetry.SetPass(wp, "Other")) == "Abc123", "tel: SetPass keeps a passphrase that is already there");
                Check(Telemetry.ReadPass("server.game.telemetry.passphrase = \"Quoted1\"\n") == "Quoted1" && Telemetry.ReadPass("server.game.telemetry.passphrase =\n") == null && Telemetry.ReadPass("x = 1\n") == null, "tel: ReadPass strips quotes, empty = none");
                Check(Telemetry.ReadPass("server.game.telemetry.passphrase = a\nserver.game.telemetry.passphrase = b\n") == "b", "tel: ReadPass last assignment wins");
                byte[] tr = System.Text.Encoding.ASCII.GetBytes("\u0000\u000bgrpc-status\u000216");
                Check(GrpcStream.Refusal(tr, 0, tr.Length, true).Contains("refused StarMaster") && GrpcStream.Refusal(tr, 0, tr.Length, false).Contains("wants a passphrase"), "tel: grpc-status 16 = passphrase refused / missing");
                byte[] tr14 = System.Text.Encoding.ASCII.GetBytes("\u0000\u000bgrpc-status\u000214");
                Check(GrpcStream.Refusal(tr14, 0, tr14.Length, true).Contains("no passphrase yet") && GrpcStream.Refusal(new byte[] { 0x88 }, 0, 1, true).Contains("refused"), "tel: grpc-status 14 / unreadable status");
                Check(GameSettings.Find("WindowMode").Default == "0" && GameSettings.Find("VSync").Default == "1" && GameSettings.Find("Upscaling").Default == "0", "gs: verified defaults");
            }

            // ----- CVars: catalog (the user.cfg VFX texture-streaming tweaks) -----
            CVarDef mips = CVars.Find("r_texturesStreamingVFXDesiredMips"), pre = CVars.Find("e_ParticleTexturePreLoading");
            Check(mips != null && mips.Min == 0 && mips.Max == 2 && mips.Def == 2 && !mips.Toggle, "catalog: DesiredMips is 0-2, game default 2, numeric");
            Check(pre != null && pre.Min == 0 && pre.Max == 1 && pre.Def == 0 && pre.Toggle, "catalog: PreLoading is 0/1, game default 0, toggle");
            Check(CVars.Find("no_such_cvar") == null, "catalog: unknown name -> null");
            Check(CVars.Clamp(mips, -3) == 0 && CVars.Clamp(mips, 9) == 2 && CVars.Clamp(mips, 1) == 1, "clamp: DesiredMips clamps to 0-2");
            Check(CVars.Clamp(pre, 7) == 1 && CVars.Clamp(pre, -1) == 0, "clamp: PreLoading clamps to 0/1");
            // value labels (v71): mips choices show resolution names; parse recovers the number
            Check(CVars.ValueLabel(mips, 0) == "0 - Full resolution" && CVars.ValueLabel(mips, 1) == "1 - Half resolution" && CVars.ValueLabel(mips, 2) == "2 - Quarter resolution", "labels: mips values name their resolution");
            Check(CVars.ValueLabel(mips, 9) == "2 - Quarter resolution" && CVars.ValueLabel(pre, 1) == "1", "labels: out-of-range clamps; unlabelled defs show the bare number");
            Check(CVars.ParseChoice("1 - Half resolution", 9) == 1 && CVars.ParseChoice("2", 9) == 2, "labels: ParseChoice recovers the leading value");
            Check(CVars.ParseChoice("garbage", 2) == 2 && CVars.ParseChoice(null, 1) == 1, "labels: ParseChoice falls back on junk/null");

            // ----- CVars: TryRead ("name = value" lines; the game is last-assignment-wins) -----
            int v;
            Check(CVars.TryRead("r_texturesStreamingVFXDesiredMips = 4\r\n", mips.Name, out v) && v == 4, "read: 'name = value'");
            Check(CVars.TryRead("R_TEXTURESSTREAMINGVFXDESIREDMIPS=6", mips.Name, out v) && v == 6, "read: case-insensitive key, no spaces");
            Check(CVars.TryRead("e_ParticleTexturePreLoading = \"1\"", pre.Name, out v) && v == 1, "read: quoted value");
            Check(CVars.TryRead("e_ParticleTexturePreLoading = 0\ne_ParticleTexturePreLoading = 1\n", pre.Name, out v) && v == 1, "read: last assignment wins");
            Check(!CVars.TryRead("g_language = english\r\n", mips.Name, out v), "read: absent -> false");
            Check(!CVars.TryRead("-- r_texturesStreamingVFXDesiredMips = 4\n", mips.Name, out v), "read: commented-out line ignored");
            Check(!CVars.TryRead("r_texturesStreamingVFXDesiredMips = high\n", mips.Name, out v), "read: non-numeric value -> false");
            Check(!CVars.TryRead(null, pre.Name, out v), "read: null text -> false");
            Check(CVars.TryRead("e_ParticleTexturePreLoading = 1.0\n", pre.Name, out v) && v == 1, "read: float-formatted value truncates to int (v70)");
            Check(CVars.TryRead("r_texturesStreamingVFXDesiredMips = 2\nr_texturesStreamingVFXDesiredMips = 5.0\n", mips.Name, out v) && v == 5, "read: float re-assignment still last-wins (v70)");
            Check(CVars.TryRead("e_ParticleTexturePreLoading = 1\rg_language = english", pre.Name, out v) && v == 1, "read: lone-CR line endings split correctly (v70)");

            // ----- CVars: Merge (emit 'name = value'; replace in place, keep everything else) -----
            string m = CVars.Merge("", pre.Name, 1);
            Check(m == pre.Name + " = 1" + Environment.NewLine, "merge: empty file -> single 'name = value' line");
            m = CVars.Merge("g_language = english\r\n", mips.Name, 3);
            Check(m.StartsWith("g_language = english") && CVars.TryRead(m, mips.Name, out v) && v == 3, "merge: append keeps existing lines");
            m = CVars.Merge("a = 1\r\nr_texturesStreamingVFXDesiredMips = 7\r\nb = 2\r\n", mips.Name, 0);
            Check(CVars.TryRead(m, mips.Name, out v) && v == 0 && m.IndexOf("= 7") < 0, "merge: replaces the old value in place");
            Check(m.IndexOf("a = 1") == 0 && m.IndexOf(mips.Name) > m.IndexOf("a = 1") && m.IndexOf("b = 2") > m.IndexOf(mips.Name), "merge: neighbours + line order preserved");
            m = CVars.Merge("E_PARTICLETEXTUREPRELOADING = 0\r\n", pre.Name, 1);
            Check(CVars.TryRead(m, pre.Name, out v) && v == 1 && m.IndexOf("E_PARTICLETEXTUREPRELOADING") < 0, "merge: case-insensitive replace normalises the name");
            m = CVars.Merge("e_ParticleTexturePreLoading = 0\nx = 9\ne_ParticleTexturePreLoading = 1\n", pre.Name, 0);
            Check(m.IndexOf(pre.Name) == m.LastIndexOf(pre.Name) && CVars.TryRead(m, pre.Name, out v) && v == 0, "merge: duplicate lines collapse (a stale last-wins dup would defeat the write)");
            m = CVars.Merge(CVars.Merge("g_language = english\r\n", pre.Name, 1), pre.Name, 1);
            Check(m.IndexOf(pre.Name) == m.LastIndexOf(pre.Name) && m.StartsWith("g_language = english"), "merge: re-applying is idempotent (no line growth)");
            m = CVars.Merge("e_ParticleTexturePreLoading = 1\rg_language = english", pre.Name, 0);
            Check(m.IndexOf("g_language = english") >= 0 && CVars.TryRead(m, pre.Name, out v) && v == 0, "merge: lone-CR endings don't swallow the next setting (v70)");

            // ----- LocOverrides (v77): ship-name overrides on global.ini -----
            string ini = "﻿a_key=Alpha\nvehicle_NameRSI_Constellation_Mk5_Andromeda=RSI Constellation Mk V Centaurus\nvehicle_NameRSI_Constellation_Mk5_Andromeda_short=Constelltn. MkV Cntr\nvehicle_NameAEGS_Tiburon_short,P=Tiburon\nvehicle_NameAEGS_Firebird_Collector_Milt,P=Aegis Sabre Firebird Wikelo War Special\nvehicle_NameEmpty=\nvehicle_DescX=desc\n";
            Check(LocOverrides.InGroup("Ships", "vehicle_NameDRAK_Cutlass_Black"), "ovr: vehicle_Name is a ship");
            Check(!LocOverrides.InGroup("Ships", "vehicle_NameDRAK_Cutlass_Black_short"), "ovr: _short excluded");
            Check(!LocOverrides.InGroup("Ships", "vehicle_NameAEGS_Tiburon_short,P"), "ovr: _short,P excluded");
            Check(LocOverrides.InGroup("Ships", "vehicle_NameAEGS_Firebird_Collector_Milt,P"), "ovr: ,P full name included");
            Check(!LocOverrides.InGroup("Ships", "vehicle_DescX"), "ovr: descriptions excluded");
            System.Collections.Generic.List<LocEntry> ships = LocOverrides.List(ini, "Ships");
            Check(ships.Count == 2 && ships[0].Value.StartsWith("Aegis") && ships[1].Key == "vehicle_NameRSI_Constellation_Mk5_Andromeda", "ovr: list = full names only, sorted, blanks skipped");
            System.Collections.Generic.List<LocOverride> ol = new System.Collections.Generic.List<LocOverride>();
            ol.Add(new LocOverride { Group = "Ships", Key = "vehicle_NameRSI_Constellation_Mk5_Andromeda", Original = "RSI Constellation Mk V Centaurus", Name = "Connie Centaurus" });
            int nch; string applied = LocOverrides.Apply(ini, ol, out nch);
            string got; Check(nch == 1 && LocOverrides.TryGet(applied, ol[0].Key, out got) && got == "Connie Centaurus", "ovr: apply renames the key");
            Check(ini.Replace("RSI Constellation Mk V Centaurus", "Connie Centaurus") == applied, "ovr: apply leaves every other byte alone");
            Check(LocOverrides.TryGet(applied, "vehicle_NameRSI_Constellation_Mk5_Andromeda_short", out got) && got == "Constelltn. MkV Cntr", "ovr: _short key untouched");
            LocOverrides.Apply(applied, ol, out nch); Check(nch == 0, "ovr: re-apply is a no-op (no needless write)");
            string crlf = LocOverrides.Apply("x=1\r\nvehicle_NameRSI_Constellation_Mk5_Andromeda=Old\r\ny=2\r\n", ol, out nch);
            Check(crlf == "x=1\r\nvehicle_NameRSI_Constellation_Mk5_Andromeda=Connie Centaurus\r\ny=2\r\n", "ovr: CRLF endings preserved");
            Check(!LocOverrides.Reconcile(applied, ol), "ovr: reconcile - our own value isn't a new original");
            string fresh = ini.Replace("RSI Constellation Mk V Centaurus", "RSI Constellation Centaurus Mk V");
            Check(LocOverrides.Reconcile(fresh, ol) && ol[0].Original == "RSI Constellation Centaurus Mk V", "ovr: reconcile picks up a StarStrings rename as the new original");
            LocOverride rt = LocOverrides.Decode(LocOverrides.Encode(new LocOverride { Group = "Ships", Key = "k,P", Original = "A|B", Name = "N\tx" }));
            Check(rt != null && rt.Key == "k,P" && rt.Original == "A|B" && rt.Name == "N x", "ovr: config encode/decode round-trips (tabs cleaned)");
            Check(LocOverrides.Decode("garbage") == null, "ovr: bad config line ignored");

            // v79: editing an override - the file still holds the OLD override, which must not become the original
            LocOverride ed = new LocOverride { Group = "Ships", Key = "vehicle_NameRSI_Constellation_Mk5_Andromeda", Original = "RSI Constellation Mk V Centaurus", Name = "RSI Centaurus", Applied = "Connie Centaurus" };
            System.Collections.Generic.List<LocOverride> el = new System.Collections.Generic.List<LocOverride>(); el.Add(ed);
            Check(!LocOverrides.Reconcile(applied, el) && ed.Original == "RSI Constellation Mk V Centaurus", "ovr: edit - previously applied name is not a new original");
            LocOverride legacy = LocOverrides.Decode("Ships\tk\tOrig\tNew");
            Check(legacy != null && legacy.Applied == "New", "ovr: v77 4-field config line -> Applied = Name");

            // v93: the admin start task + the hop file
            string tx = Elevate.TaskXml("S-1-5-21-1-2-3-1001", @"C:\Users\A&B 'x'\AppData\Local\StarMaster\StarMaster.exe");
            System.Xml.XmlDocument xd = new System.Xml.XmlDocument(); bool parsed = true;
            try { xd.LoadXml(tx.Substring(tx.IndexOf("<Task"))); } catch { parsed = false; }
            Check(parsed, "task: XML is well-formed even with & and quotes in the path");
            System.Xml.XmlNamespaceManager ns = new System.Xml.XmlNamespaceManager(xd.NameTable); ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
            Func<string, string> X = delegate (string p) { System.Xml.XmlNode n = parsed ? xd.SelectSingleNode(p, ns) : null; return n == null ? null : n.InnerText; };
            Check(X("//t:Exec/t:Command") == "\"C:\\Users\\A&B 'x'\\AppData\\Local\\StarMaster\\StarMaster.exe\"", "task: command is the quoted exe path");
            Check(X("//t:Exec/t:Arguments") == Elevate.ViaTaskArg, "task: started with --via-task");
            Check(X("//t:Exec/t:WorkingDirectory") == @"C:\Users\A&B 'x'\AppData\Local\StarMaster", "task: working dir = exe dir");
            Check(X("//t:Principal/t:RunLevel") == "HighestAvailable" && X("//t:Principal/t:UserId") == "S-1-5-21-1-2-3-1001", "task: highest privileges, for this user");
            Check(X("//t:Settings/t:ExecutionTimeLimit") == "PT0S", "task: never killed after 72 h");
            Check(X("//t:Settings/t:Priority") == "4", "task: normal priority (scheduler default 7 is below normal)");
            Check(X("//t:Settings/t:MultipleInstancesPolicy") == "Parallel", "task: a relaunch isn't swallowed while we run");
            Check(parsed && xd.SelectSingleNode("//t:Triggers", ns) == null, "task: no trigger (on demand only)");
            long now = DateTime.UtcNow.Ticks;
            Check(Elevate.ParseHopAge(now - TimeSpan.FromSeconds(5).Ticks, now), "hop: fresh file trusted");
            Check(!Elevate.ParseHopAge(now - TimeSpan.FromMinutes(5).Ticks, now), "hop: stale file ignored");
            Check(!Elevate.ParseHopAge(now + TimeSpan.FromSeconds(5).Ticks, now), "hop: future timestamp ignored");
            string hd = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sm-hoptest-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(hd);
            Elevate.WriteHop(hd, "handover --minimized");
            Check(Elevate.ReadHop(hd) == "handover --minimized", "hop: round-trips the arguments");
            Check(Elevate.ReadHop(hd) == "", "hop: read once (file deleted)");
            try { System.IO.Directory.Delete(hd, true); } catch { }

            // Sha256Matches: the pinned-download check used for PawnIO and PresentMon
            string hf = Path.Combine(Path.GetTempPath(), "StarMaster-test-" + Guid.NewGuid().ToString("N") + ".bin");
            File.WriteAllBytes(hf, System.Text.Encoding.ASCII.GetBytes("abc"));
            const string AbcSha = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
            Check(Elevate.Sha256Matches(hf, AbcSha), "sha256: matching file accepted");
            Check(Elevate.Sha256Matches(hf, AbcSha.ToLowerInvariant()), "sha256: hex case ignored");
            Check(!Elevate.Sha256Matches(hf, "00" + AbcSha.Substring(2)), "sha256: wrong hash rejected");
            Check(!Elevate.Sha256Matches(hf, ""), "sha256: empty expected hash rejected");
            File.Delete(hf);
            Check(!Elevate.Sha256Matches(hf, AbcSha), "sha256: missing file rejected");
            string lnk = Path.Combine(Path.GetTempPath(), "starmaster-test-" + Guid.NewGuid().ToString("N") + ".lnk");
            Check(Elevate.AppArgs("http://localhost:8420/editor/", @"C:\a b\StarMaster").StartsWith("--user-data-dir=\"C:\\a b\\StarMaster\\browser\" ") && Elevate.AppArgs("http://localhost:8420/editor/", "x").EndsWith(" --app=http://localhost:8420/editor/"), "app window: has a browser profile of its own");
            try { Elevate.WriteShortcut(lnk, Path.Combine(Environment.SystemDirectory, "notepad.exe"), "--app=http://localhost:8420/editor/"); Check(File.Exists(lnk) && System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(lnk)).Contains("--app=http://localhost:8420/editor/") | System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(lnk), 1, (int)new FileInfo(lnk).Length - 1).Contains("--app=http://localhost:8420/editor/"), "app window: the shortcut carries the address"); }
            finally { File.Delete(lnk); }
            Check(Elevate.PawnIoSha256.Length == 64, "sha256: PawnIO pin is a full SHA-256");
            // Signing: the self-updater only runs installers signed by the owner's Certum certificate
            const string O = "Open Source Developer Elliot Borst", Org = "Open Source Developer", L = "Wollongong", St = "New South Wales", Co = "AU";
            const string Iss = "Certum Code Signing 2021 CA";
            Check(Signing.IsOwnerCert(O, Org, L, St, Co, Iss), "signing: owner cert from Certum accepted");
            Check(Signing.IsOwnerCert(O, Org, L, St, Co, "Certum Code Signing 2027 CA"), "signing: renewed Certum CA still accepted");
            Check(!Signing.IsOwnerCert(O, Org, "Sydney", St, Co, Iss), "signing: same name, other city (a namesake) rejected");
            Check(!Signing.IsOwnerCert(O, "Some Company", L, St, Co, Iss), "signing: other organisation rejected");
            Check(!Signing.IsOwnerCert(O + " ", Org, L, St, Co, Iss), "signing: near-miss CN rejected");
            Check(!Signing.IsOwnerCert(O, Org, L, St, Co, "Evil CA"), "signing: owner identity from another CA rejected");
            Check(!Signing.IsOwnerCert(null, null, null, null, null, null), "signing: missing names rejected");
            string dnOk = "CN=Open Source Developer Elliot Borst\r\nO=Open Source Developer\r\nL=Wollongong\r\nS=New South Wales\r\nC=AU\r\n";
            Check(Signing.UniqueRdn(dnOk, "L") == "Wollongong" && Signing.UniqueRdn(dnOk, "C") == "AU", "signing: UniqueRdn reads attributes");
            Check(Signing.UniqueRdn("CN=x\r\nO=y, with comma\r\n", "O") == "y, with comma", "signing: UniqueRdn keeps commas inside a value");
            Check(Signing.UniqueRdn(dnOk + "L=Sydney\r\n", "L") == null, "signing: a repeated attribute is rejected");
            Check(Signing.UniqueRdn("CN=x\r\n", "L") == null, "signing: a missing attribute is null");
            // v169 (#76): the signed installer's own version must be the release's and newer than the running copy
            string vr; int[] t170 = WholeVersion.Parse("v170"), run169 = WholeVersion.Parse("169");
            Check(Signing.InstallerMatchesRelease("StarMaster", "170.0.0.0", t170, run169, out vr), "update: installer = tag, newer than running -> accepted");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "168.0.0.0", t170, run169, out vr) && vr.Length > 0, "update: older signed installer under a newer tag rejected");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "169.0.0.0", WholeVersion.Parse("v169"), run169, out vr), "update: same version as running rejected");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "168.0.0.0", WholeVersion.Parse("v168"), WholeVersion.Parse("150"), out vr), "update: below the hard minimum rejected");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "171.0.0.0", t170, run169, out vr), "update: version not matching the tag rejected");
            Check(!Signing.InstallerMatchesRelease("DeviceMaster", "170.0.0.0", t170, run169, out vr), "update: another product's installer rejected");
            Check(!Signing.InstallerMatchesRelease(null, "0.0.0.0", t170, run169, out vr), "update: installer with no version info (v168 and older) rejected");
            Check(!Signing.InstallerMatchesRelease("StarMaster", "170.0.0.0", new int[0], run169, out vr), "update: tag without a number rejected");
            string unsignedExe = Path.Combine(Path.GetTempPath(), "StarMaster-test-" + Guid.NewGuid().ToString("N") + ".exe");
            File.WriteAllBytes(unsignedExe, new byte[] { 0x4D, 0x5A, 0, 0 });
            string why; bool definite;
            Check(!Signing.VerifyOwnerSigned(unsignedExe, out why, out definite) && why.Length > 0, "signing: unsigned file rejected with a reason");
            File.Delete(unsignedExe);
            Check(!Signing.VerifyOwnerSigned(unsignedExe, out why, out definite) && !definite, "signing: missing file rejected, retryable");

            ClaudeLinkTests(); RendererTests();
            EditTests.Run(Check, P4k);   // v202 the binding editor (TestsEdit.cs)
            McpTests.Run(Check, P4k);   // v201 the MCP server (TestsMcp.cs)
            VoiceTests.Run(Check);   // v146 voice alerts (TestsVoice.cs)
            FilesTests.Run(Check); SecurityTests.Run(Check); ServerTests.Run(Check); ServiceTests.Run(Check); SetupTests.Run(Check);

            Console.WriteLine(failed == 0 ? "OK  " + passed + " tests passed" : "" + failed + " FAILED, " + passed + " passed");
            return failed == 0 ? 0 : 1;
        }
    }
}
