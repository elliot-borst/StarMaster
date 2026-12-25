using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Navigation;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

// embedded version info -> Task Manager shows the name (FileDescription/Product) + Publisher (Company). Bump AssemblyFileVersion with the release.
[assembly: System.Reflection.AssemblyTitle("StarMaster")]
[assembly: System.Reflection.AssemblyProduct("StarMaster")]
[assembly: System.Reflection.AssemblyDescription("Star Citizen Toolkit")]
[assembly: System.Reflection.AssemblyCompany("Elliot Borst")]
[assembly: System.Reflection.AssemblyCopyright("Elliot Borst")]
[assembly: System.Reflection.AssemblyFileVersion("228.0.0.0")]
[assembly: System.Reflection.AssemblyVersion("228.0.0.0")]

namespace StarMaster {

    // ===== test switch =====
    // TestsApp.cs builds the whole window without showing it. Headless keeps that away from the player's PC: no tray icon, keyboard
    // hook, servers, downloads, other programs or real folders. Nothing in the app sets it, and nothing in config.txt, on the command
    // line or in the environment can. An update's signature is checked the same way either way (Updater.DownloadInstaller).
    static class Seam {
        internal static bool Headless = false;
        // read only while Headless
        internal static string Dir = "", Title = "", Process = "", Folder = null;   // Dir = instead of the app's own, update and backup folders; Folder = picked in Explorer
        internal static bool GameRunning = false, Installed = false, TelemetryEnv, Stream, Overlay;   // Stream / Overlay: what the window asked for
        internal static string RunKey = null;
        internal static Func<string, string> Get = null;            // address -> text
        internal static Action<string, string> Download = null;     // address, file
        internal static Action<byte[], byte> Press = null;
        internal static Action<string> Open = delegate { };
    }

