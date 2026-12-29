using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Text;

namespace StarMaster {
    // The binding editor's server side (BindsEdit.cs). Run from Tests.cs.
    static class EditTests {
        static BindChange Ch(string section, string action, string dev, string input, string mode) { BindChange c = new BindChange(); c.Section = section; c.Action = action; c.Dev = dev; c.Input = input; c.Mode = mode; return c; }
        static List<BindChange> L(params BindChange[] c) { return new List<BindChange>(c); }
        static string Refused(Func<string> f) { try { f(); return null; } catch (ToolError e) { return e.Message; } }

        // "Save to game": the profile merged into the game's own binds, and the one backup folder
        static string GearSection(BindGame g) { foreach (BindAction a in g.Actions) if (a.Name == "v_gear") return a.Section; return null; }
        static void GameTests(Action<bool, string> check, BindGame g, string dir, string home, string live, string maps, string pp, Func<string, string> hashOf) {
            const string L = "{0201231D-0000-0000-0000-504944564944}", R = "{0200231D-0000-0000-0000-504944564944}";
            Func<string, string, string, string> file = delegate (string s1, string s2, string body) { return "<ActionMaps>\n <ActionProfiles version=\"1\">\n  <options type=\"joystick\" instance=\"1\" Product=\" VKB   " + s1 + "\"/>\n  <options type=\"joystick\" instance=\"2\" Product=\" VKB   " + s2 + "\"/>\n" + body + " </ActionProfiles>\n</ActionMaps>\n"; };
            Func<string, string, string, string> act = delegate (string sec, string name, string rb) { return "  <actionmap name=\"" + sec + "\">\n   <action name=\"" + name + "\">\n    " + rb + "\n   </action>\n  </actionmap>\n"; };
            Func<string, string, string, string> send = delegate (string changes, string ok, string ch) { return "{\"channel\":\"" + ch + "\",\"source\":\"profile\",\"hash\":\"" + hashOf(pp) + "\",\"changes\":[" + changes + "]" + (ok == null ? "" : ",\"ok\":\"" + ok + "\"") + "}"; };
            Func<string, string> tokenOf = delegate (string j) { int i = j.IndexOf("\"ask\":\""); return i < 0 ? null : j.Substring(i + 7, 24); };
            string applied = Path.Combine(home, ".applied", "LIVE.xml"), brake = "{\"section\":\"spaceship_movement\",\"action\":\"v_brake\",\"dev\":\"js\",\"input\":\"js1_button5\",\"mode\":null}";

            // this channel numbers the two sticks the other way round, and has a bind made in the game
            File.WriteAllText(pp, file(L, R, act("spaceship_movement", "v_brake", "<rebind input=\"js1_button3\"/>")));
            File.WriteAllText(maps, file(R, L, act("spaceship_movement", "v_brake", "<rebind input=\"js2_button3\"/>") + act("player", "jump", "<rebind input=\"kb1_j\"/>")));
            check(BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":0"), "game: the same stick counts as the same, whatever its number");
            string j1 = BindsEdit.GameJson(send(brake, null, "LIVE")), now = File.ReadAllText(maps);
            check(tokenOf(j1) != null && Regex.IsMatch(j1, "\"mine\":\\[\\[\\d+,\"js1_button3\\|\\w+\",\"js1_button5\\|\\w+\"\\]\\]") && now.Contains("js2_button3"), "game: shows this page's own changes, from and to, before writing anything");
            if (tokenOf(j1) != null && j1.Contains("\"other\":[]")) { j1 = BindsEdit.GameJson(send(brake, tokenOf(j1), "LIVE")); now = File.ReadAllText(maps); }   // only the no-flight-axes warning
            check(now.Contains("js2_button5") && !now.Contains("js2_button3") && !now.Contains("js1_button5"), "game: a change lands on the right stick in the game");
            check(now.Contains("kb1_j"), "game: a bind made in the game stays");
            check(File.ReadAllText(pp).Contains("js1_button5") && File.ReadAllText(applied).Replace("\r\n", "\n") == File.ReadAllText(pp).Replace("\r\n", "\n"), "game: the profile is saved too, and noted as applied");
            check(BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":0"), "game: nothing is left to do after a save");

