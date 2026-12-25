using System;
using System.IO;

namespace StarMaster {
    // ===== What StarMaster and its sensor service agree on (v229) =====
    // StarMaster itself runs with the player's normal rights. Reading the CPU temperature (PawnIO driver) and the FPS
    // (PresentMon) needs more, so a small Windows service does only that: StarMasterService.exe, in a folder only
    // administrators can change. It sends numbers over a local pipe and takes no commands, paths or settings.
    public static class ServiceInfo {
        public const string Name = "StarMasterSensors";              // the service's name in Windows
        public const string Display = "StarMaster sensors";
        public const string Exe = "StarMasterService.exe";
        public const string Pipe = "StarMaster.Sensors.v1";
        public const int Protocol = 1;                                // goes up only when the pipe's lines change
        public const int MinVersion = 229;                            // the oldest service that is still fine: raise it when the service itself gets a fix
        // The protected folder: %ProgramFiles%\StarMaster\service (Program Files, never the user's own folders)
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "StarMaster", "service"); } }
        public static string InstalledExe { get { return Path.Combine(Folder, Exe); } }
    }
}