    // ===== reused logic (UI-agnostic) =====
    static class Native {
        [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint uCode, uint uMapType);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hWnd, out int pid);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        // custom title bar (v82): measure the maximised overhang against the monitor's work area
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFO mi);
        const uint KEYUP = 0x2, SCANCODE = 0x8, EXTENDED = 0x1;
        public static string ActiveTitle() { if (Seam.Headless) return Seam.Title; StringBuilder sb = new StringBuilder(256); GetWindowText(GetForegroundWindow(), sb, 256); return sb.ToString(); }
        // process name (no extension) of the foreground window's owner - precise SC detection (title text can contain "Star Citizen" by coincidence, e.g. a terminal editing this app)
        public static string ActiveProcessName() {
            if (Seam.Headless) return Seam.Process;
            try { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); if (pid <= 0) return ""; return System.Diagnostics.Process.GetProcessById(pid).ProcessName; }
            catch { return ""; }
        }
        public static int ActivePid() { if (Seam.Headless) return 0; try { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return pid; } catch { return 0; } }
        static void Key(byte vk, bool up) {
            uint sc = MapVirtualKey(vk, 0);
            uint flags = SCANCODE | (up ? KEYUP : 0);
            if (vk == 0xA5 || vk == 0xA3 || (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x5B || vk == 0x5C) flags |= EXTENDED;
            keybd_event(vk, (byte)sc, flags, UIntPtr.Zero);
        }
        public static void Press(byte[] mods, byte key) { Press(mods, key, 40); }
        public static void Press(byte[] mods, byte key, int holdMs) {
            if (Seam.Headless) { if (Seam.Press != null) Seam.Press(mods, key); return; }
            foreach (byte m in mods) Key(m, false);
            Key(key, false); System.Threading.Thread.Sleep(holdMs); Key(key, true);
            for (int i = mods.Length - 1; i >= 0; i--) Key(mods[i], true);
        }
    }

    // The modern Explorer folder picker (IFileOpenDialog + FOS_PICKFOLDERS) - v83. The ONE sanctioned OS dialog
    // in the app: the user explicitly asked for a real Explorer window to choose the SC folder, so the path is
    // always a real directory. (WinForms' FolderBrowserDialog is the old tree dialog on .NET Framework.)
    static class FolderPicker {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialogCom { }
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint c, IntPtr specs); void SetFileTypeIndex(uint i); void GetFileTypeIndex(out uint i);
            void Advise(IntPtr sink, out uint cookie); void Unadvise(uint cookie);
            void SetOptions(uint fos); void GetOptions(out uint fos);
            void SetDefaultFolder(IShellItem si); void SetFolder(IShellItem si); void GetFolder(out IShellItem si); void GetCurrentSelection(out IShellItem si);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name); void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title); void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label); void GetResult(out IShellItem si);
        }
        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv); void GetParent(out IShellItem si);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attrs); void Compare(IShellItem si, uint hint, out int order);
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem item);
        const uint FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800, SIGDN_FILESYSPATH = 0x80058000;
        // returns the chosen folder, or null if cancelled / unavailable
        public static string Pick(IntPtr owner, string title, string start) {
            try {
                IFileOpenDialog d = (IFileOpenDialog)new FileOpenDialogCom();
                d.SetOptions(FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
                d.SetTitle(title); d.SetOkButtonLabel("Select folder");
                try {
                    string s = start; while (!string.IsNullOrEmpty(s) && !Directory.Exists(s)) s = Path.GetDirectoryName(s);
                    if (!string.IsNullOrEmpty(s)) { IShellItem si; SHCreateItemFromParsingName(s, IntPtr.Zero, typeof(IShellItem).GUID, out si); d.SetFolder(si); }
                } catch { }
                if (d.Show(owner) != 0) return null;   // 0x800704C7 = cancelled
                IShellItem res; d.GetResult(out res); string path; res.GetDisplayName(SIGDN_FILESYSPATH, out path);
                return path;
            } catch { return null; }
        }
    }

    static class Vk {
        public static byte Map(string k) {
            if (string.IsNullOrEmpty(k)) return 0; k = k.Trim().ToUpper();
            if (k.Length == 1) { char c = k[0]; if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z')) return (byte)c; }
            switch (k) {
                case "SPACE": return 0x20; case "ENTER": return 0x0D; case "TAB": return 0x09; case "ESC": return 0x1B;
                case "F1": return 0x70; case "F2": return 0x71; case "F3": return 0x72; case "F4": return 0x73;
                case "F5": return 0x74; case "F6": return 0x75; case "F7": return 0x76; case "F8": return 0x77;
                case "F9": return 0x78; case "F10": return 0x79; case "F11": return 0x7A; case "F12": return 0x7B;
                case "[": return 0xDB; case "]": return 0xDD;
                case "LEFT": return 0x25; case "UP": return 0x26; case "RIGHT": return 0x27; case "DOWN": return 0x28;
                case "INSERT": case "INS": return 0x2D; case "DELETE": case "DEL": return 0x2E;
                case "HOME": return 0x24; case "END": return 0x23;
                case "PAGEUP": case "PGUP": return 0x21; case "PAGEDOWN": case "PGDN": return 0x22;
                case "SCROLLLOCK": return 0x91; case "PAUSE": return 0x13;
            }
            return 0;
        }
    }

    public class Cmd { public string Label = "Command"; public bool Shift, Ctrl, Alt; public string Key = ""; public int Interval = 600; public bool Enabled = true; public DateTime LastFire = DateTime.MinValue; public bool Locked; }

    class TimedWebClient : WebClient {
        readonly int timeoutMs;
        public TimedWebClient() : this(30000) { }
        public TimedWebClient(int ms) { timeoutMs = ms; }
        protected override WebRequest GetWebRequest(Uri address) {
            WebRequest r = base.GetWebRequest(address);
            HttpWebRequest h = r as HttpWebRequest;
            if (h != null) { h.Timeout = timeoutMs; h.ReadWriteTimeout = timeoutMs; }
            return r;
        }
    }

    static class Updater {
        const string Owner = "elliot-borst", Repo = "StarMaster";
        const string ApiUrl = "https://api.github.com/repos/" + Owner + "/" + Repo + "/releases/latest";
        public const string ReleasesPage = "https://github.com/" + Owner + "/" + Repo + "/releases/latest";
        public class Info { public int[] Version; public string Tag; public string SetupUrl; public string PageUrl; }
        public static string LastError = "";   // human-readable reason set when CheckLatest returns null
        public static Info CheckLatest() {
            LastError = "";
            try {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ApiUrl);
                req.UserAgent = "StarMaster-Updater"; req.Accept = "application/vnd.github+json"; req.Timeout = 8000;
                string json; if (Seam.Headless) json = Seam.Get(req.RequestUri.AbsoluteUri); else using (WebResponse resp = req.GetResponse()) using (StreamReader sr = new StreamReader(resp.GetResponseStream())) json = sr.ReadToEnd();
                Match tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\""); if (!tag.Success) { LastError = "Check failed"; return null; }
                Info info = new Info(); info.Tag = tag.Groups[1].Value; info.Version = WholeVersion.Parse(info.Tag);
                Match page = Regex.Match(json, "\"html_url\"\\s*:\\s*\"([^\"]+)\""); info.PageUrl = page.Success ? page.Groups[1].Value : ReleasesPage;
                foreach (Match m in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"")) { string low = m.Groups[1].Value.ToLower(); if (low.EndsWith(".exe") && low.Contains("setup")) { info.SetupUrl = m.Groups[1].Value; break; } }
                return info;
            } catch (WebException wex) { LastError = ClassifyWebError(wex); return null; }
            catch { LastError = "Check failed"; return null; }
        }
        // turn a WebException into a short, user-facing reason
        static string ClassifyWebError(WebException wex) {
            HttpWebResponse hr = wex.Response as HttpWebResponse;
            if (hr != null && ((int)hr.StatusCode == 403 || (int)hr.StatusCode == 429)) return "Rate-limited - try later";   // GitHub anon cap is 60/hour per IP
            if (wex.Status == WebExceptionStatus.NameResolutionFailure || wex.Status == WebExceptionStatus.ConnectFailure
                || wex.Status == WebExceptionStatus.Timeout || wex.Status == WebExceptionStatus.SendFailure) return "No connection";
            return "Check failed";
        }
        // Installers are downloaded to a new folder of their own in here, and swept at the next start
        public static string UpdateDir() {
            return Path.Combine(Seam.Headless ? Seam.Dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarMaster"), "updates");
        }
        public static void Sweep() {   // the one that just installed us may still be running: it goes the next time
            try { foreach (string d in Directory.GetDirectories(UpdateDir())) try { Directory.Delete(d, true); } catch { } } catch { }
        }
        // A checked installer, held open so that nothing can write, replace or rename it until it has been started
        public sealed class Ready : IDisposable {
            public string Path; internal FileStream Hold;
            internal static Action Checking = delegate { };           // set only by the tests: runs just before the checks
            public void Dispose() { if (Hold != null) Hold.Dispose(); Hold = null; }
        }
        public static string LastDownloadError = "";
        public static bool LastDownloadDefinite;   // the download itself is bad (see Signing): don't retry this release
        public static string BlockedTag;   // a release whose installer failed the signature check (this session)
        // Returns a downloaded installer that is signed by the owner AND is the release's own version, newer than this copy (see
        // Signing), or null.
        public static Ready DownloadInstaller(Info info, int[] running) {
            string url = info.SetupUrl;
            LastDownloadError = ""; LastDownloadDefinite = false;
            string dir = null; Ready got = new Ready();
            try {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                dir = Path.Combine(UpdateDir(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
                got.Path = Path.Combine(dir, "StarMaster-Setup.exe");
                if (Seam.Headless) Seam.Download(url, got.Path);
                else using (WebClient wc = new TimedWebClient(600000)) { wc.Headers.Add("User-Agent", "StarMaster-Updater"); wc.DownloadFile(url, got.Path); }   // 10-min timeout - installers are big on slow links
            } catch { Drop(dir); return null; }
            string why; bool definite = false;
            try {
                got.Hold = new FileStream(got.Path, FileMode.Open, FileAccess.Read, FileShare.Read);   // before the checks: what they see is what runs
                Ready.Checking();
                if (Signing.VerifyOwnerSigned(got.Path, out why, out definite) && Signing.VerifyInstallerVersion(got.Path, info.Version, running, out why, out definite)) return got;
            } catch (Exception ex) { why = "couldn't open it (" + ex.Message + ")"; }
            LastDownloadError = why; LastDownloadDefinite = definite; got.Dispose(); Drop(dir);
            return null;
        }
        static void Drop(string dir) { try { if (dir != null) Directory.Delete(dir, true); } catch { } }
    }

    static class StarStrings {
        const string ApiLatest = "https://api.github.com/repos/MrKraken/StarStrings/releases/latest";
        public const string RepoPage = "https://github.com/MrKraken/StarStrings";
        public class Info { public string Build; public string ZipUrl; }
        public static Info CheckLatest() {
            try {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ApiLatest);
                req.UserAgent = "StarMaster"; req.Accept = "application/vnd.github+json"; req.Timeout = 8000;
                string json; if (Seam.Headless) json = Seam.Get(req.RequestUri.AbsoluteUri); else using (WebResponse resp = req.GetResponse()) using (StreamReader sr = new StreamReader(resp.GetResponseStream())) json = sr.ReadToEnd();
                Info i = new Info();
                Match name = Regex.Match(json, "\"name\"\\s*:\\s*\"([^\"]+)\""); Match pub = Regex.Match(json, "\"published_at\"\\s*:\\s*\"([^\"]+)\"");
                i.Build = name.Success ? name.Groups[1].Value : (pub.Success ? pub.Groups[1].Value : "latest");
                foreach (Match m in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"")) { if (m.Groups[1].Value.ToLower().EndsWith(".zip")) { i.ZipUrl = m.Groups[1].Value; break; } }
                return (i.ZipUrl != null) ? i : null;
            } catch { return null; }
        }
        public static bool Install(string zipUrl, string channelRoot, out string msg) {
            string tmpZip = null, tmpDir = null;
            try {
                if (!Directory.Exists(channelRoot)) { msg = "channel folder not found: " + channelRoot; return false; }
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                tmpZip = Path.Combine(Path.GetTempPath(), "StarStrings-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
                if (Seam.Headless) Seam.Download(zipUrl, tmpZip);
                else using (WebClient wc = new TimedWebClient()) { wc.Headers.Add("User-Agent", "StarMaster"); wc.DownloadFile(zipUrl, tmpZip); }
                tmpDir = Path.Combine(Path.GetTempPath(), "StarStrings-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                ZipFile.ExtractToDirectory(tmpZip, tmpDir);
                string dataSrc = FindDir(tmpDir, "Data"); if (dataSrc == null) { msg = "no Data folder in the downloaded zip"; return false; }
                int files = CopyTree(dataSrc, Path.Combine(channelRoot, "data"));
                EnsureLanguageLine(Path.Combine(channelRoot, "user.cfg"));
                msg = "installed " + files + " file(s) into " + channelRoot; return files > 0;
            } catch (Exception ex) { msg = "install failed: " + ex.Message; return false; }
            finally { try { if (tmpZip != null) File.Delete(tmpZip); } catch { } try { if (tmpDir != null) Directory.Delete(tmpDir, true); } catch { } }
        }
        static string FindDir(string root, string name) { try { string d = Path.Combine(root, name); if (Directory.Exists(d)) return d; foreach (string s in Directory.GetDirectories(root, name, SearchOption.AllDirectories)) return s; } catch { } return null; }
        static int CopyTree(string src, string dst) { Directory.CreateDirectory(dst); int c = 0; foreach (string f in Directory.GetFiles(src)) { File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true); c++; } foreach (string s in Directory.GetDirectories(src)) c += CopyTree(s, Path.Combine(dst, Path.GetFileName(s))); return c; }
        static void EnsureLanguageLine(string p) { try { const string line = "g_language = english"; if (File.Exists(p)) { string t = File.ReadAllText(p); if (CVars.ReadStr(t, "g_language") == null) { if (t.Length > 0 && !t.EndsWith("\n")) t += Environment.NewLine; File.WriteAllText(p, t + line + Environment.NewLine); } } else File.WriteAllText(p, line + Environment.NewLine); } catch { } }
    }

    // ===== hardware sampling (driver-free, no game injection): CPU via NtQuerySystemInformation, RAM via GlobalMemoryStatusEx, GPU via NVIDIA NVML =====
    public static class SysMon {
        // ---- CPU per-core (NtQuerySystemInformation: SystemProcessorPerformanceInformation = 8) ----
        [StructLayout(LayoutKind.Sequential)]
        struct PerfInfo { public long Idle; public long Kernel; public long User; public long Dpc; public long Interrupt; public uint InterruptCount; }
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int infoClass, IntPtr buf, int len, out int ret);
        // ---- page file (NtQuerySystemInformation: SystemPageFileInformation = 18), sizes in 4 KB pages; v193 ----
        public static bool PageFile(out long totalBytes, out long usedBytes, out string drives) {
            totalBytes = 0; usedBytes = 0; drives = "";
            int len = 4096;
            for (int tries = 0; tries < 4; tries++) {
                IntPtr buf = Marshal.AllocHGlobal(len);
                try {
                    int ret; int st = NtQuerySystemInformation(18, buf, len, out ret);
                    if (st == unchecked((int)0xC0000004)) { len = Math.Max(len * 2, ret); continue; }   // STATUS_INFO_LENGTH_MISMATCH
                    if (st != 0) return false;
                    if (ret == 0) return true;   // no page file at all
                    int off = 0;
                    while (true) {
                        IntPtr e = new IntPtr(buf.ToInt64() + off);
                        totalBytes += (long)(uint)Marshal.ReadInt32(e, 4) * 4096;
                        usedBytes += (long)(uint)Marshal.ReadInt32(e, 8) * 4096;
                        int nameLen = Marshal.ReadInt16(e, 16) & 0xFFFF;
                        IntPtr namePtr = Marshal.ReadIntPtr(e, IntPtr.Size == 8 ? 24 : 20);
                        string name = nameLen > 0 && namePtr != IntPtr.Zero ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : "";
                        int colon = name.IndexOf(":");
                        if (colon > 0) { string d = name.Substring(colon - 1, 2).ToUpperInvariant(); if (drives.IndexOf(d) < 0) drives += (drives.Length > 0 ? " " : "") + d; }
                        int next = Marshal.ReadInt32(e, 0);
                        if (next <= 0) break;
                        off += next;
                    }
                    return true;
                } catch { return false; }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return false;
        }
        // ---- RAM ----
        [StructLayout(LayoutKind.Sequential)]
        struct MemStatus { public uint Length; public uint MemoryLoad; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref MemStatus s);
        // ---- NVML (ships with the NVIDIA driver; queries the GPU, never touches the game) ----
        [StructLayout(LayoutKind.Sequential)] struct NvUtil { public uint Gpu, Mem; }
        [StructLayout(LayoutKind.Sequential)] struct NvMem { public ulong Total, Free, Used; }
        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] static extern int NvInit();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int NvHandle(uint i, out IntPtr dev);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")] static extern int NvUtilRates(IntPtr dev, out NvUtil u);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")] static extern int NvMemInfo(IntPtr dev, out NvMem m);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")] static extern int NvTemp(IntPtr dev, int sensor, out uint t);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage")] static extern int NvPower(IntPtr dev, out uint mw);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetClockInfo")] static extern int NvClock(IntPtr dev, int type, out uint mhz);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName")] static extern int NvName(IntPtr dev, StringBuilder name, uint len);

        public class Sample {
            public double CpuTotal; public string CpuName = "CPU"; public int CpuTempC = -1, CpuPowerW = -1;
            public string CpuNameColor, GpuNameColor;
            public string CpuBrand, GpuBrand;   // the DETECTED names, kept when the display name is overridden so the brand colour still applies (v90)   // override colour (hex) for the name; null = use brand colour
            public double RamUsedGB, RamTotalGB; public int RamPct;
            public bool GpuOk; public string GpuName = "GPU";
            public int GpuPct, GpuTempC, GpuPowerW, GpuCoreMhz, GpuMemMhz, VramPct;
            public double VramUsedGB, VramTotalGB;
            public int Fps = -1;   // -1 = FPS overlay off / hidden
        }

        static int cores;
        static long[] pIdle, pKernel, pUser;   // previous raw tick counts, for per-tick deltas
        static bool gpuReady; static IntPtr gpuDev = IntPtr.Zero; static string gpuName = "GPU";
        static string cpuName = "CPU";
        // CPU package watts, driver-free (v73): Windows' own "Energy Meter" counter set publishes the CPU's
        // RAPL energy sensors - the same sensor LibreHardwareMonitor reads, minus the driver. Instances are named
        // like "RAPL_Package0_PKG" and the counter is in milliwatts. Not every board exposes it, so this
        // stays optional: raplPkg is left null. (Elevated, MonTick prefers LibreHardwareMonitor's Package sensor.)
        // (The old "% Processor Performance" CPU-MHz counters lived here; the overlay dropped MHz in v59 and
        // the card in v38, so they were two PDH reads a second feeding a value nothing displayed.)
        static System.Diagnostics.PerformanceCounter raplPkg;

        public static void Init() {
            cores = Environment.ProcessorCount;
            pIdle = new long[cores]; pKernel = new long[cores]; pUser = new long[cores];
            try { object n = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null); if (n != null) cpuName = n.ToString().Trim(); } catch { }
            try {
                // enumerating the category costs ~0.5s, so it happens here (Init already runs off the UI
                // thread) and the per-tick read is then ~1ms
                System.Diagnostics.PerformanceCounterCategory cat = new System.Diagnostics.PerformanceCounterCategory("Energy Meter");
                string pkg = null;
                foreach (string i in cat.GetInstanceNames()) {
                    if (i.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) { pkg = i; break; }
                    if (pkg == null && i.IndexOf("PKG", StringComparison.OrdinalIgnoreCase) >= 0) pkg = i;   // looser match for non-AMD naming
                }
                if (pkg != null) {
                    raplPkg = new System.Diagnostics.PerformanceCounter("Energy Meter", "power", pkg, true);
                    raplPkg.NextValue();   // prime: the first read of this counter is always 0
                }
            } catch { raplPkg = null; }
            try {
                if (NvInit() == 0 && NvHandle(0, out gpuDev) == 0) {
                    gpuReady = true;
                    StringBuilder nm = new StringBuilder(96); if (NvName(gpuDev, nm, 96) == 0 && nm.Length > 0) gpuName = nm.ToString();
                }
            } catch { gpuReady = false; }
        }

        public static Sample Read() {
            Sample s = new Sample(); s.CpuName = cpuName;
            if (pIdle != null) ReadCpu(s);
            if (raplPkg != null) { try { float mw = raplPkg.NextValue(); if (mw > 0) s.CpuPowerW = (int)(mw / 1000f + 0.5f); } catch { } }
            ReadRam(s);
            if (gpuReady) ReadGpu(s);
            return s;
        }

        static void ReadCpu(Sample s) {
            try {
                int sz = Marshal.SizeOf(typeof(PerfInfo));
                IntPtr buf = Marshal.AllocHGlobal(sz * cores);
                try {
                    int ret;
                    if (NtQuerySystemInformation(8, buf, sz * cores, out ret) != 0) return;
                    // Sum the RAW tick deltas and divide once (v73), rather than averaging each core's own
                    // percentage. Cores don't all report the same amount of elapsed time - a parked or
                    // just-woken core covers a shorter slice - and averaging percentages weights that core
                    // as heavily as a fully-busy one, which skewed the total whenever cores were idling.
                    long idleSum = 0, totSum = 0;
                    for (int i = 0; i < cores; i++) {
                        PerfInfo pi = (PerfInfo)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + i * sz), typeof(PerfInfo));
                        long idleD = pi.Idle - pIdle[i];
                        long totD = (pi.Kernel + pi.User) - (pKernel[i] + pUser[i]);   // Kernel already includes Idle
                        if (totD > 0) { totSum += totD; idleSum += idleD < 0 ? 0 : idleD; }
                        pIdle[i] = pi.Idle; pKernel[i] = pi.Kernel; pUser[i] = pi.User;
                    }
                    double u = totSum > 0 ? 100.0 * (totSum - idleSum) / totSum : 0;
                    s.CpuTotal = u < 0 ? 0 : (u > 100 ? 100 : u);
                } finally { Marshal.FreeHGlobal(buf); }
            } catch { }
        }

        static void ReadRam(Sample s) {
            try {
                MemStatus m = new MemStatus(); m.Length = (uint)Marshal.SizeOf(typeof(MemStatus));
                if (!GlobalMemoryStatusEx(ref m)) return;
                s.RamTotalGB = m.TotalPhys / 1073741824.0;
                s.RamUsedGB = (m.TotalPhys - m.AvailPhys) / 1073741824.0;
                s.RamPct = (int)m.MemoryLoad;
            } catch { }
        }

        static void ReadGpu(Sample s) {
            try {
                NvUtil u; NvMem mem; uint t, mw, gc, mc;
                s.GpuName = gpuName;
                if (NvUtilRates(gpuDev, out u) == 0) s.GpuPct = (int)u.Gpu;
                if (NvMemInfo(gpuDev, out mem) == 0) { s.VramTotalGB = mem.Total / 1073741824.0; s.VramUsedGB = mem.Used / 1073741824.0; s.VramPct = mem.Total > 0 ? (int)(100UL * mem.Used / mem.Total) : 0; }
                if (NvTemp(gpuDev, 0, out t) == 0) s.GpuTempC = (int)t;
                if (NvPower(gpuDev, out mw) == 0) s.GpuPowerW = (int)(mw / 1000);
                if (NvClock(gpuDev, 0, out gc) == 0) s.GpuCoreMhz = (int)gc;
                if (NvClock(gpuDev, 2, out mc) == 0) s.GpuMemMhz = (int)mc;
                s.GpuOk = true;
            } catch { s.GpuOk = false; }
        }
    }

    // ===== FPS via Intel PresentMon (MIT, open-source). Injection-free (ETW) so it's anti-cheat-safe. =====
    // Built in (v93): downloaded on first use to %LOCALAPPDATA%\StarMaster, run hidden as our child (so it inherits
    // StarMaster's elevation - the ETW capture needs admin, or membership of Performance Log Users), CSV tailed.
    public static class FpsMon {
        const string PmUrl = "https://github.com/GameTechDev/PresentMon/releases/download/v2.4.1/PresentMon-2.4.1-x64.exe";
        // Pinned SHA-256 of that exact official file (GitHub's release-asset digest; verified against a fresh download).
        // PresentMon runs with StarMaster's elevation, so it's re-checked before EVERY launch, not just after download.
        public const string PmSha256 = "D74183E7AE630F72CD3690BE0373ECBFDC6CBB86578148AAB8FA2A7166068F34";
        const string MsCol = "msBetweenPresents";
        static System.Threading.Thread reader; static volatile bool running; static volatile int fps;
        static volatile bool gotFrames; static volatile string csvPath;
        public static volatile string Status = "";
        // Staleness (v75). A capture can die under us - PresentMon killed, its ETW session stolen by another
        // overlay tool, the reader losing the file - and `fps` is just the last number the reader ever wrote,
        // so the overlay went on confidently displaying it forever. Observed live: FPS pinned at 60 while the
        // real rate was ~130 and every other cell kept updating. So a reading is only trusted while frames are
        // actually still arriving; otherwise Fps reports 0, which the overlay renders as "--".
        const int StaleMs = 3000;          // no new frame for this long => don't trust the number
        static volatile int lastFrameTick;   // Environment.TickCount at the last parsed frame
        static volatile int lastActiveTick;  // ...or at the last Start(), so a fresh capture gets a grace period
        public static bool Stale { get { return !gotFrames || unchecked(Environment.TickCount - lastFrameTick) > StaleMs; } }
        // ms since the capture last did anything (a frame, or being started) - drives the self-heal restart
        public static int MsSinceActivity { get { return unchecked(Environment.TickCount - lastActiveTick); } }
        public static int Fps { get { return Stale ? 0 : fps; } }
        public static bool Running { get { return running; } }
        public static bool GotFrames { get { return gotFrames && !Stale; } }   // v75: false again once frames stop, so the card stops claiming "Connected"
        public static volatile string TargetName = "";   // exe the FPS belongs to (e.g. "HaloCampaignEvolved.exe")
        static volatile int targetPid;
        // is the process we last measured still alive? (gates the self-heal restart for games other than SC)
        public static bool TargetAlive() {
            int p = targetPid; if (p <= 0) return false;
            try { using (System.Diagnostics.Process pr = System.Diagnostics.Process.GetProcessById(p)) return !pr.HasExited; } catch { return false; }
        }
        // one rolling 1-second window per swap chain
        class Chain { public int Pid; public string App; public Queue<double> Win = new Queue<double>(); public double WinMs; public int Fps, LastTick; }
        // Elevated, PresentMon runs with admin rights, so it lives in an ADMIN-ONLY folder: no user-level process can
        // swap the exe or plant a DLL beside it (Windows loads DLLs from the exe's folder first). Not elevated, it runs
        // with the user's own rights, so the per-user folder grants nothing extra. (v101, SecurityStack #41)
        static string LegacyPmPath() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarMaster", "PresentMon.exe"); }
        public static string PmPath() {
            string root = Elevate.IsAdmin()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "StarMaster")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarMaster");
            return Path.Combine(root, "PresentMon.exe");
        }

        // Can PresentMon capture? Elevated (v93's normal mode, via the admin task), or a user already in
        // "Performance Log Users" (the pre-v93 one-time setup - still honoured for anyone who did it).
        public static bool Access() {
            if (Elevate.IsAdmin()) return true;
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(new SecurityIdentifier(WellKnownSidType.BuiltinPerformanceLoggingUsersSid, null)); } catch { return true; }
        }

        // Serialises EnsurePm, so two concurrent Start calls (Loaded, the toggle, the self-heal) can't race the
        // download. Only EnsurePm takes it - Stop/EndSession run on the UI thread and must never wait on a download.
        static readonly object pmLock = new object();
        // Once the admin-only copy is in place, the old per-user copy (unpinned, from v100) is just a stale binary.
        static void DropLegacyPm(string current) {
            string legacy = LegacyPmPath();
            if (string.Equals(current, legacy, StringComparison.OrdinalIgnoreCase)) return;
            try { if (File.Exists(legacy)) File.Delete(legacy); } catch { }
        }
        static bool EnsurePm() {
            lock (pmLock) {
                string p = PmPath();
                if (Elevate.Sha256Matches(p, PmSha256)) { DropLegacyPm(p); return true; }   // checked before EVERY launch
                if (File.Exists(p)) {
                    // wrong bytes (corrupt, an old build, or tampered with in the per-user folder): never run it
                    try { File.Delete(p); } catch (Exception ex) { Status = "PresentMon.exe failed its checksum and couldn't be removed: " + ex.Message; return false; }
                }
                string tmp = p + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".download";
                try {
                    Status = "Downloading PresentMon...";
                    Directory.CreateDirectory(Path.GetDirectoryName(p));
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    using (WebClient wc = new TimedWebClient()) { wc.Headers.Add("User-Agent", "StarMaster"); wc.DownloadFile(PmUrl, tmp); }
                } catch (Exception ex) { try { File.Delete(tmp); } catch { } Status = "PresentMon download failed: " + ex.Message; return false; }
                if (!Elevate.Sha256Matches(tmp, PmSha256)) {
                    try { File.Delete(tmp); } catch { }
                    Status = "PresentMon download didn't match its checksum"; return false;
                }
                try { File.Move(tmp, p); }   // only a verified file ever becomes PresentMon.exe
                catch (Exception ex) { try { File.Delete(tmp); } catch { } Status = "Couldn't install PresentMon: " + ex.Message; return false; }
                DropLegacyPm(p);
                return true;
            }
        }

        // PresentMon produces NO stdout when our process has no console (a GUI app), so we run it via `cmd ... > file`
        // (cmd gives it a console) and tail the file. That file is UTF-16LE, so the reader decodes accordingly.
        // Runs with StarMaster's own rights (elevated since v93 -> the ETW privilege comes with it).
        // v76: captures EVERY process (it used to pass --process_name StarCitizen.exe, so no other game ever showed
        // an FPS) and the reader reports whichever one is in the foreground - so it works for any game.
        public static void Start() {
            if (Seam.Headless) return;
            KillProc();        // kill any orphaned PresentMon so only ours runs
            CleanOldCsvs();    // drop stale capture files
            // failed (offline, bad copy): restart the 15 s self-heal clock so MonTick retries at most every 15 s
            if (!EnsurePm()) { lastActiveTick = Environment.TickCount; return; }
            gotFrames = false; fps = 0; TargetName = ""; targetPid = 0;
            lastActiveTick = Environment.TickCount;   // grace period: a just-started capture isn't "stalled" yet
            Status = "Waiting for frames...";
            try {
                csvPath = Path.Combine(Path.GetTempPath(), "StarMaster-fps-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".csv");
                string pmArgs = "--stop_existing_session --session_name StarMasterFPS --no_console_stats --v1_metrics --exclude dwm.exe --output_stdout";
                // full System32 path + the PresentMon folder as working dir: a bare "cmd.exe" is searched for in the
                // app's own (user-writable) folder first, and this process may be elevated
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
                psi.WorkingDirectory = Path.GetDirectoryName(PmPath());
                psi.Arguments = "/c \"\"" + PmPath() + "\" " + pmArgs + " > \"" + csvPath + "\"\"";
                psi.UseShellExecute = true; psi.CreateNoWindow = true; psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
                System.Diagnostics.Process.Start(psi);
                running = true;
                if (reader == null || !reader.IsAlive) { reader = new System.Threading.Thread(ReadLoop); reader.IsBackground = true; reader.Start(); }
            } catch (Exception ex) { Status = "FPS start failed: " + ex.Message; running = false; }
        }

        public static void Stop() { if (Seam.Headless) return; running = false; fps = 0; gotFrames = false; Status = ""; csvPath = null; KillProc(); EndSession(); }
        // Killing PresentMon leaves its ETW session running, and orphaned sessions eat the graphics providers'
        // limited session slots - enough of them and NO capture (ours or another tool's) gets frames. So end it.
        static void EndSession() {
            try {
                // same rule as Start: only ever run the pinned build (and never wait on pmLock here - this is the UI thread)
                if (!Elevate.Sha256Matches(PmPath(), PmSha256)) return;
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(PmPath(), "--terminate_existing_session --session_name StarMasterFPS");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)) p.WaitForExit(3000);
            } catch { }
        }
        // Only OUR copy (matched by path). Now that StarMaster runs elevated it could kill another tool's elevated
        // PresentMon too (DeviceMaster runs one under its own session name) - so match the exe, not the name.
        static void KillProc() {
            string mine = PmPath(), legacy = LegacyPmPath();   // also v100's per-user copy, which ran elevated
            try {
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("PresentMon")) {
                    try {
                        string fn = null; try { fn = p.MainModule.FileName; } catch { }
                        if (fn == null) continue;
                        fn = Path.GetFullPath(fn);
                        if (!string.Equals(fn, mine, StringComparison.OrdinalIgnoreCase) && !string.Equals(fn, legacy, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!p.HasExited) { p.Kill(); p.WaitForExit(1500); }
                    } catch { } finally { p.Dispose(); }
                }
            } catch { }
        }
        static void CleanOldCsvs() {
            try { foreach (string f in Directory.GetFiles(Path.GetTempPath(), "StarMaster-fps-*.csv")) { try { File.Delete(f); } catch { } } } catch { }
        }

        // single reader: follows csvPath (resets on switch) and tails the file, decoding UTF-16LE (PresentMon/cmd's encoding) or UTF-8
        static void ReadLoop() {
            string cur = null; long pos = 0; int msCol = -1, appCol = -1, pidCol = -1, scCol = -1; string lineLeft = "";
            Dictionary<string, Chain> chains = new Dictionary<string, Chain>();
            int self = 0; try { self = System.Diagnostics.Process.GetCurrentProcess().Id; } catch { }
            bool utf16 = false, encChecked = false; byte[] carry = new byte[0];
            while (running) {
                try {
                    string pth = csvPath;
                    if (pth != cur) { cur = pth; pos = 0; msCol = appCol = pidCol = scCol = -1; lineLeft = ""; chains.Clear(); carry = new byte[0]; utf16 = false; encChecked = false; }
                    if (cur != null && File.Exists(cur)) {
                        using (FileStream fs = new FileStream(cur, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                            if (fs.Length > pos) {
                                fs.Seek(pos, SeekOrigin.Begin);
                                byte[] nb = new byte[fs.Length - pos]; int read = fs.Read(nb, 0, nb.Length); pos += read;
                                byte[] all = new byte[carry.Length + read];
                                Array.Copy(carry, 0, all, 0, carry.Length); Array.Copy(nb, 0, all, carry.Length, read);
                                if (!encChecked) { encChecked = true; utf16 = all.Length >= 2 && all[0] == 0xFF && all[1] == 0xFE; }
                                string chunk;
                                if (utf16) { int usable = all.Length - (all.Length % 2); chunk = System.Text.Encoding.Unicode.GetString(all, 0, usable); int rem = all.Length - usable; carry = new byte[rem]; if (rem > 0) Array.Copy(all, usable, carry, 0, rem); }
                                else { chunk = System.Text.Encoding.UTF8.GetString(all); carry = new byte[0]; }
                                if (chunk.Length > 0 && chunk[0] == '﻿') chunk = chunk.Substring(1);   // drop BOM
                                string[] lines = (lineLeft + chunk).Split('\n');
                                for (int i = 0; i < lines.Length - 1; i++) {
                                    string line = lines[i].TrimEnd('\r'); if (line.Length == 0) continue;
                                    if (msCol < 0) {
                                        if (line.IndexOf(MsCol, StringComparison.OrdinalIgnoreCase) >= 0) {
                                            string[] h = line.Split(',');
                                            for (int j = 0; j < h.Length; j++) {
                                                string hn = h[j].Trim();
                                                if (hn.Equals(MsCol, StringComparison.OrdinalIgnoreCase)) msCol = j;
                                                else if (hn.Equals("Application", StringComparison.OrdinalIgnoreCase)) appCol = j;
                                                else if (hn.Equals("ProcessID", StringComparison.OrdinalIgnoreCase)) pidCol = j;
                                                else if (hn.Equals("SwapChainAddress", StringComparison.OrdinalIgnoreCase)) scCol = j;
                                            }
                                        }
                                        continue;
                                    }
                                    string[] f = line.Split(','); double ms; int pid = 0;
                                    if (msCol < f.Length && double.TryParse(f[msCol], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out ms) && ms > 0.0001) {
                                        int now = Environment.TickCount;
                                        lastActiveTick = now;   // the capture itself is alive (any process counts)
                                        if (pidCol < 0 || pidCol >= f.Length || !int.TryParse(f[pidCol], out pid) || pid <= 0 || pid == self) continue;
                                        string key = pid + "|" + (scCol >= 0 && scCol < f.Length ? f[scCol] : "");
                                        Chain c;
                                        if (!chains.TryGetValue(key, out c)) { c = new Chain(); c.Pid = pid; c.App = appCol >= 0 && appCol < f.Length ? f[appCol] : ""; chains[key] = c; }
                                        // Average over a fixed ONE-SECOND window, not a fixed frame count (v73).
                                        // The old 60-frame window stretched to 2s at 30fps and shrank to 0.3s at
                                        // 200fps - over-smoothed exactly when a dip mattered, jittery when it
                                        // didn't. By time, the number means what everyone reads it as: frames
                                        // presented in the last second.
                                        c.Win.Enqueue(ms); c.WinMs += ms;
                                        while (c.Win.Count > 1 && c.WinMs - c.Win.Peek() >= 1000.0) c.WinMs -= c.Win.Dequeue();
                                        if (c.WinMs > 0) c.Fps = (int)(1000.0 * c.Win.Count / c.WinMs + 0.5);
                                        c.LastTick = now;
                                    }
                                }
                                lineLeft = lines[lines.Length - 1];
                            }
                        }
                    }
                    PickTarget(chains);
                } catch { }
                System.Threading.Thread.Sleep(250);
            }
        }

        // Which process's FPS to show: the FOREGROUND one if it's presenting; otherwise keep the last game we
        // measured while it's still presenting (so a quick Alt-Tab doesn't blank it). A process with several
        // swap chains reports its busiest one. Nothing fresh => leave it; Stale turns the number into "--".
        static void PickTarget(Dictionary<string, Chain> chains) {
            int now = Environment.TickCount, fg = Native.ActivePid();
            Chain best = null, bestPrev = null, bestSc = null; List<string> dead = null;
            foreach (KeyValuePair<string, Chain> kv in chains) {
                Chain c = kv.Value; int age = unchecked(now - c.LastTick);
                if (age > 30000) { if (dead == null) dead = new List<string>(); dead.Add(kv.Key); continue; }
                if (age > StaleMs) continue;
                if (c.Pid == fg && (best == null || c.Fps > best.Fps)) best = c;
                if (c.Pid == targetPid && (bestPrev == null || c.Fps > bestPrev.Fps)) bestPrev = c;
                if (string.Equals(c.App, "StarCitizen.exe", StringComparison.OrdinalIgnoreCase) && (bestSc == null || c.Fps > bestSc.Fps)) bestSc = c;
            }
            if (dead != null) foreach (string k in dead) chains.Remove(k);
            // v88/v90: nothing presenting in front (e.g. StarMaster itself is the active window) -> Star Citizen
            // wins if it's presenting, ahead of whatever app was last in front (that once reported "1 FPS
            // (DeviceMaster.exe)" while you looked at StarMaster). Then the previous target as before.
            if (best == null) best = bestSc;
            if (best == null) best = bestPrev;
            if (best == null) return;
            targetPid = best.Pid; TargetName = best.App; fps = best.Fps;
            gotFrames = true; lastFrameTick = best.LastTick; Status = "running";
        }
    }

    // ===== colour themes (v91) + widgets =====
    // Every themed colour is ONE shared, unfrozen brush; elements hold a reference to it, so ApplyTheme only has to
    // change each brush's Color and the whole window repaints live - no rebuild. Semantic colours (status / load
    // tiers / overlay white / brand colours) are frozen and identical in every theme.
    public class Theme {
        public string Name; public string Bg, Card, Card2, Line, Line2, Text, Dim, Faint, Accent, Accent2, Ink, Inset, GradA, GradB;
        public string LogoA, LogoB;   // the logo tile's diagonal gradient (v92); the star is Ink
        public Theme(string name, string bg, string card, string card2, string line, string line2, string text, string dim, string faint, string accent, string accent2, string ink, string inset, string gradA, string gradB) {
            Name = name; Bg = bg; Card = card; Card2 = card2; Line = line; Line2 = line2; Text = text; Dim = dim; Faint = faint; Accent = accent; Accent2 = accent2; Ink = ink; Inset = inset; GradA = gradA; GradB = gradB;
        }
        public Theme Logo(string a, string b) { LogoA = a; LogoB = b; return this; }
        // v200: for the binding editor page, which wears the same colours. Names and hex values are ours: nothing to escape.
        public string Json() {
            string[] k = { "name", "bg", "card", "card2", "line", "line2", "text", "dim", "faint", "accent", "accent2", "ink", "inset", "gradA", "gradB" };
            string[] v = { Name, Bg, Card, Card2, Line, Line2, Text, Dim, Faint, Accent, Accent2, Ink, Inset, GradA, GradB };
            StringBuilder sb = new StringBuilder("{");
            for (int i = 0; i < k.Length; i++) sb.Append(i > 0 ? "," : "").Append('"').Append(k[i]).Append("\":\"").Append(v[i]).Append('"');
            return sb.Append('}').ToString();
        }
    }
    static class Ui {
        public static SolidColorBrush B(string hex) { SolidColorBrush b = new SolidColorBrush(C(hex)); b.Freeze(); return b; }
        public static SolidColorBrush B2(string hex) { hex = hex.TrimStart('#'); SolidColorBrush b = new SolidColorBrush(Color.FromArgb(Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16), Convert.ToByte(hex.Substring(6, 2), 16))); b.Freeze(); return b; }
        public static Color C(string hex) { hex = hex.TrimStart('#'); return Color.FromRgb(Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16)); }
        static Color Mix(Color a, Color b, double t) { return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t)); }
        static SolidColorBrush M() { return new SolidColorBrush(); }   // mutable - recoloured by ApplyTheme

        // fixed (semantic) colours
        public static readonly SolidColorBrush Warn = B("#ffd34d"), HotO = B("#ff9a3d"), Crit = B("#ff5d5d"), White = B("#ffffff");   // overlay load tiers + overlay text
        public static readonly SolidColorBrush Good = B("#6fdc8c"), Danger = B("#2e1519"), DangerFg = B("#ff8f80");
        public static Brush Load(double p) { if (p >= 95) return Crit; if (p >= 90) return HotO; if (p >= 85) return Warn; return White; }   // usage/mem %: white <85 -> yellow 85 -> orange 90 -> red 95
        public static Brush LoadT(double t) { if (t >= 95) return Crit; if (t >= 88) return HotO; if (t >= 80) return Warn; return White; }   // temperature: white <80 -> yellow 80 -> orange 88 -> red 95

        // themed colours (live)
        public static readonly SolidColorBrush Bg = M(), Card = M(), Card2 = M(), Line = M(), Line2 = M(), Text = M(), Dim = M(), Faint = M(),
            Accent = M(), Accent2 = M(), Ink = M(), Inset = M(),
            Bone = M(), Mauve = M(),                       // logo ring + brackets
            TitleBg = M(), IconBg = M(), Hover = M(), Knob = M();   // title bar, card icon tiles, dropdown hover, toggle/slider knobs
        static readonly LinearGradientBrush grad = new LinearGradientBrush(Colors.White, Colors.White, 0);
        public static readonly LinearGradientBrush WinBg = new LinearGradientBrush(Colors.Black, Colors.Black, 90);
        public static readonly LinearGradientBrush LogoGrad = new LinearGradientBrush(Colors.White, Colors.White, new Point(0, 0), new Point(1, 1));
        public static LinearGradientBrush AccentGrad() { return grad; }   // shared, so buttons/toggles follow the theme too
        public static readonly FontFamily Font = new FontFamily("Segoe UI"), Mono = new FontFamily("Consolas");

        public static readonly Theme[] Themes = {
            //          name             bg         card       card2      line       line2      text       dim        faint      accent     accent2    ink        inset      gradA      gradB
            new Theme("Orchid",        "#110d13", "#19141c", "#211a25", "#2c2331", "#3d3245", "#efe6f0", "#a597ad", "#6e6377", "#e47ad0", "#f2b3e6", "#1c0f1b", "#140f17", "#ec8ada", "#d268c0").Logo("#ff9fd8", "#9b7bff"),
            new Theme("Ultraviolet",   "#0e0c17", "#16131f", "#1e1a29", "#2a2440", "#3a3354", "#ece8f6", "#9a93ad", "#645d78", "#a98bff", "#ff8fc7", "#120d22", "#120f1b", "#b69cff", "#9a72ff").Logo("#c9b2ff", "#7f5cff"),
            new Theme("Hot Magenta",   "#0f0f11", "#17171a", "#1f1f23", "#2a2a30", "#3a3a42", "#f1edf0", "#98939b", "#636068", "#ff3d8b", "#ffc2d9", "#1a0a12", "#121214", "#ff5c9d", "#f02a7c").Logo("#ff8ab8", "#d81f6a"),
            new Theme("Rose Steel",    "#111215", "#181a1e", "#202227", "#2a2d33", "#3a3d45", "#e9e8ec", "#959399", "#64636a", "#f2779a", "#c9b8d6", "#1c0e13", "#141518", "#f689a8", "#e2668a").Logo("#f9a7bd", "#b79ccf"),
            new Theme("Dusk",          "#140d14", "#1c131c", "#241926", "#33243a", "#45324a", "#f3e8ef", "#a5929f", "#6f5f6c", "#ff8fb0", "#ffb59c", "#1f0f15", "#170f17", "#ffa0bd", "#ff829f").Logo("#ffb3c8", "#ff9b7a"),
            new Theme("Quantum Amber", "#0e0f11", "#16181b", "#1d2024", "#2b2f34", "#3b4047", "#ece6da", "#968f82", "#5f5a51", "#ffb547", "#ffd59a", "#1a1206", "#121316", "#ffc463", "#f0a032").Logo("#ffd27a", "#f08a24"),
            new Theme("Polaris",       "#0a1018", "#111a26", "#172232", "#223146", "#2f4360", "#e4eef7", "#8798ab", "#566679", "#7cc8f0", "#bfe6fa", "#06121c", "#0d1520", "#93d3f4", "#5fb6e6").Logo("#b4e4fa", "#4f9fe0"),
            new Theme("Aurora",        "#0b0e16", "#141a2b", "#171d33", "#232a45", "#323c5e", "#e6ecfb", "#94a0c2", "#646f93", "#79b0ff", "#a9c8ff", "#0a1228", "#0f1322", "#22d3ee", "#a855f7").Logo("#22d3ee", "#a855f7"),
        };
        public static Theme Current = Themes[0];
        public static Theme FindTheme(string name) { foreach (Theme t in Themes) if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) return t; return Themes[0]; }
        static Ui() { ApplyTheme(Themes[0]); }
        public static void ApplyTheme(Theme t) {
            Current = t;
            Color bg = C(t.Bg), card2 = C(t.Card2), accent = C(t.Accent), dim = C(t.Dim), faint = C(t.Faint), text = C(t.Text);
            Bg.Color = bg; Card.Color = C(t.Card); Card2.Color = card2; Line.Color = C(t.Line); Line2.Color = C(t.Line2);
            Text.Color = text; Dim.Color = dim; Faint.Color = faint; Accent.Color = accent; Accent2.Color = C(t.Accent2); Ink.Color = C(t.Ink); Inset.Color = C(t.Inset);
            Bone.Color = text; Mauve.Color = Mix(dim, faint, 0.45); Knob.Color = text;
            TitleBg.Color = Mix(bg, Colors.Black, 0.3); IconBg.Color = Mix(card2, accent, 0.08); Hover.Color = Mix(card2, accent, 0.13);
            grad.GradientStops[0].Color = C(t.GradA); grad.GradientStops[1].Color = C(t.GradB);
            LogoGrad.GradientStops[0].Color = C(t.LogoA ?? t.GradA); LogoGrad.GradientStops[1].Color = C(t.LogoB ?? t.GradB);
            WinBg.GradientStops[0].Color = Mix(bg, C(t.Card), 0.45); WinBg.GradientStops[1].Color = Mix(bg, Colors.Black, 0.15);
        }
    }

    // small modal to add / edit a keystroke
    public partial class MainWindow : Window {
        public const string Version = "228";
        public const string VersionDate = "2026-12-25";   // bump alongside Version at release time
        static string DefaultScRoot { get { return Seam.Headless ? Path.Combine(Seam.Dir, "sc") : @"C:\Program Files\Roberts Space Industries\StarCitizen"; } }
        string cfgPath; int[] CurrentVer;

        // keep-alive
        List<Cmd> commands = new List<Cmd>();
        StackPanel cmdPanel; TextBlock statusText; Border statusDot; Border startBtn; TextBlock startLbl;
        bool running = false, focusGuard = true, autostart = false, startMinimized = false; TextBox winTitleBox;
        // the state to show the window in when it's surfaced from the tray (Maximised by default, v59); tracks a user restore-down so it isn't lost across a tray cycle
        WindowState shownState = WindowState.Maximized;
        readonly int launchTick = Environment.TickCount;   // when this instance came up; a duplicate launch that pokes us within the startup grace window is a boot double-start, not a deliberate re-run (v68)
        const int StartupGraceMs = 5000;
        DispatcherTimer timer;
        // backup
        volatile string bindBackupDir;   // v205: where binds and settings backups go; null = the default (BindBackups)
        volatile string scRootNow; TextBox scRoot; Dropdown bkChannel, cpFrom, cpTo; bool wUser = true, wLoc = true, wCfg = true; StackPanel bkChips; TextBlock bkStatus;   // scRoot: shared SC-folder field, lives on the Settings screen
        // shader cache
        TextBlock shaderStatus, shaderSizeTxt, shaderRunNote, pageFileTxt; Dropdown pfDrop; Border pfSetBtn; Border shaderClrBtn; bool shaderBtnEnabled = true, shaderSizing = false, shaderSized = false; int shaderTick = 100;
        // VFX texture-streaming CVars (section in the Shader Cache card; merged into the selected channel's user.cfg)
        Dropdown cvChannel, cvMips; string[] cvMipChoices; bool cvPreload = false; Action<bool> setCvPreloadVisual; TextBlock cvCurrent; Border cvApplyBtn; bool cvBtnEnabled = true;
        CVarDef cvMipsDef, cvPreDef;      // catalog entries looked up by name once (no magic indices)
        bool cvDirty = false;             // user changed mips/pre-load but hasn't applied - CvRefresh leaves the controls alone so a background refresh can't silently revert the edits
        // system monitor (control card + the over-the-game OSD overlay)
        DispatcherTimer monTimer;
        StatTile[] statTiles;   // v87: the 9 overlay stats, each with its live value + source + status colour (replaced the 4 preview bars)
        MonWindow monWin; bool monOverlayOn = true, monLocked = false, monActiveOnly = false; double monOvX = 60, monOvY = 60;
        int monOvAlpha = 85, monTextAlpha = 100; string monOvColor = "000000";   // box + text opacity (0-100) + box colour
        bool monColors = true;   // overlay colours: brand names + load tiers; off = all white
        bool monNameOvr = false; string monCpuName = "", monGpuName = "";   // optional custom CPU/GPU display names
        string monCpuNameCol = "e6ecfb", monGpuNameCol = "e6ecfb";   // override name colours (default white)
        TextBox monCpuNameBox, monGpuNameBox;
        bool monFpsOn = true;
        // CPU sensors (v93: LibreHardwareMonitor, replaced HWiNFO); since v94 their status lives in the stat tiles
        bool sensorSetupBusy; int cpuTempNow = -1; int senTick = 99; bool pawnIoNow;
        // overlay show/hide global hotkey (RegisterHotKey - works while SC has focus; no injection, EAC-safe)
        bool monHotkeyOn = true; string monHotkey = "Right";
        Dropdown monHotkeyDrop; Action<bool> setOverlayToggleVisual;   // setter keeps the "Show Overlay" switch in sync when the hotkey flips it
        IntPtr hotkeyHwnd = IntPtr.Zero;
        const int HotkeyId = 0xB001;
        // HotkeyKeys = the stored names (config + Vk.Map); HotkeyChoices = what the dropdowns show (v117: "Right Arrow",
        // worded like the Visor HUD key picker so the two keybinds read the same)
        static readonly string[] HotkeyKeys = { "Right", "Left", "Up", "Down", "Insert", "Delete", "Home", "End", "PageUp", "PageDown", "ScrollLock", "Pause", "F6", "F7", "F8", "F9", "F10", "F11", "F12" };
        static readonly string[] HotkeyChoices = { "Right Arrow", "Left Arrow", "Up Arrow", "Down Arrow", "Insert", "Delete", "Home", "End", "Page Up", "Page Down", "Scroll Lock", "Pause", "F6", "F7", "F8", "F9", "F10", "F11", "F12" };
        static string HkLabel(string key) { for (int i = 0; i < HotkeyKeys.Length; i++) if (string.Equals(HotkeyKeys[i], key, StringComparison.OrdinalIgnoreCase)) return HotkeyChoices[i]; return key; }
        static string HkKey(string label) { int i = Array.IndexOf(HotkeyChoices, label); return i >= 0 ? HotkeyKeys[i] : label; }
        // starstrings
        Dropdown ssChannel; TextBlock ssInstalled, ssLatest, ssStatus, ssRunNote; Border ssDot, ssUpdateBtn, ssBadgePill; TextBlock ssUpdateLbl; bool ssBtnEnabled = true;
        StarStrings.Info ssLatestInfo; string ssInstalledBuild = "", ssRootCfg = "", ssChannelCfg = "";
        // tray
        System.Windows.Forms.NotifyIcon trayIcon; bool exiting = false;
        // single-instance: a second launch signals this handle to surface the existing window
        System.Threading.EventWaitHandle singleInstanceEvent;
        // header update button (its own label doubles as the status)
        Border updBtn; TextBlock updBtnLbl; DispatcherTimer updRevertTimer; DispatcherTimer updCheckTimer;
        DateTime lastUpdateCheck = DateTime.MinValue;   // throttles the automatic launch check (persisted in config)
        // hands-off update status line in the header top row (updates install themselves - no prompt)
        StackPanel updateNotice; TextBlock updateNoticeText;
        bool updating = false;            // a silent update is already in flight - don't start another
        Updater.Info portableUpdate;      // set when a portable copy finds an update: the header button opens the Releases page instead
        // in-app modal overlay - the ONLY way to show dialogs/messages (no OS popups anywhere)
        Grid overlayHost; Border overlayCard;

        public MainWindow() {
            cfgPath = Path.Combine(DataDir(), "config.txt");
            CurrentVer = WholeVersion.Parse(Version);
            bool firstRun = !File.Exists(cfgPath);   // decided before anything can write it
            LoadConfig();
            BindBackups.Root = delegate { return bindBackupDir; };   // before the screens are built: the Bindings tab shows this folder
            // v214: a new install starts with everything on; an existing config.txt is never changed. Only for the installed copy,
            // so a loose or test copy can't add itself to Windows' start-up or write to the game's folder.
            if (firstRun && RunningFromInstallDir()) { startMinimized = true; SetStartWithWindows(true); telAuto = true; Loaded += delegate { SaveConfig(); }; }
            // v102: one-time move of everyone's overlay show/hide hotkey to the default, Right Arrow (owner request), so it
            // can never clash with the Visor HUD toggle on Left Arrow. Later changes in the card are kept.
            if (!migrHotkeyRight) { monHotkey = "Right"; monHotkeyOn = true; migrHotkeyRight = true; Loaded += delegate { SaveConfig(); }; }

            Title = "StarMaster v" + Version;
            // never scrolls: the window resizes to fit and clamps at a minimum that keeps everything visible.
            // WIDE not tall (3-column layout) + capped to the screen work area so the title bar can never end up off-screen.
            Width = 1580; Height = 1000; MinWidth = 1340; MinHeight = 940;
            MaxWidth = SystemParameters.WorkArea.Width; MaxHeight = SystemParameters.WorkArea.Height;
            WindowState = WindowState.Maximized;   // open fullscreen (maximised) by default; the Width/Height above are the restore-down size
            WindowStartupLocation = WindowStartupLocation.CenterScreen; FontFamily = Ui.Font;
            // Crisp text: WPF defaults to TextFormattingMode.Ideal (sub-pixel glyph positioning, looks soft for small
            // static UI text). Display mode snaps glyphs to the pixel grid; ClearType + layout rounding keep everything
            // on whole device pixels. These are inherited attached properties, so every child TextBlock picks them up.
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            UseLayoutRounding = true;
            Background = Ui.WinBg;   // themed (v91)

            Grid root = new Grid { Margin = new Thickness(22, 12, 22, 22) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(Header());
            // the screens share the space under the header (tabs in the header)
            Grid screens = new Grid { Margin = new Thickness(0, 12, 0, 0) }; Grid.SetRow(screens, 1); root.Children.Add(screens);
            setView = SettingsScreen(); screens.Children.Add(setView);   // first: the other screens read the SC folder from it
            dashView = (FrameworkElement)Cards(); screens.Children.Add(dashView);
            ovView = OverlayScreen(); screens.Children.Add(ovView);
            screens.Children.Add(GameSettingsScreen());
            Grid shell = new Grid(); shell.Children.Add(root); shell.Children.Add(BuildOverlay());
            // v82: our own dark title bar (WindowChrome) instead of the native one - the native caption put the
            // icon ~3 px from the screen edge when maximised and couldn't be styled. Windows still does the
            // dragging, double-click maximise, Aero-snap, resize borders and the Alt+Space system menu.
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome {
                CaptionHeight = TitleBarH, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            frame = new Grid();
            frame.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarH) });
            frame.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            frame.Children.Add(TitleBar());
            Grid.SetRow(shell, 1); frame.Children.Add(shell);
            frameBorder = new Border { Child = frame, BorderBrush = Ui.Line2 };
            Content = frameBorder;
            StateChanged += delegate { FitFrame(); }; SizeChanged += delegate { FitFrame(); }; LocationChanged += delegate { FitFrame(); };
            Activated += delegate { if (titleText != null) titleText.Foreground = Ui.Dim; };
            Deactivated += delegate { if (titleText != null) titleText.Foreground = Ui.Faint; };

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; timer.Tick += Tick;
            if (!Seam.Headless) System.Threading.ThreadPool.QueueUserWorkItem(delegate { SysMon.Init(); if (Elevate.IsAdmin()) InitCpuSensors(); });   // NVML init is slow - do it off the UI thread (LibreHardwareMonitor only reads when elevated)
            // Normal priority, NOT DispatcherTimer's Background default (v73): a Background tick is only
            // delivered once nothing else is queued, so the overlay skipped seconds and looked frozen exactly
            // when it needed to be right - the machine flat out under a game.
            monTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) }; monTimer.Tick += MonTick; if (!Seam.Headless) monTimer.Start();
            // Re-check for updates hourly while we're running (v74). The launch check alone wasn't enough:
            // StarMaster starts with Windows and then sits in the tray for as long as the machine is up, so
            // on a PC that isn't rebooted it would never look again. CheckUpdate(true) already carries the
            // 5-minute throttle and the `updating` re-entrancy guard, so this needs no guards of its own.
            // Normal priority for the same reason as monTimer - a Background tick can be starved for hours
            // under sustained load, which is exactly the machine that would be left un-updated.
            updCheckTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMinutes(15) };   // v112: was hourly (owner: get updates sooner); 4 checks/hour is well inside GitHub's 60/hour anonymous limit
            updCheckTimer.Tick += delegate { CheckUpdate(true); }; if (!Seam.Headless) updCheckTimer.Start();
            // v112: a request from this PC (http://127.0.0.1:8420/api/update) checks for an update right away - used after a release
            SecondScreen.UpdateRequested = delegate { Dispatcher.BeginInvoke(new Action(delegate { CheckUpdate(false); })); };
            SecondScreen.InitLayouts(Path.Combine(DataDir(), "screens.json"));   // v171: Screen Designer layouts
            SecondScreen.Press = ScreenPress; SecondScreen.Keys = ScreenKeys; SecondScreen.Names = ScreenNames; SecondScreen.Theme = delegate { return Ui.Current.Json(); };   // v119: the second screen's Controls buttons
            // The binding editor at /binds. It reads the shared SC-folder field live rather than
            // caching it, so changing the field in the UI changes where the editor deploys to.
            // HomeRoot/ICloudRoot are left unset: the profile and page live in StarMaster's own
            // Documents\StarMaster\Bindings (v198), and iCloud uses BindsServer's default path.
            BindsServer.ScRoot = delegate { return scRootNow; }; BindTools.ScRoot = BindsServer.ScRoot;   // asked for on the web server's threads, which can't read a TextBox
            // listen for a second launch wanting to bring us forward (e.g. user re-runs while we're in the tray)
            if (!Seam.Headless) try {
                singleInstanceEvent = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, App.ActivateEvent);
                System.Threading.ThreadPool.RegisterWaitForSingleObject(singleInstanceEvent, delegate { Dispatcher.BeginInvoke(new Action(delegate {
                    // Ignore activation pokes fired in the first few seconds after our own launch. At boot a
                    // second startup entry (e.g. a stale Startup-folder shortcut, or Windows "restart apps"
                    // relaunching us) can start a duplicate that would otherwise yank a start-minimised window
                    // out of the tray. A deliberate user re-run happens long after startup, so it still surfaces.
                    if (unchecked(Environment.TickCount - launchTick) < StartupGraceMs) return;
                    Restore();
                })); }, null, -1, false);
            } catch { }
            if (!Seam.Headless) BuildTray();
            RefreshAppIcons();   // themed taskbar + tray icons (v91)
            Closing += OnClosing;
            Loaded += delegate { CheckUpdate(true); SSCheck(false); if (overrides.Count > 0) RunOverrides(null); };   // re-assert name overrides (no write if the file already has them)
            // launch straight to the tray: the user setting, or the installer's --minimized relaunch after a
            // silent auto-update - but a TRUE first run (no config yet) always shows the window.
            // Open MINIMISED (not the Maximised set above): Application.Run() calls Show(), and a minimised +
            // off-taskbar + Hidden window never paints, so there's no maximised flash before Loaded->Hide() runs
            // (the flash could linger under post-update AV/disk load). Restore() puts it back in shownState (Maximised).
            if ((startMinimized || App.MinimizedArg) && !firstRun) { WindowState = WindowState.Minimized; ShowInTaskbar = false; Visibility = Visibility.Hidden; Loaded += delegate { Hide(); }; }
            if (autostart) ToggleRun();
            Loaded += delegate { ApplyOverlay(); };   // restore the over-the-game overlay if it was on last session (but ApplyOverlay keeps it off the desktop when we launch straight to the tray with no game running)
            if (monFpsOn) Loaded += delegate { System.Threading.ThreadPool.QueueUserWorkItem(delegate { FpsMon.Start(); }); };   // FPS defaults on
        }

        // The Max clamps are in WPF units, whose meaning changes with the DPI - and under PerMonitorV2 (v72)
        // the DPI really can change under us: a logon-time launch can start at 96 and be corrected to the
        // screen's real 192 a moment later. Re-read the work area so that correction can't leave the window
        // clamped to a stale (2x too large) size with its title bar off-screen.
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) {
            base.OnDpiChanged(oldDpi, newDpi);
            MaxWidth = SystemParameters.WorkArea.Width; MaxHeight = SystemParameters.WorkArea.Height;
            RefreshAppIcons();   // tray icon size follows the real DPI too
        }

        // ---------- the StarMaster mark (v90 "Star lock"): targeting brackets, a ring, and a concave four-point star ----------
        // Same geometry as Make-Icon.ps1 (64-unit design space), so the window, tray and taskbar icons all match.
        static FrameworkElement LogoMark(double size) {
            // v92 "H3": a rounded-square tile in the theme's logo gradient with one dark concave star - chosen because the
            // v90 Star lock turned to mush at taskbar/tray size. Same geometry as Make-Icon.ps1.
            Canvas c = new Canvas { Width = 64, Height = 64 };
            Rectangle tile = new Rectangle { Width = 60, Height = 60, RadiusX = 14, RadiusY = 14, Fill = Ui.LogoGrad };
            Canvas.SetLeft(tile, 2); Canvas.SetTop(tile, 2); c.Children.Add(tile);
            c.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M32 7Q36.5 27.5 57 32Q36.5 36.5 32 57Q27.5 36.5 7 32Q27.5 27.5 32 7Z"), Fill = Ui.Ink });
            return new Viewbox { Width = size, Height = size, Child = c, Stretch = Stretch.Uniform };
        }
        // Tray + taskbar (v92): the mark is already a self-contained tile, so both just render it.
        static FrameworkElement TrayMark() { return LogoMark(64); }
        static FrameworkElement AppTile() { return LogoMark(64); }        static System.Windows.Media.Imaging.BitmapSource RenderMark(FrameworkElement el, int px) {
            el.Measure(new Size(64, 64)); el.Arrange(new Rect(0, 0, 64, 64)); el.UpdateLayout();
            double dpi = 96.0 * px / 64.0;
            System.Windows.Media.Imaging.RenderTargetBitmap rt = new System.Windows.Media.Imaging.RenderTargetBitmap(px, px, dpi, dpi, PixelFormats.Pbgra32);
            rt.Render(el); rt.Freeze(); return rt;
        }
        // The binding editor's window (v212): two joysticks on the same tile. Same geometry as the icon in web\editor.html.
        static FrameworkElement EditorMark() {
            Canvas c = new Canvas { Width = 64, Height = 64 };
            c.Children.Add(new Rectangle { Width = 64, Height = 64, RadiusX = 14, RadiusY = 14, Fill = Ui.LogoGrad });
            foreach (double x in new double[] { 17, 47 }) {
                Rectangle foot = new Rectangle { Width = 26, Height = 9, RadiusX = 4, RadiusY = 4, Fill = Ui.Ink }; Canvas.SetLeft(foot, x - 13); Canvas.SetTop(foot, 47); c.Children.Add(foot);
                Rectangle rod = new Rectangle { Width = 5.6, Height = 24, Fill = Ui.Ink }; Canvas.SetLeft(rod, x - 2.8); Canvas.SetTop(rod, 24); c.Children.Add(rod);
                Ellipse ball = new Ellipse { Width = 20, Height = 20, Fill = Ui.Ink }; Canvas.SetLeft(ball, x - 10); Canvas.SetTop(ball, 7.5); c.Children.Add(ball);
                Ellipse shine = new Ellipse { Width = 5.6, Height = 5.6, Fill = Ui.LogoGrad }; Canvas.SetLeft(shine, x - 5.8); Canvas.SetTop(shine, 11.7); c.Children.Add(shine);
            }
            return new Viewbox { Width = 64, Height = 64, Child = c, Stretch = Stretch.Uniform };
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
        static IntPtr edBig = IntPtr.Zero, edSmall = IntPtr.Zero;
        // Edge / Chrome give an app window the page's 32-pixel icon, which the taskbar blows up. So put a sharp one on the window
        // ourselves, again whenever the browser has put its own back (a reload).
        static void DressEditor() {
            if (Seam.Headless) return;
            IntPtr w = IntPtr.Zero, was; const uint WM_GETICON = 0x7F, WM_SETICON = 0x80, ABORTIFHUNG = 2;
            while ((w = FindWindowEx(IntPtr.Zero, w, "Chrome_WidgetWin_1", "StarMaster bindings")) != IntPtr.Zero) {
                if (edBig == IntPtr.Zero) { edBig = HIcon(EditorMark(), 96); edSmall = HIcon(EditorMark(), Math.Max(16, (int)Math.Round(16 * MonitorScale(false)))); }
                if (SendMessageTimeout(w, WM_GETICON, (IntPtr)1, IntPtr.Zero, ABORTIFHUNG, 100, out was) == IntPtr.Zero || was == edBig) continue;
                SendMessageTimeout(w, WM_SETICON, (IntPtr)1, edBig, ABORTIFHUNG, 100, out was); SendMessageTimeout(w, WM_SETICON, IntPtr.Zero, edSmall, ABORTIFHUNG, 100, out was);
            }
        }
        static IntPtr HIcon(FrameworkElement el, int px) {
            System.Windows.Media.Imaging.PngBitmapEncoder enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(RenderMark(el, px)));
            using (MemoryStream ms = new MemoryStream()) { enc.Save(ms); ms.Position = 0; using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(ms)) return bmp.GetHicon(); }
        }
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PT p, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dx, out uint dy);
        [DllImport("user32.dll")] static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilter(uint msg, uint flag);
        // The REAL scale of the monitor at a point (1.0 = 96 DPI). Not GetSystemMetrics / the screen DC: those report the
        // system DPI cached at process start, which a logon-time launch samples as 96 on a 200% screen (see v72).
        static double MonitorScale(bool atCursor) {
            try {
                PT p = new PT(); if (atCursor) GetCursorPos(out p);
                uint dx, dy;
                if (GetDpiForMonitor(MonitorFromPoint(p, atCursor ? 2u : 1u), 0, out dx, out dy) == 0 && dx > 0) return dx / 96.0;
            } catch { }
            return 1.0;
        }
        IntPtr trayHicon = IntPtr.Zero;
        // Re-draw the taskbar (Window.Icon) and tray icons in the current theme. Rendering at runtime also means the
        // running app never shows a stale icon from Windows' icon cache.
        void RefreshAppIcons() {
            try { Icon = RenderMark(AppTile(), 256); } catch { }
            try { IntPtr b = edBig, s = edSmall; edBig = edSmall = IntPtr.Zero; DressEditor(); if (b != IntPtr.Zero) { DestroyIcon(b); DestroyIcon(s); } } catch { }
            try {
                if (trayIcon == null) return;
                int px = Math.Max(16, (int)Math.Round(16 * MonitorScale(false)));   // small-icon size at the tray's real DPI (32 at 200%)
                IntPtr h = HIcon(TrayMark(), px);
                trayIcon.Icon = System.Drawing.Icon.FromHandle(h);
                if (trayHicon != IntPtr.Zero) DestroyIcon(trayHicon);
                trayHicon = h;
            } catch { }
        }

        // ---------- custom title bar (v82) ----------
        const double TitleBarH = 34;
        Grid frame; Border frameBorder; TextBlock titleText, maxGlyph;
        UIElement TitleBar() {
            Grid bar = new Grid { Background = Ui.TitleBg };
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            FrameworkElement tlogo = LogoMark(18); tlogo.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(tlogo);
            titleText = new TextBlock { Text = Title, Foreground = Ui.Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            left.Children.Add(titleText);
            bar.Children.Add(left);
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal };
            btns.Children.Add(CaptionBtn("", false, delegate { SystemCommands.MinimizeWindow(this); }));
            Border mx = CaptionBtn("", false, delegate { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); });
            maxGlyph = (TextBlock)mx.Child; btns.Children.Add(mx);
            btns.Children.Add(CaptionBtn("", true, delegate { SystemCommands.CloseWindow(this); }));   // -> OnClosing -> close-to-tray, as before
            Grid.SetColumn(btns, 1); bar.Children.Add(btns);
            bar.Children.Add(new Border { Height = 1, Background = Ui.Line, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false });
            Grid.SetColumnSpan(bar.Children[bar.Children.Count - 1], 2);
            return bar;
        }
        Border CaptionBtn(string glyph, bool close, Action click) {
            TextBlock g = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Border b = new Border { Width = 46, Height = TitleBarH, Background = Brushes.Transparent, Child = g };
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(b, true);   // clickable inside the caption area
            Brush hover = close ? Ui.B("#c42b1c") : Ui.Card2;
            b.MouseEnter += delegate { b.Background = hover; g.Foreground = close ? Brushes.White : Ui.Text; };
            b.MouseLeave += delegate { b.Background = Brushes.Transparent; g.Foreground = Ui.Dim; };
            b.MouseLeftButtonUp += delegate { click(); };
            return b;
        }
        // A maximised window is parked one resize-frame beyond every screen edge; with our own chrome that
        // frame is client area, so pad it back in or the title bar/edges get clipped. Measured from the real
        // window vs monitor work-area rects (in device px) so it's right at any DPI / taskbar position.
        void FitFrame() {
            if (frame == null) return;
            bool maxed = WindowState == WindowState.Maximized;
            if (maxGlyph != null) maxGlyph.Text = maxed ? "" : "";
            Thickness pad = new Thickness(0);
            if (maxed) {
                try {
                    IntPtr h = new WindowInteropHelper(this).Handle; PresentationSource ps = PresentationSource.FromVisual(this);
                    Native.RECT wr; Native.MONITORINFO mi = new Native.MONITORINFO(); mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
                    if (h != IntPtr.Zero && ps != null && Native.GetWindowRect(h, out wr) && Native.GetMonitorInfo(Native.MonitorFromWindow(h, 2), ref mi)) {
                        Matrix m = ps.CompositionTarget.TransformFromDevice;
                        pad = new Thickness(Math.Max(0, mi.rcWork.Left - wr.Left) * m.M11, Math.Max(0, mi.rcWork.Top - wr.Top) * m.M22,
                                            Math.Max(0, wr.Right - mi.rcWork.Right) * m.M11, Math.Max(0, wr.Bottom - mi.rcWork.Bottom) * m.M22);
                    }
                } catch { }
            }
            frame.Margin = pad;
            // restore-down could land partly below the screen (seen: top at 220 units, 1000 tall, 1032-unit screen) - nudge it back on
            if (WindowState == WindowState.Normal && IsLoaded) {
                Rect wa = SystemParameters.WorkArea;
                if (Top + ActualHeight > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - ActualHeight);
                if (Left + ActualWidth > wa.Right) Left = Math.Max(wa.Left, wa.Right - ActualWidth);
            }
            frameBorder.BorderThickness = maxed ? new Thickness(0) : new Thickness(1);   // a hairline edge when floating (no native frame now)
        }

        // ---------- header ----------
        UIElement Header() {
            DockPanel d = new DockPanel { LastChildFill = false };
            // v80: every top-bar pill is the same height (PillH) and the bar is slimmer - the launch toggles sit side by side
            const double PillH = 38;
            Border logo = new Border { Width = PillH, Height = PillH, VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement hlogo = LogoMark(PillH); hlogo.HorizontalAlignment = HorizontalAlignment.Center; hlogo.VerticalAlignment = VerticalAlignment.Center;
            logo.Child = hlogo; DockPanel.SetDock(logo, Dock.Left); d.Children.Add(logo);
            StackPanel ttl = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            ttl.Children.Add(new TextBlock { Text = "StarMaster", Foreground = Ui.Accent, FontSize = 18, FontWeight = FontWeights.Bold, LineHeight = 20, LineStackingStrategy = LineStackingStrategy.BlockLineHeight });
            // v97: the version moved under the name (its pill made room for the screen switch)
            TextBlock ver = new TextBlock { ToolTip = "Released " + VersionDate };
            ver.Inlines.Add(new Run("Version " + Version) { Foreground = Ui.Accent2, FontSize = 9.5, FontWeight = FontWeights.SemiBold });
            ver.Inlines.Add(new Run("  ·  " + VersionDate) { Foreground = Ui.Faint, FontSize = 9.5 });
            ttl.Children.Add(ver);
            DockPanel.SetDock(ttl, Dock.Left); d.Children.Add(ttl);
            // v214: every screen has its own tab; the app's own settings sit behind the one at the far right
            UIElement sw = ScreenSwitch(); DockPanel.SetDock(sw, Dock.Left); d.Children.Add(sw);
            Border st = HeaderPill(); st.Padding = new Thickness(3); scrTabs["Settings"] = ScreenTab("⚙  Settings", delegate { ShowScreen("Settings"); }); st.Child = scrTabs["Settings"];
            DockPanel.SetDock(st, Dock.Right); d.Children.Add(st);
            // hands-off update status line: only there while an update installs itself, is blocked, or (a loose copy) is available
            updateNotice = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
            updateNotice.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = Ui.Good, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            updateNoticeText = new TextBlock { Text = "", Foreground = Ui.Text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480 };
            updateNotice.Children.Add(updateNoticeText);
            updateNotice.MouseLeftButtonUp += delegate { if (portableUpdate != null) OpenPage(portableUpdate); };
            DockPanel.SetDock(updateNotice, Dock.Right); d.Children.Add(updateNotice);
            StyleScreenTabs("Dashboard");
            return d;
        }
        // ---------- Settings (v214): what used to fill the top bar. Built before the other screens, which read scRoot. ----------
        FrameworkElement SettingsScreen() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(26, 22, 26, 10), Width = 900, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
            StackPanel s = new StackPanel();
            s.Children.Add(new TextBlock { Text = "Settings", Foreground = Ui.Text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });

            StackPanel scRow = new StackPanel { Orientation = Orientation.Horizontal };
            scRoot = TextField(ssRootCfg.Length > 0 ? ssRootCfg : DefaultScRoot); scRoot.VerticalAlignment = VerticalAlignment.Center; scRoot.Padding = new Thickness(0);
            scRootNow = scRoot.Text.Trim(); scRoot.ToolTip = scRootNow; scRoot.TextChanged += delegate { scRootNow = scRoot.Text.Trim(); scRoot.ToolTip = scRootNow; };
            // v83: pick-only - the path comes from the Explorer folder picker, so it's always a real directory
            // v84: plain display text (no box, not clickable) - Browse... is the way to change it
            scRoot.IsReadOnly = true; scRoot.IsHitTestVisible = false; scRoot.Focusable = false; scRoot.Background = Brushes.Transparent; scRoot.BorderThickness = new Thickness(0);
            scRoot.FontFamily = Ui.Font; scRoot.FontSize = 11.5; scRoot.Foreground = Ui.Text; scRoot.MaxWidth = 400;
            scRow.Children.Add(scRoot);
            Border browse = Btn("Browse...", Ui.Card2, Ui.Text, false, delegate { PickScFolder(); });
            browse.Padding = new Thickness(14, 6, 14, 6); browse.Margin = new Thickness(18, 0, 0, 0); browse.VerticalAlignment = VerticalAlignment.Center;
            scRow.Children.Add(browse);
            s.Children.Add(SettingRow("Star Citizen folder", "The folder that holds LIVE, HOTFIX and so on.", scRow));

            s.Children.Add(SettingRow("Start with Windows", "Opens StarMaster when you sign in.", Toggle(StartWithWindowsOn(), delegate (bool v) { SetStartWithWindows(v); })));
            s.Children.Add(SettingRow("Start minimised", "Opens in the tray, next to the clock.", Toggle(startMinimized, delegate (bool v) { startMinimized = v; SaveConfig(); })));
            // the same setting as on the Telemetry tab, kept in sync by TelRefresh
            s.Children.Add(SettingRow("Game telemetry", "Live flight data for second screens and voice alerts. More on the Telemetry tab.", Toggle(false, delegate (bool v) { TelWrite(v, true); }, out telHeaderSet)));

            // colour theme picker (v91) - switches live, no restart
            StackPanel thr = new StackPanel { Orientation = Orientation.Horizontal };
            thr.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = Ui.Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            string[] tn = new string[Ui.Themes.Length]; for (int i = 0; i < tn.Length; i++) tn[i] = Ui.Themes[i].Name;
            Dropdown th = new Dropdown(tn, Ui.Current.Name, 160);
            th.OnChange = delegate (string v) { Ui.ApplyTheme(Ui.FindTheme(v)); RefreshAppIcons(); SaveConfig(); };
            thr.Children.Add(th);
            s.Children.Add(SettingRow("Theme", "Colours of StarMaster and the binding editor.", thr));

            updBtn = Btn("↻  Check for updates", Ui.Card2, Ui.Text, false, delegate { if (portableUpdate != null) OpenPage(portableUpdate); else CheckUpdate(false); }); updBtnLbl = (TextBlock)updBtn.Child;
            s.Children.Add(SettingRow("Updates", "New versions install by themselves. This checks right now.", updBtn));
            card.Child = s; return card;
        }
        UIElement SettingRow(string label, string help, FrameworkElement control) {
            Grid g = new Grid { MinHeight = 34 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            StackPanel t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
            t.Children.Add(new TextBlock { Text = label, Foreground = Ui.Text, FontSize = 12.5 });
            t.Children.Add(new TextBlock { Text = help, Foreground = Ui.Dim, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(t);
            control.HorizontalAlignment = HorizontalAlignment.Left; control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1); g.Children.Add(control);
            return new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 13, 0, 13), Child = g };
        }
        Border HeaderPill() { return new Border { Height = 38, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(12), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center }; }
        // ---------- in-app modal overlay (replaces every OS popup / MessageBox) ----------
        UIElement BuildOverlay() {
            overlayHost = new Grid { Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x06, 0x08, 0x0f)), Visibility = Visibility.Collapsed };
            overlayHost.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; };   // modal: swallow background clicks
            overlayCard = new Border { Background = Ui.Card, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(22, 20, 22, 20), MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            overlayHost.Children.Add(overlayCard);
            return overlayHost;
        }
        void HideOverlay() { overlayHost.Visibility = Visibility.Collapsed; overlayCard.Child = null; overlayCard.MaxWidth = 480; }
        StackPanel DialogShell(string title, double width) {
            StackPanel s = new StackPanel(); if (width > 0) s.Width = width;
            s.Children.Add(new TextBlock { Text = title, Foreground = Ui.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
            return s;
        }
        void ShowOverlay(UIElement content) { overlayCard.Child = content; overlayHost.Visibility = Visibility.Visible; }
        // a yes/no confirm, in-app
        void ShowConfirm(string title, string msg, string okText, Action onOk) {
            StackPanel s = DialogShell(title, 0);
            s.Children.Add(new TextBlock { Text = msg, Foreground = Ui.Dim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 9, 16, 9); btns.Children.Add(cancel); btns.Children.Add(Sp(10));
            Border ok = Btn(okText, Ui.AccentGrad(), Ui.Ink, true, delegate { HideOverlay(); if (onOk != null) onOk(); }); ok.Padding = new Thickness(18, 9, 18, 9); btns.Children.Add(ok);
            s.Children.Add(btns); ShowOverlay(s);
        }
        // an OK-only message, in-app
        void ShowAlert(string title, string msg) {
            StackPanel s = DialogShell(title, 0);
            s.Children.Add(new TextBlock { Text = msg, Foreground = Ui.Dim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            Border ok = Btn("OK", Ui.AccentGrad(), Ui.Ink, true, delegate { HideOverlay(); }); ok.Padding = new Thickness(18, 9, 18, 9); btns.Children.Add(ok);
            s.Children.Add(btns); ShowOverlay(s);
        }
        // the add/edit-keystroke form, in-app (was a separate AddKeyDialog window)
        void ShowKeyForm(Cmd edit, Action<Cmd> onSave) {
            StackPanel s = DialogShell(edit == null ? "Add keystroke" : "Edit keystroke", 360);
            s.Children.Add(FormLbl(edit != null && edit.Locked ? "Label  (built-in - fixed)" : "Label")); TextBox label = FormTb(edit != null ? edit.Label : ""); if (edit != null && edit.Locked) { label.IsReadOnly = true; label.Opacity = 0.6; } s.Children.Add(label);
            bool[] sh = { edit != null && edit.Shift }, ct = { edit != null && edit.Ctrl }, al = { edit != null && edit.Alt };
            StackPanel mods = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            mods.Children.Add(ModBtn("Shift", sh)); mods.Children.Add(ModBtn("Ctrl", ct)); mods.Children.Add(ModBtn("Alt", al));
            s.Children.Add(mods);
            s.Children.Add(FormLbl("Key  (A-Z, 0-9, F1-F12, Space, Enter, Tab, Esc, [ ])")); TextBox key = FormTb(edit != null ? edit.Key : ""); s.Children.Add(key);
            s.Children.Add(FormLbl("Every (seconds)")); TextBox interval = FormTb(edit != null ? edit.Interval.ToString() : "600"); s.Children.Add(interval);
            TextBlock err = new TextBlock { Foreground = Ui.DangerFg, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            s.Children.Add(err);
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 8, 16, 8); btns.Children.Add(cancel); btns.Children.Add(Sp(10));
            Border save = Btn("Save", Ui.AccentGrad(), Ui.Ink, true, null); save.Padding = new Thickness(20, 8, 20, 8);
            save.MouseLeftButtonUp += delegate {
                string k = key.Text.Trim();
                if (Vk.Map(k) == 0) { err.Text = "Key '" + k + "' not recognized. Use A-Z, 0-9, F1-F12, Space, Enter, Tab, Esc, [ or ]."; err.Visibility = Visibility.Visible; return; }
                int iv; if (!int.TryParse(interval.Text.Trim(), out iv)) iv = 600; if (iv < 1) iv = 1; if (iv > 3600) iv = 3600;
                Cmd r = new Cmd { Label = label.Text.Trim().Length > 0 ? label.Text.Trim() : "Command", Shift = sh[0], Ctrl = ct[0], Alt = al[0], Key = k, Interval = iv, Enabled = true };
                HideOverlay(); if (onSave != null) onSave(r);
            };
            btns.Children.Add(save); s.Children.Add(btns);
            ShowOverlay(s);
        }
        TextBlock FormLbl(string t) { return new TextBlock { Text = t, Foreground = Ui.Dim, FontSize = 10, Margin = new Thickness(0, 8, 0, 4) }; }
        TextBox FormTb(string v) { return new TextBox { Text = v, Background = Ui.Bg, Foreground = Ui.Text, CaretBrush = Ui.Accent, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Padding = new Thickness(7, 5, 7, 5), FontSize = 11.5 }; }
        UIElement ModBtn(string t, bool[] state) { Border b = Btn(t, state[0] ? (Brush)Ui.AccentGrad() : Ui.Card2, state[0] ? Ui.Ink : Ui.Text, false, null); b.Margin = new Thickness(0, 0, 8, 0); b.Padding = new Thickness(14, 7, 14, 7); b.MouseLeftButtonUp += delegate { state[0] = !state[0]; b.Background = state[0] ? (Brush)Ui.AccentGrad() : Ui.Card2; ((TextBlock)b.Child).Foreground = state[0] ? Ui.Ink : Ui.Text; }; return b; }

        UIElement Cards() {
            // 2 x 2 tiles that fill the window (v215: System Monitor moved to the Overlay tab)
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            FrameworkElement ka = KeepAliveCard(); Grid.SetRow(ka, 0); Grid.SetColumn(ka, 0); ka.Margin = new Thickness(0, 0, 9, 18); ka.VerticalAlignment = VerticalAlignment.Stretch; g.Children.Add(ka);
            FrameworkElement bk = BackupCard(); Grid.SetRow(bk, 0); Grid.SetColumn(bk, 1); bk.Margin = new Thickness(9, 0, 0, 18); bk.VerticalAlignment = VerticalAlignment.Stretch; g.Children.Add(bk);
            FrameworkElement ss = StarStringsCard(); Grid.SetRow(ss, 1); Grid.SetColumn(ss, 0); ss.Margin = new Thickness(0, 0, 9, 0); ss.VerticalAlignment = VerticalAlignment.Stretch; g.Children.Add(ss);
            // v196: Shader Cache shares its cell with a short Windows card (page file) underneath
            Grid scCell = new Grid(); Grid.SetRow(scCell, 1); Grid.SetColumn(scCell, 1); scCell.Margin = new Thickness(9, 0, 0, 0);
            scCell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); scCell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            FrameworkElement sc = ShaderCacheCard(); sc.VerticalAlignment = VerticalAlignment.Stretch; scCell.Children.Add(sc);
            FrameworkElement win = WindowsCard(); Grid.SetRow(win, 1); win.Margin = new Thickness(0, 18, 0, 0); scCell.Children.Add(win);
            g.Children.Add(scCell);
            return g;
        }
        // ---------- Windows card (v196): the page file, split out of the Shader Cache card ----------
        FrameworkElement WindowsCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "\u229e", "Windows page file", "--");
            head.Margin = new Thickness(0);
            // the page file reading is the card subtitle; dropdown + Set sit on the right of the header row
            pageFileTxt = (TextBlock)((StackPanel)head.Children[1]).Children[1];
            pageFileTxt.FontFamily = Ui.Mono; pageFileTxt.FontSize = 11; pageFileTxt.Margin = new Thickness(0, 2, 0, 0);
            pageFileTxt.ToolTip = "Windows page file (virtual memory). Star Citizen uses a lot of memory - a small page file can cause crashes.\nGreen: 32 GB or more. Yellow: 16-32 GB. Red: under 16 GB or none.\nSet changes it (admin); Windows applies it after a restart.";
            StackPanel pfRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            List<string> pfItems = new List<string>(); pfItems.Add(PageFileCfg.Label(0)); foreach (int g in PageFileCfg.SizesGb) pfItems.Add(PageFileCfg.Label(g));
            string pfDrive; int pfNow = PageFileCfg.Describe(ReadPagingFiles(), out pfDrive);
            pfDrop = new Dropdown(pfItems.ToArray(), PageFileCfg.Label(PageFileCfg.Nearest(pfNow)), 130); pfRow.Children.Add(pfDrop);
            pfSetBtn = Btn("Set", Ui.Card2, Ui.Text, false, delegate { PageFileSet(); }); pfSetBtn.Padding = new Thickness(14, 8, 14, 8); pfSetBtn.Margin = new Thickness(8, 0, 0, 0); pfRow.Children.Add(pfSetBtn);
            DockPanel.SetDock(pfRow, Dock.Right); head.Children.Add(pfRow);
            UpdatePageFile();
            return card;
        }
        // ---------- shader cache card (half-width tile) ----------
        FrameworkElement ShaderCacheCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "♻", "Shader Cache", "cache clear + VFX texture streaming tweaks");
            shaderSizeTxt = new TextBlock { Text = "Cache size: checking...", Foreground = Ui.Text, FontSize = 11, FontFamily = Ui.Mono, Margin = new Thickness(0, 0, 28, 0) };
            shaderClrBtn = Btn("♻  Clear shader cache", Ui.AccentGrad(), Ui.Ink, true, delegate { if (shaderBtnEnabled) ClearShaderCache(); }); shaderClrBtn.Padding = new Thickness(18, 10, 18, 10); shaderClrBtn.HorizontalAlignment = HorizontalAlignment.Left;
            shaderClrBtn.ToolTip = "Deletes the shader cache at %LOCALAPPDATA%\\Star Citizen - safe, the game rebuilds it on next launch. Close Star Citizen first.";
            StackPanel clrRow = new StackPanel { Orientation = Orientation.Horizontal }; clrRow.Children.Add(shaderClrBtn);
            shaderSizeTxt.Margin = new Thickness(16, 0, 0, 0); shaderSizeTxt.VerticalAlignment = VerticalAlignment.Center; clrRow.Children.Add(shaderSizeTxt); body.Children.Add(clrRow);
            shaderRunNote = new TextBlock { Text = "Star Citizen is running - close it to clear the cache or apply tweaks.", Foreground = Ui.Warn, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed }; body.Children.Add(shaderRunNote);
            shaderStatus = new TextBlock { Text = "", Foreground = Ui.Dim, FontSize = 10, FontFamily = Ui.Mono, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) }; body.Children.Add(shaderStatus);
            // --- VFX texture streaming (user.cfg CVars from the CVars catalog) ---
            body.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 12, 0, 10) });
            DockPanel capRow = new DockPanel { LastChildFill = false };
            TextBlock cvCap = Caps("VFX streaming - user.cfg"); DockPanel.SetDock(cvCap, Dock.Left); capRow.Children.Add(cvCap);
            cvCurrent = new TextBlock { Text = "", Foreground = Ui.Dim, FontSize = 9.5, FontFamily = Ui.Mono, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(cvCurrent, Dock.Right); capRow.Children.Add(cvCurrent);
            body.Children.Add(capRow);
            cvMipsDef = CVars.Find("r_texturesStreamingVFXDesiredMips"); cvPreDef = CVars.Find("e_ParticleTexturePreLoading");
            cvMipChoices = new string[cvMipsDef.Max - cvMipsDef.Min + 1]; for (int i = 0; i < cvMipChoices.Length; i++) cvMipChoices[i] = CVars.ValueLabel(cvMipsDef, cvMipsDef.Min + i);
            cvMips = new Dropdown(cvMipChoices, CVars.ValueLabel(cvMipsDef, cvMipsDef.Def), 168); cvMips.OnChange = delegate (string v) { cvDirty = true; };
            StackPanel mipsRow = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Margin = new Thickness(0, 8, 0, 0), ToolTip = CvTip(cvMipsDef) };
            mipsRow.Children.Add(cvMips);
            mipsRow.Children.Add(new TextBlock { Text = cvMipsDef.Label, Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) });
            body.Children.Add(mipsRow);
            StackPanel preRow = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Margin = new Thickness(0, 8, 0, 0), ToolTip = CvTip(cvPreDef) };
            preRow.Children.Add(Toggle(cvPreload, delegate (bool v) { cvPreload = v; cvDirty = true; }, out setCvPreloadVisual));
            preRow.Children.Add(new TextBlock { Text = cvPreDef.Label, Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) });
            body.Children.Add(preRow);
            StackPanel applyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            string[] chans = BackupOps.DetectChannels(scRoot != null ? scRoot.Text.Trim() : ""); if (chans.Length == 0) chans = new string[] { "LIVE", "HOTFIX" };
            cvChannel = new Dropdown(chans, Pick(chans, "LIVE"), 92); cvChannel.OnChange = delegate (string v) { cvDirty = false; CvRefresh(); };   // switching channel deliberately loads that channel's state
            applyRow.Children.Add(cvChannel); applyRow.Children.Add(Sp(9));
            cvApplyBtn = Btn("Apply to user.cfg", Ui.Card2, Ui.Text, false, delegate { if (cvBtnEnabled) CvApply(); }); cvApplyBtn.Padding = new Thickness(14, 8, 14, 8); applyRow.Children.Add(cvApplyBtn);
            body.Children.Add(applyRow);
            CvRefresh();
            return card;
        }
        // tooltip = exact CVar name + what it does (semantics direction unverified for DesiredMips - the tip says so)
        static ToolTip CvTip(CVarDef d) { return new ToolTip { Content = new TextBlock { Text = d.Name + "\n\n" + d.Tip, MaxWidth = 340, TextWrapping = TextWrapping.Wrap } }; }
        // reads the selected channel's user.cfg and reflects it in the section: controls sync to the file
        // (game defaults when unset) and the caps-row readout shows what's actually set right now
        void CvRefresh() { CvRefresh(false); }
        void CvRefresh(bool justApplied) {
            if (cvCurrent == null || scRoot == null) return;
            string text = null; bool readFail = false;
            try { string cfg = Path.Combine(Path.Combine(scRoot.Text.Trim(), cvChannel.Value), "user.cfg"); if (File.Exists(cfg)) text = File.ReadAllText(cfg); }
            catch { readFail = true; }   // locked / access-denied / invalid path - say so instead of claiming "not set"
            if (readFail) { cvCurrent.Text = "can't read user.cfg"; cvCurrent.Foreground = Ui.Warn; return; }
            int mips, pre; bool hasMips = CVars.TryRead(text, cvMipsDef.Name, out mips), hasPre = CVars.TryRead(text, cvPreDef.Name, out pre);
            if (!cvDirty) {   // don't clobber un-applied user edits when a backup/LostFocus refresh lands
                cvMips.SetItems(cvMipChoices, CVars.ValueLabel(cvMipsDef, hasMips ? mips : cvMipsDef.Def));
                cvPreload = CVars.Clamp(cvPreDef, hasPre ? pre : cvPreDef.Def) == 1;
                if (setCvPreloadVisual != null) setCvPreloadVisual(cvPreload);
            }
            cvCurrent.Text = (justApplied ? "✓ " : "") + (hasMips || hasPre
                ? "mips " + (hasMips ? mips.ToString() : "unset") + " · pre " + (hasPre ? (pre != 0 ? "on" : "off") : "unset")
                : "not set (game defaults)");
            cvCurrent.Foreground = justApplied ? Ui.Good : Ui.Dim;
        }
        void CvApply() {
            if (ScRunning()) { shaderStatus.Text = "close Star Citizen first - user.cfg is only read at launch"; shaderStatus.Foreground = Ui.Warn; return; }
            int mipsVal = CVars.Clamp(cvMipsDef, CVars.ParseChoice(cvMips.Value, cvMipsDef.Def));   // "1 - Half resolution" -> 1; dropdown only offers 0-2, but clamp anyway
            int preVal = CVars.Clamp(cvPreDef, cvPreload ? 1 : 0);
            string channelRoot, cfg;
            try { channelRoot = Path.Combine(scRoot.Text.Trim(), cvChannel.Value); cfg = Path.Combine(channelRoot, "user.cfg"); }
            catch { shaderStatus.Text = "SC folder path is invalid - fix it in Settings (no quotes)"; shaderStatus.Foreground = Ui.Warn; return; }   // e.g. a pasted Explorer "Copy as path" with quotes - Path.Combine throws, don't crash
            if (!Directory.Exists(channelRoot)) { shaderStatus.Text = "channel not found: " + channelRoot; shaderStatus.Foreground = Ui.Warn; return; }
            ShowConfirm("Apply VFX streaming tweaks", "Writes to:\n\n" + cfg + "\n\n" + cvMipsDef.Name + " = " + mipsVal + "\n" + cvPreDef.Name + " = " + preVal + "\n\nYour other user.cfg settings are kept (existing lines updated in place). Takes effect on the next game launch.", "Apply", delegate {
                if (ScRunning()) { shaderStatus.Text = "close Star Citizen first - user.cfg is only read at launch"; shaderStatus.Foreground = Ui.Warn; return; }   // re-check: the game may have launched while the confirm sat open
                try {
                    string text = File.Exists(cfg) ? File.ReadAllText(cfg) : "";
                    text = CVars.Merge(text, cvMipsDef.Name, mipsVal);
                    text = CVars.Merge(text, cvPreDef.Name, preVal);
                    File.WriteAllText(cfg, text);
                    shaderStatus.Text = "VFX tweaks written to " + cvChannel.Value + " user.cfg"; shaderStatus.Foreground = Ui.Good;
                    cvDirty = false; CvRefresh(true);
                } catch (Exception ex) { shaderStatus.Text = "user.cfg write failed: " + ex.Message; shaderStatus.Foreground = Ui.DangerFg; }
            });
        }
        void SetCvBtnEnabled(bool on) {
            if (cvApplyBtn == null || cvBtnEnabled == on) return;
            cvBtnEnabled = on;
            cvApplyBtn.Opacity = on ? 1.0 : 0.4;
            cvApplyBtn.Cursor = on ? Cursors.Hand : Cursors.Arrow;
        }
        // called each visible tick: disable the SC-writing actions (Clear shader cache, StarStrings install) while the game is running, and refresh the cache-size readout (throttled, off-thread)
        void UpdateShaderCard() {
            bool running = ScRunning();
            if (shaderClrBtn != null) {
                SetShaderBtnEnabled(!running);
                SetCvBtnEnabled(!running);   // Apply writes user.cfg in the SC folder - gated like the other SC-writing actions
                shaderRunNote.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
                // The cache-size walk is a recursive scan of thousands of files - it caused a periodic CPU blip while the window was open.
                // Do it once when the card first appears, then only every ~30s and NEVER while the game is running (the size barely changes and Clear is disabled anyway).
                bool due = ++shaderTick >= 30;
                if (!shaderSized || (due && !running)) { shaderTick = 0; shaderSized = true; RefreshShaderSize(); }
                if (due || shaderTick == 0) UpdatePageFile();
            }
            if (ssUpdateBtn != null) {
                SetSsBtnEnabled(!running);
                ssRunNote.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        // v193: Windows page file size, coloured by how comfortable it is for Star Citizen (cheap: one ntdll call)
        void UpdatePageFile() {
            if (pageFileTxt == null) return;
            long total, used; string drives;
            if (!SysMon.PageFile(out total, out used, out drives)) { pageFileTxt.Text = "Can't read the page file"; pageFileTxt.Foreground = Ui.Dim; return; }
            if (total <= 0) { pageFileTxt.Text = "No page file"; pageFileTxt.Foreground = Ui.Crit; return; }
            double gb = total / 1073741824.0;
            pageFileTxt.Text = gb.ToString("0") + " GB" + (drives.Length > 0 ? " on " + drives : "") + " \u00b7 " + (used / 1073741824.0).ToString("0.0") + " GB used";
            pageFileTxt.Foreground = gb >= 31.5 ? Ui.Good : gb >= 15.5 ? Ui.Warn : Ui.Crit;
            string d; int set = PageFileCfg.Describe(ReadPagingFiles(), out d);
            if (set > 0 && Math.Abs(set - gb) >= 1) { pageFileTxt.Text += " \u00b7 " + set + " GB after restart"; pageFileTxt.Foreground = Ui.Warn; }
        }
        static string[] ReadPagingFiles() {
            if (Seam.Headless) return null;
            try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PageFileCfg.Key)) { return k == null ? null : k.GetValue(PageFileCfg.Value) as string[]; } }
            catch { return null; }
        }
        // the drive the page file is on now (else the configured one, else the Windows drive)
        static string PageFileDrive() {
            long t, u; string drives;
            if (SysMon.PageFile(out t, out u, out drives) && drives.Length >= 2) return drives.Substring(0, 2);
            string d; PageFileCfg.Describe(ReadPagingFiles(), out d); if (d.Length == 2) return d;
            string root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\"; return root.Substring(0, 2).ToUpperInvariant();
        }
        void PageFileSet() {
            if (pfDrop == null) return;
            int gb = PageFileCfg.ParseLabel(pfDrop.Value);
            string drive = PageFileDrive();
            string what = gb <= 0 ? "Let Windows manage the page file size on every drive." : "Set a fixed " + gb + " GB page file on " + drive + " (the only page file).";
            ShowConfirm("Set page file", what + "\n\nWindows applies it after a restart. Make sure " + drive + " has " + (gb > 0 ? gb + " GB" : "enough space") + " free. Windows asks for permission first.", "Set", delegate {
                string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                    int r = PageFileSetup.Ask(exe, drive, gb);
                    Dispatcher.BeginInvoke(new Action(delegate {
                        UpdatePageFile();
                        if (r == 0) ShowAlert("Page file set", "Done - restart Windows to apply it.");
                        else ShowAlert("Page file", r == -1 ? "Not changed: the Windows prompt was declined." : "Couldn't set it. Set it in Windows instead: System > About > Advanced system settings > Performance.");
                    }));
                });
            });
        }
        void SetShaderBtnEnabled(bool on) {
            if (shaderClrBtn == null || shaderBtnEnabled == on) return;
            shaderBtnEnabled = on;
            shaderClrBtn.Opacity = on ? 1.0 : 0.4;
            shaderClrBtn.Cursor = on ? Cursors.Hand : Cursors.Arrow;
        }
        // walk %LOCALAPPDATA%\Star Citizen off the UI thread (can be GBs / thousands of files) and show the total
        void RefreshShaderSize() {
            if (shaderSizing) return;
            shaderSizing = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                string dir = Renderer.CacheDir();
                string txt; try { txt = Directory.Exists(dir) ? "Cache size: " + FmtSize(DirSize(dir)) : "Cache size: no cache folder yet"; }
                catch { txt = "Cache size: n/a"; }
                Dispatcher.BeginInvoke(new Action(delegate { if (shaderSizeTxt != null) shaderSizeTxt.Text = txt; shaderSizing = false; }));
            });
        }
        static long DirSize(string dir) {
            long total = 0;
            try { foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) { try { total += new FileInfo(f).Length; } catch { } } } catch { }
            return total;
        }
        static string FmtSize(long b) {
            if (b < 1024) return b + " B";
            double kb = b / 1024.0; if (kb < 1024) return kb.ToString("0") + " KB";
            double mb = kb / 1024.0; if (mb < 1024) return mb.ToString("0.0") + " MB";
            return (mb / 1024.0).ToString("0.00") + " GB";
        }

        // ---------- system monitor card (full-width; it's the control panel - the live numbers live in the over-the-game OSD overlay) ----------
        // the Overlay tab (v215; was the Dashboard's System Monitor card): the settings on the left, the live numbers on the right
        FrameworkElement OverlayScreen() {
            Grid g = new Grid { Visibility = Visibility.Collapsed };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
            FrameworkElement set = OverlayCard(); set.Margin = new Thickness(0, 0, 9, 0); set.VerticalAlignment = VerticalAlignment.Stretch; g.Children.Add(set);
            StackPanel body; DockPanel head; Border stats = CardShell(out body, out head, "◉", "Live stats", "what the overlay shows, and where each number comes from");
            body.Children.Add(StatGrid());   // v94: the CPU sensors / PresentMon boxes are gone - their status is in these tiles
            stats.Margin = new Thickness(9, 0, 0, 0); stats.VerticalAlignment = VerticalAlignment.Stretch; Grid.SetColumn(stats, 1); g.Children.Add(stats);
            return g;
        }
        FrameworkElement OverlayCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "▦", "Overlay", "live CPU / RAM / GPU / FPS over the game (no injection)");
            // overlay controls (in the body - the narrow column header has no room for them)
            StackPanel ov = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            ov.Children.Add(Toggle(monOverlayOn, delegate (bool v) { monOverlayOn = v; ApplyOverlay(); }, out setOverlayToggleVisual));
            ov.Children.Add(new TextBlock { Text = "  Show Overlay", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(ov);
            // global hotkey to show/hide the overlay - toggles it without alt-tabbing out of the game
            StackPanel hk = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            hk.Children.Add(Toggle(monHotkeyOn, delegate (bool v) { monHotkeyOn = v; HotkeyChanged(); }, out hkDashSet));   // v102: shared with the Bindings tab
            hk.Children.Add(new TextBlock { Text = "  Toggle overlay with a hotkey", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(hk);
            StackPanel hkr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            hkr.Children.Add(new TextBlock { Text = "Hotkey", Width = 64, Foreground = Ui.Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            monHotkeyDrop = new Dropdown(HotkeyChoices, HkLabel(monHotkey), 130) { IsEnabled = monHotkeyOn, Opacity = monHotkeyOn ? 1.0 : 0.4 };
            monHotkeyDrop.OnChange = delegate (string k) { monHotkey = HkKey(k); HotkeyChanged(); };
            hkr.Children.Add(monHotkeyDrop);
            body.Children.Add(hkr);
            StackPanel lk = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            lk.Children.Add(Toggle(monLocked, delegate (bool v) { monLocked = v; if (monWin != null) monWin.SetLocked(v); }));
            lk.Children.Add(new TextBlock { Text = "  Lock Position", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(lk);
            // only display the overlay while Star Citizen is the foreground window (hidden on the desktop / Alt-Tab / other apps)
            StackPanel ao = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            ao.Children.Add(Toggle(monActiveOnly, delegate (bool v) { monActiveOnly = v; ApplyOverlay(); }));
            ao.Children.Add(new TextBlock { Text = "  Only show over Star Citizen", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(ao);
            StackPanel cl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            cl.Children.Add(Toggle(monColors, delegate (bool v) { monColors = v; if (monWin != null) monWin.SetColors(v); }));
            cl.Children.Add(new TextBlock { Text = "  Show Colours", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(cl);
            // custom CPU/GPU display names
            StackPanel no = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            no.Children.Add(Toggle(monNameOvr, delegate (bool v) { monNameOvr = v; if (monCpuNameBox != null) monCpuNameBox.IsEnabled = v; if (monGpuNameBox != null) monGpuNameBox.IsEnabled = v; }));
            no.Children.Add(new TextBlock { Text = "  Override names (blank = detected)", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(no);
            monCpuNameBox = TextField(monCpuName); monCpuNameBox.IsEnabled = monNameOvr; monCpuNameBox.TextChanged += delegate { monCpuName = monCpuNameBox.Text; };
            body.Children.Add(NameOverrideRow("CPU name", monCpuNameBox, monCpuNameCol, delegate (string h) { monCpuNameCol = h; }));
            monGpuNameBox = TextField(monGpuName); monGpuNameBox.IsEnabled = monNameOvr; monGpuNameBox.TextChanged += delegate { monGpuName = monGpuNameBox.Text; };
            body.Children.Add(NameOverrideRow("GPU name", monGpuNameBox, monGpuNameCol, delegate (string h) { monGpuNameCol = h; }));
            // FPS via PresentMon (reads frames via ETW). The Show-FPS toggle; PresentMon's health/status lives in its own box at the bottom (mirrors the CPU sensors box).
            StackPanel fp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            fp.Children.Add(Toggle(monFpsOn, delegate (bool v) { ToggleFps(v); }));
            fp.Children.Add(new TextBlock { Text = "  Show FPS", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(fp);
            // box + text opacity sliders (10% steps)
            body.Children.Add(OpacityRow("Box Opacity", monOvAlpha, delegate (int v) { monOvAlpha = v; SetOverlayStyle(); }));
            body.Children.Add(OpacityRow("Text Opacity", monTextAlpha, delegate (int v) { monTextAlpha = v; SetOverlayStyle(); }));
            // overlay box colour (v88: "Box Colour" to match Box Opacity; wider swatches, each named underneath -
            // the colours are deliberately dark (it's a backdrop), so the names do the distinguishing)
            StackPanel coR = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 16) };
            coR.Children.Add(new TextBlock { Text = "Box Colour", Width = 96, Foreground = Ui.Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) });
            string[] swatches = { "000000", "0a0e18", "10131c", "141a2b", "0a1a14", "1a0e12", "140a1e", "20242e" };
            string[] swNames = { "Black", "Navy", "Charcoal", "Slate", "Forest", "Wine", "Plum", "Graphite" };
            List<Border> swBorders = new List<Border>(); List<TextBlock> swLabels = new List<TextBlock>();
            for (int si = 0; si < swatches.Length; si++) {
                string h = swatches[si]; bool selNow = string.Equals(h, monOvColor, StringComparison.OrdinalIgnoreCase);
                StackPanel cell = new StackPanel { Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                Border sw = new Border { Width = 48, Height = 26, CornerRadius = new CornerRadius(7), Background = Ui.B(h), BorderBrush = selNow ? Ui.Accent : Ui.Line2, BorderThickness = new Thickness(selNow ? 2 : 1) };
                TextBlock nm = new TextBlock { Text = swNames[si], FontSize = 9, Foreground = selNow ? Ui.Accent : Ui.Faint, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
                cell.Children.Add(sw); cell.Children.Add(nm);
                swBorders.Add(sw); swLabels.Add(nm);
                cell.MouseLeftButtonUp += delegate {
                    monOvColor = h; SetOverlayStyle();
                    foreach (Border b in swBorders) { b.BorderBrush = Ui.Line2; b.BorderThickness = new Thickness(1); }
                    foreach (TextBlock l in swLabels) l.Foreground = Ui.Faint;
                    sw.BorderBrush = Ui.Accent; sw.BorderThickness = new Thickness(2); nm.Foreground = Ui.Accent;
                };
                coR.Children.Add(cell);
            }
            body.Children.Add(coR);
            return card;
        }
        // ---- v87: overlay stats grid - every stat the overlay shows, in overlay order, with its live value,
        // where it comes from, and a status colour (green = reading now, red = no reading, faint = turned off).
        // Status is decided from the live sample each tick, so "green" means it really is working.
        public class StatTile { public Border Root; public TextBlock Val, Src; public Border Dot; public bool Setup; }
        static readonly string[] StatNames = { "FPS", "CPU %", "GPU %", "CPU temp", "GPU temp", "RAM", "VRAM", "CPU watts", "GPU watts" };
        FrameworkElement StatGrid() {
            StackPanel s = new StackPanel();
            Grid g = new Grid { Margin = new Thickness(-3, 0, -3, 0) };
            for (int c = 0; c < 3; c++) g.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 3; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            statTiles = new StatTile[StatNames.Length];
            for (int i = 0; i < StatNames.Length; i++) {
                StatTile st = new StatTile();
                StackPanel inner = new StackPanel();
                DockPanel top = new DockPanel();
                st.Val = new TextBlock { Text = "--", Foreground = Ui.Text, FontSize = 12, FontWeight = FontWeights.SemiBold, FontFamily = Ui.Mono };
                DockPanel.SetDock(st.Val, Dock.Right); top.Children.Add(st.Val);
                top.Children.Add(new TextBlock { Text = StatNames[i], Foreground = Ui.Dim, FontSize = 10, VerticalAlignment = VerticalAlignment.Center });
                inner.Children.Add(top);
                StackPanel src = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
                st.Dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.Faint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                src.Children.Add(st.Dot);
                st.Src = new TextBlock { Text = "", Foreground = Ui.Faint, FontSize = 9.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                src.Children.Add(st.Src);
                inner.Children.Add(src);
                st.Root = new Border { Margin = new Thickness(3), Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(9), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Child = inner };
                ToolTipService.SetShowDuration(st.Root, 30000);
                // a tile whose source needs the one-time admin setup runs it on click (replaces the old boxes' Set up buttons)
                StatTile cap = st;
                st.Root.MouseLeftButtonUp += delegate { if (cap.Setup) SetupSensors(); };
                Grid.SetRow(st.Root, i / 3); Grid.SetColumn(st.Root, i % 3); g.Children.Add(st.Root);
                statTiles[i] = st;
            }
            s.Children.Add(g);
            return s;
        }
        // value + source + state: state 1 = working (green), 0 = no reading (red), -1 = turned off (faint), 2 = pending (yellow)
        // sub = the subtitle (source name when healthy, the short reason otherwise); tip = the full explanation;
        // setup = clicking the tile runs the one-time admin setup
        void SetStat(int i, string val, string sub, int state) { SetStat(i, val, sub, state, null, false); }
        void SetStat(int i, string val, string sub, int state, string tip, bool setup) {
            if (statTiles == null) return;
            StatTile st = statTiles[i];
            Brush c = state == 1 ? Ui.Good : state == 2 ? Ui.Warn : state == 0 ? Ui.Crit : Ui.Faint;
            st.Val.Text = val; st.Val.Foreground = state == 1 ? Ui.Text : c;
            st.Src.Text = sub; st.Src.Foreground = state == 1 ? Ui.Dim : c;
            st.Dot.Background = c;
            st.Root.BorderBrush = state == 1 ? Ui.Line : c;
            if (tip == null && state == 0) tip = StatNames[i] + " isn't reading (" + sub + ").";
            st.Root.ToolTip = string.IsNullOrEmpty(tip) ? null : tip + (setup ? "\n\nClick to set up." : "");
            st.Setup = setup;
            st.Root.Cursor = setup ? Cursors.Hand : null;
        }
        const string SenSrc = "LibreHardwareMonitor";
        // ---- source status (v94: was the CPU sensors / PresentMon boxes) -> state, subtitle, tooltip, click-to-set-up
        const string SetupTip = "One Windows prompt: installs the PawnIO sensor driver (signed, open source) and lets StarMaster start with admin rights from then on - no more prompts. Covers CPU temperature, CPU watts and FPS.";
        void SensorStatus(out int state, out string sub, out string tip, out bool setup) {
            setup = false; tip = null;
            if (sensorSetupBusy) { state = 2; sub = "setting up..."; tip = "Approve the Windows prompt to finish the setup."; return; }
            if (!Elevate.IsAdmin()) {
                state = 0;
                if (RunningFromInstallDir()) { sub = "needs setup - click"; tip = "Needs a one-time admin setup to read the CPU's sensors.\n" + SetupTip; setup = true; }
                else { sub = "needs admin rights"; tip = "Reading the CPU's sensors needs admin rights. This isn't the installed copy - run it as administrator, or use the installed StarMaster."; }
                return;
            }
            if (!pawnIoNow) { state = 0; sub = "PawnIO missing - click"; tip = "The PawnIO sensor driver isn't installed. Setting up installs it (no further prompts - StarMaster already has admin rights)."; setup = true; return; }
            if (SensorState.Failed) { state = 0; sub = "library failed"; tip = "The sensor library failed to start: " + SensorState.Error; return; }
            if (!SensorState.Ready) { state = 2; sub = "starting..."; tip = "Starting the sensors..."; return; }
            state = 1; sub = SenSrc;
        }
        void FpsStatus(out int state, out string sub, out string tip, out bool setup) {
            setup = false; tip = null; sub = "PresentMon";
            if (!monFpsOn) { state = -1; tip = "Off - turn on Show FPS above."; return; }
            if (!FpsMon.Access()) {   // not elevated (and not in Performance Log Users) -> the ETW capture can't start
                state = sensorSetupBusy ? 2 : 0;
                if (sensorSetupBusy) { sub = "setting up..."; tip = "Approve the Windows prompt to finish the setup."; }
                else if (RunningFromInstallDir()) { sub = "needs setup - click"; tip = "FPS capture needs the one-time admin setup.\n" + SetupTip; setup = true; }
                else { sub = "needs admin rights"; tip = "FPS capture needs admin rights. This isn't the installed copy - run it as administrator, or use the installed StarMaster."; }
                return;
            }
            if (FpsMon.Status.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0) { state = 0; sub = "failed to start"; tip = FpsMon.Status; return; }   // download / start error
            if (FpsMon.GotFrames) { string tn = FpsMon.TargetName; state = 1; tip = string.IsNullOrEmpty(tn) || tn == "<unknown>" ? null : "FPS of " + tn; return; }
            if (!ScRunning()) { state = 1; tip = "Ready - shows the FPS of the game in front."; return; }
            state = 2; sub = "waiting for frames"; tip = "Game running - waiting for frames. Stuck? Close RTSS / Afterburner, then toggle Show FPS.";
        }
        void UpdateStats(SysMon.Sample smp, int cpuWattsLhm) {
            int fs; string fsub, ftip; bool fset; FpsStatus(out fs, out fsub, out ftip, out fset);
            SetStat(0, !monFpsOn ? "off" : FpsMon.GotFrames && FpsMon.Fps > 0 ? FpsMon.Fps.ToString() : "--", fsub, fs, ftip, fset);
            int ss; string ssub, stip; bool sset; SensorStatus(out ss, out ssub, out stip, out sset);
            bool cpuOk = smp.CpuTotal >= 0;
            SetStat(1, cpuOk ? (int)(smp.CpuTotal + 0.5) + "%" : "--", "Windows", cpuOk ? 1 : 0);
            SetStat(2, smp.GpuOk ? smp.GpuPct + "%" : "n/a", "NVIDIA driver", smp.GpuOk ? 1 : 0);
            if (smp.CpuTempC >= 0) SetStat(3, smp.CpuTempC + "°C", SenSrc, 1);
            else if (ss == 1) SetStat(3, "--", "no sensor found", 0, "LibreHardwareMonitor doesn't recognise this CPU's temperature sensor yet.", false);
            else SetStat(3, "--", ssub, ss, stip, sset);
            bool gt = smp.GpuOk && smp.GpuTempC > 0;
            SetStat(4, gt ? smp.GpuTempC + "°C" : "n/a", "NVIDIA driver", gt ? 1 : 0);
            bool ram = smp.RamTotalGB > 0;
            SetStat(5, ram ? smp.RamUsedGB.ToString("0.0") + "/" + smp.RamTotalGB.ToString("0") + "GB" : "--", "Windows", ram ? 1 : 0);
            SetStat(6, smp.GpuOk ? smp.VramUsedGB.ToString("0.0") + "/" + smp.VramTotalGB.ToString("0") + "GB" : "n/a", "NVIDIA driver", smp.GpuOk ? 1 : 0);
            // CPU watts: LibreHardwareMonitor's Package sensor when it reads (elevated), else Windows' RAPL counter
            if (cpuWattsLhm >= 0) SetStat(7, cpuWattsLhm + "W", SenSrc, 1);
            else if (smp.CpuPowerW >= 0) SetStat(7, smp.CpuPowerW + "W", "Windows", 1, "From Windows' Energy Meter counter (LibreHardwareMonitor isn't reading: " + (ss == 1 ? "no package sensor" : ssub) + ").", false);
            else if (ss == 1) SetStat(7, "--", "no sensor found", 0, "Neither LibreHardwareMonitor nor Windows reports this CPU's package power.", false);
            else SetStat(7, "--", ssub, ss, stip, sset);
            bool gw = smp.GpuOk && smp.GpuPowerW >= 0;
            SetStat(8, gw ? smp.GpuPowerW + "W" : "n/a", "NVIDIA driver", gw ? 1 : 0);
        }
        // Single source of truth for the OSD overlay's visibility. Called on launch, from every overlay-related
        // toggle/hotkey, from Restore()/OnClosing(), and each MonTick. Decides whether the overlay should be on
        // screen right now and shows/hides + (re)creates the window to match:
        //   - overlay off               -> hidden
        //   - "Only show over SC" on     -> visible only while StarCitizen.exe is the FOREGROUND window
        //   - always-on, window OPEN     -> visible (the on-desktop preview while you're using StarMaster)
        //   - always-on, in the TRAY     -> visible only while StarCitizen is running (a minimised launch / close-to-tray
        //                                    must not clutter the bare desktop; the overlay still auto-appears over the game)
        // The tray case is why "start minimised" felt broken: the overlay used to be forced on at launch regardless.
        void ApplyOverlay() {
            bool want = monOverlayOn && (monActiveOnly
                ? string.Equals(Native.ActiveProcessName(), "StarCitizen", StringComparison.OrdinalIgnoreCase)   // foreground-gated
                : (IsVisible || ScRunning()));   // always-on while the window's up; in the tray, only while the game runs
            if (Seam.Headless) { Seam.Overlay = want; return; }
            if (want) {
                if (monWin == null) { monWin = new MonWindow(); monWin.Left = monOvX; monWin.Top = monOvY; monWin.Closed += delegate { if (monWin != null) { monOvX = monWin.Left; monOvY = monWin.Top; } monWin = null; }; }
                if (monWin.Visibility != Visibility.Visible) { monWin.Show(); monWin.SetLocked(monLocked); monWin.SetStyle(monOvAlpha, monOvColor, monTextAlpha); monWin.SetColors(monColors); }
            } else if (monWin != null && monWin.Visibility == Visibility.Visible) { monOvX = monWin.Left; monOvY = monWin.Top; monWin.Hide(); }
        }
        static bool ScRunning() { if (Seam.Headless) return Seam.GameRunning; try { return System.Diagnostics.Process.GetProcessesByName("StarCitizen").Length > 0; } catch { return false; } }
        // ----- overlay show/hide global hotkey (RegisterHotKey; delivered as WM_HOTKEY to our HWND even while the game has focus and we're in the tray) -----
        protected override void OnSourceInitialized(EventArgs e) {
            base.OnSourceInitialized(e);
            hotkeyHwnd = new WindowInteropHelper(this).Handle;
            HwndSource src = HwndSource.FromHwnd(hotkeyHwnd);
            if (src != null) src.AddHook(HotkeyHook);
            ApplyHotkey();
        }
        IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) {
            if (msg == 0x0312 && wParam.ToInt32() == HotkeyId) { ToggleOverlayHotkey(); handled = true; }   // 0x0312 = WM_HOTKEY
            return IntPtr.Zero;
        }
        // flip the overlay on/off from the hotkey (runs on the UI thread), keeping the card's "Show Overlay" switch in sync + persisting
        void ToggleOverlayHotkey() {
            monOverlayOn = !monOverlayOn;
            ApplyOverlay();
            if (setOverlayToggleVisual != null) setOverlayToggleVisual(monOverlayOn);
            SaveConfig();
        }
        // (re)register the global hotkey to match the current settings; no-op until the HWND exists
        // v105: a low-level keyboard hook instead of RegisterHotKey. Star Citizen reads the keyboard through raw input in a way
        // that stops Windows delivering registered hotkeys while the game has focus (user-confirmed: the key worked on the
        // desktop, never in-game). A WH_KEYBOARD_LL hook sees the key first, in any app, without touching the game (the same
        // mechanism push-to-talk apps use). It runs on its OWN thread with its own message loop, so a busy UI thread can never
        // delay the PC's keyboard input. Same behaviour as before: a bare press of the chosen key (no Ctrl/Alt/Shift/Win)
        // toggles once (no auto-repeat) and is kept from other apps; injected keys (e.g. our own keep-alive) are ignored.
        delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] struct HookMsg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out HookMsg msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        LowLevelProc llProc; volatile int hookVk; bool hookDown; bool hookStarted;
        void ApplyHotkey() {
            hookVk = monHotkeyOn ? Vk.Map(monHotkey) : 0;
            if (hookStarted || hookVk == 0 || Seam.Headless) return;
            hookStarted = true;
            System.Threading.Thread t = new System.Threading.Thread(delegate () {
                llProc = LowLevelKeyboard;   // kept in a field so the GC can't collect the callback
                if (SetWindowsHookEx(13, llProc, GetModuleHandle(null), 0) == IntPtr.Zero) return;   // 13 = WH_KEYBOARD_LL
                HookMsg m; while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }   // the hook needs a message loop on its thread
            });
            t.IsBackground = true; t.Name = "StarMaster hotkey"; t.Start();
        }
        IntPtr LowLevelKeyboard(int nCode, IntPtr wParam, IntPtr lParam) {
            int want = hookVk;
            if (nCode >= 0 && want != 0) {
                int vk = Marshal.ReadInt32(lParam), flags = Marshal.ReadInt32(lParam, 8), m = wParam.ToInt32();
                if (vk == want && (flags & 0x10) == 0) {   // 0x10 = LLKHF_INJECTED
                    bool mods = GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0 || GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0;   // Shift / Ctrl / Alt / Win held (high bit set = negative)
                    if (m == 0x100 || m == 0x104) {   // key down
                        if (!mods) { if (!hookDown) { hookDown = true; Dispatcher.BeginInvoke(new Action(ToggleOverlayHotkey)); } return new IntPtr(1); }
                    } else if (m == 0x101 || m == 0x105) {   // key up
                        if (hookDown) { hookDown = false; return new IntPtr(1); }
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
        // a labelled opacity slider (0-100, 10% steps) with a live % readout
        UIElement OpacityRow(string label, int initial, Action<int> set) {
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            r.Children.Add(new TextBlock { Text = label, Width = 96, Foreground = Ui.Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            TextBlock val = new TextBlock { Text = initial + "%", Width = 44, Foreground = Ui.Text, FontSize = 11, FontFamily = Ui.Mono, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
            MonSlider sl = new MonSlider(initial, 10, delegate (int v) { val.Text = v + "%"; set(v); }); sl.VerticalAlignment = VerticalAlignment.Center;
            r.Children.Add(sl); r.Children.Add(Sp(10)); r.Children.Add(val);
            return r;
        }
        // 4 fixed name-colour swatches (white / green / red / blue), aligned under the name field
        // one override-name row on a single line (keeps the card short): label + a short name field + a compact colour dropdown
        static readonly string[] ClrNames = { "White", "Green", "Vivid green", "Red", "Vivid red", "Blue", "Vivid blue" };
        static readonly string[] ClrHex = { "e6ecfb", "76e0a1", "2fe06a", "ff6b7d", "ff4040", "5bbcff", "3b82ff" };
        UIElement NameOverrideRow(string k, TextBox box, string curColor, Action<string> setColor) {
            box.Width = 160; box.VerticalAlignment = VerticalAlignment.Center;
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            r.Children.Add(new TextBlock { Text = k, Foreground = Ui.Dim, FontSize = 11, Width = 72, VerticalAlignment = VerticalAlignment.Center });
            r.Children.Add(box);
            Dropdown cd = ColorDropdown(curColor, setColor); cd.Margin = new Thickness(8, 0, 0, 0);
            r.Children.Add(cd);
            return r;
        }
        // colour picker as a dark dropdown; names map to the same 7 hex swatches used across the overlay
        Dropdown ColorDropdown(string curHex, Action<string> setColor) {
            string curName = ClrNames[0];
            for (int i = 0; i < ClrHex.Length; i++) if (string.Equals(ClrHex[i], curHex, StringComparison.OrdinalIgnoreCase)) { curName = ClrNames[i]; break; }
            Dropdown d = new Dropdown(ClrNames, curName, 118);
            d.OnChange = delegate (string name) { for (int i = 0; i < ClrNames.Length; i++) if (ClrNames[i] == name) { setColor(ClrHex[i]); break; } };
            return d;
        }
        void SetOverlayStyle() { if (monWin != null) monWin.SetStyle(monOvAlpha, monOvColor, monTextAlpha); }
        // turn FPS on/off (PresentMon, off the UI thread - download + UAC can block)
        void ToggleFps(bool on) {
            monFpsOn = on;
            if (on) { System.Threading.ThreadPool.QueueUserWorkItem(delegate { FpsMon.Start(); }); }
            else { FpsMon.Stop(); }
            RefreshStats();
        }
        // One-time setup: ONE Windows prompt for the elevated run (StarMaster.exe --elevated-setup, see ServiceSetup), which puts the
        // sensor service in place. We keep running: the tiles pick the service up by themselves.
        void SetupSensors() {
            if (sensorSetupBusy || Seam.Headless) return;
            sensorSetupBusy = true; RefreshStats();
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                int r = Elevate.RunElevated(exe, Elevate.SetupArgs());
                Dispatcher.BeginInvoke(new Action(delegate {
                    sensorSetupBusy = false;
                    string[] t = ServiceSetup.Explain(r);
                    if (t != null) ShowAlert(t[0], t[1]);
                    if (screenOn && !SecondScreen.Running) ScreenApply();   // it may listen now
                    RefreshStats();
                }));
            });
        }
        // re-run the tiles from the last sample right away (a status change between 1 s ticks)
        SysMon.Sample lastSmp; int lastLhmW = -1;
        void RefreshStats() { if (lastSmp != null) UpdateStats(lastSmp, lastLhmW); }
        void MonTick(object s, EventArgs e) {
            try { DressEditor(); } catch { }
            SpawnTick();   // v160: hide chat / visor HUD once after spawning in
            ApplyOverlay();   // keep the overlay's visibility in sync (active-only foreground tracking + the tray "only while the game runs" rule)
            bool overlay = monWin != null && monOverlayOn && monWin.Visibility == Visibility.Visible;
            bool screen = SecondScreen.Running && SecondScreen.Watching;   // v106: a second screen / iPad is showing the stats
            if (!IsVisible && !overlay && !screen) return;   // nothing on screen - skip the sample
            SysMon.Sample smp = SysMon.Read();
            smp.Fps = monFpsOn ? FpsMon.Fps : -1;
            // FPS self-heal (v75): if the game is running but the capture has produced nothing for 15s, it's
            // broken, not slow - restart it. Start() resets lastActiveTick, so this self-throttles to one
            // attempt per 15s instead of needing a retry counter. Off-thread: Start kills and respawns a
            // process and must never block the 1s tick.
            if (monFpsOn && FpsMon.Running && FpsMon.MsSinceActivity > 15000 && (ScRunning() || FpsMon.TargetAlive()))
                System.Threading.ThreadPool.QueueUserWorkItem(delegate { FpsMon.Start(); });
            smp.CpuBrand = smp.CpuName; smp.GpuBrand = smp.GpuName;
            if (monNameOvr) { if (!string.IsNullOrEmpty(monCpuName)) smp.CpuName = monCpuName; if (!string.IsNullOrEmpty(monGpuName)) smp.GpuName = monGpuName; smp.CpuNameColor = monCpuNameCol; smp.GpuNameColor = monGpuNameCol; }
            // CPU temperature (+ package watts) from LibreHardwareMonitor - real values only when elevated with
            // PawnIO installed; -1 otherwise, which the overlay shows as "--". Watts fall back to Windows' RAPL counter.
            int t, w; ReadCpuSensors(out t, out w);
            smp.CpuTempC = t; cpuTempNow = t;
            if (w >= 0) smp.CpuPowerW = w;
            if (++senTick >= 5) { senTick = 0; pawnIoNow = Elevate.PawnIoInstalled(); }   // registry read, ~5 s cadence (catches an install/uninstall mid-session)
            if (IsVisible) {
                UpdateShaderCard();
                lastSmp = smp; lastLhmW = w;
                UpdateStats(smp, w);
            }
            if (overlay) monWin.Update(smp);
            if (screen) LiveState.SetPerf(PerfDict(smp));
        }
        // kept in its own method so a missing lib\ DLL fails here (caught) rather than when MonTick is compiled
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void ReadCpuSensors(out int t, out int w) { t = -1; w = -1; try { ReadCpuSensorsCore(out t, out w); } catch { } }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void ReadCpuSensorsCore(out int t, out int w) { CpuSensors.Read(out t, out w); }
        public static void InitCpuSensors() { try { InitCpuSensorsCore(); } catch (Exception ex) { SensorState.Failed = true; SensorState.Error = "lib\\ DLLs missing or broken: " + ex.Message; } }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void InitCpuSensorsCore() { CpuSensors.Init(); }
        public static void CloseCpuSensors() { try { CloseCpuSensorsCore(); } catch { } }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void CloseCpuSensorsCore() { CpuSensors.Close(); }

        Border CardShell(out StackPanel body, out DockPanel head, string icon, string title, string sub) {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(20, 18, 20, 18), VerticalAlignment = VerticalAlignment.Top };
            StackPanel s = new StackPanel();
            head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 15) };
            Border ic = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = Ui.IconBg, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Child = new TextBlock { Text = icon, FontSize = 14, Foreground = Ui.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            DockPanel.SetDock(ic, Dock.Left); head.Children.Add(ic);
            StackPanel tt = new StackPanel { Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            tt.Children.Add(new TextBlock { Text = title, Foreground = Ui.Text, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            tt.Children.Add(new TextBlock { Text = sub, Foreground = Ui.Faint, FontSize = 10 });
            DockPanel.SetDock(tt, Dock.Left); head.Children.Add(tt);
            s.Children.Add(head); card.Child = s; body = s; return card;
        }
        StackPanel StatusBadge(out Border dot, out TextBlock txt, string text, Brush color) {
            StackPanel st = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
            txt = new TextBlock { Text = text, Foreground = color, FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            st.Children.Add(dot); st.Children.Add(txt); return st;
        }

        // ---------- keep-alive card ----------
        FrameworkElement KeepAliveCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "♥", "Keep-Alive", "anti-idle keystrokes");
            StackPanel kaBadge = StatusBadge(out statusDot, out statusText, "Stopped", Ui.Dim); statusDot.Background = Ui.Faint; kaBadge.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(kaBadge, Dock.Right); head.Children.Add(kaBadge);
            cmdPanel = new StackPanel(); body.Children.Add(cmdPanel); RefreshCommands();
            Border add = new Border { Margin = new Thickness(0, 2, 0, 0), Padding = new Thickness(10), CornerRadius = new CornerRadius(11), BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = new TextBlock { Text = "+  Add keystroke", Foreground = Ui.Dim, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center } };
            add.MouseLeftButtonUp += delegate { AddKey(); }; body.Children.Add(add);
            // focus guard
            StackPanel fg = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            fg.Children.Add(Toggle(focusGuard, delegate (bool v) { focusGuard = v; }));
            fg.Children.Add(new TextBlock { Text = "  Only while window contains:", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
            winTitleBox = new TextBox { Text = winTitle(), Width = 110, Background = Ui.Bg, Foreground = Ui.Text, CaretBrush = Ui.Accent, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Padding = new Thickness(6, 4, 6, 4), FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            fg.Children.Add(winTitleBox); body.Children.Add(fg);
            StackPanel au = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            au.Children.Add(Toggle(autostart, delegate (bool v) { autostart = v; })); au.Children.Add(new TextBlock { Text = "  Auto-start on launch", Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            body.Children.Add(au);
            startBtn = Btn("▶  Start", Ui.AccentGrad(), Ui.Ink, true, delegate { ToggleRun(); }); startBtn.Margin = new Thickness(0, 16, 0, 0); startLbl = (TextBlock)startBtn.Child;
            body.Children.Add(startBtn);
            return card;
        }
        string winTitleField = "Star Citizen";
        string winTitle() { return winTitleField; }

        void RefreshCommands() {
            cmdPanel.Children.Clear();
            foreach (Cmd c in commands) cmdPanel.Children.Add(CmdRow(c));
        }
        UIElement CmdRow(Cmd c) {
            Cmd cc = c;
            Border row = new Border { Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(12, 9, 10, 9), CornerRadius = new CornerRadius(11), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
            if (!c.Enabled) row.Opacity = 0.6;
            DockPanel d = new DockPanel { LastChildFill = false };
            StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            left.Children.Add(new TextBlock { Text = c.Label, Foreground = Ui.Text, FontSize = 11.5, FontWeight = FontWeights.SemiBold });
            left.Children.Add(new TextBlock { Text = Combo(c) + " · every " + c.Interval + "s", Foreground = Ui.Dim, FontSize = 10, FontFamily = Ui.Mono });
            left.MouseLeftButtonUp += delegate { EditKey(cc); };
            DockPanel.SetDock(left, Dock.Left); d.Children.Add(left);
            StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            Border tg = Toggle(c.Enabled, delegate (bool v) { cc.Enabled = v; row.Opacity = v ? 1.0 : 0.6; }); tg.Margin = new Thickness(0, 0, 10, 0); right.Children.Add(tg);
            if (c.Locked) {
                // built-in default: no delete button, just a lock glyph so it's clear why
                right.Children.Add(new TextBlock { Text = "🔒", Foreground = Ui.Faint, FontSize = 10.5, Width = 22, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Built-in keystroke (can't be removed)" });
            } else {
                Border del = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Ui.Card2, Child = new TextBlock { Text = "✕", Foreground = Ui.Dim, FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                del.MouseLeftButtonUp += delegate { commands.Remove(cc); RefreshCommands(); }; right.Children.Add(del);
            }
            DockPanel.SetDock(right, Dock.Right); d.Children.Add(right);
            row.Child = d; return row;
        }
        void AddKey() { ShowKeyForm(null, delegate (Cmd r) { commands.Add(r); RefreshCommands(); }); }
        void EditKey(Cmd c) { ShowKeyForm(c, delegate (Cmd r) { int i = commands.IndexOf(c); r.Enabled = c.Enabled; r.LastFire = c.LastFire; r.Locked = c.Locked; if (c.Locked) r.Label = c.Label; commands[i] = r; RefreshCommands(); }); }
        string Combo(Cmd c) { List<string> p = new List<string>(); if (c.Shift) p.Add("Shift"); if (c.Ctrl) p.Add("Ctrl"); if (c.Alt) p.Add("Alt"); p.Add(c.Key); return string.Join("+", p.ToArray()); }

        void ToggleRun() {
            running = !running;
            if (running) { foreach (Cmd c in commands) c.LastFire = DateTime.Now; timer.Start(); startLbl.Text = "■  Stop"; startBtn.Background = Ui.Danger; startLbl.Foreground = Ui.DangerFg; statusText.Text = "Running"; statusText.Foreground = Ui.Good; statusDot.Background = Ui.Good; }
            else { timer.Stop(); startLbl.Text = "▶  Start"; startBtn.Background = Ui.AccentGrad(); startLbl.Foreground = Ui.Ink; statusText.Text = "Stopped"; statusText.Foreground = Ui.Dim; statusDot.Background = Ui.Faint; }
        }
        void Tick(object s, EventArgs e) {
            foreach (Cmd c in commands) {
                if (!c.Enabled) continue;
                if ((DateTime.Now - c.LastFire).TotalSeconds < c.Interval) continue;
                if (focusGuard) {
                    // Gate on the actual foreground PROCESS being the game - a window whose TITLE merely contains the text (e.g. a terminal titled "...Star Citizen...") must not receive keystrokes.
                    if (!string.Equals(Native.ActiveProcessName(), "StarCitizen", StringComparison.OrdinalIgnoreCase)) continue;
                    string t = winTitleBox.Text.Trim().ToLower(); if (t.Length == 0 || !Native.ActiveTitle().ToLower().Contains(t)) continue;
                }
                c.LastFire = DateTime.Now;
                List<byte> mods = new List<byte>(); if (c.Shift) mods.Add(0xA0); if (c.Ctrl) mods.Add(0xA2); if (c.Alt) mods.Add(0xA4);
                byte vk = Vk.Map(c.Key); if (vk == 0) continue;
                byte[] mm = mods.ToArray(); System.Threading.ThreadPool.QueueUserWorkItem(delegate { Native.Press(mm, vk); });   // send off the UI thread (Press sleeps 40ms)
            }
        }

        // ---------- backup card ----------
        FrameworkElement BackupCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "▤", "Backup / Restore", "settings · bindings · StarStrings");
            StackPanel checks = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
            checks.Children.Add(Check("User settings & bindings (user\\)", wUser, delegate (bool v) { wUser = v; }));
            checks.Children.Add(Check("StarStrings text mod (data\\Localization\\)", wLoc, delegate (bool v) { wLoc = v; }));
            checks.Children.Add(Check("Game settings (user.cfg - whole file)", wCfg, delegate (bool v) { wCfg = v; }));
            body.Children.Add(checks);
            StackPanel r1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            bkChannel = new Dropdown(new string[] { "LIVE", "HOTFIX" }, "LIVE", 120); r1.Children.Add(bkChannel); r1.Children.Add(Sp(9));
            Border bk = Btn("Back up now", Ui.AccentGrad(), Ui.Ink, true, delegate { DoBackup(); }); bk.Padding = new Thickness(15, 8, 15, 8); r1.Children.Add(bk);
            body.Children.Add(r1);
            StackPanel r2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            cpFrom = new Dropdown(new string[] { "LIVE (current)" }, "LIVE (current)", 150); r2.Children.Add(cpFrom);
            r2.Children.Add(new TextBlock { Text = "  →  ", Foreground = Ui.Accent, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            cpTo = new Dropdown(new string[] { "HOTFIX" }, "HOTFIX", 110); r2.Children.Add(cpTo);
            body.Children.Add(r2);
            // button on its own line so it never overflows the (now narrower) card
            Border cp = Btn("Copy / Restore", Ui.Card2, Ui.Text, false, delegate { DoCopy(); }); cp.Padding = new Thickness(15, 8, 15, 8); cp.HorizontalAlignment = HorizontalAlignment.Left; cp.Margin = new Thickness(0, 0, 0, 12); body.Children.Add(cp);
            bkStatus = new TextBlock { Foreground = Ui.Dim, FontSize = 10, FontFamily = Ui.Mono, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }; body.Children.Add(bkStatus);
            DockPanel rb = new DockPanel { LastChildFill = false }; TextBlock rc = Caps("Recent backups"); DockPanel.SetDock(rc, Dock.Left); rb.Children.Add(rc);
            Border openFld = new Border { Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right, Child = new TextBlock { Text = "Open folder ↗", Foreground = Ui.Accent2, FontSize = 9.5 } };
            openFld.MouseLeftButtonUp += delegate { try { Directory.CreateDirectory(BackupOps.BackupsRoot); OpenLink(BackupOps.BackupsRoot); } catch { } };
            DockPanel.SetDock(openFld, Dock.Right); rb.Children.Add(openFld); body.Children.Add(rb);
            bkChips = new StackPanel { Margin = new Thickness(0, 6, 0, 0) }; body.Children.Add(bkChips);
            RefreshChannels();
            return card;
        }
        void RefreshChannels() {
            if (scRoot == null) return;
            string root = scRoot.Text.Trim();
            string[] chans = BackupOps.DetectChannels(root); if (chans.Length == 0) chans = new string[] { "LIVE", "HOTFIX" };
            bkChannel.SetItems(chans, Pick(chans, "LIVE")); cpTo.SetItems(chans, Pick(chans, "HOTFIX"));
            List<string> from = new List<string>(); foreach (string c in chans) from.Add(c + " (current)"); string[] snaps = BackupOps.Snapshots(); foreach (string s in snaps) from.Add(s);
            cpFrom.SetItems(from.ToArray(), from.Count > 0 ? from[0] : "");
            if (ssChannel != null) ssChannel.SetItems(chans, Pick(chans, ssChannel.Value));
            if (cvChannel != null) { cvChannel.SetItems(chans, Pick(chans, cvChannel.Value)); CvRefresh(); }
            bkChips.Children.Clear();
            int shown = 0;
            foreach (string s in snaps) { if (shown++ >= 4) break; bkChips.Children.Add(new TextBlock { Text = s, Foreground = Ui.Dim, FontSize = 9.5, FontFamily = Ui.Mono, Margin = new Thickness(0, 2, 0, 2) }); }
            if (snaps.Length == 0) bkChips.Children.Add(new TextBlock { Text = "(none yet)", Foreground = Ui.Faint, FontSize = 9.5 });
        }
        // v83: choose the SC folder in Explorer. Accepts the root (has LIVE/HOTFIX...), and fixes up the common
        // slip of picking a channel folder (...\StarCitizen\LIVE) to its parent. Anything else asks first.
        void PickScFolder() {
            string cur = scRoot.Text.Trim();
            string p = Seam.Headless ? Seam.Folder : FolderPicker.Pick(new WindowInteropHelper(this).Handle, "Choose your Star Citizen folder (the one containing LIVE / HOTFIX)", cur.Length > 0 ? cur : DefaultScRoot);
            if (p == null) return;
            if (BackupOps.DetectChannels(p).Length == 0) {
                string parent = Path.GetDirectoryName(p.TrimEnd('\\'));
                if (!string.IsNullOrEmpty(parent) && BackupOps.DetectChannels(parent).Length > 0) p = parent;   // picked LIVE itself
                else {
                    string chosen = p;
                    ShowConfirm("No Star Citizen channels found", "This folder has no LIVE / HOTFIX / PTU channel folders:\n\n" + chosen + "\n\nThe usual location is\n" + DefaultScRoot + "\n\nUse it anyway?", "Use anyway", delegate { SetScFolder(chosen); });
                    return;
                }
            }
            SetScFolder(p);
        }
        void SetScFolder(string p) {
            scRoot.Text = p; SaveConfig(); RefreshChannels(); RefreshOverrides();
            if (overrides.Count > 0) RunOverrides(null);
        }
        string Pick(string[] arr, string want) { foreach (string a in arr) if (a == want) return want; return arr.Length > 0 ? arr[0] : ""; }
        void DoBackup() {
            string root = scRoot.Text.Trim(); string ch = bkChannel.Value;
            string src = Path.Combine(root, ch); if (!Directory.Exists(src)) { BkSay("channel not found: " + src, true); return; }
            string dst = Path.Combine(BackupOps.BackupsRoot, ch + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            BkSay("backing up " + ch + " ...", false);
            RunBg(delegate { return BackupOps.Backup(src, dst, wUser, wLoc, wCfg, BkLog); }, delegate { RefreshChannels(); });
        }
        void DoCopy() {
            string root = scRoot.Text.Trim(); string from = cpFrom.Value, to = cpTo.Value;
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) { BkSay("pick From and To", true); return; }
            string srcBase = from.EndsWith(" (current)") ? Path.Combine(root, from.Substring(0, from.Length - 10)) : Path.Combine(BackupOps.BackupsRoot, from);
            string dstBase = Path.Combine(root, to);
            if (!Directory.Exists(srcBase)) { BkSay("source not found: " + srcBase, true); return; }
            try { if (string.Equals(Path.GetFullPath(srcBase).TrimEnd('\\'), Path.GetFullPath(dstBase).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { BkSay("source and target are the same - nothing to do", true); return; } } catch { }
            ShowConfirm("Confirm copy / restore", "Copy the ticked items\n\nFROM:  " + from + "\nTO:      " + to + " channel\n\nExisting files are overwritten (nothing deleted). Close Star Citizen first.", "Copy / Restore", delegate {
                BkSay("copying " + from + " → " + to + " ...", false);
                RunBg(delegate { return BackupOps.Restore(srcBase, dstBase, wUser, wLoc, wCfg, BkLog); }, delegate { RefreshChannels(); });   // a restore can overwrite user.cfg - refresh so the VFX readout stays truthful
            });
        }
        // delete the SC shader cache (%LOCALAPPDATA%\Star Citizen) - it regenerates on next launch; fixes most graphical glitches
        void ClearShaderCache() {
            if (ScRunning()) { shaderStatus.Text = "close Star Citizen first - it's holding the cache open"; shaderStatus.Foreground = Ui.Warn; return; }
            string dir = Renderer.CacheDir();
            if (!Directory.Exists(dir)) { shaderStatus.Text = "no shader cache found at " + dir; shaderStatus.Foreground = Ui.Dim; return; }
            ShowConfirm("Clear shader cache", "Delete the Star Citizen shader cache?\n\n" + dir + "\n\nSafe to do - the game rebuilds it on next launch (the first load will be a bit slower). Your Graphics Renderer choice is kept. Close Star Citizen first.", "Clear cache", delegate {
                shaderStatus.Text = "clearing shader cache ..."; shaderStatus.Foreground = Ui.Dim;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                    string res; Brush fg;
                    try { Renderer.ClearCache(dir); res = "shader cache cleared - it rebuilds on next launch"; fg = Ui.Good; }
                    catch (Exception ex) { res = "could not fully clear (files in use? close Star Citizen and retry): " + ex.Message; fg = Ui.DangerFg; }
                    Dispatcher.BeginInvoke(new Action(delegate { shaderStatus.Text = res; shaderStatus.Foreground = fg; RefreshShaderSize(); }));
                });
            });
        }
        void BkSay(string m, bool warn) { bkStatus.Text = m; bkStatus.Foreground = warn ? Ui.Warn : Ui.Dim; }
        void BkLog(string m) { Dispatcher.BeginInvoke(new Action(delegate { BkSay(m, false); })); }
        void RunBg(Func<CopyResult> work, Action then) {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                CopyResult res; try { res = work(); } catch (Exception ex) { res = new CopyResult { Text = "error: " + ex.Message, Warn = true }; }
                Dispatcher.BeginInvoke(new Action(delegate { BkSay(res.Text, res.Warn); if (then != null) then(); }));
            });
        }

        // ---------- starstrings card (half-width tile: stacked vertically) ----------
        FrameworkElement StarStringsCard() {
            // v77: compacted (installed/latest side by side, controls on one row, one-line credit) so the
            // rest of the tile is free for the Name overrides list, which fills whatever height is left.
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "◉", "StarStrings", "");
            head.Margin = new Thickness(0, 0, 0, 12);
            // subtitle doubles as the credit (v78): "by MrKraken · github.com/MrKraken/StarStrings" - full credit to him, on one line
            TextBlock sub = (TextBlock)((StackPanel)head.Children[1]).Children[1];
            sub.Inlines.Add(new Run("community localization by MrKraken · "));
            Hyperlink link = new Hyperlink(new Run("github.com/MrKraken/StarStrings")) { Foreground = Ui.Accent, TextDecorations = null };
            try { link.NavigateUri = new Uri("https://github.com/MrKraken/StarStrings"); } catch { }
            link.RequestNavigate += delegate (object s, RequestNavigateEventArgs e) { OpenLink(e.Uri.AbsoluteUri); };
            link.Cursor = Cursors.Hand;
            sub.Inlines.Add(link);
            StackPanel ssBadge = StatusBadge(out ssDot, out ssStatus, "not checked", Ui.Dim); ssDot.Background = Ui.Faint;
            ssBadgePill = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(0), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top, Child = ssBadge };
            DockPanel.SetDock(ssBadgePill, Dock.Right); head.Children.Add(ssBadgePill);
            // controls + a compact two-line Installed/Latest readout to their right (full build string in the tooltip)
            DockPanel ctl = new DockPanel { LastChildFill = true };
            ssChannel = new Dropdown(new string[] { "LIVE", "HOTFIX" }, ssChannelCfg.Length > 0 ? ssChannelCfg : "LIVE", 100); ctl.Children.Add(ssChannel); ctl.Children.Add(Sp(9));
            ssChannel.OnChange = delegate (string v) { RefreshOverrides(); if (overrides.Count > 0) RunOverrides(null); };   // overrides go into the selected channel's global.ini
            Border ck = Btn("↻ Check", Ui.Card2, Ui.Text, false, delegate { SSCheck(true); }); ck.Padding = new Thickness(14, 8, 14, 8); ctl.Children.Add(ck); ctl.Children.Add(Sp(9));
            ssUpdateBtn = Btn("✓ Up to date", Ui.AccentGrad(), Ui.Ink, true, delegate { if (ssBtnEnabled) SSInstall(); }); ssUpdateBtn.Padding = new Thickness(14, 8, 14, 8); ssUpdateLbl = (TextBlock)ssUpdateBtn.Child; ctl.Children.Add(ssUpdateBtn);
            foreach (UIElement el in ctl.Children) DockPanel.SetDock(el, Dock.Left);
            Grid ver = new Grid { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ver.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); ver.ColumnDefinitions.Add(new ColumnDefinition());
            ver.RowDefinitions.Add(new RowDefinition()); ver.RowDefinitions.Add(new RowDefinition());
            ssInstalled = VerCell(ver, 0, "Installed", Ui.Text); ssLatest = VerCell(ver, 1, "Latest", Ui.Accent);
            ssInstalled.Text = "(not installed)"; if (ssInstalledBuild.Length > 0) SetBuildText(ssInstalled, ssInstalledBuild);
            ssLatest.Text = "(check)";
            ctl.Children.Add(ver);
            body.Children.Add(ctl);
            ssRunNote = new TextBlock { Text = "Star Citizen is running - close it to install/update.", Foreground = Ui.Warn, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed }; body.Children.Add(ssRunNote);

            // ---- Name overrides: fills the rest of the tile (the card's StackPanel is re-hosted in a Grid so the list gets a star row) ----
            card.Child = null;
            Grid g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.Children.Add(body);
            DockPanel oh = new DockPanel { LastChildFill = false };
            Border ohb = new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 10, 0, 6), Margin = new Thickness(0, 12, 0, 0), Child = oh };
            StackPanel ohl = new StackPanel { Orientation = Orientation.Horizontal };
            ohl.Children.Add(new TextBlock { Text = "NAME OVERRIDES", Foreground = Ui.Dim, FontSize = 9.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            ovrCount = new TextBlock { Foreground = Ui.Faint, FontSize = 9.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; ohl.Children.Add(ovrCount);
            DockPanel.SetDock(ohl, Dock.Left); oh.Children.Add(ohl);
            ovrStatus = new TextBlock { Foreground = Ui.Faint, FontSize = 9.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(ovrStatus, Dock.Right); oh.Children.Add(ovrStatus);
            Grid.SetRow(ohb, 1); g.Children.Add(ohb);
            ovrPanel = new StackPanel();
            ScrollViewer sv = DarkScroll(ovrPanel); Grid.SetRow(sv, 2); g.Children.Add(sv);
            Border add = new Border { Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10), CornerRadius = new CornerRadius(11), BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = new TextBlock { Text = "+  Add override", Foreground = Ui.Dim, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center } };
            add.MouseLeftButtonUp += delegate { ShowOverrideGroups(); };
            Grid.SetRow(add, 3); g.Children.Add(add);
            card.Child = g;
            RefreshOverrides();
            return card;
        }

        TextBlock VerCell(Grid g, int row, string cap, Brush fg) {
            TextBlock c = new TextBlock { Text = cap, Foreground = Ui.Faint, FontSize = 9.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetRow(c, row); g.Children.Add(c);
            TextBlock v = new TextBlock { Foreground = fg, FontSize = 10, FontFamily = Ui.Mono, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(v, row); Grid.SetColumn(v, 1); g.Children.Add(v);
            return v;
        }
        // "SC LIVE Build (release-2026-10-09-292e6be)" -> "2026-10-09 · 292e6be" (full name in the tooltip)
        static void SetBuildText(TextBlock tb, string build) {
            if (tb == null) return;
            Match m = Regex.Match(build ?? "", @"(\d{4}-\d{2}-\d{2})-([0-9a-fA-F]{5,})");
            tb.Text = m.Success ? m.Groups[1].Value + " · " + m.Groups[2].Value : build;
            tb.ToolTip = build;
        }

        // ---------- name overrides (v77): user renames layered on top of StarStrings' global.ini ----------
        List<LocOverride> overrides = new List<LocOverride>();
        StackPanel ovrPanel; TextBlock ovrStatus, ovrCount; bool ovrBusy = false;

        string LocPath() {
            try { return Path.Combine(scRoot.Text.Trim(), ssChannel.Value, "data", "Localization", "english", "global.ini"); } catch { return null; }
        }
        // global.ini is UTF-8 (with a BOM as StarStrings ships it); keep whichever it had
        static string ReadLoc(string p, out bool bom) {
            byte[] b = File.ReadAllBytes(p);
            bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
            int o = bom ? 3 : 0; return new UTF8Encoding(false).GetString(b, o, b.Length - o);
        }
        void SetOvrStatus(string t, Brush fg) { if (ovrStatus != null) { ovrStatus.Text = t; ovrStatus.Foreground = fg; ovrStatus.ToolTip = t; } }

        void RefreshOverrides() {
            if (ovrPanel == null) return;
            ovrPanel.Children.Clear();
            ovrCount.Text = overrides.Count > 0 ? "· " + overrides.Count : "";
            if (overrides.Count == 0) {
                ovrPanel.Children.Add(new TextBlock { Text = "None yet - e.g. shorten long ship names.", Foreground = Ui.Faint, FontSize = 10, Margin = new Thickness(2, 0, 2, 4), ToolTip = "Your renames are layered on top of StarStrings and re-applied automatically after every StarStrings update." });
                return;
            }
            List<LocOverride> sorted = new List<LocOverride>(overrides);
            sorted.Sort(delegate (LocOverride a, LocOverride b) { return string.Compare(a.Original, b.Original, StringComparison.OrdinalIgnoreCase); });
            foreach (LocOverride o in sorted) ovrPanel.Children.Add(OverrideRow(o));
        }
        UIElement OverrideRow(LocOverride o) {
            LocOverride oo = o;
            Border row = new Border { Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(11, 5, 9, 5), CornerRadius = new CornerRadius(11), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
            DockPanel d = new DockPanel();
            Border del = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Ui.Card2, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Remove - puts the original name back", Child = new TextBlock { Text = "✕", Foreground = Ui.Dim, FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            del.MouseLeftButtonUp += delegate { RemoveOverride(oo); };
            DockPanel.SetDock(del, Dock.Right); d.Children.Add(del);
            Border grp = new Border { CornerRadius = new CornerRadius(6), Background = Ui.Card2, Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = o.Group, Foreground = Ui.Faint, FontSize = 9.5 } };
            DockPanel.SetDock(grp, Dock.Right); d.Children.Add(grp);
            StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Click to edit  ·  " + o.Key };
            left.Children.Add(new TextBlock { Text = o.Name, Foreground = Ui.Text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock orig = new TextBlock { FontSize = 10, Foreground = Ui.Faint, TextTrimming = TextTrimming.CharacterEllipsis };
            orig.Inlines.Add(new Run("original  ")); orig.Inlines.Add(new Run(o.Original) { Foreground = Ui.Dim });
            left.Children.Add(orig);
            left.MouseLeftButtonUp += delegate { ShowRenameForm(oo.Group, oo.Key, oo.Original, oo); };
            d.Children.Add(left);
            row.Child = d; return row;
        }
        LocOverride FindOverride(string key) { foreach (LocOverride o in overrides) if (string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase)) return o; return null; }
        void RemoveOverride(LocOverride o) {
            overrides.Remove(o); SaveConfig(); RefreshOverrides();
            RunOverrides(new LocOverride[] { new LocOverride { Group = o.Group, Key = o.Key, Original = o.Original, Name = o.Original } });   // write the original back
        }

        // Write every override (plus any reverts) into the selected channel's global.ini, off the UI thread.
        // Reconciles first: if StarStrings rewrote a value, that fresh value becomes the remembered original.
        void RunOverrides(IList<LocOverride> reverts) {
            string p = LocPath(); string ch = ssChannel != null ? ssChannel.Value : "";
            if (p == null || !File.Exists(p)) { if (overrides.Count > 0 || reverts != null) SetOvrStatus("no global.ini in " + ch + " - install StarStrings first", Ui.Warn); return; }
            if (ovrBusy) { Dispatcher.BeginInvoke(new Action(delegate { RunOverrides(reverts); }), DispatcherPriority.Background); return; }
            ovrBusy = true; SetOvrStatus("applying...", Ui.Dim);
            List<LocOverride> work = new List<LocOverride>();
            foreach (LocOverride o in overrides) work.Add(new LocOverride { Group = o.Group, Key = o.Key, Original = o.Original, Name = o.Name, Applied = o.Applied });
            List<LocOverride> all = new List<LocOverride>();
            if (reverts != null) all.AddRange(reverts);
            all.AddRange(work);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                string res = null; Brush fg = Ui.Good; bool reconciled = false, wrote = false;
                try {
                    bool bom; string text = ReadLoc(p, out bom);
                    reconciled = LocOverrides.Reconcile(text, work);
                    int missing = 0; foreach (LocOverride o in work) { string v; if (!LocOverrides.TryGet(text, o.Key, out v)) missing++; }
                    int n; string outText = LocOverrides.Apply(text, all, out n);
                    if (n > 0) File.WriteAllText(p, outText, new UTF8Encoding(bom));
                    wrote = true;   // the file now holds every Name
                    res = n > 0 ? "✓ applied to " + ch + " - restart Star Citizen to see it" : (work.Count > 0 ? "✓ all applied (" + ch + ")" : "✓ original restored (" + ch + ")");
                    if (missing > 0) { res = missing + " name(s) not found in " + ch; fg = Ui.Warn; }
                } catch (Exception ex) { res = "couldn't write global.ini: " + ex.Message; fg = Ui.DangerFg; }
                Dispatcher.BeginInvoke(new Action(delegate {
                    ovrBusy = false;
                    bool dirty = reconciled;
                    foreach (LocOverride w in work) {
                        LocOverride o = FindOverride(w.Key); if (o == null) continue;
                        if (reconciled) o.Original = w.Original;
                        if (wrote && o.Name == w.Name && o.Applied != w.Name) { o.Applied = w.Name; dirty = true; }   // remember what is in the file now (skip if the user edited it again meanwhile)
                    }
                    if (dirty) { SaveConfig(); RefreshOverrides(); }
                    SetOvrStatus(res, fg);
                }));
            });
        }

        // a thin dark scrollbar (WPF's default is a light-grey Win32-looking bar)
        static Style darkScrollStyle;
        ScrollViewer DarkScroll(UIElement content) {
            ScrollViewer sv = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            if (darkScrollStyle == null) {
                try {
                    darkScrollStyle = (Style)System.Windows.Markup.XamlReader.Parse(
                        "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                        "<Setter Property='Width' Value='8'/><Setter Property='MinWidth' Value='8'/><Setter Property='Margin' Value='6,0,0,0'/>" +
                        "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>" +
                        "<Track x:Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>" +
                        "<Border Background='{DynamicResource SmThumb}' CornerRadius='4'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track>" +
                        "</ControlTemplate></Setter.Value></Setter></Style>");
                } catch { }
            }
            if (darkScrollStyle != null) sv.Resources.Add(typeof(ScrollBar), darkScrollStyle);
            sv.Resources["SmThumb"] = Ui.Line2;   // themed thumb (v91)
            return sv;
        }

        // step 1: pick a group (only Ships today; more groups slot into LocOverrides.Groups)
        void ShowOverrideGroups() {
            StackPanel s = DialogShell("Add override", 420);
            s.Children.Add(new TextBlock { Text = "What do you want to rename?", Foreground = Ui.Dim, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 10) });
            foreach (string grp in LocOverrides.Groups) {
                string gg = grp;
                Border b = new Border { Padding = new Thickness(14, 11, 14, 11), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(11), Background = Ui.Inset, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                DockPanel d = new DockPanel();
                TextBlock arr = new TextBlock { Text = "›", Foreground = Ui.Accent, FontSize = 15.5, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(arr, Dock.Right); d.Children.Add(arr);
                StackPanel t = new StackPanel();
                t.Children.Add(new TextBlock { Text = gg, Foreground = Ui.Text, FontSize = 12, FontWeight = FontWeights.SemiBold });
                t.Children.Add(new TextBlock { Text = gg == "Ships" ? "Ship and vehicle names (fleet manager, hangars, HUD)" : "", Foreground = Ui.Faint, FontSize = 10 });
                d.Children.Add(t); b.Child = d;
                b.MouseEnter += delegate { b.BorderBrush = Ui.Accent; }; b.MouseLeave += delegate { b.BorderBrush = Ui.Line2; };
                b.MouseLeftButtonUp += delegate { ShowGroupList(gg); };
                s.Children.Add(b);
            }
            s.Children.Add(new TextBlock { Text = "More groups (weapons, items...) can be added later.", Foreground = Ui.Faint, FontSize = 10, Margin = new Thickness(0, 2, 0, 0) });
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 8, 16, 8); btns.Children.Add(cancel);
            s.Children.Add(btns);
            ShowOverlay(s);
        }

        // step 2: the full list for a group, read live from the channel's global.ini, with search
        void ShowGroupList(string group) {
            string p = LocPath(); string ch = ssChannel.Value;
            if (p == null || !File.Exists(p)) { ShowAlert("StarStrings not installed", "There's no localization file for " + ch + " yet:\n\n" + p + "\n\nInstall StarStrings for this channel first - overrides are layered on top of it."); return; }
            StackPanel wait = DialogShell("Add override - " + group, 560);
            wait.Children.Add(new TextBlock { Text = "Reading " + ch + " localization...", Foreground = Ui.Dim, FontSize = 11.5 });
            ShowWide(wait, 620);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                List<LocEntry> items = null; string err = null;
                try { bool bom; items = LocOverrides.List(ReadLoc(p, out bom), group); } catch (Exception ex) { err = ex.Message; }
                Dispatcher.BeginInvoke(new Action(delegate {
                    if (overlayHost.Visibility != Visibility.Visible || overlayCard.Child != wait) return;   // cancelled meanwhile
                    if (items == null) { ShowAlert("Couldn't read global.ini", err); return; }
                    BuildGroupList(group, items);
                }));
            });
        }
        void BuildGroupList(string group, List<LocEntry> items) {
            StackPanel s = DialogShell("Add override - " + group, 560);
            TextBox search = FormTb(""); search.FontSize = 11.5;
            TextBlock count = new TextBlock { Foreground = Ui.Faint, FontSize = 10, Margin = new Thickness(0, 0, 0, 4) };
            DockPanel sh = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(count, Dock.Right); sh.Children.Add(count);
            sh.Children.Add(new TextBlock { Text = "Search  (name or part of a name)", Foreground = Ui.Dim, FontSize = 10 });
            s.Children.Add(sh); s.Children.Add(search);
            StackPanel list = new StackPanel();
            List<KeyValuePair<Border, string>> rows = new List<KeyValuePair<Border, string>>();
            foreach (LocEntry e in items) {
                LocEntry ee = e; LocOverride ex = FindOverride(e.Key);
                string original = ex != null ? ex.Original : e.Value;   // once applied, the file holds our override - show the remembered original
                Border r = new Border { Padding = new Thickness(11, 7, 11, 7), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                DockPanel d = new DockPanel();
                if (ex != null) { TextBlock tag = new TextBlock { Text = "→ " + ex.Name, Foreground = Ui.Accent, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) }; DockPanel.SetDock(tag, Dock.Right); d.Children.Add(tag); }
                StackPanel t = new StackPanel();
                t.Children.Add(new TextBlock { Text = original, Foreground = Ui.Text, FontSize = 11.5 });
                t.Children.Add(new TextBlock { Text = e.Key, Foreground = Ui.Faint, FontSize = 9.5, FontFamily = Ui.Mono });
                d.Children.Add(t); r.Child = d;
                r.MouseEnter += delegate { r.Background = Ui.Card2; }; r.MouseLeave += delegate { r.Background = Brushes.Transparent; };
                r.MouseLeftButtonUp += delegate { ShowRenameForm(group, ee.Key, original, FindOverride(ee.Key)); };
                list.Children.Add(r);
                rows.Add(new KeyValuePair<Border, string>(r, (original + " " + e.Key).ToLowerInvariant()));
            }
            Border box = new Border { Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(4), CornerRadius = new CornerRadius(10), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
            ScrollViewer sv = DarkScroll(list); sv.Height = Math.Max(240, Math.Min(460, ActualHeight - 330));
            box.Child = sv; s.Children.Add(box);
            Action filter = delegate {
                string[] toks = search.Text.Trim().ToLowerInvariant().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int shown = 0;
                foreach (KeyValuePair<Border, string> kv in rows) {
                    bool ok = true; foreach (string tk in toks) if (kv.Value.IndexOf(tk, StringComparison.Ordinal) < 0) { ok = false; break; }
                    kv.Key.Visibility = ok ? Visibility.Visible : Visibility.Collapsed; if (ok) shown++;
                }
                count.Text = shown == rows.Count ? rows.Count + " " + group.ToLowerInvariant() : shown + " of " + rows.Count;
                sv.ScrollToTop();
            };
            search.TextChanged += delegate { filter(); };
            filter();
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            Border back = Btn("‹ Back", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); ShowOverrideGroups(); }); back.Padding = new Thickness(16, 8, 16, 8); btns.Children.Add(back); btns.Children.Add(Sp(10));
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 8, 16, 8); btns.Children.Add(cancel);
            s.Children.Add(btns);
            ShowWide(s, 620);
            Dispatcher.BeginInvoke(new Action(delegate { search.Focus(); }), DispatcherPriority.Input);
        }

        // step 3: rename - always shows the original; the override starts as the original (or the current override)
        void ShowRenameForm(string group, string key, string original, LocOverride existing) {
            StackPanel s = DialogShell(existing != null ? "Edit override" : "Rename " + (group == "Ships" ? "ship" : group.ToLowerInvariant()), 520);
            s.Children.Add(FormLbl("Original name"));
            s.Children.Add(new Border { Padding = new Thickness(8, 6, 8, 6), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Child = new TextBlock { Text = original, Foreground = Ui.Dim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap } });
            s.Children.Add(new TextBlock { Text = key, Foreground = Ui.Faint, FontSize = 9.5, FontFamily = Ui.Mono, Margin = new Thickness(0, 4, 0, 0) });
            s.Children.Add(FormLbl("Override name"));
            TextBox tb = FormTb(existing != null ? existing.Name : original); s.Children.Add(tb);
            TextBlock len = new TextBlock { Foreground = Ui.Faint, FontSize = 10, Margin = new Thickness(0, 6, 0, 0) }; s.Children.Add(len);
            Action upd = delegate { int n = LocOverrides.Clean(tb.Text).Length; len.Text = n + " characters  ·  original " + original.Length + (n < original.Length ? "  (" + (original.Length - n) + " shorter)" : ""); };
            tb.TextChanged += delegate { upd(); }; upd();
            Action save = delegate {
                string name = LocOverrides.Clean(tb.Text);
                HideOverlay();
                if (name.Length == 0 || name == original) { if (existing != null) RemoveOverride(existing); return; }   // back to the original = no override
                LocOverride o = existing != null ? existing : FindOverride(key);
                if (o == null) { o = new LocOverride { Group = group, Key = key, Original = original }; overrides.Add(o); }
                o.Name = name; SaveConfig(); RefreshOverrides(); RunOverrides(null);
            };
            tb.KeyDown += delegate (object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; save(); } else if (e.Key == Key.Escape) { e.Handled = true; HideOverlay(); } };
            DockPanel btns = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 16, 0, 0) };
            Border reset = Btn("Reset to original", Ui.Card2, Ui.Text, false, delegate { tb.Text = original; tb.Focus(); tb.SelectAll(); }); reset.Padding = new Thickness(14, 8, 14, 8); DockPanel.SetDock(reset, Dock.Left); btns.Children.Add(reset);
            Border ok = Btn("Save", Ui.AccentGrad(), Ui.Ink, true, delegate { save(); }); ok.Padding = new Thickness(20, 8, 20, 8); DockPanel.SetDock(ok, Dock.Right); btns.Children.Add(ok);
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 8, 16, 8); cancel.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(cancel, Dock.Right); btns.Children.Add(cancel);
            s.Children.Add(btns);
            ShowWide(s, 620);
            Dispatcher.BeginInvoke(new Action(delegate { tb.Focus(); tb.SelectAll(); }), DispatcherPriority.Input);
        }
        void ShowWide(UIElement content, double maxW) { overlayCard.MaxWidth = maxW; ShowOverlay(content); }
        // a stacked label + wrapping mono value (for the half-width tile)
        StackPanel BuildRow(string cap, out TextBlock val, string v, Brush fg) { StackPanel s = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; s.Children.Add(Caps(cap)); val = new TextBlock { Text = v, Foreground = fg, FontSize = 11, FontFamily = Ui.Mono, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap }; s.Children.Add(val); return s; }
        void SSCheck(bool announce) {
            if (announce) ssLatest.Text = "checking...";
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                StarStrings.Info info = StarStrings.CheckLatest();
                Dispatcher.BeginInvoke(new Action(delegate {
                    ssLatestInfo = info;
                    if (info == null) { ssLatest.Text = "(offline)"; SetSsBadge("offline", Ui.Dim, Ui.Faint, false); return; }
                    SetBuildText(ssLatest, info.Build);
                    bool cur = ssInstalledBuild.Length > 0 && ssInstalledBuild == info.Build;
                    if (ssInstalledBuild.Length == 0) { ssUpdateLbl.Text = "↓ Install"; SetSsBadge("Not installed", Ui.Ink, Ui.Ink, true); }
                    else if (cur) { ssUpdateLbl.Text = "✓ Re-install"; SetSsBadge("Up to date", Ui.Good, Ui.Good, false); }
                    else { ssUpdateLbl.Text = "↓ Update"; SetSsBadge("Update available", Ui.Ink, Ui.Ink, true); }
                }));
            });
        }
        // StarStrings status pill: 'highlight' turns it into a bold filled accent chip so "update available" / "not installed" really stand out
        void SetSsBadge(string text, Brush fg, Brush dot, bool highlight) {
            if (ssStatus == null) return;
            ssStatus.Text = text; ssStatus.Foreground = fg; ssDot.Background = dot;
            ssBadgePill.Background = highlight ? (Brush)Ui.AccentGrad() : Brushes.Transparent;
            ssBadgePill.Padding = highlight ? new Thickness(11, 5, 11, 5) : new Thickness(0);
            ssStatus.FontSize = highlight ? 11.5 : 10.5;
            ssStatus.FontWeight = highlight ? FontWeights.Bold : FontWeights.SemiBold;
        }
        void SetSsBtnEnabled(bool on) {
            if (ssUpdateBtn == null || ssBtnEnabled == on) return;
            ssBtnEnabled = on;
            ssUpdateBtn.Opacity = on ? 1.0 : 0.4;
            ssUpdateBtn.Cursor = on ? Cursors.Hand : Cursors.Arrow;
        }
        void SSInstall() {
            if (ScRunning()) { ssStatus.Text = "close Star Citizen first"; ssStatus.Foreground = Ui.Warn; return; }
            if (ssLatestInfo == null || string.IsNullOrEmpty(ssLatestInfo.ZipUrl)) { SSCheck(true); return; }
            string root = scRoot.Text.Trim(); string ch = ssChannel.Value; string channelRoot = Path.Combine(root, ch);
            ShowConfirm("Install StarStrings", "Install StarStrings into:\n\n" + channelRoot + "\n\nCopies the data\\ folder and ensures user.cfg has 'g_language = english'. Close Star Citizen first.", "Install", delegate {
                ssStatus.Text = "installing..."; ssStatus.Foreground = Ui.Dim; string zip = ssLatestInfo.ZipUrl; string build = ssLatestInfo.Build;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                    string msg; bool ok = StarStrings.Install(zip, channelRoot, out msg);
                    Dispatcher.BeginInvoke(new Action(delegate {
                        if (ok) { ssInstalledBuild = build; SetBuildText(ssInstalled, build); SetSsBadge("Installed - restart SC", Ui.Good, Ui.Good, false); ssUpdateLbl.Text = "✓ Re-install"; SaveConfig(); if (overrides.Count > 0) RunOverrides(null); }   // the install just overwrote global.ini - put the user's renames back on top
                        else { SetSsBadge("failed: " + msg, Ui.DangerFg, Ui.Crit, false); }
                    }));
                });
            });
        }

        // ---------- self-update ----------
        void SetUpdBtn(string text, Brush fg) { if (updBtnLbl != null) { updBtnLbl.Text = text; updBtnLbl.Foreground = fg; } }
        // after a successful "up to date" check, revert the label to the default prompt after 30 s
        void RevertUpdBtnAfter(int seconds) {
            if (updRevertTimer != null) updRevertTimer.Stop();
            updRevertTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            updRevertTimer.Tick += delegate { updRevertTimer.Stop(); SetUpdBtn("↻  Check for updates", Ui.Text); };
            updRevertTimer.Start();
        }
        void CheckUpdate(bool auto) {
            // auto (launch) checks back off if one ran in the last 5 minutes - avoids hammering GitHub's anon rate limit
            double since = (DateTime.Now - lastUpdateCheck).TotalMinutes; if (auto && since >= 0 && since < 5) return;   // below 0: the PC's clock was ahead then, so that check doesn't count
            if (updating) return;
            if (updRevertTimer != null) updRevertTimer.Stop();
            SetUpdBtn("↻  Checking...", Ui.Dim);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                Updater.Info info = Updater.CheckLatest();
                lastUpdateCheck = DateTime.Now;
                Dispatcher.BeginInvoke(new Action(delegate {
                    if (info == null) SetUpdBtn("⚠  " + (Updater.LastError.Length > 0 ? Updater.LastError : "Check failed"), Ui.DangerFg);
                    else if (WholeVersion.Compare(info.Version, CurrentVer) > 0) StartAutoUpdate(info);
                    else { SetUpdBtn("✓  Up to date", Ui.Good); RevertUpdBtnAfter(30); }
                    SaveConfig();   // persist lastUpdateCheck so rapid relaunches stay throttled too
                }));
            });
        }
        // Hands-off update: no button, no dialog. Show a status line, download the setup asset,
        // run it fully silent and exit; the installer's [Run] entry relaunches the new version
        // with --minimized. The tray icon is released first so no ghost icon lingers.
        void StartAutoUpdate(Updater.Info info) {
            if (info.Tag == Updater.BlockedTag) { ShowUpdateStatus("Update " + info.Tag + " blocked: not a genuine StarMaster release"); return; }
            if (info.SetupUrl == null || !RunningFromInstallDir()) {
                // Running from anywhere but the install dir (or a release with no setup asset). Since v74 we
                // don't publish a portable build at all, but the guard stays: a loose copy - an old portable,
                // a dev build, one on a USB stick - must NOT be silently installed over, because the silent
                // install would replace the INSTALLED copy and leave THIS exe stale, re-triggering every
                // launch. Point the header and the Check button at the Releases page instead.
                portableUpdate = info;
                SetUpdBtn("↑  " + info.Tag + " available - open Releases", Ui.Accent);
                ShowUpdateStatus(info.Tag + " available - open Releases"); updateNotice.Cursor = Cursors.Hand;
                return;
            }
            updating = true;
            ShowUpdateStatus("Updating to " + info.Tag + " - downloading...");
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                Updater.Ready p = Updater.DownloadInstaller(info, CurrentVer);
                Dispatcher.BeginInvoke(new Action(delegate {
                    if (p == null && Updater.LastDownloadError.Length > 0) {
                        // downloaded but failed the signature check: never run it and don't send the user to the Releases
                        // page (it may offer the same file). A definite failure (wrong signer, tampered) blocks this
                        // release for the session; a network/chain problem is retried at the next hourly check.
                        updating = false;
                        if (Updater.LastDownloadDefinite) { Updater.BlockedTag = info.Tag; ShowUpdateStatus("Update " + info.Tag + " blocked: " + Updater.LastDownloadError); }
                        else ShowUpdateStatus("Update " + info.Tag + " not installed yet: " + Updater.LastDownloadError + " - retrying at the next check");
                        return;
                    }
                    if (p == null) { updating = false; ShowUpdateStatus("Update download failed - opening the Releases page"); OpenPage(info); return; }
                    // p was verified on the worker thread (WinVerifyTrust can block on the network, so never here) and is held open since
                    ShowUpdateStatus("Updating to " + info.Tag + " - installing...");
                    try {
                        exiting = true;
                        if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); trayIcon = null; }   // release before the installer replaces us
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p.Path, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /FORCECLOSEAPPLICATIONS /SMPID=" + System.Diagnostics.Process.GetCurrentProcess().Id) { UseShellExecute = false });   // v113: the installer waits for this process to exit before copying (it used to race us and leave the old exe in place)
                        System.Windows.Application.Current.Shutdown();
                    } catch { p.Dispose(); exiting = false; updating = false; ShowUpdateStatus("Update failed - opening the Releases page"); OpenPage(info); }
                }));
            });
        }
        void ShowUpdateStatus(string text) {
            if (updateNotice == null || updateNoticeText == null) return;
            updateNoticeText.Text = text; updateNoticeText.ToolTip = text;
            if (portableUpdate == null) SetUpdBtn("↻  Check for updates", Ui.Text);   // the check itself is done
            updateNotice.Visibility = Visibility.Visible;
        }
        static string DataDir() { return Seam.Headless ? Seam.Dir : AppDomain.CurrentDomain.BaseDirectory; }
        static void OpenLink(string url) { if (Seam.Headless) Seam.Open(url); else Elevate.OpenUrl(url); }
        static void Stream(bool on) { if (Seam.Headless) Seam.Stream = on; else if (on) GrpcStream.Start(); else GrpcStream.Stop(); }
        void OpenPage(Updater.Info info) { OpenLink(info != null && info.PageUrl != null ? info.PageUrl : Updater.ReleasesPage); }
        // start-with-Windows is managed in-app (per-user HKCU Run key - the silent installer can't ask)
        static string RunKeyPath { get { return Seam.Headless ? Seam.RunKey : @"Software\Microsoft\Windows\CurrentVersion\Run"; } }
        static bool StartWithWindowsOn() {
            try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath)) return k != null && k.GetValue("StarMaster") != null; } catch { return false; }
        }
        static void SetStartWithWindows(bool on) {
            try {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath)) {
                    if (on) k.SetValue("StarMaster", "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --minimized");
                    else k.DeleteValue("StarMaster", false);
                }
            } catch { }
        }
        internal static bool RunningFromInstallDir() {
            if (Seam.Headless) return Seam.Installed;
            try { string i = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarMaster"); string e = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); return string.Equals(Path.GetFullPath(e).TrimEnd('\\'), Path.GetFullPath(i).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); } catch { return false; }
    }

    }

    // ===== shared widgets (static on MainWindow for AddKeyDialog reuse) =====
    public partial class MainWindow {
        public static Border Btn(string text, Brush bg, Brush fg, bool bold, Action onClick) {
            TextBlock tb = new TextBlock { Text = text, Foreground = fg, FontSize = 11.5, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center };
            Border b = new Border { Background = bg, CornerRadius = new CornerRadius(10), Padding = new Thickness(13, 10, 13, 10), Cursor = Cursors.Hand, Child = tb, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (bg == Ui.Card2) { b.BorderBrush = Ui.Line2; b.BorderThickness = new Thickness(1); }
            if (onClick != null) b.MouseLeftButtonUp += delegate { onClick(); };
            return b;
        }
        Border Toggle(bool on, Action<bool> changed) { Action<bool> ignore; return Toggle(on, changed, out ignore); }
        // setState lets callers flip the switch's visuals programmatically (without firing `changed`) - used by the overlay show/hide hotkey to keep this switch in sync
        Border Toggle(bool on, Action<bool> changed, out Action<bool> setState) {
            // v100: a worded switch - "ON"/"OFF" printed in the track opposite the knob, so the state is obvious at a glance
            Border track = new Border { Width = 56, Height = 22, CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            Grid inner = new Grid();
            TextBlock word = new TextBlock { FontSize = 8.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            Ellipse knob = new Ellipse { Width = 16, Height = 16, Fill = Ui.Knob, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
            inner.Children.Add(word); inner.Children.Add(knob); track.Child = inner; bool[] st = { on };
            Action<bool> apply = delegate (bool v) {
                st[0] = v; track.Background = v ? (Brush)Ui.AccentGrad() : Ui.Line2;
                knob.HorizontalAlignment = v ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                word.Text = v ? "ON" : "OFF"; word.Foreground = v ? Ui.Ink : Ui.Text;
                word.HorizontalAlignment = v ? HorizontalAlignment.Left : HorizontalAlignment.Right; word.Margin = v ? new Thickness(9, 0, 0, 0) : new Thickness(0, 0, 8, 0);
            };
            apply(on);
            track.MouseLeftButtonUp += delegate { apply(!st[0]); if (changed != null) changed(st[0]); };
            setState = apply;
            return track;
        }
        UIElement Check(string text, bool on, Action<bool> changed) {
            StackPanel s = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
            s.Children.Add(Toggle(on, changed)); s.Children.Add(new TextBlock { Text = "  " + text, Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            return s;
        }
        TextBox TextField(string v) { return new TextBox { Text = v, Background = Ui.Bg, Foreground = Ui.Text, CaretBrush = Ui.Accent, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Padding = new Thickness(10, 7, 10, 7), FontSize = 10.5, FontFamily = Ui.Mono }; }
        TextBlock Caps(string t) { return new TextBlock { Text = t.ToUpper(), Foreground = Ui.Faint, FontSize = 9.5 }; }
        FrameworkElement Sp(int w) { return new Border { Width = w }; }

        // ---------- tray + lifecycle ----------
        void BuildTray() {
            trayIcon = new System.Windows.Forms.NotifyIcon();
            try { trayIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }
            if (trayIcon.Icon == null) trayIcon.Icon = System.Drawing.SystemIcons.Application;   // a Visible NotifyIcon with no icon never appears -> app would be unreachable
            trayIcon.Text = "StarMaster"; trayIcon.Visible = true;
            System.Windows.Forms.ContextMenuStrip m = new System.Windows.Forms.ContextMenuStrip();
            m.BackColor = System.Drawing.Color.FromArgb(23, 29, 51); m.ForeColor = System.Drawing.Color.FromArgb(230, 236, 251); m.ShowImageMargin = false;
            m.Items.Add("Open StarMaster", null, delegate { Restore(); });
            m.Items.Add("Exit StarMaster", null, delegate { exiting = true; Close(); });
            m.Opening += delegate { ScaleTrayMenu(m); };
            trayIcon.ContextMenuStrip = m;
            // We usually run elevated (v93), and UIPI then blocks Explorer's "TaskbarCreated" broadcast - so after an
            // Explorer (re)start, NotifyIcon never re-adds itself. Let that one message through, process-wide.
            try { ChangeWindowMessageFilter(RegisterWindowMessage("TaskbarCreated"), 1); } catch { }
            // A logon-time launch can register the icon before the shell/DPI settle, leaving a blank slot.
            // Re-assert it twice once the desktop is up (cheap: one NIM_MODIFY each).
            int reasserts = 0;
            DispatcherTimer t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(15) };
            t.Tick += delegate { RefreshAppIcons(); if (++reasserts >= 2) t.Stop(); else t.Interval = TimeSpan.FromSeconds(45); };
            t.Start();
            trayIcon.MouseClick += delegate (object s, System.Windows.Forms.MouseEventArgs e) { if (e.Button == System.Windows.Forms.MouseButtons.Left) Restore(); };   // single left-click opens; right-click still shows the menu
        }
        // WinForms (no per-monitor DPI support on .NET Framework without app.config) sizes the menu from the cached
        // system DPI - 96 for a logon-time launch - so it came out half-size on a 200% screen. Size it in PIXELS from
        // the real DPI of the monitor it opens on.
        double trayMenuScale = 0;
        void ScaleTrayMenu(System.Windows.Forms.ContextMenuStrip m) {
            double s = MonitorScale(true);
            if (s == trayMenuScale) return;
            trayMenuScale = s;
            m.Font = new System.Drawing.Font("Segoe UI", (float)(14 * s), System.Drawing.GraphicsUnit.Pixel);
            int h = (int)(10 * s), v = (int)(5 * s);
            m.Padding = new System.Windows.Forms.Padding((int)(2 * s));
            foreach (System.Windows.Forms.ToolStripItem it in m.Items) it.Padding = new System.Windows.Forms.Padding(h, v, h, v);
        }
        void Restore() { Dispatcher.BeginInvoke(new Action(delegate { ShowInTaskbar = true; Visibility = Visibility.Visible; Show(); if (WindowState == WindowState.Minimized) WindowState = shownState; Activate(); ApplyOverlay(); })); }   // surface in shownState (Maximised by default, or the size the user left it at); preserved across the tray Hide()/Show() cycle. ApplyOverlay() brings the on-desktop overlay back now that the window is up.
        void OnClosing(object s, System.ComponentModel.CancelEventArgs e) {
            SaveConfig();
            if (!exiting && trayIcon != null && trayIcon.Icon != null && trayIcon.Visible) { if (WindowState != WindowState.Minimized) shownState = WindowState; e.Cancel = true; Hide(); ApplyOverlay(); return; }   // overlay keeps running while we're in the tray; remember the visible state so it comes back the same. ApplyOverlay() drops the on-desktop overlay unless the game is running (it stays put over SC).
            timer.Stop(); if (monTimer != null) monTimer.Stop(); FpsMon.Stop(); if (monWin != null) { monWin.Close(); monWin = null; }
            hookVk = 0;   // the hook thread is a background thread and ends with the process
            if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); }
        }

        // ---------- config ----------
        static bool IsColour(string hex) { return Regex.IsMatch(hex, "^#*[0-9A-Fa-f]{6}"); }   // what Ui.C can read; anything else keeps the default
        void LoadConfig() {
            commands = new List<Cmd>(); overrides = new List<LocOverride>(); autostart = false; focusGuard = true; startMinimized = false; winTitleField = "Star Citizen";
            try {
                if (File.Exists(cfgPath)) foreach (string line in File.ReadAllLines(cfgPath)) {
                    string ln = line.Trim(); if (ln.Length == 0 || ln.StartsWith("#")) continue;
                    if (line.StartsWith("ovr=")) { LocOverride o = LocOverrides.Decode(line.Substring(4).TrimEnd('\r', '\n')); if (o != null) overrides.Add(o); continue; }   // before the '|' command-row test: a name may contain '|'
                    if (ln.IndexOf('|') >= 0) { string[] f = ln.Split('|'); if (f.Length >= 7) { Cmd c = new Cmd(); c.Label = f[0]; c.Shift = f[1] == "1"; c.Ctrl = f[2] == "1"; c.Alt = f[3] == "1"; c.Key = f[4]; double iv; if (!double.TryParse(f[5], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out iv)) iv = 600; c.Interval = (int)Math.Max(1, Math.Min(3600, iv)); c.Enabled = f[6] == "1"; if (f.Length == 8 && f[7].StartsWith("enc.")) c.Label = UnEsc(f[7].Substring(4)); commands.Add(c); } }
                    else if (ln.IndexOf('=') > 0) { string[] kv = ln.Split(new char[] { '=' }, 2); string k = kv[0].Trim().ToLower(), v = kv[1].Trim(); if (k.StartsWith("enc.")) { k = k.Substring(4); v = UnEsc(v); } if (k == "autostart") autostart = v == "1"; else if (k == "bind_backups") bindBackupDir = v.Length > 0 ? v : null; else if (k == "focusguard") focusGuard = v == "1"; else if (k == "startminimized") startMinimized = v == "1"; else if (k == "wintitle") winTitleField = v; else if (k == "starstrings_build") ssInstalledBuild = v; else if (k == "starstrings_root") ssRootCfg = v; else if (k == "starstrings_channel") ssChannelCfg = v; else if (k == "lastcheck") { long t; if (long.TryParse(v, out t) && t > 0 && t <= DateTime.MaxValue.Ticks) lastUpdateCheck = new DateTime(t); } else if (k == "mon_overlay") monOverlayOn = v == "1"; else if (k == "mon_lock") monLocked = v == "1"; else if (k == "mon_activeonly") monActiveOnly = v == "1"; else if (k == "mon_ovx") { int x; if (int.TryParse(v, out x)) monOvX = x; } else if (k == "mon_ovy") { int y; if (int.TryParse(v, out y)) monOvY = y; } else if (k == "mon_ovalpha") { int a; if (int.TryParse(v, out a)) monOvAlpha = a; } else if (k == "mon_ovcolor") { if (IsColour(v)) monOvColor = v; } else if (k == "mon_colors") monColors = v == "1"; else if (k == "mon_nameovr") monNameOvr = v == "1"; else if (k == "mon_cpuname") monCpuName = v; else if (k == "mon_gpuname") monGpuName = v; else if (k == "mon_cpunamecol") { if (IsColour(v)) monCpuNameCol = v; } else if (k == "mon_gpunamecol") { if (IsColour(v)) monGpuNameCol = v; } else if (k == "mon_fps") monFpsOn = v == "1"; else if (k == "mon_textalpha") { int t; if (int.TryParse(v, out t)) monTextAlpha = t; } else if (k == "theme") Ui.ApplyTheme(Ui.FindTheme(v)); else if (k == "mon_hotkey_on") monHotkeyOn = v == "1"; else if (k == "mon_hotkey") { if (v.Length > 0) monHotkey = v; } else if (k == "migr_hotkey_right") migrHotkeyRight = v == "1"; else if (k == "screen_on") screenOn = v == "1"; else if (k == "screen_code") SecondScreen.Code = v; else if (k.StartsWith("voice_")) VoiceConfig(k, v); else if (k == "spawn_chat_off") spawnChatOff = v == "1"; else if (k == "spawn_hud_off") spawnHudOff = v == "1"; else if (k == "spawn_done") spawnDone = v; else if (k == "visor_auto") visorAutoDone = v; else if (k == "tel_auto") telAuto = v == "1"; else if (k == "doors_auto") doorsAutoDone = v; else if (k == "ahud_auto") ahudAutoDone = v; else if (k == "mfd_auto") mfdAutoDone = v; else if (k == "tel_pass") telPass = v; }
                }
            } catch { }
            // Always-present locked defaults: back-fill any that are missing (incl. for users upgrading from a pre-v4 config that only had Wipe Visor) and mark existing ones locked so they can't be deleted.
            foreach (Cmd def in DefaultCmds()) {
                Cmd existing = null;
                foreach (Cmd c in commands) if (string.Equals(c.Label, def.Label, StringComparison.OrdinalIgnoreCase)) { existing = c; break; }
                if (existing == null) commands.Add(def); else existing.Locked = true;
            }
        }
        // The built-in keystrokes that every user gets and cannot delete. Enabled-state and key/interval stay user-editable; the label is fixed (so back-fill matching stays stable).
        static Cmd[] DefaultCmds() {
            return new Cmd[] {
                new Cmd { Label = "Wipe Visor", Alt = true, Key = "X", Interval = 600, Enabled = true, Locked = true },
                new Cmd { Label = "Auto Accept", Key = "[", Interval = 1, Enabled = false, Locked = true },
            };
        }
        // config.txt is one line per setting, trimmed, and a '|' makes a line a keystroke. Text the player typed that doesn't fit that is
        // written escaped as enc.<key>=..., which older versions skip; everything else is written as it always was.
        static string Esc(string s) {
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < s.Length; i++) { char ch = s[i]; if (ch == '%' || ch == '|' || ch == '\r' || ch == '\n' || (i == 0 || i == s.Length - 1) && char.IsWhiteSpace(ch)) b.Append('%').Append(((int)ch).ToString("X4")); else b.Append(ch); }
            return b.ToString();
        }
        static string UnEsc(string s) { return Regex.Replace(s, "%([0-9A-Fa-f]{4})", delegate (Match m) { return ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString(); }); }
        static readonly char[] LineBreaks = { '\r', '\n' };
        static void Put(StringBuilder sb, string key, string v) {
            v = v ?? ""; bool split = v.IndexOf('|') >= 0 || v.IndexOfAny(LineBreaks) >= 0;
            if (!split) sb.AppendLine(key + "=" + v);
            if (split || v.Trim() != v) sb.AppendLine("enc." + key + "=" + Esc(v));
        }
        // Label|Shift|Ctrl|Alt|Key|Interval|Enabled. A label that doesn't fit gets a name close to it there, and the real one in an 8th field, which older versions skip.
        static string CmdLine(Cmd c) {
            string l = c.Label ?? "", safe = l.Replace("|", "/").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (safe.StartsWith("#") || safe.StartsWith("ovr=")) safe = "'" + safe;
            return safe + "|" + (c.Shift ? "1" : "0") + "|" + (c.Ctrl ? "1" : "0") + "|" + (c.Alt ? "1" : "0") + "|" + c.Key + "|" + c.Interval + "|" + (c.Enabled ? "1" : "0") + (safe == l ? "" : "|enc." + Esc(l));
        }
        void SaveConfig() {
            try {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# StarMaster config");
                sb.AppendLine("autostart=" + (autostart ? "1" : "0"));
                sb.AppendLine("focusguard=" + (focusGuard ? "1" : "0"));
                sb.AppendLine("startminimized=" + (startMinimized ? "1" : "0"));
                Put(sb, "wintitle", winTitleBox != null ? winTitleBox.Text : winTitleField);
                Put(sb, "starstrings_build", ssInstalledBuild);
                Put(sb, "starstrings_root", scRoot != null ? scRoot.Text : ssRootCfg);
                Put(sb, "starstrings_channel", ssChannel != null ? ssChannel.Value : ssChannelCfg);
                sb.AppendLine("lastcheck=" + lastUpdateCheck.Ticks);
                if (monWin != null) { monOvX = monWin.Left; monOvY = monWin.Top; }
                sb.AppendLine("mon_overlay=" + (monOverlayOn ? "1" : "0"));
                sb.AppendLine("mon_lock=" + (monLocked ? "1" : "0"));
                sb.AppendLine("mon_activeonly=" + (monActiveOnly ? "1" : "0"));
                sb.AppendLine("mon_ovx=" + (int)monOvX);
                sb.AppendLine("mon_ovy=" + (int)monOvY);
                sb.AppendLine("mon_ovalpha=" + monOvAlpha);
                sb.AppendLine("mon_ovcolor=" + monOvColor);
                sb.AppendLine("mon_colors=" + (monColors ? "1" : "0"));
                sb.AppendLine("mon_nameovr=" + (monNameOvr ? "1" : "0"));
                Put(sb, "mon_cpuname", monCpuNameBox != null ? monCpuNameBox.Text : monCpuName);
                Put(sb, "mon_gpuname", monGpuNameBox != null ? monGpuNameBox.Text : monGpuName);
                sb.AppendLine("mon_cpunamecol=" + monCpuNameCol);
                sb.AppendLine("mon_gpunamecol=" + monGpuNameCol);
                sb.AppendLine("mon_fps=" + (monFpsOn ? "1" : "0"));
                sb.AppendLine("mon_textalpha=" + monTextAlpha);
                sb.AppendLine("mon_hotkey_on=" + (monHotkeyOn ? "1" : "0"));
                sb.AppendLine("mon_hotkey=" + monHotkey);
                sb.AppendLine("migr_hotkey_right=" + (migrHotkeyRight ? "1" : "0"));
                sb.AppendLine("visor_auto=" + visorAutoDone);
                if (telAuto) sb.AppendLine("tel_auto=1");
                Put(sb, "bind_backups", bindBackupDir); sb.AppendLine("doors_auto=" + doorsAutoDone); sb.AppendLine("ahud_auto=" + ahudAutoDone); sb.AppendLine("mfd_auto=" + mfdAutoDone);
                sb.AppendLine("screen_on=" + (screenOn ? "1" : "0"));
                VoiceSaveConfig(sb);
                sb.AppendLine("spawn_chat_off=" + (spawnChatOff ? "1" : "0")); sb.AppendLine("spawn_hud_off=" + (spawnHudOff ? "1" : "0")); sb.AppendLine("spawn_done=" + spawnDone); Put(sb, "tel_pass", telPass);
                Put(sb, "screen_code", SecondScreen.Code);
                sb.AppendLine("theme=" + Ui.Current.Name);
                sb.AppendLine("# name overrides: ovr=Group<TAB>Key<TAB>Original<TAB>Name");
                foreach (LocOverride o in overrides) sb.AppendLine("ovr=" + LocOverrides.Encode(o));
                sb.AppendLine("# commands: Label|Shift|Ctrl|Alt|Key|Interval|Enabled");
                foreach (Cmd c in commands) sb.AppendLine(CmdLine(c));
                File.WriteAllText(cfgPath, sb.ToString());
            } catch { }
        }
    }

    // custom dark dropdown
    // The options of one setting: equal widths while they fit, so rows line up; in a small window each gets the room its word needs
    public class SegPanel : Panel {
        const double Roomy = 88;
        double widest, total;
        protected override Size MeasureOverride(Size avail) {
            double h = 0; widest = Roomy; total = 0;
            foreach (UIElement c in InternalChildren) { c.Measure(new Size(double.PositiveInfinity, avail.Height)); widest = Math.Max(widest, c.DesiredSize.Width); total += c.DesiredSize.Width; h = Math.Max(h, c.DesiredSize.Height); }
            return new Size(Math.Min(widest * InternalChildren.Count, avail.Width), h);
        }
        protected override Size ArrangeOverride(Size s) {
            int n = InternalChildren.Count; double x = 0; bool equal = s.Width + 0.5 >= widest * n;
            foreach (UIElement c in InternalChildren) {
                double w = equal ? s.Width / n : total <= s.Width ? c.DesiredSize.Width + (s.Width - total) / n : c.DesiredSize.Width * s.Width / total;
                c.Arrange(new Rect(x, 0, w, s.Height)); x += w;
            }
            return s;
        }
    }

    public class Dropdown : Border {
        Popup popup; StackPanel list; TextBlock label; public string Value;
        public Action<string> OnChange;   // fired when the user picks an item (optional; most call sites just read Value on demand)
        public Dropdown(string[] items, string initial, double minW) {
            Background = Ui.Bg; BorderBrush = Ui.Line2; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(8); Padding = new Thickness(11, 7, 9, 7); Cursor = Cursors.Hand; MinWidth = minW; VerticalAlignment = VerticalAlignment.Center;
            DockPanel dp = new DockPanel();
            TextBlock arr = new TextBlock { Text = " ▾", Foreground = Ui.Dim, FontSize = 9.5, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(arr, Dock.Right); dp.Children.Add(arr);
            label = new TextBlock { Foreground = Ui.Text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }; dp.Children.Add(label);
            Child = dp;
            list = new StackPanel();
            popup = new Popup { PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Child = new Border { Background = Ui.Card2, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = list, MinWidth = minW } };
            SetItems(items, initial);
            MouseLeftButtonUp += delegate { if (list.Children.Count > 0) popup.IsOpen = !popup.IsOpen; };
        }
        public void SetItems(string[] items, string initial) {
            list.Children.Clear();
            string sel = null;
            if (!string.IsNullOrEmpty(initial)) foreach (string mm in items) if (mm == initial) { sel = initial; break; }
            if (sel == null && items.Length > 0) sel = items[0];
            Value = sel != null ? sel : "";
            foreach (string it in items) {
                string cur = it;
                Border row = new Border { Padding = new Thickness(12, 8, 12, 8), Cursor = Cursors.Hand, Child = new TextBlock { Text = cur, Foreground = Ui.Text, FontSize = 11 } };
                row.MouseEnter += delegate { row.Background = Ui.Hover; };
                row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += delegate { Value = cur; label.Text = cur; popup.IsOpen = false; if (OnChange != null) OnChange(cur); };
                list.Children.Add(row);
            }
            label.Text = Value;
        }
    }

    // horizontal load bar: a rounded track with a star-sized fill column (auto-scales to its container width)
    public class MonBar : Border {
        ColumnDefinition fillCol, restCol; Border fill;
        public MonBar(double height) {
            Height = height; CornerRadius = new CornerRadius(height / 2); Background = Ui.Inset; BorderBrush = Ui.Line; BorderThickness = new Thickness(1); ClipToBounds = true;
            Grid g = new Grid();
            fillCol = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
            restCol = new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) };
            g.ColumnDefinitions.Add(fillCol); g.ColumnDefinitions.Add(restCol);
            fill = new Border { Background = Ui.Good, CornerRadius = new CornerRadius(height / 2) }; Grid.SetColumn(fill, 0); g.Children.Add(fill);
            Child = g;
        }
        public void Set(double pct) { if (pct < 0) pct = 0; if (pct > 100) pct = 100; fillCol.Width = new GridLength(pct, GridUnitType.Star); restCol.Width = new GridLength(100 - pct, GridUnitType.Star); fill.Background = Ui.Load(pct); }
    }

    // a small dark slider that snaps to `step`-sized increments (used for overlay opacity 0-100 in 10% steps)
    public class MonSlider : Canvas {
        Border fill, knob; double w = 170, h = 22; int step; Action<int> cb; bool drag; int val;
        public MonSlider(int initial, int step, Action<int> cb) : this(initial, step, cb, 170) { }
        public MonSlider(int initial, int step, Action<int> cb, double width) {
            w = width; this.step = step; this.cb = cb; Width = w; Height = h; Background = Brushes.Transparent; Cursor = Cursors.Hand;
            Border track = new Border { Width = w, Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
            Canvas.SetTop(track, (h - 6) / 2); Canvas.SetLeft(track, 0); Children.Add(track);
            fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.Accent };
            Canvas.SetTop(fill, (h - 6) / 2); Canvas.SetLeft(fill, 0); Children.Add(fill);
            knob = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Ui.Knob, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1) };
            Canvas.SetTop(knob, (h - 16) / 2); Children.Add(knob);
            MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { drag = true; CaptureMouse(); ApplyX(e.GetPosition(this).X); };
            MouseMove += delegate (object o, MouseEventArgs e) { if (drag) ApplyX(e.GetPosition(this).X); };
            MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { drag = false; ReleaseMouseCapture(); };
            // without a Width of its own it follows the room it gets
            SizeChanged += delegate { if (ActualWidth > 0 && Math.Abs(ActualWidth - w) > 0.01) { w = ActualWidth; track.Width = w; Apply(val, false); } };
            Apply(initial, false);
        }
        void ApplyX(double x) { Apply((int)System.Math.Round(x / w * 100), true); }
        void Apply(int pct, bool fire) {
            if (pct < 0) pct = 0; if (pct > 100) pct = 100;
            val = (int)System.Math.Round(pct / (double)step) * step;
            double fw = w * val / 100.0;
            fill.Width = fw < 0.5 ? 0.5 : fw;
            double kx = fw - 8; if (kx < 0) kx = 0; if (kx > w - 16) kx = w - 16; Canvas.SetLeft(knob, kx);
            if (fire && cb != null) cb(val);
        }
        public int Val { get { return val; } }
        public void SetVal(int pct) { Apply(pct, false); }   // programmatic set, no callback (v97 Graphics)
    }

    // the over-the-game OSD: a borderless, always-on-top, transparent window. Draggable; "lock" makes it click-through (WS_EX_TRANSPARENT) so clicks pass to the game.
    public class MonWindow : Window {
        TextBlock fpsCell; TextBlock[] cpuC, gpuC; bool locked, colors = true; Border box; StackPanel content;
        public MonWindow() {
            Title = "StarMaster Overlay";   // so Task Manager shows a name for this window
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
            // crisp overlay text (own top-level window, so it doesn't inherit MainWindow's TextOptions). Pixel-snap the
            // glyphs; ClearType auto-falls-back to grayscale AA on this transparent window, but Display mode is the win.
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            UseLayoutRounding = true;
            ShowActivated = false;   // never steal foreground when Show()n - else "Only show over SC" would show->activate->(SC no longer foreground)->hide in a 1s flicker loop, fighting Discord's overlay
            ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.Manual;
            box = new Border { Background = Ui.B2("#d8000000"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 11, 16, 12) };   // no border (just the rounded background)
            StackPanel s = new StackPanel();
            // 2 rows (CPU+RAM, GPU+VRAM). Col 0 = the FPS counter (spans both rows, vertically centred, no "FPS" label - keeps the overlay slim); cols 1-5 = Name | % | C | MEM | W. Auto columns => CPU and GPU line up; each cell coloured independently.
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // col 0: FPS (collapses to 0 width when FPS is off)
            for (int c = 0; c < 5; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition());
            fpsCell = new TextBlock { FontFamily = Ui.Mono, FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Ui.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 14, 0), Visibility = Visibility.Collapsed };
            Grid.SetRow(fpsCell, 0); Grid.SetRowSpan(fpsCell, 2); Grid.SetColumn(fpsCell, 0); g.Children.Add(fpsCell);
            cpuC = new TextBlock[5]; gpuC = new TextBlock[5];
            for (int c = 0; c < 5; c++) {
                cpuC[c] = Cell(c == 0); Grid.SetRow(cpuC[c], 0); Grid.SetColumn(cpuC[c], c + 1); g.Children.Add(cpuC[c]);
                gpuC[c] = Cell(c == 0); Grid.SetRow(gpuC[c], 1); Grid.SetColumn(gpuC[c], c + 1); g.Children.Add(gpuC[c]);
            }
            s.Children.Add(g);
            content = s; box.Child = s; Content = box;
            MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { if (!locked && e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
            SourceInitialized += delegate { Apply(); };
        }
        static TextBlock Cell(bool name) {
            return new TextBlock { FontFamily = Ui.Mono, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ui.White,
                TextAlignment = name ? TextAlignment.Left : TextAlignment.Right, HorizontalAlignment = name ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Margin = new Thickness(name ? 0 : 16, 1, 0, 1) };
        }
        public void SetColors(bool v) { colors = v; }
        public void Update(SysMon.Sample s) {
            if (s.Fps >= 0) { fpsCell.Text = (s.Fps > 0 ? s.Fps.ToString() : "--"); fpsCell.Visibility = Visibility.Visible; } else fpsCell.Visibility = Visibility.Collapsed;
            Set(cpuC, CleanName(s.CpuName), NameBrush(s.CpuBrand ?? s.CpuName, s.CpuNameColor), (int)(s.CpuTotal + 0.5), s.CpuTempC, s.RamUsedGB, s.RamTotalGB, s.RamPct, s.CpuPowerW, colors);
            if (s.GpuOk) Set(gpuC, CleanName(s.GpuName), NameBrush(s.GpuBrand ?? s.GpuName, s.GpuNameColor), s.GpuPct, s.GpuTempC, s.VramUsedGB, s.VramTotalGB, s.VramPct, s.GpuPowerW, colors);
            else Set(gpuC, CleanName(s.GpuName), NameBrush(s.GpuBrand ?? s.GpuName, s.GpuNameColor), -1, -1, 0, 0, -1, -1, colors);
        }
        // name colour: white if colours off; else the chosen override colour, else the brand colour
        Brush NameBrush(string name, string overrideHex) {
            if (!colors) return Ui.White;
            if (!string.IsNullOrEmpty(overrideHex)) return Ui.B(overrideHex);
            return BrandColor(name);
        }
        // fill one row. With colour on: name=brand, %/temp/MEM=load tiers, W=white. Colour off: everything white.
        static void Set(TextBlock[] c, string name, Brush nameBrush, int pct, int temp, double memUsed, double memTot, int memPct, int watt, bool color) {
            c[0].Text = name; c[0].Foreground = nameBrush;
            c[1].Text = pct >= 0 ? pct + "%" : "n/a"; c[1].Foreground = color && pct >= 0 ? Ui.Load(pct) : Ui.White;
            c[2].Text = temp >= 0 ? temp + "°C" : ""; c[2].Foreground = color ? Ui.LoadT(temp) : Ui.White;
            c[3].Text = memTot > 0 ? memUsed.ToString("0") + "GB" : ""; c[3].Foreground = color && memPct >= 0 ? Ui.Load(memPct) : Ui.White;
            c[4].Text = watt >= 0 ? watt + "W" : "";
        }
        static Brush BrandColor(string n) {
            if (n == null) return Ui.White;
            if (n.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Arc", StringComparison.OrdinalIgnoreCase) >= 0) return Ui.B("#3b82ff");   // Intel = vivid blue (v90)
            if (n.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0) return Ui.B("#2fe06a");   // NVIDIA = vivid green (v90)
            if (n.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Ryzen", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0) return Ui.B("#ff4040");   // AMD = vivid red (v90)
            return Ui.White;
        }
        // keep the brand, trim only redundant words: "NVIDIA GeForce RTX 5090" -> "NVIDIA RTX 5090", "AMD Ryzen 7 9800X3D 8-Core Processor" -> "AMD Ryzen 7 9800X3D"
        static string CleanName(string s) {
            if (s == null) return "";
            s = s.Replace("(R)", "").Replace("(TM)", "").Replace("(r)", "").Replace("(tm)", "").Replace("GeForce ", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, "\\s*\\d+-Core Processor", "");
            s = s.Replace(" Processor", "").Replace(" CPU", "");
            return System.Text.RegularExpressions.Regex.Replace(s, "\\s+", " ").Trim();
        }
        public void SetStyle(int boxAlpha, string rgb, int textAlpha) {
            try {
                if (boxAlpha < 0) boxAlpha = 0; if (boxAlpha > 100) boxAlpha = 100;
                byte a = (byte)(boxAlpha * 255 / 100);
                byte hit = a < 1 ? (byte)1 : a;   // keep the background just barely opaque so it stays draggable at 0%
                box.Background = Ui.B2(hit.ToString("x2") + (string.IsNullOrEmpty(rgb) ? "000000" : rgb.TrimStart('#')));
                if (textAlpha < 0) textAlpha = 0; if (textAlpha > 100) textAlpha = 100;
                if (content != null) content.Opacity = textAlpha / 100.0;
            } catch { }
        }
        public void SetLocked(bool v) { locked = v; Apply(); }
        void Apply() {
            try {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle; if (h == IntPtr.Zero) return;
                int ex = GetWindowLong(h, -20);                       // GWL_EXSTYLE (WPF manages WS_EX_LAYERED)
                ex |= 0x08000000;                                     // WS_EX_NOACTIVATE: never take foreground (a click on the overlay must not steal focus from the game)
                if (locked) ex |= 0x20; else ex &= ~0x20;             // WS_EX_TRANSPARENT: click-through when locked
                SetWindowLong(h, -20, ex);
            } catch { }
        }
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int n);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr h, int n, int v);
    }

    // The part of the start that is about rights (see Elevate.Decide): true = go on and show the app, false = quit, another copy takes
    // over. Someone always ends up running: a copy only quits once it has seen the next one, and otherwise carries on itself.
    static class Elevated {
        internal static Func<bool> Take = App.TakeMutex, Running = App.SomeoneRunning; internal static Action Free = App.FreeMutex;   // seams for TestsApp.cs
        internal static Func<string, string, int> Install = ServiceSetup.RunInstall;
        internal static int TaskMs = 30000;
        internal static bool Continue(Elevate.Start what, string exe, bool minimized) {
            string dir = Path.GetDirectoryName(exe);
            if (what == Elevate.Start.Run || Running()) return true;   // running already: the normal way on shows that copy and quits
            if (what == Elevate.Start.AskTask) {
                Elevate.WriteHop(dir, minimized ? "--minimized" : "");
                if (Elevate.RunTask() && Elevate.HopTaken(dir, TaskMs)) return false;
                Elevate.ReadHop(dir);   // (clears the file)
                return true;
            }
            // Holding the app's mutex keeps a second start (Start with Windows and a click, say) from doing the same thing at once
            if (!Take()) return true;
            if (what == Elevate.Start.Move) Install(null, dir);   // what it couldn't do shows on the tiles, which then offer Set up
            Free();
            // no use when Windows has only one set of rights for this user
            if (!Elevate.CanDropNow()) return true;
            return !Elevate.StartNormal(exe, Elevate.MovedArg + (minimized ? " --minimized" : ""), Running);
        }
    }

    // Windows' page file setting is machine-wide, so it is written by a separate elevated run of this exe (one Windows prompt). That
    // run takes a drive letter and one of our own sizes, and nothing else.
    static class PageFileSetup {
        internal static Func<string, bool> Fixed = delegate (string drive) { return new DriveInfo(drive).DriveType == DriveType.Fixed; };
        internal static Action<string[]> Write = delegate (string[] lines) {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PageFileCfg.Key, true)) k.SetValue(PageFileCfg.Value, lines, Microsoft.Win32.RegistryValueKind.MultiString);
        };
        public static int Ask(string exe, string drive, int gb) { return Elevate.RunElevated(exe, Elevate.PageFileArg + " " + drive.Substring(0, 1).ToUpperInvariant() + " " + gb); }
        // 0 = done, 2 = not something we ask for, 3 = Windows said no
        public static int Run(string drive, string gb) {
            try {
                int size = gb == "0" ? 0 : -1;
                foreach (int s in PageFileCfg.SizesGb) if (gb == s.ToString(System.Globalization.CultureInfo.InvariantCulture)) size = s;
                if (size < 0 || drive.Length != 1 || drive[0] < 'A' || drive[0] > 'Z' || !Fixed(drive + ":")) return 2;
                Write(PageFileCfg.Build(drive + ":", size));
                return 0;
            } catch { return 3; }
        }
    }

    public class App {
        // single-instance plumbing (shared by the installed and portable builds, per-user)
        public const string MutexName = "StarMaster.SingleInstance.v1";
        public const string ActivateEvent = "StarMaster.Activate.v1";
        // set by the installer's [Run] relaunch after a silent auto-update; MainWindow starts to the
        // tray when it's present (unless it's a true first run - no config yet - which always shows)
        public static bool MinimizedArg;
        static System.Threading.Mutex mtx;
        internal static bool TakeMutex() {
            bool first = false;
            try { mtx = new System.Threading.Mutex(true, MutexName, out first); } catch (UnauthorizedAccessException) { }   // an elevated copy has it
            if (!first && mtx != null) { mtx.Dispose(); mtx = null; }
            return first;
        }
        internal static void FreeMutex() { if (mtx != null) { mtx.ReleaseMutex(); mtx.Dispose(); mtx = null; } }
        internal static bool SomeoneRunning() {
            System.Threading.Mutex m;
            try { if (!System.Threading.Mutex.TryOpenExisting(MutexName, out m)) return false; m.Dispose(); return true; } catch (UnauthorizedAccessException) { return true; }
        }
        [STAThread]
        static void Main(string[] args) {
            // Per-monitor DPI (v72) - MUST be the first thing we do: WPF caches this switch the moment it
            // builds its first window, and there's no app.config to set it in (we ship a lone .exe). The
            // manifest asks Windows for PerMonitorV2, but WPF only scales to each window's own DPI - and
            // only re-scales on WM_DPICHANGED - when this "don't" switch is off. Without it the manifest
            // alone would be WORSE than before: no bitmap-stretching, but WPF would still lay out at the
            // stale start-up system DPI, i.e. a half-size window instead of a blurry one.
            try { AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false); } catch { }
            HookLibResolve();
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location, exeDir = Path.GetDirectoryName(exe);
            // the elevated runs we ask for ourselves: no UI, no single-instance mutex - just do it and exit
            if (args.Length > 0 && args[0].StartsWith("--elevated-", StringComparison.Ordinal)) {
                Environment.ExitCode = args[0] == Elevate.SetupArg && args.Length == 2 ? ServiceSetup.RunInstall(args[1], exeDir)
                    : args[0] == Elevate.PageFileArg && args.Length == 3 ? PageFileSetup.Run(args[1], args[2]) : 2;
                return;
            }
            bool viaTask = false, moved = false, admin = Elevate.IsAdmin();
            foreach (string a in args) {
                if (string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)) MinimizedArg = true;
                else if (a == Elevate.ViaTaskArg) viaTask = true;
                else if (a == Elevate.MovedArg) moved = true;
            }
            if (viaTask && Array.IndexOf(Elevate.ReadHop(exeDir).Split(' '), "--minimized") >= 0) MinimizedArg = true;   // started by the old admin task: our real arguments came via the hop file
            if (!Elevated.Continue(Elevate.Decide(admin, admin && Elevate.CanDrop(), MainWindow.RunningFromInstallDir(), Elevate.TaskExists(), viaTask, moved), exe, MinimizedArg)) return;
            bool createdNew = TakeMutex();
            if (!createdNew) {                                  // already running
                // A --minimized launch means "start in the background" - it must never pull the live instance
                // to the foreground. On boot the Start-with-Windows Run key can fire alongside a Windows
                // "restart apps" relaunch; only a deliberate re-run (no --minimized) should surface the window.
                if (!MinimizedArg) { try { System.Threading.EventWaitHandle.OpenExisting(ActivateEvent).Set(); } catch { } }
                return;
            }
            if (!Elevate.CanDrop()) {   // not in the rare copy that had to stay elevated: any program can turn a folder in these into a link to another one
                Updater.Sweep();
                try { foreach (string f in Directory.GetFiles(Path.GetTempPath(), "StarMaster-Setup-*.exe")) { try { File.Delete(f); } catch { } } } catch { }   // where v228 and older put them
            }
            System.Windows.Application app = new System.Windows.Application();
            app.Run(new MainWindow());
            // Don't orphan PresentMon (v75). Every exit path lands here - including the auto-updater, which
            // calls Shutdown() and used to leave its capture process running. Found one still alive 2 hours
            // and two updates later, surviving every later KillProc; new ones won't accumulate.
            try { FpsMon.Stop(); } catch { }
            MainWindow.CloseCpuSensors();
            GC.KeepAlive(mtx);
        }
        // LibreHardwareMonitorLib + its System.* dependencies live in <exe dir>\lib (v93). Their versions don't
        // match what LHM was built against exactly and we have no app.config for binding redirects, so resolve by
        // simple name from that folder. Hooked before anything can touch an LHM type.
        static void HookLibResolve() {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lib");
            AppDomain.CurrentDomain.AssemblyResolve += delegate (object s, ResolveEventArgs e) {
                try {
                    string p = Path.Combine(dir, new System.Reflection.AssemblyName(e.Name).Name + ".dll");
                    return File.Exists(p) ? System.Reflection.Assembly.LoadFrom(p) : null;
                } catch { return null; }
            };
        }
    }
}
