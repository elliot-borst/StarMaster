using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("StarMaster sensors")]
[assembly: AssemblyProduct("StarMaster")]
[assembly: AssemblyDescription("Reads the CPU temperature and FPS for StarMaster")]
[assembly: AssemblyCompany("Elliot Borst")]
[assembly: AssemblyCopyright("Elliot Borst")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace StarMaster {
    // ===== StarMasterService.exe (v229) =====
    // Runs as LocalSystem from a folder only administrators can change (ServiceInfo.Folder) and gives StarMaster, which has the
    // player's normal rights, two things over a local pipe: the CPU's temperature and watts, and the FPS. It takes no input:
    // no commands, settings or paths. It loads and starts only files from its own folder and from Windows, and writes no files.
    public static class ServiceProgram {
        // the libraries in <own folder>\lib, by name; nothing else is loaded from there
        static readonly string[] Libs = { "LibreHardwareMonitorLib", "System.Memory", "System.Buffers", "System.Numerics.Vectors", "System.Runtime.CompilerServices.Unsafe" };
        static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

        public static int Main(string[] args) {
            // every DLL this process loads by name, the sensor library's included: Windows' System32 or our own folder, never PATH
            SetDefaultDllDirectories(0x800 | 0x200);
            AppDomain.CurrentDomain.AssemblyResolve += delegate (object s, ResolveEventArgs e) {
                string name = new AssemblyName(e.Name).Name;
                return Array.IndexOf(Libs, name) >= 0 ? Assembly.LoadFrom(Path.Combine(Dir, "lib", name + ".dll")) : null;
            };
            if (args.Length == 1 && args[0] == "--remove") return ServiceSetup.RunRemove();
            int seconds;
            if (args.Length == 2 && args[0] == "--console" && int.TryParse(args[1], out seconds)) return RunConsole(seconds);
            if (args.Length > 0 || Environment.UserInteractive) return 1;   // started by hand
            ServiceBase.Run(new SensorService());
            return 0;
        }
        // the same loop without the service, for testing: another pipe and trace session, so it can run beside the real one
        static int RunConsole(int seconds) {
            Readings r = new Readings(Dir, "StarMasterFPSTest");
            SensorServer server = new SensorServer(ServiceInfo.Pipe + ".test", r.Start, r.Stop, delegate { string b = r.Block(); Console.Write(b); return b; });
            Thread t = new Thread(server.Run); t.Start(); Console.WriteLine("pipe: " + ServiceInfo.Pipe + ".test");
            Thread.Sleep(Math.Max(1, Math.Min(seconds, 86400)) * 1000);
            server.Quit(); t.Join(); return 0;
        }
        class SensorService : ServiceBase {
            SensorServer server; Thread thread;
            public SensorService() { ServiceName = ServiceInfo.Name; CanShutdown = true; AutoLog = false; }
            protected override void OnStart(string[] args) {
                Readings r = new Readings(Dir, "StarMasterFPS");
                server = new SensorServer(ServiceInfo.Pipe, r.Start, r.Stop, r.Block);
                thread = new Thread(server.Run); thread.IsBackground = true; thread.Start();
            }
            protected override void OnStop() { server.Quit(); thread.Join(15000); }
            protected override void OnShutdown() { OnStop(); }
        }

        // what goes into each block
        class Readings {
            readonly FpsCapture fps; readonly object cpu = new object();
            volatile bool on; bool driver; int ticks;
            public Readings(string dir, string session) { fps = new FpsCapture(dir, session); }
            public void Start() { on = true; ticks = 0; driver = Elevate.PawnIoInstalled(); if (driver) OpenCpu(); fps.Start(); }
            public void Stop() { on = false; fps.Stop(); lock (cpu) CloseCpu(); }
            // opening the library takes a second or more, so not on the pipe's thread
            void OpenCpu() { ThreadPool.QueueUserWorkItem(delegate { lock (cpu) if (on) try { InitCpu(); } catch (Exception ex) { SensorState.Error = ex.Message; SensorState.Failed = true; } }); }
            public string Block() {
                int now = Environment.TickCount, t = -1, w = -1;
                if (++ticks % 5 == 0) { bool had = driver; driver = Elevate.PawnIoInstalled(); if (driver && !had) OpenCpu(); }
                fps.Check(now);
                string state = !driver ? "nodriver The PawnIO sensor driver isn't installed." : SensorState.Failed ? "failed " + SensorState.Error : SensorState.Ready ? "ok" : "starting";
                if (driver && SensorState.Ready) try { ReadCpu(out t, out w); } catch { }
                StringBuilder b = new StringBuilder();
                b.Append("cpu ").Append(t).Append(' ').Append(w).Append('\n');
                b.Append("state ").Append(SensorWire.Clean(state, SensorWire.MaxText)).Append('\n');
                b.Append("fps ").Append(fps.State).Append(' ').Append(SensorWire.Clean(fps.Text, SensorWire.MaxText)).Append('\n');
                foreach (SensorApp a in fps.Apps(now)) b.Append("app ").Append(a.Pid).Append(' ').Append(a.Fps).Append(' ').Append(SensorWire.Clean(a.Name, SensorWire.MaxName)).Append('\n');
                return b.Append("end\n").ToString();
            }
            // in methods of their own, so a missing library fails here and not when the class loads
            [MethodImpl(MethodImplOptions.NoInlining)] static void InitCpu() { CpuSensors.Init(); }
            [MethodImpl(MethodImplOptions.NoInlining)] static void ReadCpu(out int t, out int w) { CpuSensors.Read(out t, out w); }
            static void CloseCpu() { try { CloseCpuCore(); } catch { } }
            [MethodImpl(MethodImplOptions.NoInlining)] static void CloseCpuCore() { CpuSensors.Close(); }
        }
        [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);
    }
}
