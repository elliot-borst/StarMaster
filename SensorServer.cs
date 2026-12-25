using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace StarMaster {
    // The parts of the sensor service (StarMasterService.cs) that need neither the service nor the sensor library, so the tests
    // can run them. The service runs as LocalSystem: whatever comes from a player's program is kept within limits here.

    // PresentMon's CSV (--v1_metrics) -> each program's frame rate
    public class FpsTable {
        public const int MaxChains = 256, MaxLine = 4096, LiveMs = 3000, MaxFrames = 20000;
        // one rolling 1-second window per swap chain
        class Chain { public int Pid; public string App; public Queue<double> Win = new Queue<double>(); public double WinMs; public int Fps, LastTick; }
        readonly Dictionary<string, Chain> chains = new Dictionary<string, Chain>();
        readonly StringBuilder part = new StringBuilder(); bool skip;
        int columns, msCol = -1, appCol = -1, pidCol = -1, scCol = -1;
        public int LastRow; public bool AnyRow;   // when any program last presented
        public int Count { get { lock (chains) return chains.Count; } }

        public void Feed(char[] c, int count, int now) {
            for (int i = 0; i < count; i++) {
                if (c[i] == '\n') { if (!skip) Line(part.ToString().TrimEnd('\r'), now); part.Length = 0; skip = false; }
                else if (part.Length >= MaxLine) skip = true;
                else if (!skip) part.Append(c[i]);
            }
        }
        void Line(string line, int now) {
            string[] f = line.Split(',');
            if (msCol < 0) {
                for (int j = 0; j < f.Length; j++) {
                    string h = f[j].Trim();
                    if (h.Equals("msBetweenPresents", StringComparison.OrdinalIgnoreCase)) msCol = j;
                    else if (h.Equals("Application", StringComparison.OrdinalIgnoreCase)) appCol = j;
                    else if (h.Equals("ProcessID", StringComparison.OrdinalIgnoreCase)) pidCol = j;
                    else if (h.Equals("SwapChainAddress", StringComparison.OrdinalIgnoreCase)) scCol = j;
                }
                if (appCol < 0 || pidCol < 0 || scCol < 0) msCol = -1;
                columns = f.Length; return;
            }
            double ms; int pid;
            if (f.Length != columns) return;   // e.g. a comma in a program's name: the numbers would be in the wrong columns
            if (!double.TryParse(f[msCol], NumberStyles.Float, CultureInfo.InvariantCulture, out ms) || !(ms > 0.0001) || ms > 1e9) return;
            if (!int.TryParse(f[pidCol], out pid) || pid <= 0) return;
            lock (chains) {
                LastRow = now; AnyRow = true;
                string key = pid + "|" + f[scCol]; Chain c;
                if (!chains.TryGetValue(key, out c)) {
                    if (chains.Count >= MaxChains) DropOldest(now);
                    c = new Chain { Pid = pid, App = f[appCol] }; chains[key] = c;
                }
                // Average over a fixed ONE-SECOND window, not a fixed frame count (v73): frames presented in the last second
                c.Win.Enqueue(ms); c.WinMs += ms;
                while (c.Win.Count > 1 && (c.WinMs - c.Win.Peek() >= 1000.0 || c.Win.Count > MaxFrames)) c.WinMs -= c.Win.Dequeue();
                if (c.WinMs > 0) c.Fps = (int)(1000.0 * c.Win.Count / c.WinMs + 0.5);
                c.LastTick = now;
            }
        }
        void DropOldest(int now) {
            string old = null; int age = -1;
            foreach (KeyValuePair<string, Chain> k in chains) { int a = unchecked(now - k.Value.LastTick); if (a > age) { age = a; old = k.Key; } }
            if (old != null) chains.Remove(old);
        }
        // what presented in the last 3 seconds, each program with its busiest swap chain
        public List<SensorApp> Apps(int now) {
            Dictionary<int, SensorApp> best = new Dictionary<int, SensorApp>(); List<string> dead = new List<string>();
            lock (chains) {
                foreach (KeyValuePair<string, Chain> k in chains) {
                    Chain c = k.Value; int age = unchecked(now - c.LastTick); SensorApp a;
                    if (age > 30000) dead.Add(k.Key);
                    if (age <= LiveMs && (!best.TryGetValue(c.Pid, out a) || c.Fps > a.Fps)) best[c.Pid] = new SensorApp { Pid = c.Pid, Fps = c.Fps, Name = c.App };
                }
                foreach (string d in dead) chains.Remove(d);
            }
            List<SensorApp> r = new List<SensorApp>(best.Values);
            r.Sort(delegate (SensorApp x, SensorApp y) { return y.Fps.CompareTo(x.Fps); });
            if (r.Count > SensorWire.MaxApps) r.RemoveRange(SensorWire.MaxApps, r.Count - SensorWire.MaxApps);
            return r;
        }
    }

    // Runs PresentMon (Intel, MIT; no injection, it reads Windows' own event tracing) and reads its output from a pipe
    public class FpsCapture {
        const int QuietMs = 15000, MaxQuietMs = 300000;
        readonly string exe, dir, session;
        volatile FpsTable table; Process proc; int started, quiet; volatile string error = "";
        public FpsCapture(string dir, string session) { this.dir = dir; this.session = session; exe = Path.Combine(dir, PresentMonFile.Exe); }

        public void Start() { quiet = QuietMs; Launch(); }
        public void Stop() {
            if (table == null && error == "") return;
            table = null; error = "";
            // Killing PresentMon would leave its trace session running, and Windows has only a few; ending the session ends PresentMon
            try {
                if (Elevate.Sha256Matches(exe, PresentMonFile.Sha256)) using (Process p = Process.Start(Command("--terminate_existing_session --session_name " + session))) p.WaitForExit(3000);
            } catch { }
            Kill();
        }
        public string State { get { FpsTable t = table; return error != "" ? "failed" : t != null && t.AnyRow ? "ok" : "starting"; } }
        public string Text { get { return error; } }
        public List<SensorApp> Apps(int now) { FpsTable t = table; return t == null ? new List<SensorApp>() : t.Apps(now); }

        // Once a second: nothing presented for 15 seconds -> the capture may have died (v75), start it again. An idle desktop looks
        // the same, so without the game the next tries come later and later.
        public void Check(int now) {
            FpsTable t = table; int last = t != null && t.AnyRow ? t.LastRow : started;
            if (t != null && t.AnyRow) quiet = QuietMs;
            if (unchecked(now - last) < QuietMs || unchecked(now - started) < QuietMs) return;
            if (unchecked(now - started) < quiet && !GameRuns()) return;
            int next = Math.Min(quiet * 2, MaxQuietMs); Launch(); quiet = next;
        }
        static bool GameRuns() {
            try { Process[] p = Process.GetProcessesByName("StarCitizen"); foreach (Process x in p) x.Dispose(); return p.Length > 0; } catch { return false; }
        }
        // Never through a shell, by full path, in its own folder, and with nothing of ours in its environment
        ProcessStartInfo Command(string args) {
            ProcessStartInfo i = new ProcessStartInfo(exe, args);
            i.UseShellExecute = false; i.CreateNoWindow = true; i.WorkingDirectory = dir;
            i.EnvironmentVariables.Clear();
            i.EnvironmentVariables["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return i;
        }
        void Launch() {
            table = null; Kill(); started = Environment.TickCount;
            try {
                if (!File.Exists(exe)) { error = "PresentMon isn't installed"; return; }
                if (!Elevate.Sha256Matches(exe, PresentMonFile.Sha256)) { error = "PresentMon.exe isn't the file StarMaster installed"; return; }   // before every start
                ProcessStartInfo i = Command("--stop_existing_session --session_name " + session + " --no_console_stats --v1_metrics --exclude dwm.exe --output_stdout");
                i.RedirectStandardOutput = true; i.RedirectStandardError = true;
                i.StandardOutputEncoding = i.StandardErrorEncoding = new UTF8Encoding(false);
                Process p = Process.Start(i); FpsTable t = new FpsTable();
                proc = p; table = t; error = "";
                StringBuilder said = new StringBuilder();
                Read(p.StandardError, delegate (char[] c, int n) { lock (said) if (said.Length < 1000) said.Append(c, 0, Math.Min(n, 1000)); });
                Read(p.StandardOutput, delegate (char[] c, int n) {
                    if (n > 0) { t.Feed(c, n, Environment.TickCount); return; }
                    if (table != t) return;   // we stopped it
                    lock (said) error = "PresentMon stopped" + (said.Length > 0 ? ": " + SensorWire.Clean(said.ToString(), 160) : "");
                });
            } catch (Exception ex) { error = "PresentMon didn't start: " + ex.Message; }
        }
        // read(text, count) until the end, then once with 0
        static void Read(StreamReader r, Action<char[], int> read) {
            Thread th = new Thread(delegate () {
                char[] b = new char[8192];
                try { int n; while ((n = r.Read(b, 0, b.Length)) > 0) read(b, n); } catch { }
                read(b, 0);
            });
            th.IsBackground = true; th.Start();
        }
        // ours, and any left behind by a service that crashed: matched by path, as other tools run their own PresentMon
        void Kill() {
            if (proc != null) { try { if (!proc.HasExited) { proc.Kill(); proc.WaitForExit(1500); } } catch { } proc.Dispose(); proc = null; }
            try {
                foreach (Process p in Process.GetProcessesByName("PresentMon")) {
                    try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(1500); } } catch { } finally { p.Dispose(); }
                }
            } catch { }
        }
    }

    // The pipe: sends every listener one block a second and reads nothing. start / stop / block are only called on Run's thread;
    // the sensors run only while somebody listens.
    public class SensorServer {
        public const int MaxClients = 3, TickMs = 1000, StuckMs = 5000, LingerMs = 5000;
        class Client { public NamedPipeServerStream Pipe; public IAsyncResult Write; public int Since; }
        readonly string name; readonly Action start, stop; readonly Func<string> block;
        readonly ManualResetEvent quit = new ManualResetEvent(false);
        readonly List<Client> clients = new List<Client>(); NamedPipeServerStream listen; IAsyncResult connect;
        public SensorServer(string name, Action start, Action stop, Func<string> block) { this.name = name; this.start = start; this.stop = stop; this.block = block; }

        public void Quit() { quit.Set(); }
        public void Run() {
            // Somebody else may hold the name before we start, or Windows may refuse for a moment: keep trying
            while (!quit.WaitOne(0)) {
                bool working = false;
                try { Serve(ref working); } catch { }
                foreach (Client c in clients) c.Pipe.Dispose();
                clients.Clear(); if (listen != null) { listen.Dispose(); listen = null; }
                if (working) try { stop(); } catch { }
                quit.WaitOne(5000);
            }
        }
        // One free instance stays open the whole time, so while the service runs nobody else can create the pipe
        void Serve(ref bool working) {
            int next = Environment.TickCount, left = next;
            listen = Create(name, Access(WindowsIdentity.GetCurrent().User), true); connect = Wait();
            while (true) {
                int wait = working ? Math.Max(0, unchecked(next - Environment.TickCount)) : Timeout.Infinite;
                int w = WaitHandle.WaitAny(new WaitHandle[] { quit, connect.AsyncWaitHandle }, wait);
                if (w == 0) return;
                if (w == 1) Accept();
                int now = Environment.TickCount;
                if (clients.Count > 0) { left = now; if (!working) { working = true; start(); next = now; } }
                if (!working || unchecked(now - next) < 0) continue;
                next = now + TickMs;
                byte[] b = Encoding.UTF8.GetBytes(block());
                for (int i = clients.Count - 1; i >= 0; i--) if (!Send(clients[i], b)) { clients[i].Pipe.Dispose(); clients.RemoveAt(i); }
                if (clients.Count == 0 && unchecked(now - left) >= LingerMs) { working = false; stop(); }
            }
        }
        // A listener that connects and leaves again before we wait makes the wait fail: free the instance and wait again
        IAsyncResult Wait() {
            while (true) {
                try { return listen.BeginWaitForConnection(null, null); } catch (IOException) { if (quit.WaitOne(20)) throw; DisconnectNamedPipe(listen.SafePipeHandle); }
            }
        }
        void Accept() {
            NamedPipeServerStream more = null;
            try {
                listen.EndWaitForConnection(connect);
                if (clients.Count < MaxClients) more = Create(name, Access(WindowsIdentity.GetCurrent().User), false);
            } catch (IOException) { } catch (Win32Exception) { }
            if (more != null) {
                Client c = new Client { Pipe = listen }; listen = more;
                connect = Wait();
                if (Send(c, Encoding.UTF8.GetBytes("v " + ServiceInfo.Protocol + "\n"))) clients.Add(c); else c.Pipe.Dispose();
                return;
            }
            // full, or it left again: hang up and wait on the same instance, not faster than a few times a second
            quit.WaitOne(200);
            try { listen.Disconnect(); } catch (InvalidOperationException) { } catch (IOException) { }
            connect = Wait();
        }
        // Never waits. A listener that doesn't read misses blocks, and after 5 seconds is cut off.
        static bool Send(Client c, byte[] b) {
            try {
                if (c.Write != null) {
                    if (!c.Write.IsCompleted) return unchecked(Environment.TickCount - c.Since) < StuckMs;
                    c.Pipe.EndWrite(c.Write); c.Write = null;
                }
                c.Since = Environment.TickCount; c.Write = c.Pipe.BeginWrite(b, 0, b.Length, null, null);
                return true;
            } catch { return false; }
        }

        // What a listener needs to connect and read, and no more: reading the access list or creating instances isn't in it
        internal const PipeAccessRights ListenerRights = PipeAccessRights.ReadData | PipeAccessRights.ReadAttributes | PipeAccessRights.Synchronize;
        // self = the account the server runs as: LocalSystem in the service
        internal static PipeSecurity Access(SecurityIdentifier self) {
            PipeSecurity s = new PipeSecurity();
            s.SetAccessRuleProtection(true, false);
            s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), ListenerRights, AccessControlType.Allow));
            if (self != null) s.AddAccessRule(new PipeAccessRule(self, PipeAccessRights.FullControl, AccessControlType.Allow));
            return s;
        }
        // Made by hand because .NET can't ask for "only if nobody has this name yet" together with more than one instance
        internal static NamedPipeServerStream Create(string name, PipeSecurity access, bool first) {
            const int Outbound = 2, Overlapped = 0x40000000, First = 0x80000, RejectRemote = 8;
            byte[] sd = access.GetSecurityDescriptorBinaryForm(); GCHandle pin = GCHandle.Alloc(sd, GCHandleType.Pinned);
            try {
                SecurityAttributes a = new SecurityAttributes(); a.Length = Marshal.SizeOf(a); a.Descriptor = pin.AddrOfPinnedObject();
                SafePipeHandle h = CreateNamedPipe(@"\\.\pipe\" + name, Outbound | Overlapped | (first ? First : 0), RejectRemote, MaxClients + 1, 65536, 0, 0, ref a);
                if (h.IsInvalid) throw new Win32Exception();
                return new NamedPipeServerStream(PipeDirection.Out, true, false, h);
            } finally { pin.Free(); }
        }
        [DllImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool DisconnectNamedPipe(SafePipeHandle pipe);
        [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }
        [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern SafePipeHandle CreateNamedPipe(string name, int open, int mode, int max, int outSize, int inSize, int timeout, ref SecurityAttributes sa);
    }
}
