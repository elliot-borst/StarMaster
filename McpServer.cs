using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace StarMaster {
    // The Model Context Protocol server: lets a player's own Claude read their Star Citizen binds. Claude starts
    // StarMasterMcp.exe itself and talks JSON-RPC over stdin/stdout, one message per line; nothing listens on the network.
    // It is its own small program (McpProgram.cs) so that it needs neither admin rights nor StarMaster's window, and so an
    // update can replace StarMaster.exe while Claude is open. Read-only.
    //
    // Speaks both kinds of protocol: "initialize" (up to 2025-11-25) and the one without a handshake (2026-07-28).
    public class McpServer {
        const string Modern = "2026-07-28", MetaVersion = "io.modelcontextprotocol/protocolVersion", MetaServer = "io.modelcontextprotocol/serverInfo";
        static readonly string[] Legacy = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
        const string Instructions = "Reads the user's Star Citizen key and stick binds on this PC. It can't change them: when a change is needed, tell the user which action and input to change in the game "
            + "(Options > Keybindings). Inputs look like js1_button3 (js1 and js2 are the sticks; star_citizen_status says which is which), kb1_lalt+t or mo1_mouse2. Use the action names the tools return, never guessed ones. "
            + "The user may not be technical: call things by their names, not their ids.";

        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly string version;
        public McpServer(string version) { this.version = version; json.MaxJsonLength = 16 * 1024 * 1024; }

        public void Run(TextReader input, TextWriter output) {
            string line;
            while ((line = input.ReadLine()) != null) {
                if (line.Trim().Length == 0) continue;
                string answer = Handle(line);
                if (answer != null) { output.Write(answer + "\n"); output.Flush(); }
            }
        }

        // one message in, one out; null = nothing to answer (a notification)
        public string Handle(string line) {
            Dictionary<string, object> msg;
            try { msg = json.DeserializeObject(line) as Dictionary<string, object>; } catch (Exception) { return Error(null, -32700, "Not valid JSON", null); }
            if (msg == null) return Error(null, -32600, "Expected one JSON-RPC message", null);
            object id; bool request = msg.TryGetValue("id", out id); string method = Str(msg, "method");
            if (method == null) return request ? Error(id, -32600, "No method", null) : null;
            if (!request) return null;
            Dictionary<string, object> p = Obj(msg, "params"), meta = Obj(p, "_meta");
            string asked = Str(meta, MetaVersion);
            if (asked != null && asked != Modern && Array.IndexOf(Legacy, asked) < 0)
                return Error(id, -32022, "Unsupported protocol version", D("supported", Versions(), "requested", asked));
            switch (method) {
                case "initialize":
                    string v = Str(p, "protocolVersion"); if (Array.IndexOf(Legacy, v) < 0) v = Legacy[0];
                    return Result(id, D("protocolVersion", v, "capabilities", D("tools", D()), "serverInfo", Info(), "instructions", Instructions));
                case "server/discover":
                    return Result(id, D("supportedVersions", Versions(), "capabilities", D("tools", D()), "instructions", Instructions, "ttlMs", 3600000, "cacheScope", "public"));
                case "ping": return Result(id, D());
                case "tools/list": return Result(id, D("tools", Tools(), "ttlMs", 3600000, "cacheScope", "public"));
                case "tools/call": return Call(id, p);
                default: return Error(id, -32601, "Unknown method " + method, null);
            }
        }

        string Call(object id, Dictionary<string, object> p) {
            string name = Str(p, "name"); Dictionary<string, object> a = Obj(p, "arguments"); string text; bool failed = false;
            try {
                string channel = Str(a, "channel");
                switch (name) {
                    case "star_citizen_status": text = BindTools.Status(); break;
                    case "find_actions": text = BindTools.FindActions(channel, Str(a, "query")); break;
                    case "what_does_input_do": text = BindTools.WhatDoes(channel, Str(a, "input")); break;
                    case "list_binds": text = BindTools.List(channel, Str(a, "device"), Str(a, "section"), Flag(a, "changed_only")); break;
                    case "find_problems": text = BindTools.Problems(channel); break;
                    case "find_free_buttons": int n; int.TryParse(Str(a, "stick"), out n); text = BindTools.FreeButtons(channel, n); break;
                    default: return Error(id, -32602, "Unknown tool: " + name, null);
                }
            } catch (ToolError ex) { text = ex.Message; failed = true; }
            catch (Exception ex) { text = "StarMaster could not do that: " + ex.Message; failed = true; }
            return Result(id, D("content", new object[] { D("type", "text", "text", text) }, "isError", failed));
        }

        // ---- the tool list ------------------------------------------------------------------
        static object[] Tools() {
            object channel = D("type", "string", "description", "Which installed version, e.g. LIVE or HOTFIX. Leave out for LIVE.");
            return new object[] {
                Tool("star_citizen_status", "Star Citizen on this PC", "Which versions of Star Citizen are installed, which joystick is js1, js2 and so on, when the binds were last saved, and whether the game is running. Start here.", null),
                Tool("find_actions", "Find an action", "Search the game's actions by plain words (\"landing gear\", \"fire\") and see what each one is bound to now.", new[] { "query" }, "channel", channel, "query", D("type", "string", "description", "Words from the action's name or description")),
                Tool("what_does_input_do", "What a button does", "Everything one button, key or axis does now, how it is triggered (tap, hold, press), and whether two of those clash.", new[] { "input" }, "channel", channel, "input", D("type", "string", "description", "e.g. \"js2 button 3\", \"js1 hat1_up\", \"lalt+t\", \"mouse2\"")),
                Tool("list_binds", "List binds", "The binds in effect, both the player's own and the game's defaults.", null, "channel", channel,
                    "device", D("type", "string", "description", "js1, js2, kb, mo or gp. Leave out for all."), "section", D("type", "string", "description", "Only sections whose name contains this, e.g. \"mining\""),
                    "changed_only", D("type", "boolean", "description", "true = leave out game defaults")),
                Tool("find_problems", "Find conflicts", "Inputs where one press does two different things at the same time, and saved binds that do nothing in this version of the game.", null, "channel", channel),
                Tool("find_free_buttons", "Free stick buttons", "Joystick button numbers with nothing on them.", null, "channel", channel, "stick", D("type", "integer", "description", "1 for js1, 2 for js2. Leave out for all."))
            };
        }
        static object Tool(string name, string title, string what, string[] required, params object[] props) {
            Dictionary<string, object> schema = D("type", "object", "properties", D(props), "additionalProperties", false); if (required != null) schema["required"] = required;
            return D("name", name, "title", title, "description", what, "inputSchema", schema, "annotations", D("title", title, "readOnlyHint", true, "openWorldHint", false));
        }

        // ---- JSON ---------------------------------------------------------------------------
        static object[] Versions() { List<object> l = new List<object>(); l.Add(Modern); l.AddRange(Legacy); return l.ToArray(); }
        object Info() { return D("name", "starmaster", "title", "StarMaster", "version", version); }
        string Result(object id, Dictionary<string, object> r) { r["resultType"] = "complete"; r["_meta"] = D(MetaServer, Info()); return json.Serialize(D("jsonrpc", "2.0", "id", id, "result", r)); }
        string Error(object id, int code, string message, object data) {
            Dictionary<string, object> e = D("code", code, "message", message); if (data != null) e["data"] = data;
            return json.Serialize(D("jsonrpc", "2.0", "id", id, "error", e));
        }
        static Dictionary<string, object> D(params object[] kv) { Dictionary<string, object> d = new Dictionary<string, object>(); for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; return d; }
        static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) ? o as Dictionary<string, object> : null; }
        static string Str(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o != null && !(o is Dictionary<string, object>) && !(o is object[]) ? Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) : null; }
        static bool Flag(Dictionary<string, object> d, string k) { return string.Equals(Str(d, k), "true", StringComparison.OrdinalIgnoreCase); }
    }
}
