using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace StarMaster {
    // Changing binds through Claude (the change_binds tool of McpServer.cs). It goes through the same Apply / IntoGame / backup code as
    // the editor's "Save to game". Always two calls: the first writes nothing and says exactly what would change, with a code; only the
    // same changes sent again with that code are saved. The code covers the files as they are, so nothing unseen can be written.
    public static partial class BindsEdit {
        // changes: { action: "section:name", input: "js1_button3" | "none" | "default", device: "stick" | "keyboard" | "gamepad", press: "tap" }
        public static string Change(string channel, object[] changes, string confirm) {
            if (changes == null || changes.Length == 0) throw new ToolError("Say what to change: a list of { action, input }.");
            if (changes.Length > 100) throw new ToolError("That is more than 100 changes. Do them in smaller steps.");
            lock (BindsServer.SaveLock) {
                BindGame g = BindTools.Game(BindTools.Channel(channel)); bool prof = HasProfile(), running = GameRunning();
                string gamePath = FilePath(false, g), game = ReadXml(gamePath); if (game == null) throw new ToolError(g.Channel + " hasn't saved a binds file yet. Start it once, close it, then try again.");
                PlayerBinds before = BindTools.Read(game, g, gamePath); Dictionary<BindAction, Dictionary<string, Slot>> old = Slots(game, g, null);
                HashSet<BindAction> asked = new HashSet<BindAction>(); List<BindChange> mine = new List<BindChange>();
                foreach (object o in changes) {
                    BindChange c = Read(o as Dictionary<string, object>, g, before, old, asked);
                    if (mine.Exists(delegate (BindChange x) { return x.Section == c.Section && x.Action == c.Action && SlotOf(x.Dev) == SlotOf(c.Dev); })) throw new ToolError(c.Section + ":" + c.Action + " is in the list twice for the same device. It can hold one stick bind, one keyboard or mouse bind and one gamepad bind.");
                    mine.Add(c);
                }

                mine.Sort(delegate (BindChange x, BindChange y) { return string.IsNullOrEmpty(x.Input) == string.IsNullOrEmpty(y.Input) ? 0 : string.IsNullOrEmpty(x.Input) ? -1 : 1; });   // clear first, so there is room (each action has at most one of each)
                string path = FilePath(true, g), xml = null, next = null, result; Merge m = null; List<string> onlyHere = new List<string>(); bool needsGame = !prof;
                if (prof) {   // the tools speak the game's stick numbers, the profile has its own
                    next = xml = ReadXml(path); Dictionary<int, int> toGame, back; StickMaps(xml, game, out toGame, out back);
                    // applied together, as each round reads the whole profile: one bind per action (one) or not (many); a second change to an action needs the first one's result
                    Dictionary<BindAction, Dictionary<string, Slot>> prf = Slots(next, g, null); List<BindChange> one = new List<BindChange>(), many = new List<BindChange>(); HashSet<string> touched = new HashSet<string>();
                    foreach (BindChange c in mine) {
                        if (touched.Contains(c.Action)) { next = Apply(Apply(next, one, g, true), many, g, false); one.Clear(); many.Clear(); touched.Clear(); prf = Slots(next, g, null); }
                        BindAction a = g.Find(c.Section, c.Action); Dictionary<string, Slot> has; if (!prf.TryGetValue(a, out has)) has = new Dictionary<string, Slot>();
                        // a profile holds one bind per action; when that is on another device, this change goes into this version of the game only
                        bool taken = false; foreach (KeyValuePair<string, Slot> k in has) if (k.Key != SlotOf(c.Dev) && k.Value.Input.Length > 0) taken = true;
                        if (taken) { needsGame = true; if (!has.ContainsKey(SlotOf(c.Dev))) { if (!string.IsNullOrEmpty(c.Input)) onlyHere.Add("- " + BindTools.Name(g, a) + ": " + c.Input); continue; } }
                        if (c.Input == null && !has.ContainsKey(SlotOf(c.Dev))) { needsGame = true; continue; }   // the profile already leaves it to the game
                        BindChange q = Copy(c); BindInput x = BindInput.Read(c.Input); int n; if (x != null && c.Dev == "js" && back.TryGetValue(x.Inst, out n)) q.Input = "js" + n + "_" + x.Input;
                        (taken ? many : one).Add(q); touched.Add(c.Action);
                    }
                    next = Apply(Apply(next, one, g, true), many, g, false);
                    next = ListSticks(next, game); if (Alike(next, xml)) { next = xml; needsGame = true; }
                    m = ForGame(g, next); Dictionary<BindAction, Dictionary<string, Slot>> there = Slots(m.Xml, g, null); List<BindChange> rest = new List<BindChange>();
                    foreach (BindChange c in mine) {   // what the profile couldn't say
                        BindAction a = g.Find(c.Section, c.Action); Dictionary<string, Slot> has; Slot s = null, w = new Slot(); w.Input = c.Input; w.Mode = c.Mode; if (there.TryGetValue(a, out has)) has.TryGetValue(SlotOf(c.Dev), out s);
                        if (Text(a, s) != (c.Input == null ? null : Text(a, w))) rest.Add(c);
                    }
                    result = m.Xml = Apply(m.Xml, rest, g, false);
                } else result = Apply(game, mine, g, false);

                PlayerBinds after = BindTools.Read(result, g, gamePath); List<string> todo = new List<string>(), also = new List<string>();
                foreach (BindAction a in g.Actions) { string w = BindTools.Ways(g, before, a), v = BindTools.Ways(g, after, a); if (w != v) (asked.Contains(a) ? todo : also).Add("- " + BindTools.Name(g, a) + ": " + w + "  ->  " + v); }
                if (todo.Count == 0 && also.Count == 0 && next == xml) return "Nothing to change: " + g.Channel + " already has it like that.";
                string code = Hash(g.Channel + "\n" + next + "\n" + result + "\n" + game).Substring(0, 8);
                StringBuilder sb = new StringBuilder();
                if (string.IsNullOrEmpty(confirm)) sb.Append("PREVIEW. Nothing is saved yet.\n"); else if (!string.Equals(confirm.Trim(), code, StringComparison.OrdinalIgnoreCase)) { confirm = null; sb.Append("NOTHING WAS SAVED: that code is for other changes, or the binds changed since. This is the new preview.\n"); }
                if (!string.IsNullOrEmpty(confirm)) {
                    List<string> notes = new List<string>(); string why;
                    if (running && needsGame) throw new ToolError("Nothing was saved. Star Citizen is running, and it writes its binds file when it exits, which would undo this. Close the game first, then send this again.");
                    string appliedPath = BindsServer.AppliedPath(g.Channel), applied = prof ? ReadXml(appliedPath) : null;
                    if (running) { if ((why = BindsServer.SaveProfile(next)) != null) throw new ToolError(why); BindLog.Profile(g, xml, next, BindLog.ByClaude); }
                    else if (prof) Put(g, next, m, notes, BindLog.ByClaude);
                    else if ((why = SaveGame(gamePath, g.Channel, result, BindLog.ByClaude)) != null) throw new ToolError(why);
                    KeepUndo(g, running ? null : game, xml, applied, notes);
                    sb.Append(running ? "SAVED to the player's profile only, because Star Citizen is running. It is NOT in the game yet: once the game is closed, press Save to game in StarMaster's binding editor, or send the same changes again.\n"
                        : "SAVED to " + g.Channel + ". The game uses it next time it starts. The old binds were backed up first (StarMaster > Bindings > Restore).\n");
                    foreach (string n in notes) sb.Append("Note: " + n + "\n");
                }
                sb.Append("\n" + g.Channel + (g.Version == null ? "" : " " + g.Version.Major + "." + g.Version.Minor) + (todo.Count == 0 ? ": the binds asked for are already like that in the game.\n" : ":\n" + BindTools.Cap(todo, 100, "") + "\n"));
                if (also.Count > 0) sb.Append("Also different, because the player's saved profile says so and saving brings the game in line with it:\n" + string.Join("\n", also.ToArray()) + "\n");
                if (onlyHere.Count > 0) sb.Append("Only in " + g.Channel + ", not in the player's saved profile, because a profile holds one bind per action and this one's is on another device:\n" + string.Join("\n", onlyHere.ToArray()) + "\n");
                List<string> clash = BindTools.NewClashes(g, before, after); if (clash.Count > 0) sb.Append("New clashes, where one press would now do two things:\n" + BindTools.Cap(clash, 30, "") + "\n");
                if (string.IsNullOrEmpty(confirm)) {
                    if (running) sb.Append(!needsGame ? "Star Citizen is running, so saving now would only reach the player's profile, not the game.\n" : "Star Citizen is running. It has to be closed before this can be saved.\n");
                    sb.Append("Tell the player what will change, in plain words, and ask. Only after they agree, call change_binds again with the same changes and confirm = \"" + code + "\".\n");
                } else sb.Append("To undo all of this, call change_binds with undo = true.\n");
                return sb.ToString();
            }
        }

        static BindChange Read(Dictionary<string, object> e, BindGame g, PlayerBinds now, Dictionary<BindAction, Dictionary<string, Slot>> old, HashSet<BindAction> asked) {
            if (e == null) throw new ToolError("Each change needs an action and an input.");
            string id = (S(e, "action") ?? "").Trim(), input = (S(e, "input") ?? "").Trim(), device = (S(e, "device") ?? "").Trim().ToLowerInvariant(), press = (S(e, "press") ?? "").Trim().ToLowerInvariant().Replace(' ', '_');
            int at = id.IndexOf(':'); BindAction a = at < 0 ? null : g.Find(id.Substring(0, at), id.Substring(at + 1));
            if (a == null) throw new ToolError("\"" + id + "\" is not an action in " + g.Channel + ". Use the id find_actions gives, e.g. spaceship_movement:v_toggle_landing_system.");
            asked.Add(a); BindChange c = new BindChange(); c.Section = a.Section; c.Action = a.Name; Dictionary<string, Slot> has; if (!old.TryGetValue(a, out has)) has = new Dictionary<string, Slot>();
            string low = input.ToLowerInvariant();
            if (low.Length == 0) throw new ToolError("What should " + id + " be on? Give an input, \"none\" to clear it, or \"default\" for the game's own.");
            if (low == "none" || low == "default") {
                if (device.Length > 0) c.Dev = device == "stick" || device == "joystick" || device == "js" ? "js" : device == "keyboard" || device == "mouse" || device == "kb" ? "kb" : device == "gamepad" || device == "gp" ? "gp" : null;
                else {
                    HashSet<string> on = new HashSet<string>(); foreach (LiveBind b in now.Of(a)) on.Add(SlotOf(b.In.Dev)); if (low == "default") foreach (string k in has.Keys) on.Add(k);
                    if (on.Count == 1) foreach (string k in on) c.Dev = k;
                }
                if (c.Dev == null) throw new ToolError("Which one for " + id + "? Add device: stick, keyboard or gamepad.");
                c.Input = low == "none" ? "" : null; return c;
            }
            c.Input = BindTools.Exact(g, now, input); c.Dev = c.Input.Substring(0, 2);
            if (press.Length > 0) { if (!g.Modes.ContainsKey(press)) { List<string> l = new List<string>(g.Modes.Keys); l.Sort(StringComparer.Ordinal); throw new ToolError("There is no \"" + press + "\" press type. There are: " + string.Join(", ", l.ToArray()) + "."); } c.Mode = press; }
            else { Slot s; if (has.TryGetValue(SlotOf(c.Dev), out s) && s.Input.Length > 0 && s.Mode != BindText.UnknownMode) c.Mode = s.Mode; }
            return c;
        }

        // ---- undo: the files exactly as they were before the last save Claude made ------------------
        static string UndoPath() { return Path.Combine(BindsServer.Home(), ".applied", "undo.json"); }
        static bool Alike(string a, string b) { return a == b || a != null && b != null && BindsServer.ToEol(a, "\n") == BindsServer.ToEol(b, "\n"); }
        static string Print(string xml) { return xml == null ? "" : Hash(BindsServer.ToEol(xml, "\n")); }
        static void KeepUndo(BindGame g, string game, string profile, string applied, List<string> notes) {   // game null = only the profile was saved
            Dictionary<string, object> u = new Dictionary<string, object>(); u["channel"] = g.Channel; u["game"] = game; u["profile"] = profile; u["applied"] = applied;
            u["gameNow"] = Print(ReadXml(FilePath(false, g))); u["profileNow"] = profile == null ? "" : Print(ReadXml(FilePath(true, g)));
            try { Links.Check(UndoPath()); Directory.CreateDirectory(Path.GetDirectoryName(UndoPath())); File.WriteAllText(UndoPath(), Js().Serialize(u), new UTF8Encoding(false)); }
            catch (Exception ex) { try { Links.Check(UndoPath()); File.Delete(UndoPath()); } catch (Exception) { } notes.Add("undo won't work for this one (" + ex.Message + "); use Restore instead."); }
        }
        public static string UndoLast(string confirm) {
            lock (BindsServer.SaveLock) {
                Dictionary<string, object> u = null; try { if (File.Exists(UndoPath()) && Links.Between(BindsServer.Home(), UndoPath()) == null) u = Body(File.ReadAllText(UndoPath())); } catch (ToolError) { }
                if (u == null) throw new ToolError("There is no change by Claude to undo. change_history shows what changed; Restore in StarMaster (Bindings tab) puts a whole backup back.");
                BindGame g = BindTools.Game(BindTools.Channel(S(u, "channel"))); string gp = FilePath(false, g), game = ReadXml(gp), gameWas = S(u, "game"), profWas = S(u, "profile"), prof = profWas == null ? null : ReadXml(FilePath(true, g)), why;
                if (gameWas != null && Print(game) != S(u, "gameNow") || profWas != null && Print(prof) != S(u, "profileNow")) throw new ToolError("The binds changed again since Claude's last change, so undoing it could lose something. Use change_history to see what it was and change_binds to set it.");
                string from = gameWas != null ? game : prof, to = gameWas != null ? gameWas : profWas; PlayerBinds x = BindTools.Read(from, g, gp), y = BindTools.Read(to, g, gp); List<string> l = new List<string>();
                foreach (BindAction a in g.Actions) { string w = BindTools.Ways(g, x, a), v = BindTools.Ways(g, y, a); if (w != v) l.Add("- " + BindTools.Name(g, a) + ": " + w + "  ->  " + v); }
                string code = Hash("undo\n" + from + "\n" + to + "\n" + prof + "\n" + profWas).Substring(0, 8), what = "\n" + (gameWas == null ? "The player's profile" : g.Channel) + ":\n" + string.Join("\n", l.ToArray()) + "\n";
                if (string.IsNullOrEmpty(confirm) || !string.Equals(confirm.Trim(), code, StringComparison.OrdinalIgnoreCase)) return "PREVIEW of the undo. Nothing is saved yet.\n" + what + "Tell the player and ask. Only after they agree, call change_binds again with undo = true and confirm = \"" + code + "\".\n";
                if (gameWas != null && GameRunning()) throw new ToolError("Nothing was saved. Star Citizen is running, and it writes its binds file when it exits, which would undo this. Close the game first, then send this again.");
                if (profWas != null && (why = BindsServer.SaveProfile(profWas)) != null) throw new ToolError(why);
                if (gameWas == null) BindLog.Profile(g, prof, profWas, BindLog.ByClaude);
                else {
                    if ((why = SaveGame(gp, g.Channel, gameWas, BindLog.ByClaude)) != null) throw new ToolError((profWas == null ? "" : "The profile is back as it was, but the game's binds are not: ") + why);
                    string path = BindsServer.AppliedPath(g.Channel), was = S(u, "applied"); if (profWas != null) { if (was != null) BindsServer.WriteProfileAtomic(path, was); else { Links.Check(path); File.Delete(path); } BindsServer.Deploy(true, null); }
                }
                File.Delete(UndoPath()); return "UNDONE. The binds are exactly as they were before Claude's last change" + (gameWas == null ? "." : "; the game uses them next time it starts.") + "\n" + what;
            }
        }
    }
}
