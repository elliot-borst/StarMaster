using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace StarMaster {
    // The one PresentMon build that is ever run. The service checks the file against Sha256 before every start, the setup before it
    // installs it. A newer PresentMon means changing both together.
    public static class PresentMonFile {
        public const string Exe = "PresentMon.exe";
        public const string Url = "https://github.com/GameTechDev/PresentMon/releases/download/v2.4.1/PresentMon-2.4.1-x64.exe";
        public const string Sha256 = "D74183E7AE630F72CD3690BE0373ECBFDC6CBB86578148AAB8FA2A7166068F34";
    }

    // What the pipe's two ends have in common: the lines are described at SensorFeed
    public static class SensorWire {
        public const int MaxApps = 32, MaxText = 200, MaxName = 100;
        // one line, safe to send and to show
        public static string Clean(string s, int max) {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < s.Length && b.Length < max; i++) b.Append(char.IsControl(s[i]) || s[i] == '\u2028' || s[i] == '\u2029' ? ' ' : s[i]);
            return b.ToString().Trim();
        }
    }

    public class SensorApp { public int Pid, Fps; public string Name; }
    // One block from the service. Never changed once it is made.
    public class SensorReading {
        public int TempC = -1, Watts = -1, Tick;                   // -1 = no reading; Tick = Environment.TickCount when it arrived
        public string State = "", StateText = "", FpsState = "", FpsText = "";
        public List<SensorApp> Apps = new List<SensorApp>();       // everything that presented in the last 3 seconds
    }

    // Reads the service's lines (ServiceInfo.Protocol 1): "v 1" once, then about every second
    //   cpu <temp or -1> <watts or -1>  |  state <word> <text>  |  fps <word> <text>  |  app <pid> <fps> <exe> ...  |  end
    // Anything else is skipped, so a later version can add lines. Too long or too many lines throw: the caller hangs up.
    public class SensorFeed {
        public const int MaxLine = 1024, MaxLines = 200;
        public Action<SensorReading> Block = delegate { };
        public bool OtherVersion;                                  // the service speaks another version than we do
        bool hello; int lines, len; readonly byte[] line = new byte[MaxLine]; SensorReading now = new SensorReading();

        public void Feed(byte[] data, int count) {
            for (int i = 0; i < count; i++) {
                if (data[i] != (byte)'\n') { if (len == MaxLine) throw new InvalidDataException("line too long"); line[len++] = data[i]; continue; }
                string s = Encoding.UTF8.GetString(line, 0, len).TrimEnd('\r'); len = 0;
                if (++lines > MaxLines) throw new InvalidDataException("too many lines");
                Line(s);
            }
        }
        void Line(string s) {
            string[] p = s.Split(new char[] { ' ' }, 4); int a, b;
            if (!hello) {
                if (p[0] != "v" || p.Length < 2 || !int.TryParse(p[1], out a)) throw new InvalidDataException("not the sensor service");
                if (a != ServiceInfo.Protocol) { OtherVersion = true; throw new InvalidDataException("another version"); }
                hello = true; return;
            }
            string[] t = s.Split(new char[] { ' ' }, 3); string text = t.Length > 2 ? SensorWire.Clean(t[2], SensorWire.MaxText) : "";
            if (p[0] == "cpu" && p.Length > 2 && int.TryParse(p[1], out a) && int.TryParse(p[2], out b)) {
                now.TempC = a > 0 && a < 150 ? a : -1; now.Watts = b >= 0 && b < 1000 ? b : -1;
            } else if (p[0] == "state" && p.Length > 1) { now.State = p[1]; now.StateText = text; }
            else if (p[0] == "fps" && p.Length > 1) { now.FpsState = p[1]; now.FpsText = text; }
            else if (p[0] == "app" && p.Length > 3 && now.Apps.Count < SensorWire.MaxApps && int.TryParse(p[1], out a) && int.TryParse(p[2], out b)) {
                if (a > 0 && b >= 0 && b < 100000) now.Apps.Add(new SensorApp { Pid = a, Fps = b, Name = SensorWire.Clean(p[3], SensorWire.MaxName) });
            } else if (p[0] == "end") { now.Tick = Environment.TickCount; SensorReading r = now; now = new SensorReading(); lines = 0; Block(r); }
        }
    }

    // Keeps one connection to the service open while it is wanted: the service only works while somebody listens.
    public class SensorClient {
        const int SilentMs = 10000;                                // connected but nothing comes: hang up and try again
        readonly string pipeName; readonly Func<int> servicePid;   // the process Windows runs the service in, 0 = not running
        readonly ManualResetEvent wanted = new ManualResetEvent(false), unwanted = new ManualResetEvent(true);
        readonly object gate = new object();
        Thread thread; volatile SensorReading last; volatile bool otherVersion; volatile int since;
        public SensorClient(string pipeName, Func<int> servicePid) { this.pipeName = pipeName; this.servicePid = servicePid; }

        public const int StaleMs = 3000;
        // the newest reading, or null when there is none from the last 3 seconds
        public SensorReading Latest { get { SensorReading r = last; return r != null && unchecked(Environment.TickCount - r.Tick) <= StaleMs ? r : null; } }
        public bool OtherVersion { get { return otherVersion; } }
        // how long we have been waiting for a reading; 0 while they arrive or nobody asks
        public int WaitingMs { get { return Latest != null || !wanted.WaitOne(0) ? 0 : unchecked(Environment.TickCount - since); } }

        public void Want(bool on) {
            lock (gate) {
                if (on == wanted.WaitOne(0)) return;
                if (on) {
                    since = Environment.TickCount; unwanted.Reset(); wanted.Set();
                    if (thread == null) { thread = new Thread(Loop); thread.IsBackground = true; thread.Name = "Sensor link"; thread.Start(); }
                } else { wanted.Reset(); unwanted.Set(); }
            }
        }
        void Loop() {
            int wait = 1000;
            while (true) {
                wanted.WaitOne();
                bool got = false;
                try { got = Listen(); } catch { }
                if (got) { wait = 1000; since = Environment.TickCount; }
                unwanted.WaitOne(wait); wait = Math.Min(wait * 2, 15000);
                if (unwanted.WaitOne(0)) { last = null; wait = 1000; }
            }
        }
        // until the connection ends; true = there was at least one reading
        bool Listen() {
            int pid = servicePid(); if (pid == 0) return false;
            bool got = false;
            // the least access that works, and a server that isn't ours can't act as the player
            using (NamedPipeClientStream p = new NamedPipeClientStream(".", pipeName, PipeAccessRights.ReadData | PipeAccessRights.ReadAttributes | PipeAccessRights.Synchronize,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None)) {
                p.Connect(200);
                int server; if (!GetNamedPipeServerProcessId(p.SafePipeHandle.DangerousGetHandle(), out server) || server != pid) return false;
                SensorFeed f = new SensorFeed { Block = delegate (SensorReading r) { last = r; got = true; otherVersion = false; } };
                byte[] b = new byte[4096];
                try {
                    while (true) {
                        IAsyncResult ar = p.BeginRead(b, 0, b.Length, null, null);
                        if (WaitHandle.WaitAny(new WaitHandle[] { unwanted, ar.AsyncWaitHandle }, SilentMs) != 1) return got;   // closing the pipe ends the read
                        int n = p.EndRead(ar); if (n == 0) return got;
                        f.Feed(b, n);
                    }
                } catch (InvalidDataException) { if (f.OtherVersion) otherVersion = true; return got; }
                catch (IOException) { return got; }
            }
        }
        [DllImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out int pid);
    }

    // The app's connection to its sensor service
    public static class SensorLink {
        internal static Func<bool> InstalledCheck = ServiceInstalled;   // set only by the tests
        internal static SensorReading TestReading = null;                 // likewise
        static readonly SensorClient client = new SensorClient(ServiceInfo.Pipe, ServicePid);
        public static void Want(bool on) { client.Want(on); }
        public static bool Installed { get { return InstalledCheck(); } }
        public static SensorReading Latest { get { return TestReading ?? client.Latest; } }
        public static bool OtherVersion { get { return client.OtherVersion; } }
        public static int WaitingMs { get { return client.WaitingMs; } }

        // the installed service is from before the last fix to it: the setup puts the new one in place. Looked up again once a minute
        static int oldAt; static bool old; internal static Func<int> InstalledVersion = delegate { try { return System.Diagnostics.FileVersionInfo.GetVersionInfo(ServiceInfo.InstalledExe).FileMajorPart; } catch { return 0; } };
        public static bool Outdated { get { if (oldAt == 0 || unchecked(Environment.TickCount - oldAt) > 60000) { int v = InstalledVersion(); old = v > 0 && v < ServiceInfo.MinVersion; oldAt = Environment.TickCount | 1; } return old; } }
        internal static void LookAgain() { oldAt = 0; }
        // Windows has just started and hasn't got round to our service yet
        internal static Func<bool> Booting = delegate { return unchecked((uint)Environment.TickCount) < 300000 && ServicePid() == 0; };

        static bool ServiceInstalled() {
            try { return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + ServiceInfo.Name, "ImagePath", null) != null; } catch { return false; }
        }
        // Only an administrator can create or change the service, so the process Windows names here is the real one. Needs no rights.
        internal static int ServicePid() {
            IntPtr m = OpenSCManager(null, null, 1), s = IntPtr.Zero;   // SC_MANAGER_CONNECT
            if (m == IntPtr.Zero) return 0;
            try {
                s = OpenService(m, ServiceInfo.Name, 4);                // SERVICE_QUERY_STATUS
                byte[] b = new byte[36]; int need;                      // SERVICE_STATUS_PROCESS; the process id is its 8th number
                return s != IntPtr.Zero && QueryServiceStatusEx(s, 0, b, b.Length, out need) ? BitConverter.ToInt32(b, 28) : 0;
            } finally { if (s != IntPtr.Zero) CloseServiceHandle(s); CloseServiceHandle(m); }
        }
        [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern IntPtr OpenSCManager(string machine, string db, int access);
        [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern IntPtr OpenService(IntPtr m, string name, int access);
        [DllImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool QueryServiceStatusEx(IntPtr s, int level, byte[] buf, int size, out int needed);
        [DllImport("advapi32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool CloseServiceHandle(IntPtr h);
    }
}
