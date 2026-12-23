using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace StarMaster {
    // The binding editor's server side (BindsEdit.cs). Run from Tests.cs.
    static class EditTests {
        static BindChange Ch(string section, string action, string dev, string input, string mode) { BindChange c = new BindChange(); c.Section = section; c.Action = action; c.Dev = dev; c.Input = input; c.Mode = mode; return c; }
        static List<BindChange> L(params BindChange[] c) { return new List<BindChange>(c); }
        static string Refused(Func<string> f) { try { f(); return null; } catch (ToolError e) { return e.Message; } }

        public static void Run(Action<bool, string> check, Func<byte[], bool, byte[]> p4k) {
            BindGame g = new BindGame(); g.ReadProfile(McpTests.GameList());
            string xml = "<ActionMaps>\n <ActionProfiles version=\"1\">\n  <options type=\"joystick\" instance=\"1\" Product=\" VKB  L   {0201231D-0000}\"/>\n  <modifiers />\n  <actionmap name=\"spaceship_movement\">\n   <action name=\"v_brake\">\n    <rebind input=\"js1_button3\"/>\n   </action>\n   <action name=\"v_gear\">\n    <rebind input=\"js1_ \"/>\n    <rebind input=\"kb1_g\"/>\n   </action>\n  </actionmap>\n  <actionmap name=\"old_section\">\n   <action name=\"v_brake\">\n    <rebind input=\"js1_button3\"/>\n   </action>\n  </actionmap>\n </ActionProfiles>\n</ActionMaps>\n";
            check(BindsEdit.Apply(xml, L(), g, false) == xml && BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_brake", "js", "js1_button3", null)), g, false).Replace(" ", "").Replace("\n", "") == xml.Replace(" ", "").Replace("\n", ""), "edit: a change to what it already is leaves the file as it was");

            string t = BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_brake", "js", "js2_button7", "tap")), g, false);
            check(t.Contains("   <action name=\"v_brake\">\n    <rebind input=\"js2_button7\" activationMode=\"tap\"/>\n   </action>"), "edit: a bind is replaced in the game's own layout");
            check(t.Split(new[] { "js2_button7" }, StringSplitOptions.None).Length == 3 && !t.Contains("js1_button3"), "edit: a copy kept for another game version follows");
            check(t.Contains("<modifiers />") && t.Contains("Product=\" VKB  L   {0201231D-0000}\"/>"), "edit: the rest of the file keeps its text");

            t = BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_gear", "js", "js1_button9", "double_tap")), g, false);
            check(t.Contains("\"kb1_g\"") && t.Contains("<rebind input=\"js1_button9\" multiTap=\"2\" activationMode=\"double_tap\"/>") && !t.Contains("js1_ "), "edit: other devices keep their bind in the game's file");
            t = BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_gear", "js", "js1_button9", null)), g, true);
            check(!t.Contains("kb1_g") && t.Contains("js1_button9"), "edit: a profile holds one bind per action");
            check(Refused(delegate { return BindsEdit.Apply(BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_gear", "js", null, null)), g, false), L(Ch("spaceship_movement", "v_gear", "js", "", null)), g, true); }) != null, "edit: a profile says when it can't clear a second device");
            t = BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_gear", "mo", "mo1_mouse3", null)), g, false);
            check(!t.Contains("kb1_g") && t.Contains("mo1_mouse3") && t.Contains("js1_ "), "edit: keyboard and mouse share one slot");

            t = BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_brake", "kb", "", null)), g, false);
            check(t.Contains("<rebind input=\"kb1_ \"/>") && t.Contains("js1_button3"), "edit: clearing writes the game's blank bind");
            t = BindsEdit.Apply(xml, L(Ch("spaceship_movement", "v_brake", "js", null, null), Ch("spaceship_movement", "v_gear", "js", null, null), Ch("spaceship_movement", "v_gear", "kb", null, null)), g, false);
            check(!t.Contains("actionmap") && t.Contains("  <modifiers />\n </ActionProfiles>"), "edit: back to default removes the entry and an empty section");
            t = BindsEdit.Apply(xml, L(Ch("player", "jump", "js", "js1_button2", null)), g, false);
            check(t.Contains("  <actionmap name=\"player\">\n   <action name=\"jump\">\n    <rebind input=\"js1_button2\"/>\n   </action>\n  </actionmap>\n </ActionProfiles>"), "edit: a new section is written like the game writes it");
            check(Refused(delegate { return BindsEdit.Apply(xml, L(Ch("player", "nope", "js", "js1_button2", null)), g, false); }) != null, "edit: an unknown action is refused");

            string dir = Path.Combine(Path.GetTempPath(), "sm-edit-" + Guid.NewGuid().ToString("N")), live = Path.Combine(dir, "sc", "LIVE"), home = Path.Combine(dir, "home"), maps = Path.Combine(live, BindsServer.ActionMapsRel);
            Directory.CreateDirectory(Path.GetDirectoryName(maps)); Directory.CreateDirectory(home); Directory.CreateDirectory(Path.Combine(live, @"data\Localization\english"));
            File.WriteAllBytes(Path.Combine(live, "Data.p4k"), p4k(McpTests.GameList(), false)); File.WriteAllText(Path.Combine(live, @"data\Localization\english\global.ini"), "ui_brake=Spacebrake\n");
            File.WriteAllText(maps, xml.Replace("\n", "\r\n"));
            Func<bool> was = BindsEdit.GameRunning; bool running = false; BindsEdit.GameRunning = delegate { return running; };
            BindTools.ScRoot = delegate { return Path.Combine(dir, "sc"); }; BindsServer.HomeRoot = delegate { return home; };
            try {
                string o = BindsEdit.OpenJson(null, null);
                check(o.Contains("\"source\":\"game\"") && o.Contains("Spacebrake") && o.Contains("[1,\"VKB L\",\"231d:0201\"]") && o.Contains("\"hasProfile\":false"), "edit: opens the game's binds without a profile");
                Func<string, string> hashOf = delegate (string path) { return BindsEdit.Hash(BindsServer.ReadFile(path)); };
                Func<string, string, string> body = delegate (string hash, string input) { return "{\"channel\":\"LIVE\",\"source\":\"\",\"hash\":\"" + hash + "\",\"changes\":[{\"section\":\"spaceship_movement\",\"action\":\"v_brake\",\"dev\":\"js\",\"input\":\"" + input + "\",\"mode\":null}]}"; };
                string h = hashOf(maps), before = File.ReadAllText(maps);
                check(BindsEdit.ViewJson(body(h, "js1_button8")).Contains("js1_button8") && File.ReadAllText(maps) == before, "edit: a preview writes nothing");
                running = true; check((Refused(delegate { return BindsEdit.SaveJson(body(h, "js1_button8")); }) ?? "").Contains("Close Star Citizen") && File.ReadAllText(maps) == before, "edit: no save while the game runs");
                running = false; check(Refused(delegate { return BindsEdit.SaveJson(body("old", "js1_button8")); }) != null && File.ReadAllText(maps) == before, "edit: no save over a file that changed");
                foreach (string bad in new[] { "js1_", "xx1_a", "js1_a\\\"b", "kb1_t", "js1_button3 " }) check(Refused(delegate { return BindsEdit.SaveJson(body(h, bad)); }) != null, "edit: refuses input " + bad);
                check(Refused(delegate { return BindsEdit.SaveJson("[1]"); }) != null && Refused(delegate { return BindsEdit.SaveJson("{\"hash\":\"" + h + "\",\"changes\":[5]}"); }) != null, "edit: refuses a malformed message");
                BindsEdit.SaveJson(body(h, "js1_button8")); string after = File.ReadAllText(maps);
                check(after.Contains("js1_button8") && after.Replace("\r\n", "").IndexOf('\n') < 0, "edit: saves, keeping the line endings");
                string[] bak = Directory.GetFiles(Path.Combine(home, ".backups", "saves")); check(bak.Length == 1 && File.ReadAllText(bak[0]) == before, "edit: the old binds are backed up first");

                running = true; File.WriteAllText(Path.Combine(home, BindsServer.ProfileName), "<ActionMaps profileName=\"X\">\n <actionmap name=\"player\">\n  <action name=\"jump\">\n   <rebind input=\"js1_button2\"/>\n  </action>\n </actionmap>\n</ActionMaps>\n");
                string pp = BindsServer.ProfilePath(); after = File.ReadAllText(maps);
                check(BindsEdit.OpenJson("LIVE", null).Contains("\"source\":\"profile\"") && BindsEdit.OpenJson("LIVE", "game").Contains("\"source\":\"game\""), "edit: a profile comes first, the game's file on request");
                BindsEdit.SaveJson(body(hashOf(pp), "js1_button5"));
                check(File.ReadAllText(pp).Contains("\n <actionmap name=\"spaceship_movement\">\n  <action name=\"v_brake\">\n   <rebind input=\"js1_button5\"/>") && File.ReadAllText(maps) == after, "edit: a profile can be saved while the game runs, and the game's file is left alone");
                check(BindsEdit.DevicesJson() == "{}" && BindsEdit.SaveDevices("{\"a\":1}") == "{\"ok\":true}" && BindsEdit.DevicesJson().Contains("\"a\":1") && Refused(delegate { return BindsEdit.SaveDevices("nope"); }) != null, "edit: button positions are kept");
                BindsEdit.SaveDevices("{\"b\":{\"x\":2}}"); check(BindsEdit.DevicesJson().Contains("\"a\":1") && BindsEdit.DevicesJson().Contains("\"x\":2"), "edit: saving one stick's positions keeps the others");
                BindsEdit.SaveDevices("{\"a\":null}"); check(!BindsEdit.DevicesJson().Contains("\"a\""), "edit: a stick's positions can be forgotten");
                string devFile = Path.Combine(BindsServer.Home(), "editor-devices.json"); File.WriteAllText(devFile, "{broken");
                check(Refused(delegate { return BindsEdit.DevicesJson(); }) != null && Refused(delegate { return BindsEdit.SaveDevices("{\"c\":1}"); }) != null && File.ReadAllText(devFile) == "{broken", "edit: a damaged positions file is reported, not wiped");
                File.Delete(devFile);
            } finally { BindsEdit.GameRunning = was; BindTools.ScRoot = null; BindsServer.HomeRoot = null; Directory.Delete(dir, true); }
        }
    }
}
