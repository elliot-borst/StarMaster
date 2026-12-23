using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

[assembly: AssemblyTitle("StarMaster MCP server")]
[assembly: AssemblyProduct("StarMaster")]
[assembly: AssemblyCompany("Elliot Borst")]

namespace StarMaster {
    // StarMasterMcp.exe: started by Claude, not by the player. See McpServer.cs.
    static class McpProgram {
        static int Main() {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            if (!Console.IsInputRedirected) {   // someone double-clicked it
                Console.WriteLine("This is the part of StarMaster that Claude talks to. Claude starts it by itself.\nTo connect it: StarMaster > Game Settings > Keybinds.\n\nPress Enter to close.");
                Console.ReadLine(); return 0;
            }
            BindTools.ScRoot = delegate { return ConfigRoot(Path.Combine(dir, "config.txt")); };
            UTF8Encoding utf8 = new UTF8Encoding(false);
            using (StreamReader i = new StreamReader(Console.OpenStandardInput(), utf8))
            using (StreamWriter o = new StreamWriter(Console.OpenStandardOutput(), utf8))
                new McpServer(StarMasterVersion(dir)).Run(i, o);
            return 0;
        }
        // the Star Citizen folder set in StarMaster's top bar; null = the usual place
        static string ConfigRoot(string config) {
            try { foreach (string l in File.ReadAllLines(config)) if (l.StartsWith("starstrings_root=", StringComparison.OrdinalIgnoreCase)) return l.Substring(17).Trim(); } catch (IOException) { }
            return null;
        }
        static string StarMasterVersion(string dir) {
            try { return FileVersionInfo.GetVersionInfo(Path.Combine(dir, "StarMaster.exe")).FileMajorPart.ToString(); } catch (IOException) { return "0"; }
        }
    }
}