            // changed in the game since: asks first, writes nothing until told
            File.WriteAllText(maps, now.Replace("js2_button5", "js1_button9")); string before = File.ReadAllText(maps), prof = File.ReadAllText(pp);
            check(BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":1"), "game: a bind changed in the game shows as different");
            string j2 = BindsEdit.GameJson(send("", null, "LIVE"));
            check(tokenOf(j2) != null && j2.Contains("\"js2_button9|") && j2.Contains("\"js1_button5|") && j2.Contains("kb1_j|") && File.ReadAllText(maps) == before, "game: says what it would change, in the profile's stick numbers, and writes nothing");
            File.WriteAllText(maps, before.Replace("js1_button9", "js1_button10"));
            check(tokenOf(BindsEdit.GameJson(send(brake.Replace("button5", "button6"), tokenOf(j2), "LIVE"))) != null && File.ReadAllText(maps).Contains("js1_button10") && File.ReadAllText(pp) == prof, "game: an ok for something else doesn't count");
            BindsEdit.GameJson(send("", tokenOf(BindsEdit.GameJson(send("", null, "LIVE"))), "LIVE"));
            check(File.ReadAllText(maps).Contains("js2_button5") && !File.ReadAllText(maps).Contains("js1_button10"), "game: with the ok, the profile wins");

            // dropped from the profile: gone from the game too, but only if the game still had what the profile put there
            string none = brake.Replace("\"js1_button5\"", "null"); string t1 = tokenOf(BindsEdit.GameJson(send(none, null, "LIVE")));
            if (t1 != null) BindsEdit.GameJson(send(none, t1, "LIVE"));
            check(!File.ReadAllText(maps).Contains("v_brake") && File.ReadAllText(maps).Contains("kb1_j"), "game: a bind taken out of the profile leaves the game, and only that one");

            // a cleared bind on a device the action has no default for changes nothing
            File.WriteAllText(pp, file(L, R, act("spaceship_movement", "v_brake", "<rebind input=\"js1_ \"/>")));
            check(BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":0"), "game: a blank stick bind is no difference when there was nothing to clear");

            // a stick this channel has never seen
            File.WriteAllText(pp, file(L, R, act("spaceship_movement", "v_brake", "<rebind input=\"js1_button3\"/>"))); File.WriteAllText(maps, file(R, R.Replace("0200", "0999"), "")); before = File.ReadAllText(maps); prof = File.ReadAllText(pp);
            check((Refused(delegate { return BindsEdit.GameJson(send("", null, "LIVE")); }) ?? "").Contains("doesn't know stick 1") && File.ReadAllText(maps) == before && File.ReadAllText(pp) == prof, "game: an unknown stick is refused, not guessed");
            check(BindsEdit.GameJson(send(brake, null, "LIVE")).Contains("\"cant\":\"LIVE doesn\\u0027t know stick 1") && File.ReadAllText(maps) == before && File.ReadAllText(pp).Contains("js1_button5"), "game: the changes still go to the profile when the game can't take them");
            File.WriteAllText(pp, prof);
            check(BindsEdit.OpenJson("LIVE", "profile").Contains("doesn\\u0027t know stick 1"), "game: the page is told why it can't be put in the game");

            // a stick only the game has: its binds are its own, and it can be bound from the page
            string pedals = "{0300231D-0000-0000-0000-504944564944}", put1 = "<rebind input=\"js1_button3\"/>";
            File.WriteAllText(maps, file(pedals, L, act("spaceship_movement", "v_brake", put1))); File.WriteAllText(pp, file(L, R, act("spaceship_movement", "v_brake", put1)));
            check(BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":1") && BindsEdit.OpenJson("LIVE", "profile").Contains("[3,\"VKB\",\"231d:0300\"]"), "game: another stick with the same number isn't taken for the profile's, and gets a number of its own");
            string three = brake.Replace("js1_button5", "js3_button5"), t3 = tokenOf(BindsEdit.GameJson(send(three, null, "LIVE"))); if (t3 != null) BindsEdit.GameJson(send(three, t3, "LIVE"));
            check(File.ReadAllText(maps).Contains("js1_button5") && File.ReadAllText(pp).Contains("js3_button5") && Regex.IsMatch(File.ReadAllText(pp), "instance=\"3\" Product=\" VKB   \\{0300231D") && BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":0"), "game: a stick new to the profile is bound, and listed in the profile");

            // the same action on another device, bound in the game, is asked about
            File.WriteAllText(maps, file(L, R, act("spaceship_movement", "v_brake", "<rebind input=\"kb1_j\"/>"))); File.WriteAllText(pp, file(L, R, act("spaceship_movement", "v_brake", "<rebind input=\"kb1_k\"/>")));
            File.WriteAllText(applied, File.ReadAllText(pp)); string j5 = BindsEdit.GameJson(send(brake, null, "LIVE")); check(tokenOf(j5) != null && File.ReadAllText(maps).Contains("kb1_j"), "game: the same action's bind on another device isn't replaced without asking");

            // the game's own stick defaults count in its own numbers
            File.WriteAllText(maps, file(R, L, "")); File.WriteAllText(pp, file(L, R, act("spaceship_general", "v_gear", "<rebind input=\"js2_button12\"/>").Replace("spaceship_general", GearSection(g))));
            check(BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":0"), "game: a default on the same stick is no difference when the numbers are swapped");
            File.WriteAllText(pp, File.ReadAllText(pp).Replace("js2_button12", "js1_button12")); string sw = BindsEdit.GameJson(send("", null, "LIVE")); if (tokenOf(sw) != null) BindsEdit.GameJson(send("", tokenOf(sw), "LIVE"));
            check(File.ReadAllText(maps).Contains("js2_button12"), "game: the other stick's same button is one, and is saved");

            // while the game runs only the profile is saved
            File.WriteAllText(maps, file(L, R, "")); before = File.ReadAllText(maps); BindsEdit.GameRunning = delegate { return true; };
            string j3 = BindsEdit.GameJson(send(brake, null, "LIVE"));
            check(j3.Contains("\"running\":true") && File.ReadAllText(maps) == before && File.ReadAllText(pp).Contains("js1_button5") && BindsEdit.OpenJson("LIVE", "profile").Contains("\"pending\":1"), "game: with the game open, only the profile is saved, and the rest waits");
            BindsEdit.GameRunning = delegate { return false; };

            // ---- the backup folder
            string bdir = BindBackups.Dir(); check(bdir == Path.Combine(dir, "Backups", "Bindings"), "backups: the default is beside the bindings folder");
            List<BindBackups.Item> l = BindBackups.List(); check(l.Exists(delegate (BindBackups.Item i) { return i.Kind == BindBackups.Binds && i.Where == "LIVE"; }) && l.Exists(delegate (BindBackups.Item i) { return i.Kind == BindBackups.Profile; }) && l[0].When >= l[l.Count - 1].When, "backups: lists what was saved, newest first");
            Directory.Delete(bdir, true);
            string stay = Path.Combine(bdir, "my notes.xml"); Directory.CreateDirectory(bdir); File.WriteAllText(stay, "x");
            for (int i = 0; i < 55; i++) File.WriteAllText(Path.Combine(bdir, "actionmaps.LIVE.20260101-0000" + i.ToString("00") + ".xml"), "<a/>");
            File.WriteAllText(Path.Combine(bdir, "actionmaps.HOTFIX.20250101-000000.xml"), "<a/>"); File.WriteAllText(Path.Combine(bdir, "attributes.LIVE.20250101-000000.xml"), "<a/>");
            BindBackups.Add(maps, BindBackups.Binds, "LIVE"); l = BindBackups.List();
            check(l.FindAll(delegate (BindBackups.Item i) { return i.Kind == BindBackups.Binds && i.Where == "LIVE"; }).Count == BindBackups.Keep && l.Count == BindBackups.Keep + 2 && File.Exists(stay), "backups: keeps the newest 50 of one kind and touches nothing else");

            // restore
            File.WriteAllText(maps, "<ActionMaps>\n <mine/>\n</ActionMaps>\n"); BindBackups.Item put = new BindBackups.Item(); put.Kind = BindBackups.Binds; put.Where = "LIVE"; put.Path = Path.Combine(dir, "put.xml"); File.WriteAllText(put.Path, "<broken");
            string sc = Path.Combine(dir, "sc"); check(BindsEdit.Restore(put, sc) != null && File.ReadAllText(maps).Contains("<mine/>"), "backups: a damaged backup isn't restored");
            File.WriteAllText(put.Path, "<Attributes/>"); check((BindsEdit.Restore(put, sc) ?? "").Contains("the backup is not a Star Citizen binding profile") && File.ReadAllText(maps).Contains("<mine/>"), "backups: another kind of file isn't restored as binds");
            File.WriteAllText(put.Path, "<ActionMaps/>"); BindsEdit.GameRunning = delegate { return true; }; check((BindsEdit.Restore(put, sc) ?? "").Contains("Close Star Citizen") && File.ReadAllText(maps).Contains("<mine/>"), "backups: no restore while the game runs"); BindsEdit.GameRunning = delegate { return false; };
            check(BindsEdit.Restore(put, sc) == null && File.ReadAllText(maps) == "<ActionMaps/>" && File.ReadAllText(BindBackups.List()[0].Path).Contains("<mine/>"), "backups: a restore backs up what it replaces");
            put.Where = "PTU"; check((BindsEdit.Restore(put, sc) ?? "").Contains("not installed"), "backups: no restore into a version that isn't there");

            // gather what older versions left, then move house
            string prefs = Path.GetDirectoryName(maps); File.WriteAllText(Path.Combine(prefs, "actionmaps.starmaster-20261208-175606.xml"), "one"); File.WriteAllText(Path.Combine(prefs, "attributes.starmaster-20261130-100610.xml"), "two");
            Directory.CreateDirectory(Path.Combine(home, ".backups", "saves")); Directory.CreateDirectory(Path.Combine(home, ".backups", "20261222-193332")); File.WriteAllText(Path.Combine(home, ".backups", "saves", "layout_ShadowHound.20261223-172505-991.xml"), "three"); File.WriteAllText(Path.Combine(home, ".backups", "20261222-193332", "layout_ShadowHound.LIVE.xml"), "four");
            int moved, failed = BindBackups.Collect(new[] { live }, out moved);
            check(failed == 0 && moved == 4 && File.ReadAllText(Path.Combine(bdir, "actionmaps.LIVE.20261208-175606.xml")) == "one" && File.ReadAllText(Path.Combine(bdir, "attributes.LIVE.20261130-100610.xml")) == "two" && File.ReadAllText(Path.Combine(bdir, "layout_ShadowHound.20261223-172505-991.xml")) == "three"
                && File.ReadAllText(Path.Combine(bdir, BindBackups.OldName, "editor", "20261222-193332", "layout_ShadowHound.LIVE.xml")) == "four" && !Directory.Exists(Path.Combine(home, ".backups")) && File.Exists(maps) && Directory.GetFiles(prefs).Length == 1, "backups: older ones are gathered from the game's folder and .backups");
            check(BindBackups.Collect(new[] { live }, out moved) == 0 && moved == 0, "backups: gathering again finds nothing");
            string other = Path.Combine(dir, "elsewhere"); int had = BindBackups.List().Count;
            check(BindBackups.Refuse(other, sc) == null && BindBackups.Refuse(Path.Combine(live, "x"), sc) != null && BindBackups.Refuse(Path.Combine(bdir, BindBackups.OldName, "y"), sc) != null, "backups: not inside Star Citizen or its own Old folder");
            BindBackups.MoveTo(bdir, other, out moved); BindBackups.Root = delegate { return other; };
            check(moved == had + 1 && BindBackups.List().Count == had && File.Exists(Path.Combine(other, BindBackups.OldName, "editor", "20261222-193332", "layout_ShadowHound.LIVE.xml")) && File.Exists(stay), "backups: choosing another folder takes them along, and leaves the player's own files");
            BindBackups.Root = null;
        }

        static string Rows(int n, Func<int, string> one) { System.Text.StringBuilder b = new System.Text.StringBuilder(); for (int i = 0; i < n; i++) { if (i > 0) b.Append(','); b.Append(one(i)); } return b.ToString(); }
        static bool Quick(Action a) { System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew(); a(); return w.ElapsedMilliseconds < 15000; }
        // Large and odd messages and files: refused in words, or done quickly; never a crash
        static void LimitTests(Action<bool, string> check, BindGame g, string home, string maps, Func<string, string> hashOf) {
            Func<string, string> body = delegate (string list) { return "{\"channel\":\"LIVE\",\"source\":\"game\",\"hash\":\"" + hashOf(maps) + "\",\"changes\":[" + list + "]}"; };
            Func<string, string, string, string, string> one = delegate (string sec, string act, string dev, string input) { return "{\"section\":\"" + sec + "\",\"action\":\"" + act + "\",\"dev\":\"" + dev + "\",\"input\":" + (input == null ? "null" : "\"" + input + "\"") + ",\"mode\":null}"; };
            string keep = File.ReadAllText(maps); string why = Refused(delegate { return BindsEdit.SaveJson(body(Rows(1001, delegate (int i) { return one("gone", "v_" + i, "js", null); }))); });
            check(why == "That is more than 1000 changes at once. Save what you have first, then go on." && File.ReadAllText(maps) == keep, "limits: more than 1000 changes at once are refused in words (" + why + ")");
            check((Refused(delegate { return BindsEdit.SaveJson(body(one("spaceship_movement", "v_brake", "js", "js1_button8") + "," + one("spaceship_movement", "v_brake", "js", "js1_button9"))); }) ?? "").Contains("twice") && Refused(delegate { return BindsEdit.ViewJson(body(one("spaceship_movement", "v_brake", "js", "js1_button8") + "," + one("spaceship_movement", "v_brake", "kb", "kb1_j"))); }) == null, "limits: the same action twice on one device is refused, on two it isn't");
            foreach (string[] bad in new[] { new[] { "a b", "v_brake", null }, new[] { "spaceship_movement", new string('v', 81), null }, new[] { "spaceship_movement", "v_brake", "js99999999999_button1" }, new[] { "spaceship_movement", "v_brake", "js1_" + new string('b', 500) }, new[] { "spaceship_movement", "v_brake", "js0_button1" } })
                check((why = Refused(delegate { return BindsEdit.SaveJson(body(one(bad[0], bad[1], "js", bad[2]))); })) != null && why.Length < 200, "limits: an odd name or input is refused (" + why + ")");

            // 1000 changes against the largest file that is still read
            File.WriteAllText(maps, "<ActionMaps>" + Rows(300, delegate (int m) { return "<actionmap name=\"gone" + m + "\">" + Rows(50, delegate (int i) { return "<action name=\"v_" + (m * 50 + i) + "\"><rebind input=\"js1_button" + (i + 1) + "\"/></action>"; }).Replace(",", "") + "</actionmap>"; }).Replace(",", "") + "</ActionMaps>");
            string big = null; check(Quick(delegate { big = BindsEdit.ViewJson(body(Rows(1000, delegate (int i) { return one("gone" + i / 50, "v_" + i, "js", null); }))); }) && big.Length < 200000, "limits: 1000 changes to 15,000 binds are shown quickly");
            check(Quick(delegate { BindsEdit.SaveJson(body(Rows(1000, delegate (int i) { return one("gone" + i / 50, "v_" + i, "js", null); }))); }) && !File.ReadAllText(maps).Contains("\"v_999\"") && File.ReadAllText(maps).Contains("\"v_1000\""), "limits: and saved");

            // what isn't a stick, press type or input is passed over, also when the profile goes into the game
            string odd = "<ActionMaps><options type=\"joystick\" instance=\"99999999999\" Product=\"x {0201231D-0000}\"/><options type=\"joystick\" instance=\"1\" Product=\"VKB {0201231D-0000}\"/><actionmap name=\"spaceship_movement\"><action name=\"v_brake\"><rebind input=\"js99999999999_button1\"/></action><action name=\"v_gear\"><rebind input=\"js1_button9\" activationMode=\"no such&#10;type\"/></action></actionmap></ActionMaps>";
            File.WriteAllText(maps, odd); string shown = BindsEdit.OpenJson("LIVE", "game"); check(shown.Contains("[1,\"VKB\",\"231d:0201\"]") && shown.Contains("js1_button9") && !shown.Contains("99999999999") && !shown.Contains("no such"), "limits: odd values in the file don't stop the page");
            string pp = BindsServer.ProfilePath(), prof = File.ReadAllText(pp); File.WriteAllText(pp, odd); File.WriteAllText(maps, "<ActionMaps><options type=\"joystick\" instance=\"1\" Product=\"VKB {0201231D-0000}\"/></ActionMaps>");
            Func<string, string> save = delegate (string ok) { return BindsEdit.GameJson("{\"channel\":\"LIVE\",\"source\":\"profile\",\"hash\":\"" + hashOf(pp) + "\",\"changes\":[]" + (ok == null ? "" : ",\"ok\":\"" + ok + "\"") + "}"); };
            string ask = save(null); int at = ask.IndexOf("\"ask\":\""); if (at >= 0) save(ask.Substring(at + 7, 24)); string into = File.ReadAllText(maps), left = BindsEdit.OpenJson("LIVE", "profile"); File.WriteAllText(pp, prof); check(left.Contains("\"pending\":0"), "limits: a press type the game doesn't have is no difference for ever"); check(into.Contains("js1_button9") && !into.Contains("no such") && !into.Contains("99999999999"), "limits: and are never put in the game");
            foreach (string dtd in new[] { "<!DOCTYPE ActionMaps [<!ENTITY e \"js1_button3\">]><ActionMaps><actionmap name=\"spaceship_movement\"><action name=\"v_brake\"><rebind input=\"&e;\"/></action></actionmap></ActionMaps>" }) {
                File.WriteAllText(maps, dtd); check((Refused(delegate { return BindsEdit.OpenJson("LIVE", "game"); }) ?? "").Contains("is damaged"), "limits: a file with a DTD is damaged");
                bool threw = false; try { Keybinds.GetKb(dtd, "spaceship_movement", "v_brake"); } catch (System.Xml.XmlException) { threw = true; } check(threw, "limits: for the Bindings tab too");
                string rk = "<!DOCTYPE ActionMaps [<!ENTITY e \"kb1_f9\">]><ActionMaps><ActionProfiles><actionmap name=\"" + RemoteKeys.Catalog[0].Map + "\"><action name=\"" + RemoteKeys.Catalog[0].Action + "\"><rebind input=\"&e;\"/></action></actionmap></ActionProfiles></ActionMaps>";
                check(RemoteKeys.KeyFor(RemoteKeys.Catalog[0], rk) == RemoteKeys.Catalog[0].Default, "limits: and for the second screen's keys");
            }
            File.WriteAllText(maps, keep);

            // button positions
            check(Refused(delegate { return BindsEdit.SaveDevices("{\"a\":1}"); }) != null && Refused(delegate { return BindsEdit.SaveDevices("{\"" + new string('k', 41) + "\":{}}"); }) != null, "limits: positions in another form are refused");
            check((Refused(delegate { return BindsEdit.SaveDevices("{" + Rows(65, delegate (int i) { return "\"s" + i + "\":{}"; }) + "}"); }) ?? "").StartsWith("There is no room") && Refused(delegate { return BindsEdit.SaveDevices("{\"a\":{\"names\":{\"x\":\"" + new string('n', 1024 * 1024) + "\"}}}"); }) != null && BindsEdit.DevicesJson() == "{}", "limits: positions of more than 64 sticks, or 1 MB, are refused");
        }

        public static void Run(Action<bool, string> check, Func<byte[], bool, byte[]> p4k) {
            BindGame g = new BindGame(); g.ReadProfile(McpTests.GameList());
            string artPage = BindsEdit.Page("<a><!--STICKS--><b>", "<svg>L</svg>", "<svg>R</svg>", "<svg>VL</svg>", "<svg>VR</svg>");
            check(artPage.Contains("data-art=\"left\"") && artPage.Contains("<svg>L</svg>") && artPage.Contains("data-art=\"right\"") && artPage.Contains("<svg>R</svg>") && artPage.Contains("data-art=\"virpil-left\"><svg>VL</svg>") && artPage.Contains("data-art=\"virpil-right\"><svg>VR</svg>") && !artPage.Contains("<!--STICKS-->"), "editor page: every stick drawing is put in");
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
            BindTools.ScRoot = delegate { return Path.Combine(dir, "sc"); }; BindsServer.HomeRoot = delegate { return home; }; BindBackups.Root = null;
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
                string[] bak = Directory.GetFiles(Path.Combine(dir, "Backups", "Bindings")); check(bak.Length == 1 && File.ReadAllText(bak[0]) == before, "edit: the old binds are backed up first");

                running = true; File.WriteAllText(Path.Combine(home, BindsServer.ProfileName), "<ActionMaps profileName=\"X\">\n <actionmap name=\"player\">\n  <action name=\"jump\">\n   <rebind input=\"js1_button2\"/>\n  </action>\n </actionmap>\n</ActionMaps>\n");
                string pp = BindsServer.ProfilePath(); after = File.ReadAllText(maps);
                check(BindsEdit.OpenJson("LIVE", null).Contains("\"source\":\"profile\"") && BindsEdit.OpenJson("LIVE", "game").Contains("\"source\":\"game\""), "edit: a profile comes first, the game's file on request");
                BindsEdit.SaveJson(body(hashOf(pp), "js1_button5"));
                check(File.ReadAllText(pp).Contains("\n <actionmap name=\"spaceship_movement\">\n  <action name=\"v_brake\">\n   <rebind input=\"js1_button5\"/>") && File.ReadAllText(maps) == after, "edit: a profile can be saved while the game runs, and the game's file is left alone");
                check(BindsEdit.DevicesJson() == "{}" && BindsEdit.SaveDevices("{\"a\":{\"y\":1}}") == "{\"ok\":true}" && BindsEdit.DevicesJson().Contains("\"y\":1") && Refused(delegate { return BindsEdit.SaveDevices("nope"); }) != null, "edit: button positions are kept");
                BindsEdit.SaveDevices("{\"b\":{\"x\":2}}"); check(BindsEdit.DevicesJson().Contains("\"y\":1") && BindsEdit.DevicesJson().Contains("\"x\":2"), "edit: saving one stick's positions keeps the others");
                BindsEdit.SaveDevices("{\"a\":null}"); check(!BindsEdit.DevicesJson().Contains("\"a\""), "edit: a stick's positions can be forgotten");
                string devFile = Path.Combine(BindsServer.Home(), "editor-devices.json"); File.WriteAllText(devFile, "{broken");
                check(Refused(delegate { return BindsEdit.DevicesJson(); }) != null && Refused(delegate { return BindsEdit.SaveDevices("{\"c\":{}}"); }) != null && File.ReadAllText(devFile) == "{broken", "edit: a damaged positions file is reported, not wiped");
                File.Delete(devFile);
                string old = "<ActionMaps>\n <actionmap name=\"gone\">\n  <action name=\"v_brake\">\n   <rebind input=\"js1_button3\"/>\n  </action>\n </actionmap>\n <modifiers />\n</ActionMaps>";
                check(!BindsEdit.Apply(old, L(Ch("gone", "v_brake", "js", null, null)), g, true).Contains("gone") && Refused(delegate { return BindsEdit.Apply(old, L(Ch("gone", "v_brake", "js", "js1_button4", null)), g, true); }) != null, "edit: an entry this version has no use for can be removed, not changed");
                running = false; LimitTests(check, g, home, maps, hashOf); GameTests(check, g, dir, home, live, maps, pp, hashOf);
            } finally { BindsEdit.GameRunning = was; BindTools.ScRoot = null; BindsServer.HomeRoot = null; Directory.Delete(dir, true); }
        }
    }
}
