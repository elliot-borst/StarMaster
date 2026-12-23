using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace StarMaster {
    // The MCP server and the bind rules behind it (BindsGame.cs, BindsTools.cs, McpServer.cs). Run from Tests.cs.
    static class McpTests {
        // the game's binary XML from lines of "parent tag name=value name=value" (parent = index of an earlier line)
        static byte[] Cry(params string[] lines) {
            List<int[]> nodes = new List<int[]>(), attrs = new List<int[]>(); MemoryStream text = new MemoryStream();
            Func<string, int> S = delegate (string x) { int at = (int)text.Position; byte[] b = Encoding.UTF8.GetBytes(x + "\0"); text.Write(b, 0, b.Length); return at; };
            foreach (string l in lines) {
                string[] p = l.Split(' '); int first = attrs.Count;
                for (int i = 2; i < p.Length; i++) { int e = p[i].IndexOf('='); attrs.Add(new[] { S(p[i].Substring(0, e)), S(p[i].Substring(e + 1)) }); }
                nodes.Add(new[] { S(p[1]), 0, p.Length - 2, int.Parse(p[0]), first, 0, 0 });
            }
            MemoryStream o = new MemoryStream(); BinaryWriter w = new BinaryWriter(o); int np = 44, ap = np + nodes.Count * 28, sp = ap + attrs.Count * 8;
            w.Write(Encoding.ASCII.GetBytes("CryXmlB\0"));
            foreach (int v in new[] { sp + (int)text.Length, np, nodes.Count, ap, attrs.Count, sp, 0, sp, (int)text.Length }) w.Write(v);
            foreach (int[] n in nodes) foreach (int v in n) w.Write(v);
            foreach (int[] a in attrs) foreach (int v in a) w.Write(v);
            w.Write(text.ToArray()); return o.ToArray();
        }
        internal static byte[] GameList() {
            return Cry("-1 profile",
                "0 ActivationMode name=tap onPress=0 multiTap=1 pressTriggerThreshold=-1 releaseTriggerThreshold=0.25",          // 1
                "0 ActivationMode name=press onPress=1 multiTap=1 pressTriggerThreshold=-1 releaseTriggerThreshold=-1",
                "0 ActivationMode name=delayed_press onPress=1 multiTap=1 pressTriggerThreshold=0.25 releaseTriggerThreshold=-1",
                "0 ActivationMode name=double_tap onPress=1 multiTap=2 pressTriggerThreshold=-1 releaseTriggerThreshold=-1",
                "0 actionmap name=spaceship_movement UILabel=@ui_move",                                                          // 5
                "5 action name=v_pitch joystick=y", "5 action name=v_brake keyboard=x UILabel=@ui_brake UIDescription=@ui_brakeDesc", "5 action name=v_gear activationMode=tap keyboard=n joystick=button12",
                "5 action name=v_step UILabel=@ui_step", "5 action name=v_slide UILabel=@ui_slide",                               // 9, 10
                "0 actionmap name=spaceship_targeting", "11 action name=v_unlock activationMode=tap keyboard=lalt+t", "11 action name=v_auto ActivationMode=delayed_press keyboard=t", "11 action name=v_cycle activationMode=tap keyboard=t",
                "0 actionmap name=spaceship_salvage", "15 action name=v_beam activationMode=press keyboard=lalt+mouse2",         // 15
                "0 actionmap name=spaceship_mining", "17 action name=v_laser activationMode=press",
                "0 actionmap name=player", "19 action name=jump keyboard=space", "19 action name=climb keyboard=space",
                "0 actionmap name=seat_general", "22 action name=v_doors activationMode=press",
                "0 actionmap name=vehicle_general", "24 action name=v_doors activationMode=press",
                "0 actionmap name=default", "26 action name=ui_up", "27 keyboard input=up activationMode=press", "27 gamepad", "29 inputdata input=dpad_up", "26 action name=ui_back keyboard=x",
                "19 action name=roll activationMode=press", "32 keyboard input=q activationMode=double_tap", "32 joystick activationMode=tap");   // 32
        }
        static string Bind(string section, string action, string input, string more) { return "<actionmap name=\"" + section + "\"><action name=\"" + action + "\"><rebind input=\"" + input + "\"" + more + "/></action></actionmap>"; }
        static string Maps(params string[] maps) { return "<ActionMaps><ActionProfiles><options type=\"joystick\" instance=\"1\" Product=\" VKB  Left   {0201-00}\"/><options type=\"joystick\" instance=\"2\"/>" + string.Join("", maps) + "</ActionProfiles></ActionMaps>"; }

        static bool Has(string s, params string[] parts) { foreach (string p in parts) if (s.IndexOf(p, StringComparison.Ordinal) < 0) return false; return true; }
        // do these two binds on one stick button clash?
        static string Clash(BindGame g, string s1, string a1, string more1, string s2, string a2, string more2) {
            PlayerBinds p = PlayerBinds.Read(Maps(Bind(s1, a1, "js1_button3", more1), Bind(s2, a2, "js1_button3", more2)), g);
            List<LiveBind> on = new List<LiveBind>(); foreach (LiveBind b in p.Binds) if (b.In.Key == "js1_button3") on.Add(b);
            return on.Count == 2 ? BindRules.Clash(g, on[0], on[1]) : "found " + on.Count;
        }

        public static void Run(Action<bool, string> check, Func<byte[], bool, byte[]> p4k) {
            BindGame g = new BindGame(); g.Channel = "LIVE"; g.ReadProfile(GameList());
            g.ReadNames("\uFEFFui_move=Flight\nui_brake,P=Space=brake\r\nui_brakeDesc=Stops\\nthe ship\nui_step=Limiter (tap)\nui_slide=Limiter (hold)\n");
            BindAction brake = g.Find("spaceship_movement", "v_brake");
            check(brake.Label == "Space=brake" && brake.Desc == "Stops the ship" && g.SectionLabel("spaceship_movement") == "Flight", "mcp: names come from the game's text file");
            check(g.SectionLabel("player") == "player" && g.Find("spaceship_movement", "v_gear").Label == "", "mcp: a missing name falls back to the id");
            check(g.Find("default", "ui_up").Defaults.Count == 2 && g.Find("default", "ui_up").Defaults[1].Show == "gp1_dpad_up", "mcp: default inputs written as child elements are read");
            bool threw = false; try { new BindGame().ReadProfile(Cry("-1 profile")); } catch (InvalidDataException) { threw = true; } check(threw, "mcp: an action list without flight controls is refused");

            // effective binds
            PlayerBinds none = PlayerBinds.Read(null, g);
            check(!none.HasFile && none.Of(brake).Count == 1 && none.Of(brake)[0].IsDefault, "mcp: no file = the game's defaults");
            PlayerBinds pb = PlayerBinds.Read(Maps(Bind("spaceship_movement", "v_brake", "kb1_ ", ""), Bind("spaceship_movement", "v_gear", "js2_button4", " multiTap=\"2\""), Bind("gone", "v_old", "js1_button1", "")), g);
            check(pb.Of(brake).Count == 0, "mcp: a blank bind clears the default");
            List<LiveBind> gear = pb.Of(g.Find("spaceship_movement", "v_gear"));
            check(gear.Count == 2 && gear[0].In.Show == "js2_button4" && BindRules.How(g, gear[0]) == "double tap" && gear[1].In.Show == "kb1_n" && gear[1].IsDefault, "mcp: a stick bind replaces the stick default and keeps the keyboard one");
            check(pb.Sticks.Count == 1 && pb.Sticks[0][1] == "VKB Left" && pb.Dead.Count == 1, "mcp: sticks and dead binds are listed");

            BindAction roll = g.Find("player", "roll");
            pb = PlayerBinds.Read(Maps(Bind("spaceship_movement", "v_brake", "mo1_mouse3", ""), Bind("player", "roll", "js1_button3", ""), Bind("spaceship_movement", "v_gear", "js1_button4", ""), Bind("spaceship_movement", "v_gear", "js2_ ", "")), g);
            check(pb.Of(brake).Count == 1 && pb.Of(brake)[0].In.Show == "mo1_mouse3", "mcp: a mouse bind replaces the keyboard default");
            check(BindRules.How(g, pb.Of(roll)[0]) == "tap" && BindRules.How(g, pb.Of(roll)[1]) == "double tap", "mcp: a device's own activation mode counts for the player's bind");
            check(pb.Of(g.Find("spaceship_movement", "v_gear")).Count == 1, "mcp: a later blank stick bind clears an earlier one");

            // what clashes
            check(Clash(g, "spaceship_movement", "v_brake", "", "spaceship_targeting", "v_unlock", "") == "", "rules: press + tap in the same seat clash");
            check(Clash(g, "spaceship_targeting", "v_unlock", "", "spaceship_targeting", "v_auto", "") == null, "rules: tap + hold don't");
            check(Clash(g, "spaceship_movement", "v_brake", "", "spaceship_targeting", "v_auto", "") == "", "rules: press + hold clash");
            check(Clash(g, "spaceship_movement", "v_brake", "", "spaceship_targeting", "v_unlock", " activationMode=\"delayed_press\"") == "" && Clash(g, "spaceship_movement", "v_brake", " activationMode=\"delayed_press\"", "spaceship_targeting", "v_unlock", "") == null, "rules: the player's own activation mode counts");
            check(Clash(g, "spaceship_movement", "v_brake", "", "spaceship_movement", "v_gear", " multiTap=\"2\"") == null, "rules: press + double tap don't");
            check(Clash(g, "spaceship_targeting", "v_auto", "", "spaceship_targeting", "v_cycle", "") == null && Clash(g, "player", "jump", "", "player", "climb", "") == null, "rules: a pair the game puts on one key doesn't");
            check(Clash(g, "spaceship_targeting", "v_auto", " activationMode=\"press\"", "spaceship_targeting", "v_cycle", " activationMode=\"press\"") == "", "rules: that pair does clash once the player makes both a press");
            check(Clash(g, "seat_general", "v_doors", "", "vehicle_general", "v_doors", "") == null, "rules: the same action in two sections doesn't");
            check(Clash(g, "spaceship_movement", "v_step", "", "spaceship_movement", "v_slide", "") == null, "rules: a pair the game names (tap) and (hold) doesn't");
            check(Clash(g, "spaceship_targeting", "v_unlock", "", "spaceship_salvage", "v_beam", "") == "salvage", "rules: a mode-only clash names the mode");
            check(Clash(g, "spaceship_mining", "v_laser", "", "spaceship_salvage", "v_beam", "") == null && Clash(g, "player", "jump", "", "spaceship_movement", "v_brake", "") == null, "rules: two modes, or foot and ship, are never active together");
            check(BindInput.KeyOf("kb", 1, "LAlt+Mouse2") == BindInput.KeyOf("mo", 1, "mouse2 + lalt"), "rules: keyboard and mouse combos compare the same");

            // the words people use for inputs
            BindInput js2 = new BindInput(); js2.Dev = "js"; js2.Inst = 2; js2.Input = "button3"; BindInput hat = new BindInput(); hat.Dev = "js"; hat.Input = "hat1_up"; BindInput key = new BindInput(); key.Dev = "kb"; key.Input = "lalt+t"; BindInput mouse = new BindInput(); mouse.Dev = "mo"; mouse.Input = "mouse2";
            foreach (string s in new[] { "js2 button 3", "JS2_BTN_3", "joystick 2 button3", "js2_button3", "button3" }) check(BindTools.ParseInput(s)(js2), "input: " + s);
            check(!BindTools.ParseInput("js1 button 3")(js2) && !BindTools.ParseInput("js2 button 33")(js2), "input: another stick or button doesn't match");
            check(BindTools.ParseInput("js1 hat 1 up")(hat) && BindTools.ParseInput("left alt + T")(key) && BindTools.ParseInput("mouse2")(mouse) && BindTools.ParseInput("kb1_lalt+t")(key), "input: hats, keys and mouse");

            foreach (string s in new[] { "js2button3", "button 3 on js2", "button 3 on the joystick 2", "stick 2 button 3" }) check(BindTools.ParseInput(s)(js2), "input: " + s);
            check(BindTools.ParseInput("alt+t")(key) && !BindTools.ParseInput("ctrl+t")(key) && BindTools.ParseInput("mouse button 2")(mouse) && BindTools.ParseInput("right click")(mouse), "input: either alt, and mouse button names");
            BindInput wheel = new BindInput(); wheel.Dev = "mo"; wheel.Input = "mwheel_up"; check(BindTools.ParseInput("mouse wheel up")(wheel) && BindTools.ParseInput("scroll up")(wheel) && BindTools.ParseInput("mwheel_up")(wheel), "input: the mouse wheel");
            check(!BindTools.ParseInput("t")(key) && BindTools.ParseInput("t", true)(key) && !BindTools.ParseInput("alt+t", true)(key), "input: a key used only in a combination");

            // the whole thing over the protocol, on a small game folder
            string dir = Path.Combine(Path.GetTempPath(), "sm-mcp-" + Guid.NewGuid().ToString("N")), live = Path.Combine(dir, "LIVE"), maps = Path.Combine(live, BindsServer.ActionMapsRel);
            Directory.CreateDirectory(Path.GetDirectoryName(maps)); Directory.CreateDirectory(Path.Combine(live, @"data\Localization\english")); Directory.CreateDirectory(Path.Combine(dir, "HOTFIX"));
            File.WriteAllBytes(Path.Combine(live, "Data.p4k"), p4k(GameList(), false)); File.WriteAllText(Path.Combine(live, @"data\Localization\english\global.ini"), "ui_brake=Spacebrake\n");
            File.WriteAllText(maps, Maps(Bind("spaceship_movement", "v_brake", "js1_button3", ""), Bind("spaceship_targeting", "v_unlock", "js1_button3", ""), Bind("vehicle_general", "v_gear", "js1_button5", "")));
            byte[] before = File.ReadAllBytes(maps); BindTools.ScRoot = delegate { return dir; }; McpServer m = new McpServer("201");
            Func<string, string, string> call = delegate (string tool, string a) { return m.Handle("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + a + "}}"); };
            try {
                string r = m.Handle("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
                check(Has(r, "\"id\":\"a\"", "\"protocolVersion\":\"2025-06-18\"", "\"tools\":{}", "\"version\":\"201\""), "mcp: initialize answers with the client's version");
                check(Has(m.Handle("{\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"1999-01-01\"}}"), "\"protocolVersion\":\"2025-11-25\""), "mcp: initialize offers our newest to an unknown version");
                check(Has(m.Handle("{\"id\":1,\"method\":\"server/discover\",\"params\":{\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\"}}}"), "\"supportedVersions\":[\"2026-07-28\"", "\"resultType\":\"complete\""), "mcp: discover for clients without a handshake");
                check(Has(m.Handle("{\"id\":1,\"method\":\"tools/list\",\"params\":{\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"1900-01-01\"}}}"), "-32022", "\"requested\":\"1900-01-01\""), "mcp: an unsupported version is refused with the list");
                check(m.Handle("{\"method\":\"notifications/initialized\"}") == null, "mcp: notifications get no answer");
                check(Has(m.Handle("nonsense"), "-32700") && Has(m.Handle("[]"), "-32600") && Has(m.Handle("{\"id\":1,\"method\":\"x\"}"), "-32601") && Has(call("x", "{}"), "-32602"), "mcp: bad messages get the right errors");
                r = m.Handle("{\"id\":1,\"method\":\"tools/list\"}");
                check(Has(r, "star_citizen_status", "find_problems", "\"readOnlyHint\":true") && !Has(r, "\"readOnlyHint\":false") && r.IndexOf('\n') < 0, "mcp: every tool is listed, read-only, on one line");
                r = call("find_problems", "{}");
                check(Has(r, "\"isError\":false", "1 clash on 1 input,", "Spacebrake", "js1_button5: v_gear is saved in vehicle_general, but this version has it in spaceship_movement"), "mcp: find_problems");
                check(Has(call("what_does_input_do", "{\"input\":\"js1 button 3\"}"), "Spacebrake (spaceship_movement)", "One press does two"), "mcp: what_does_input_do");
                check(Has(call("what_does_input_do", "{\"input\":\"js1 button 40\"}"), "\"isError\":false", "Nothing is bound") && Has(call("what_does_input_do", "{\"input\":\"the big red one\"}"), "\"isError\":true", "an input StarMaster knows"), "mcp: free and unknown inputs are told apart");
                check(Has(call("what_does_input_do", "{\"input\":\"lalt\"}"), "on its own", "Used together with other", "v_beam"), "mcp: a modifier shows its combinations");
                check(Has(call("find_actions", "{\"query\":\"spacebrake\"}"), "1 found", "js1_button3 [press], kb1_x [press, game default]"), "mcp: find_actions");
                check(Has(call("find_actions", "{\"query\":\"spacebrake thing\"}"), "match some of them", "Spacebrake"), "mcp: find_actions falls back to some of the words");
                check(Has(call("list_binds", "{\"device\":\"js1\",\"changed_only\":true}"), "2 binds") && Has(call("list_binds", "{\"device\":\"stick\"}"), "\"isError\":true"), "mcp: list_binds");
                check(Has(call("find_free_buttons", "{\"stick\":1}"), "js1 (VKB Left): unused: button1, button2", "Highest in use: button12"), "mcp: find_free_buttons");
                check(Has(call("find_problems", "{\"channel\":\"PTU\"}"), "\"isError\":true", "Installed: LIVE."), "mcp: a version that isn't installed is said");
                check(Has(call("star_citizen_status", "{}"), "js1 = VKB Left"), "mcp: star_citizen_status");
                File.WriteAllText(maps, "<ActionMaps>"); check(Has(call("find_problems", "{}"), "\"isError\":true", "is damaged"), "mcp: a damaged binds file is said"); File.WriteAllBytes(maps, before);
                StringWriter o = new StringWriter(); m.Run(new StringReader("{\"id\":1,\"method\":\"ping\"}\n\n{\"method\":\"n\"}\n"), o);
                check(o.ToString().EndsWith("}\n") && o.ToString().Split('\n').Length == 2, "mcp: one line per answer, and it ends when the input does");
                check(Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == 3, "mcp: nothing is written to the game folder");
            } finally { BindTools.ScRoot = null; Directory.Delete(dir, true); }
        }
    }
}
