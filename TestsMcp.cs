using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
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
                "19 action name=roll activationMode=press", "32 keyboard input=q activationMode=double_tap", "32 joystick activationMode=tap",   // 32
                "5 action name=v_toggle_jump_request activationMode=tap", "0 actionmap name=spaceship_weapons", "36 action name=v_fire activationMode=press",   // 35
                "0 actionmap name=spaceship_scanning", "38 action name=v_scan activationMode=press", "0 actionmap name=spaceship_quantum", "40 action name=v_quantum activationMode=press");   // 38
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

            check(Clash(g, "spaceship_movement", "v_toggle_jump_request", "", "spaceship_weapons", "v_fire", "") == null, "mcp: a jump request (NAV mode) doesn't clash with firing guns");
            check(Clash(g, "spaceship_movement", "v_toggle_jump_request", "", "spaceship_movement", "v_brake", "") == "NAV", "mcp: a jump request still clashes with other flight controls, in NAV mode");
            Func<string, string, string, string> jump = delegate (string sec, string act, string how) { return Clash(g, "spaceship_movement", "v_toggle_jump_request", how, sec, act, ""); };
            check(jump("spaceship_quantum", "v_quantum", "") == "NAV QTM" && jump("spaceship_scanning", "v_scan", "") == "NAV SCN", "mcp: what works in all of NAV meets NAV QTM and NAV SCN");
            check(Clash(g, "spaceship_quantum", "v_quantum", "", "spaceship_scanning", "v_scan", "") == null && Clash(g, "spaceship_weapons", "v_fire", "", "spaceship_scanning", "v_scan", "") == null, "mcp: two different modes never clash");

            check(BindRules.ModeOf(g.Find("spaceship_weapons", "v_fire")) == "SCM GUN" && BindRules.ModeOf(g.Find("spaceship_movement", "v_toggle_jump_request")) == "NAV" && BindRules.ModeOf(brake) == "" && BindRules.ModeOf(g.Find("default", "ui_up")) == null, "mcp: the mode an action needs, any mode, or not known");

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
                check(Has(r, "star_citizen_status", "find_problems", "\"readOnlyHint\":true") && r.Split(new[] { "\"readOnlyHint\":false" }, StringSplitOptions.None).Length == 2 && Has(r, "\"destructiveHint\":true") && r.IndexOf('\n') < 0, "mcp: every tool is listed, only change_binds writes, on one line");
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

                // changing binds: a player without a profile
                string home = Path.Combine(dir, "docs", "Bindings"), log = Path.Combine(home, BindLog.FileName); bool running = false; BindsServer.HomeRoot = delegate { return home; }; BindsServer.ScRoot = BindTools.ScRoot; BindsServer.ICloudRoot = delegate { return Path.Combine(dir, "none"); }; BindsEdit.GameRunning = delegate { return running; };
                Func<string, string, string> change = delegate (string list, string code) { return call("change_binds", "{\"changes\":[" + list + "]" + (code == null ? "" : ",\"confirm\":\"" + code + "\"") + "}"); };
                Func<string, string> codeOf = delegate (string s) { Match x = Regex.Match(s, "confirm = \\\\\"([0-9a-f]{8})"); return x.Success ? x.Groups[1].Value : null; };
                string gearTo = "{\"action\":\"spaceship_movement:v_gear\",\"input\":\"js1 button 9\"}"; r = change(gearTo, null); string code1 = codeOf(r);
                check(code1 != null && Has(r, "PREVIEW", "js1_button12 [tap, game default], kb1_n [tap, game default]  -", "js1_button9 [tap]") && File.ReadAllText(maps) == Encoding.UTF8.GetString(before) && !Directory.Exists(home), "mcp: a change is previewed first and nothing is written");
                check(Has(change(gearTo.Replace("button 9", "button 10"), code1), "NOTHING WAS SAVED") && Has(change(gearTo, "yes"), "NOTHING WAS SAVED") && File.ReadAllText(maps) == Encoding.UTF8.GetString(before), "mcp: a code only counts for the changes it was given for");
                running = true; check(Has(change(gearTo, code1), "\"isError\":true", "Close the game first") && File.ReadAllText(maps) == Encoding.UTF8.GetString(before), "mcp: nothing is saved while the game runs"); running = false;
                r = change(gearTo, code1); check(Has(r, "SAVED to LIVE", "To undo") && File.ReadAllText(maps).Contains("js1_button9") && File.ReadAllBytes(BindBackups.List()[0].Path).Length == before.Length, "mcp: with the code it is saved, after a backup");
                check(File.ReadAllLines(log).Length == 1 && Regex.IsMatch(File.ReadAllText(log), @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d \| LIVE \| .*js1_button12 \[tap, game default\].* -> .*js1_button9 \[tap\].* \| by Claude \| spaceship_movement:v_gear\r?\n$"), "log: one row for the change");
                check(Has(change(gearTo, null), "Nothing to change"), "mcp: a change that is already there says so");
                Func<string> undoIt = delegate { string s = call("change_binds", "{\"undo\":true}"); return call("change_binds", "{\"undo\":true,\"confirm\":\"" + codeOf(s) + "\"}"); };
                string beforeUndo = File.ReadAllText(maps); check(Has(call("change_binds", "{\"undo\":true}"), "PREVIEW of the undo", "js1_button9 [tap], kb1_n", "js1_button12") && File.ReadAllText(maps) == beforeUndo, "mcp: an undo is previewed too"); r = undoIt();
                check(Has(r, "UNDONE") && File.ReadAllText(maps) == Encoding.UTF8.GetString(before) && File.ReadAllLines(log).Length == 2 && Has(undoIt(), "no change by Claude to undo"), "mcp: and that puts it back");
                check(Has(change(gearTo.Replace("button 9", "button 3"), null), "New clashes", "Spacebrake"), "mcp: a clash the change would make is said");
                foreach (string[] bad in new[] { new[] { gearTo.Replace("v_gear", "v_nope"), "not an action" }, new[] { gearTo.Replace("js1 button 9", "button 9"), "Which stick" }, new[] { gearTo.Replace("js1", "js4"), "no stick js4" }, new[] { gearTo.Replace("js1 button 9", "alt+g"), "Left or right alt" }, new[] { gearTo.Replace("js1 button 9", "the big one"), "isn" }, new[] { gearTo.Replace("}", ",\"press\":\"poke\"}"), "press type" }, new[] { gearTo.Replace("js1 button 9", "none"), "Which one" }, new[] { gearTo.Replace("js1 button 9", "js1 up"), "isn" }, new[] { gearTo.Replace("js1 button 9", "js1 button 999"), "1 to 128" }, new[] { gearTo.Replace("js1 button 9", "gp1_t"), "isn" }, new[] { gearTo.Replace("js1 button 9", "kb3_t"), "only one" }, new[] { gearTo.Replace("js1 button 9", "js1_lalt+button3"), "isn" } })
                    check(Has(change(bad[0], null), "\"isError\":true", bad[1]), "mcp: refused: " + bad[1]);
                check(Has(change("", null), "\"isError\":true") && Has(call("change_binds", "{}"), "\"isError\":true"), "mcp: a call without changes is refused");

                // a bind changed in the game's own menu is found by the log
                File.WriteAllText(maps, File.ReadAllText(maps).Replace("js1_button3", "js1_button7")); r = call("change_history", "{\"query\":\"spacebrake button7\"}");
                check(Has(r, "js1_button3 [press]", "js1_button7 [press]", "in the game") && Has(call("change_history", "{\"query\":\"nothing like this\"}"), "No logged change") && Has(call("change_history", "{\"limit\":1}"), "older ones"), "log: changes made in the game are found, and it can be searched");

                // with a profile, and the sticks numbered the other way round in the game
                string sl = "{0201231D-0000-0000-0000-504944564944}", sr = "{0200231D-0000-0000-0000-504944564944}", pp = Path.Combine(home, "layout_ShadowHound.xml");
                Func<string, string, string, string> file = delegate (string s1, string s2, string body) { return "<ActionMaps><options type=\"joystick\" instance=\"1\" Product=\"A " + s1 + "\"/><options type=\"joystick\" instance=\"2\" Product=\"B " + s2 + "\"/>" + body + "</ActionMaps>"; };
                File.WriteAllText(pp, file(sl, sr, Bind("spaceship_movement", "v_brake", "js1_button3", ""))); File.WriteAllText(maps, file(sr, sl, Bind("spaceship_movement", "v_brake", "js2_button3", "") + Bind("player", "jump", "kb1_j", "")));
                string brakeTo = "{\"action\":\"spaceship_movement:v_brake\",\"input\":\"js2_button6\"}"; r = change(brakeTo, null); change(brakeTo, codeOf(r));
                check(File.ReadAllText(maps).Contains("js2_button6") && File.ReadAllText(pp).Contains("js1_button6") && File.ReadAllText(maps).Contains("kb1_j"), "mcp: the stick asked for is the game's, in the profile and in the game");
                string pBefore = File.ReadAllText(pp), keyTo = "{\"action\":\"spaceship_movement:v_brake\",\"input\":\"f9\"}"; r = change(keyTo, null); r = change(keyTo, codeOf(r));
                check(Has(r, "Only in LIVE", "kb1_f9") && File.ReadAllText(pp) == pBefore && File.ReadAllText(maps).Contains("js2_button6") && File.ReadAllText(maps).Contains("kb1_f9"), "mcp: a key beside the profile's stick bind goes into the game only, and the stick bind stays");
                running = true; string kn = "{\"action\":\"spaceship_movement:v_brake\",\"input\":\"default\",\"device\":\"keyboard\"}"; check(Has(change(kn, codeOf(change(kn, null))), "Close the game first"), "mcp: a change only the game can hold waits for the game to close"); running = false;
                change(kn, codeOf(change(kn, null))); check(!File.ReadAllText(maps).Contains("kb1_f9") && File.ReadAllText(pp) == pBefore && Has(change(kn, null), "Nothing to change"), "mcp: default clears a bind only the game had");
                string two = brakeTo.Replace("6", "11") + "," + keyTo; change(two, codeOf(change(two, null))); check(File.ReadAllText(maps).Contains("js2_button11") && File.ReadAllText(maps).Contains("kb1_f9") && File.ReadAllText(pp).Contains("js1_button11"), "mcp: a stick and a key for one action in one call both arrive");
                undoIt(); check(!File.ReadAllText(maps).Contains("kb1_f9") && File.ReadAllText(maps).Contains("js2_button6") && File.ReadAllText(pp) == pBefore, "mcp: and one undo takes both back, in the game and the profile");
                check(Has(change(brakeTo + "," + brakeTo.Replace("6", "7"), null), "twice"), "mcp: one action twice on one stick is refused");
                File.WriteAllText(pp, File.ReadAllText(pp).Replace("js1_button6\"", "js1_button6\" activationMode=\"hold\"")); string other = "{\"action\":\"spaceship_movement:v_gear\",\"input\":\"js2_button20\"}";
                r = change(other, null); check(Has(r, "Also different", "hold]"), "mcp: another press type is a difference and is shown"); File.WriteAllText(pp, pBefore);
                string lg = File.ReadAllText(log); File.WriteAllText(Path.Combine(home, ".applied", "seen-LIVE.xml"), ""); BindLog.NoteAll(); File.WriteAllText(maps, File.ReadAllText(maps).Replace("js2_button6", "js2_button16")); BindLog.NoteAll();
                check(File.ReadAllText(log).Length > lg.Length && File.ReadAllText(log).Contains("js2_button16"), "log: a damaged copy doesn't stop it"); string good = File.ReadAllText(maps); File.WriteAllText(maps, good.Substring(0, good.Length / 2)); lg = File.ReadAllText(log); BindLog.NoteAll(); File.WriteAllText(maps, good); BindLog.NoteAll();
                check(File.ReadAllText(log) == lg, "log: a half-written game file is not taken for a change"); File.WriteAllText(maps, good.Replace("js2_button16", "js2_button6")); BindLog.NoteAll();


                running = true; r = change(brakeTo.Replace("6", "8"), null); r = change(brakeTo.Replace("6", "8"), codeOf(r)); running = false;
                check(Has(r, "NOT in the game yet") && File.ReadAllText(pp).Contains("js1_button8") && File.ReadAllText(maps).Contains("js2_button6") && File.ReadAllText(log).Contains("| profile |"), "mcp: while the game runs only the profile is saved, and that is said");
            } finally { BindTools.ScRoot = null; BindsServer.ScRoot = null; BindsServer.HomeRoot = null; BindsServer.ICloudRoot = null; BindsEdit.GameRunning = delegate { return false; }; Directory.Delete(dir, true); }
        }
    }
}
