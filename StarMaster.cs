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
[assembly: System.Reflection.AssemblyFileVersion("246.0.0.0")]
[assembly: System.Reflection.AssemblyVersion("246.0.0.0")]
// Windows DLLs come from System32 only: without this, .NET looks in our own (user-writable) folder first
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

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
        public static bool GameInFront() { return string.Equals(ActiveProcessName(), "StarCitizen", StringComparison.OrdinalIgnoreCase); }
        public static int ActivePid() { if (Seam.Headless) return 0; try { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return pid; } catch { return 0; } }
        static void Key(byte vk, bool up) {
            uint sc = MapVirtualKey(vk, 0);
            uint flags = SCANCODE | (up ? KEYUP : 0);
            if (vk == 0xA5 || vk == 0xA3 || (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x5B || vk == 0x5C) flags |= EXTENDED;
            keybd_event(vk, (byte)sc, flags, UIntPtr.Zero);
        }
        public static void Hold(byte vk, bool down) { if (!Seam.Headless) Key(vk, !down); }   // press without letting go, or let go (auto run)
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
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string file, IntPtr zero, uint flags);
        // Drivers put nvml.dll in System32. Old ones had it only here; once it is loaded by full path, the imports below find it by name
        static void FindNvml() {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll");
            if (!File.Exists(Path.Combine(Environment.SystemDirectory, "nvml.dll")) && File.Exists(old)) LoadLibraryEx(old, IntPtr.Zero, 0x900);   // its own folder + System32
        }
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
        // stays optional: raplPkg is left null. (MonTick prefers the sensor service's Package sensor.)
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
                FindNvml();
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

    // ===== FPS (v229: captured by the sensor service, see StarMasterService.cs) =====
    // The service sends every program's frame rate; which one to show is picked here, as only we know what is in front.
    public static class FpsMon {
        static bool running; static int fps, targetPid, lastTick; static bool gotFrames;
        public static string TargetName = "";   // exe the FPS belongs to (e.g. "HaloCampaignEvolved.exe")
        public static bool Running { get { return running; } }
        // v75: an old number is never shown. No news from the service for 3 s, or nothing presenting any more -> 0, drawn as "—"
        public static bool GotFrames { get { return running && gotFrames && unchecked(Environment.TickCount - lastTick) <= SensorClient.StaleMs; } }
        public static int Fps { get { return GotFrames ? fps : 0; } }
        public static void Start() { running = true; }
        public static void Stop() { running = false; gotFrames = false; targetPid = 0; TargetName = ""; }

        // The program in front if it's presenting; else (e.g. StarMaster itself is in front) Star Citizen, ahead of whatever was in
        // front last (v90); else that one while it still presents, so a quick Alt-Tab doesn't blank it.
        public static void Pick(SensorReading r, int front) {
            if (r == null || !running) return;
            SensorApp best = null, sc = null, prev = null;
            foreach (SensorApp a in r.Apps) {
                if (a.Pid == Self) continue;
                if (a.Pid == front) best = a;
                if (a.Pid == targetPid) prev = a;
                if (string.Equals(a.Name, "StarCitizen.exe", StringComparison.OrdinalIgnoreCase) && (sc == null || a.Fps > sc.Fps)) sc = a;
            }
            best = best ?? sc ?? prev;
            gotFrames = best != null; if (best == null) return;
            targetPid = best.Pid; TargetName = best.Name; fps = best.Fps; lastTick = r.Tick;
        }
        static readonly int Self = System.Diagnostics.Process.GetCurrentProcess().Id;

        // until v228 we ran PresentMon ourselves: its copy and its output files aren't needed any more
        public static void DropLeftovers(string temp, string appFolder) {
            try { foreach (string f in Directory.GetFiles(temp, "StarMaster-fps-*.csv")) { try { File.Delete(f); } catch { } } } catch { }
            try { File.Delete(Path.Combine(appFolder, "PresentMon.exe")); } catch { }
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
        public static readonly SolidColorBrush Warn = B("#ffb83d"), HotO = B("#ff7a4d"), Crit = B("#ff5c5c"), White = B("#ffffff");   // overlay load tiers + overlay text
        public static readonly SolidColorBrush Good = B("#21cc6b"), Danger = B("#2e1519"), DangerFg = B("#ff5c5c");
        public static readonly SolidColorBrush SolidRed = B("#c42b1c"), OnSolidRed = B("#ffffff");   // the destroy button in a dialog (design guide, #251)   // the design guide's Good, Attention, Warning and Problem (#220)
        public static Brush Load(double p) { if (p >= 95) return Crit; if (p >= 90) return HotO; if (p >= 85) return Warn; return White; }   // usage/mem %: white <85 -> yellow 85 -> orange 90 -> red 95
        public static Brush LoadT(double t) { if (t >= 95) return Crit; if (t >= 88) return HotO; if (t >= 80) return Warn; return White; }   // temperature: white <80 -> yellow 80 -> orange 88 -> red 95

        // themed colours (live)
        public static readonly SolidColorBrush Bg = M(), Card = M(), Card2 = M(), Line = M(), Line2 = M(), Text = M(), Dim = M(), Faint = M(),
            Accent = M(), Accent2 = M(), Ink = M(), Inset = M(),
            Bone = M(), Mauve = M(),                       // logo ring + brackets
            TitleBg = M(), IconBg = M(), Hover = M(), Pressed = M(), Knob = M();   // title bar, card icon tiles, hover and pressed (design guide #222), toggle/slider knobs
        static readonly LinearGradientBrush grad = new LinearGradientBrush(Colors.White, Colors.White, 0);
        public static readonly LinearGradientBrush GradHover = new LinearGradientBrush(Colors.White, Colors.White, 0), GradPressed = new LinearGradientBrush(Colors.White, Colors.White, 0);   // the gradient lightened by 14 % and 28 % (design guide)
        public static readonly LinearGradientBrush WinBg = new LinearGradientBrush(Colors.Black, Colors.Black, 90);
        public static readonly LinearGradientBrush LogoGrad = new LinearGradientBrush(Colors.White, Colors.White, new Point(0, 0), new Point(1, 1));
        public static LinearGradientBrush AccentGrad() { return grad; }   // shared, so buttons/toggles follow the theme too
        // #255: Segoe Fluent Icons last, so an icon glyph (private-use range) inside a text is drawn from it
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI, Segoe Fluent Icons, Segoe MDL2 Assets"), Mono = new FontFamily("Consolas, Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");   // #219: card icons, one colour (design guide)
        // #219: the design guide's type sizes - card title, body (settings, buttons), detail rows and menu tabs, notes
        public const double FsDialog = 20, FsTitle = 15.5, FsBody = 14, FsDetail = 13, FsNote = 12;

        public static readonly Theme[] Themes = {
            //          name             bg         card       card2      line       line2      text       dim        faint      accent     accent2    ink        inset      gradA      gradB
            new Theme("Orchid",        "#110d13", "#19141c", "#211a25", "#2c2331", "#716677", "#efe6f0", "#a597ad", "#8d8294", "#e47ad0", "#f2b3e6", "#1c0f1b", "#140f17", "#ec8ada", "#d268c0").Logo("#ff9fd8", "#9b7bff"),
            new Theme("Ultraviolet",   "#0e0c17", "#16131f", "#1e1a29", "#2a2440", "#6c6681", "#ece8f6", "#9a93ad", "#89839a", "#a98bff", "#ff8fc7", "#120d22", "#120f1b", "#b69cff", "#9a72ff").Logo("#c9b2ff", "#7f5cff"),
            new Theme("Hot Magenta",   "#0f0f11", "#17171a", "#1f1f23", "#2a2a30", "#6b6a71", "#f1edf0", "#98939b", "#8b878e", "#ff3d8b", "#ffc2d9", "#1a0a12", "#121214", "#ff5c9d", "#f02a7c").Logo("#ff8ab8", "#d81f6a"),
            new Theme("Rose Steel",    "#111215", "#181a1e", "#202227", "#2a2d33", "#6b6d74", "#e9e8ec", "#959399", "#8b8a90", "#f2779a", "#c9b8d6", "#1c0e13", "#141518", "#f689a8", "#e2668a").Logo("#f9a7bd", "#b79ccf"),
            new Theme("Dusk",          "#140d14", "#1c131c", "#241926", "#33243a", "#746377", "#f3e8ef", "#a5929f", "#91838e", "#ff8fb0", "#ffb59c", "#1f0f15", "#170f17", "#ffa0bd", "#ff829f").Logo("#ffb3c8", "#ff9b7a"),
            new Theme("Quantum Amber", "#0e0f11", "#16181b", "#1d2024", "#2b2f34", "#696b6d", "#ece6da", "#968f82", "#8e887e", "#ffb547", "#ffd59a", "#1a1206", "#121316", "#ffc463", "#f0a032").Logo("#ffd27a", "#f08a24"),
            new Theme("Polaris",       "#0a1018", "#111a26", "#172232", "#223146", "#5c6e86", "#e4eef7", "#8798ab", "#7e8c9c", "#7cc8f0", "#bfe6fa", "#06121c", "#0d1520", "#93d3f4", "#5fb6e6").Logo("#b4e4fa", "#4f9fe0"),
            new Theme("Aurora",        "#0b0e16", "#141a2b", "#171d33", "#232a45", "#5667a1", "#e6ecfb", "#94a0c2", "#7985aa", "#79b0ff", "#a9c8ff", "#0a1228", "#0f1322", "#22d3ee", "#a855f7").Logo("#22d3ee", "#a855f7"),
        };
        public static Theme Current = Themes[0];
        public static Theme FindTheme(string name) { foreach (Theme t in Themes) if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) return t; return Themes[0]; }
        static Ui() { ApplyTheme(Themes[0]); }
        // #219: under Windows' high contrast the system's own colours replace the theme (design guide). Current stays the theme
        // the player chose: it is what config.txt, the theme picker and the web pages use; high contrast only changes the paint.
        internal static Func<bool> HighContrastOn = delegate { return SystemParameters.HighContrast; };
        static string H(Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }
        public static Theme HighContrastTheme() {
            string win = H(SystemColors.WindowColor), text = H(SystemColors.WindowTextColor), face = H(SystemColors.ControlColor), gray = H(SystemColors.GrayTextColor),
                hi = H(SystemColors.HighlightColor), hiText = H(SystemColors.HighlightTextColor), link = H(SystemColors.HotTrackColor);
            //               name             bg   card card2 line  line2 text  dim   faint accent accent2 ink     inset gradA gradB
            return new Theme("High contrast", win, win, face, text, text, text, text, gray, link,  hi,     hiText, win,  hi,   hi).Logo(hi, hi);
        }
        public static void ApplyTheme(Theme t) {
            Current = t;
            if (HighContrastOn()) t = HighContrastTheme();
            Color bg = C(t.Bg), card2 = C(t.Card2), accent = C(t.Accent), dim = C(t.Dim), faint = C(t.Faint), text = C(t.Text);
            Bg.Color = bg; Card.Color = C(t.Card); Card2.Color = card2; Line.Color = C(t.Line); Line2.Color = C(t.Line2);
            Text.Color = text; Dim.Color = dim; Faint.Color = faint; Accent.Color = accent; Accent2.Color = C(t.Accent2); Ink.Color = C(t.Ink); Inset.Color = C(t.Inset);
            Bone.Color = text; Mauve.Color = Mix(dim, faint, 0.45); Knob.Color = Colors.White;   // #254: a white knob, on and off
            if (HighContrastOn()) Knob.Color = bg;   // #219: the off switch track is the text colour, so the knob takes the window colour to stay visible
            TitleBg.Color = Mix(bg, Colors.Black, 0.3); IconBg.Color = Mix(card2, accent, 0.08); Hover.Color = Mix(card2, accent, 0.13); Pressed.Color = Mix(card2, accent, 0.06);   // in Aurora these are the guide's #24304E and #1D263F
            grad.GradientStops[0].Color = C(t.GradA); grad.GradientStops[1].Color = C(t.GradB);
            GradHover.GradientStops[0].Color = Mix(C(t.GradA), Colors.White, 0.14); GradHover.GradientStops[1].Color = Mix(C(t.GradB), Colors.White, 0.14);
            GradPressed.GradientStops[0].Color = Mix(C(t.GradA), Colors.White, 0.28); GradPressed.GradientStops[1].Color = Mix(C(t.GradB), Colors.White, 0.28);
            LogoGrad.GradientStops[0].Color = C(t.LogoA ?? t.GradA); LogoGrad.GradientStops[1].Color = C(t.LogoB ?? t.GradB);
            WinBg.GradientStops[0].Color = Mix(bg, C(t.Card), 0.45); WinBg.GradientStops[1].Color = Mix(bg, Colors.Black, 0.15);
        }

        // #222, the design guide's hover and press: they change at once. A raised button takes Hover and Pressed, a gradient
        // button the lightened gradients; any other background (a red Stop button, a plain row) is left alone.
        static Brush HoverOf(Brush rest) { return rest == Card2 ? (Brush)Hover : rest == grad ? GradHover : null; }
        static Brush PressOf(Brush rest) { return rest == Card2 ? (Brush)Pressed : rest == grad ? GradPressed : null; }
        static bool Ours(Brush b) { return b == Hover || b == Pressed || b == GradHover || b == GradPressed; }
        public static void HoverPress(Border b) {
            Brush[] rest = { null };
            Action enter = delegate { if (Ours(b.Background)) return; Brush h = HoverOf(b.Background); if (h != null) { rest[0] = b.Background; b.Background = h; } };
            b.MouseEnter += delegate { enter(); };
            b.MouseLeave += delegate { if (rest[0] != null && Ours(b.Background)) b.Background = rest[0]; rest[0] = null; };
            b.PreviewMouseLeftButtonDown += delegate { Brush r = rest[0] ?? b.Background; Brush p = PressOf(r); if (p != null) { rest[0] = r; b.Background = p; } };
            b.PreviewMouseLeftButtonUp += delegate { if (rest[0] != null && Ours(b.Background)) b.Background = HoverOf(rest[0]); };
            // a click may give the button a new background (on/off buttons): show that one hovered once the click is done
            b.MouseLeftButtonUp += delegate { b.Dispatcher.BeginInvoke(new Action(delegate { if (b.IsMouseOver) enter(); })); };
        }
        // #223, keyboard (design guide): Tab reaches it, Enter or Space clicks it (sent as the same mouse-up a click makes),
        // the focus ring shows only for the keyboard, and while disabled it is at 40 % and out of the Tab order.
        public static void Keyboard(FrameworkElement e) {
            Border b = e as Border;
            e.Focusable = true;
            e.FocusVisualStyle = FocusRing(b != null ? b.CornerRadius.TopLeft : 4);
            e.KeyDown += delegate (object o, KeyEventArgs k) {
                if ((k.Key != Key.Enter && k.Key != Key.Space) || !e.IsEnabled || k.OriginalSource != e) return;
                k.Handled = true;
                e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
            };
            e.IsEnabledChanged += delegate { e.Opacity = e.IsEnabled ? 1.0 : 0.4; };
        }
        static readonly Dictionary<double, Style> focusRings = new Dictionary<double, Style>();
        // The focus ring (design guide): 2 px in the accent, 2 outside the control, following its corners.
        // #255, design guide: icons are Segoe Fluent Icons, written as their glyphs inside the text
        public static void Say(TextBlock t, string s) { t.Text = s; }   // the glyph comes from Segoe Fluent Icons through the font's fallback (Font, Mono)
        public static Style FocusRing(double radius) {
            Style cached; if (focusRings.TryGetValue(radius, out cached)) return cached;
            FrameworkElementFactory ring = new FrameworkElementFactory(typeof(Border));
            ring.SetValue(FrameworkElement.MarginProperty, new Thickness(-4));
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius + 4));
            // bound, not set: a sealed style freezes the brushes set in it, and ApplyTheme recolours Accent in place
            ring.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding { Source = Accent });
            Style style = new Style(typeof(Control));
            style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = ring }));
            style.Seal();
            focusRings[radius] = style;
            return style;
        }
        // A row that is plain until hovered: Hover under the mouse, Pressed while held.
        public static void RowHoverPress(Border r) {
            Keyboard(r);
            r.MouseEnter += delegate { r.Background = Hover; };
            r.MouseLeave += delegate { r.Background = Brushes.Transparent; };
            r.PreviewMouseLeftButtonDown += delegate { r.Background = Pressed; };
            r.PreviewMouseLeftButtonUp += delegate { if (r.IsMouseOver) r.Background = Hover; };
        }
        // The soft shadow under menus, drop-down lists and tooltips (design guide): 4 down, 16 blur, black at 22 %.
        public static System.Windows.Media.Effects.DropShadowEffect MenuShadow() {
            return new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, Opacity = 0.22, BlurRadius = 16, ShadowDepth = 4, Direction = 270 };
        }
        // Tooltips (design guide): radius 4, the raised colour, the strong line, the menu shadow, text 12.
        public static Style ToolTipStyle() {
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            // bound, not set, as in FocusRing: the style would lock these shared brushes and ApplyTheme could no longer recolour them
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding { Source = Card2 });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding { Source = Line2 });
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetValue(Border.PaddingProperty, new Thickness(8, 4, 8, 5));
            border.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 4, 12, 20));
            border.SetValue(UIElement.EffectProperty, MenuShadow());
            border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            Style style = new Style(typeof(ToolTip));
            style.Setters.Add(new Setter(Control.ForegroundProperty, new System.Windows.Data.Binding { Source = Text }));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, Font));
            style.Setters.Add(new Setter(ToolTip.HasDropShadowProperty, false));
            style.Setters.Add(new Setter(Control.OverridesDefaultStyleProperty, true));
            style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ToolTip)) { VisualTree = border }));
            return style;
        }
        // Something appears (design guide): it fades in over 167 ms and a menu also slides into place over 200 ms. Not when
        // Windows animations are off.
        public static void Appear(FrameworkElement e, bool slide) {
            if (!SystemParameters.ClientAreaAnimation) return;
            System.Windows.Media.Animation.CubicEase ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            e.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(167)) { EasingFunction = ease });
            if (!slide) return;
            TranslateTransform move = e.RenderTransform as TranslateTransform ?? new TranslateTransform();
            e.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }
    }

    // small modal to add / edit a keystroke
    public partial class MainWindow : Window {
        public const string Version = "246";
        public const string VersionDate = "2026-12-31";   // bump alongside Version at release time
        static string DefaultScRoot { get { return Seam.Headless ? Path.Combine(Seam.Dir, "sc") : @"C:\Program Files\Roberts Space Industries\StarCitizen"; } }
        string cfgPath; int[] CurrentVer;

        // keep-alive
        List<Cmd> commands = new List<Cmd>();
        StackPanel cmdPanel; TextBlock statusText; Border statusDot; Border startBtn; TextBlock startLbl;
        bool running = false, focusGuard = true, autostart = false, startMinimized = false;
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
        bool sensorSetupBusy;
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
            PreviewKeyDown += delegate (object o, KeyEventArgs k) { if (Shortcut(k.Key == Key.System ? k.SystemKey : k.Key, Keyboard.Modifiers)) k.Handled = true; };   // #252: Ctrl+1-6 and Ctrl+comma, only while this window has the focus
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

            Grid root = new Grid { Margin = new Thickness(24, 12, 24, 24) };   // #219: 24 from the window's edges (design guide)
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
            if (!Seam.Headless) System.Threading.ThreadPool.QueueUserWorkItem(delegate { SysMon.Init(); if (!Elevate.CanDrop()) FpsMon.DropLeftovers(Path.GetTempPath(), Elevate.AppData); });   // NVML init is slow - do it off the UI thread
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
            SecondScreen.Press = ScreenPress; SecondScreen.Keys = ScreenKeys; SecondScreen.Names = ScreenNames; SecondScreen.Theme = delegate { return Ui.Current.Json(); };
            SecondScreen.Icon = delegate (int px) { using (System.Drawing.Bitmap b = DrawIcon(false, px)) using (MemoryStream m = new MemoryStream()) { b.Save(m, System.Drawing.Imaging.ImageFormat.Png); return m.ToArray(); } };   // the home-screen icon for phones   // v119: the second screen's Controls buttons
            // The binding editor. It reads the shared SC-folder field live rather than
            // caching it, so changing the field in the UI changes where the editor deploys to.
            // HomeRoot/ICloudRoot are left unset: the profile lives in StarMaster's own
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
            // #219: follow Windows' high contrast as it is switched on or off
            SystemParameters.StaticPropertyChanged += delegate (object o, System.ComponentModel.PropertyChangedEventArgs e) {
                if (e.PropertyName == "HighContrast") Dispatcher.BeginInvoke(new Action(delegate { Ui.ApplyTheme(Ui.Current); RefreshAppIcons(); }));
            };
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
            if (monFpsOn) FpsMon.Start();   // FPS defaults on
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
        // The tray, taskbar and editor window icons are drawn with GDI+, never with WPF: in a copy that Windows starts right after a
        // boot, WPF's RenderTargetBitmap gives an empty picture for as long as it runs (v243, seen live: 0 visible pixels).
        static System.Drawing.Color Gdi(SolidColorBrush b) { return Gdi(b.Color); }
        static System.Drawing.Color Gdi(Color c) { return System.Drawing.Color.FromArgb(c.R, c.G, c.B); }
        static System.Drawing.Drawing2D.GraphicsPath RoundRect(float x, float y, float w, float h, float r) {
            System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath(); float d = 2 * r;
            p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        // editor = false: LogoMark (same geometry as there and in Make-Icon.ps1); true: two joysticks on the same tile (v212), as in web\editor.html
        static System.Drawing.Bitmap DrawIcon(bool editor, int px) {
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
            using (System.Drawing.SolidBrush ink = new System.Drawing.SolidBrush(Gdi(Ui.Ink))) {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.ScaleTransform(px / 64f, px / 64f);
                System.Drawing.RectangleF box = editor ? new System.Drawing.RectangleF(0, 0, 64, 64) : new System.Drawing.RectangleF(2, 2, 60, 60);
                using (System.Drawing.Drawing2D.LinearGradientBrush grad = new System.Drawing.Drawing2D.LinearGradientBrush(box, Gdi(Ui.LogoGrad.GradientStops[0].Color), Gdi(Ui.LogoGrad.GradientStops[1].Color), System.Drawing.Drawing2D.LinearGradientMode.ForwardDiagonal)) {
                    grad.WrapMode = System.Drawing.Drawing2D.WrapMode.TileFlipXY;
                    using (System.Drawing.Drawing2D.GraphicsPath tile = RoundRect(box.X, box.Y, box.Width, box.Height, 14)) g.FillPath(grad, tile);
                    if (!editor) using (System.Drawing.Drawing2D.GraphicsPath star = new System.Drawing.Drawing2D.GraphicsPath()) {
                        float[] q = { 32, 7, 36.5f, 27.5f, 57, 32, 36.5f, 36.5f, 32, 57, 27.5f, 36.5f, 7, 32, 27.5f, 27.5f, 32, 7 };   // point, control, point, ...
                        for (int i = 0; i < 16; i += 4) star.AddBezier(q[i], q[i + 1], (q[i] + 2 * q[i + 2]) / 3, (q[i + 1] + 2 * q[i + 3]) / 3, (q[i + 4] + 2 * q[i + 2]) / 3, (q[i + 5] + 2 * q[i + 3]) / 3, q[i + 4], q[i + 5]);
                        star.CloseFigure(); g.FillPath(ink, star);
                    } else foreach (float x in new float[] { 17, 47 }) {
                        using (System.Drawing.Drawing2D.GraphicsPath foot = RoundRect(x - 13, 47, 26, 9, 4)) g.FillPath(ink, foot);
                        g.FillRectangle(ink, x - 2.8f, 24, 5.6f, 24); g.FillEllipse(ink, x - 10, 7.5f, 20, 20); g.FillEllipse(grad, x - 5.8f, 11.7f, 5.6f, 5.6f);
                    }
                }
            }
            return bmp;
        }
        // The window's icon as a real .ico: WPF uses its pictures as they are, while it would redraw a single one (with the same empty result).
        static System.Windows.Media.Imaging.BitmapSource WindowIcon() {
            int[] sizes = { 256, 128, 96, 64, 48, 40, 32, 24, 20, 16 }; MemoryStream ico = new MemoryStream(), all = new MemoryStream(); BinaryWriter w = new BinaryWriter(ico);
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            foreach (int s in sizes) using (System.Drawing.Bitmap b = DrawIcon(false, s)) using (MemoryStream one = new MemoryStream()) {
                b.Save(one, System.Drawing.Imaging.ImageFormat.Png);
                w.Write((byte)s); w.Write((byte)s); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write((int)one.Length); w.Write(6 + 16 * sizes.Length + (int)all.Length); one.WriteTo(all);
            }
            all.WriteTo(ico); ico.Position = 0;
            return new System.Windows.Media.Imaging.IconBitmapDecoder(ico, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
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
                if (edBig == IntPtr.Zero) { edBig = HIcon(true, 96); edSmall = HIcon(true, Math.Max(16, (int)Math.Round(16 * MonitorScale(false)))); }
                if (SendMessageTimeout(w, WM_GETICON, (IntPtr)1, IntPtr.Zero, ABORTIFHUNG, 100, out was) == IntPtr.Zero || was == edBig) continue;
                SendMessageTimeout(w, WM_SETICON, (IntPtr)1, edBig, ABORTIFHUNG, 100, out was); SendMessageTimeout(w, WM_SETICON, IntPtr.Zero, edSmall, ABORTIFHUNG, 100, out was);
            }
        }
        static IntPtr HIcon(bool editor, int px) { using (System.Drawing.Bitmap b = DrawIcon(editor, px)) return b.GetHicon(); }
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
            try { Icon = WindowIcon(); } catch { }
            try { IntPtr b = edBig, s = edSmall; edBig = edSmall = IntPtr.Zero; DressEditor(); if (b != IntPtr.Zero) { DestroyIcon(b); DestroyIcon(s); } } catch { }
            try {
                if (trayIcon == null) return;
                int px = Math.Max(16, (int)Math.Round(16 * MonitorScale(false)));   // small-icon size at the tray's real DPI (32 at 200%)
                IntPtr h = HIcon(false, px);
                trayIcon.Icon = System.Drawing.Icon.FromHandle(h);
                if (trayHicon != IntPtr.Zero) DestroyIcon(trayHicon);
                trayHicon = h;
            } catch { }
        }

        // ---------- custom title bar (v82) ----------
        const double TitleBarH = 34;
        Grid frame; Border frameBorder; TextBlock titleText, maxGlyph;
        UIElement TitleBar() {
            Grid bar = new Grid { Background = Ui.Bg };   // #254: the background colour, a 1 px line below
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            FrameworkElement tlogo = LogoMark(18); tlogo.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(tlogo);
            titleText = new TextBlock { Text = Title, Foreground = Ui.Dim, FontSize = Ui.FsNote, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            left.Children.Add(titleText);
            bar.Children.Add(left);
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal };
            btns.Children.Add(CaptionBtn("", false, delegate { SystemCommands.MinimizeWindow(this); })); ((Border)btns.Children[0]).ToolTip = "Minimize";
            Border mx = CaptionBtn("", false, delegate { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); });
            maxGlyph = (TextBlock)mx.Child; btns.Children.Add(mx); mx.ToolTip = "Maximize";
            btns.Children.Add(CaptionBtn("", true, delegate { SystemCommands.CloseWindow(this); })); ((Border)btns.Children[2]).ToolTip = "Close";   // -> OnClosing -> close-to-tray, as before
            Grid.SetColumn(btns, 1); bar.Children.Add(btns);
            bar.Children.Add(new Border { Height = 1, Background = Ui.Line, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false });
            Grid.SetColumnSpan(bar.Children[bar.Children.Count - 1], 2);
            return bar;
        }
        Border CaptionBtn(string glyph, bool close, Action click) {
            TextBlock g = new TextBlock { Text = glyph, FontFamily = Ui.Icons, FontSize = 10, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Border b = new Border { Width = 46, Height = TitleBarH, Background = Brushes.Transparent, Child = g };
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(b, true);   // clickable inside the caption area
            Brush hover = close ? Ui.B("#c42b1c") : Ui.Hover, pressed = close ? Ui.B("#a32416") : Ui.Pressed;   // #222: the guide's hover and pressed; Close is solid red
            b.MouseEnter += delegate { b.Background = hover; g.Foreground = close ? Brushes.White : Ui.Text; };
            b.MouseLeave += delegate { b.Background = Brushes.Transparent; g.Foreground = Ui.Dim; };
            b.PreviewMouseLeftButtonDown += delegate { b.Background = pressed; };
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
            if (maxGlyph != null) ((Border)maxGlyph.Parent).ToolTip = maxed ? "Restore" : "Maximize";   // #254: the tooltip says what the button does now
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
            ver.Inlines.Add(new Run("Version " + Version) { Foreground = Ui.Faint, FontSize = Ui.FsNote });   // #254: "Version 123 · date" at 12, faint
            ver.Inlines.Add(new Run("  ·  " + VersionDate) { Foreground = Ui.Faint, FontSize = Ui.FsNote });
            ttl.Children.Add(ver);
            DockPanel.SetDock(ttl, Dock.Left); d.Children.Add(ttl);
            // v214: every screen has its own tab; the app's own settings sit behind the one at the far right
            UIElement sw = ScreenSwitch(); DockPanel.SetDock(sw, Dock.Left); d.Children.Add(sw);
            Border st = HeaderPill(); st.Padding = new Thickness(2); scrTabs["Settings"] = ScreenTab("Settings", delegate { ShowScreen("Settings"); }); TextBlock stt = (TextBlock)scrTabs["Settings"].Child; stt.Inlines.Clear(); stt.Inlines.Add(new Run("\uE713") { FontFamily = Ui.Icons }); stt.Inlines.Add(new Run("  Settings")); scrTabs["Settings"].ToolTip = "Settings  (Ctrl+,)"; st.Child = scrTabs["Settings"];   // #254: the gear icon and the word
            DockPanel.SetDock(st, Dock.Right); d.Children.Add(st);
            // #219: on the far right, what StarMaster is connected to and its state (design guide: header)
            Border hs = HeaderPill(); StackPanel hsp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            hdrDot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            hdrText = new TextBlock { FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center };
            hsp.Children.Add(hdrDot); hsp.Children.Add(hdrText); hs.Child = hsp; hs.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(hs, Dock.Right); d.Children.Add(hs); HeaderState();
            // hands-off update status line: only there while an update installs itself, is blocked, or (a loose copy) is available
            updateNotice = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
            updateNotice.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = Ui.Good, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            updateNoticeText = new TextBlock { Text = "", Foreground = Ui.Text, FontSize = Ui.FsDetail, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480 };
            updateNotice.Children.Add(updateNoticeText);
            Ui.Keyboard(updateNotice);
            updateNotice.MouseLeftButtonUp += delegate { if (portableUpdate != null) OpenPage(portableUpdate); };
            DockPanel.SetDock(updateNotice, Dock.Right); d.Children.Add(updateNotice);
            StyleScreenTabs("Dashboard");
            return d;
        }
        // ---------- Settings (v214): what used to fill the top bar. Built before the other screens, which read scRoot. ----------
        // #254, design guide (Settings): cards General, Appearance, Updates, then StarMaster's own, each with a heading
        FrameworkElement SettingsScreen() {
            DockPanel scRow = new DockPanel();   // #219: Browse at the right, the folder takes what is left
            scRoot = TextField(ssRootCfg.Length > 0 ? ssRootCfg : DefaultScRoot); scRoot.VerticalAlignment = VerticalAlignment.Center; scRoot.Padding = new Thickness(0);
            scRootNow = scRoot.Text.Trim(); scRoot.ToolTip = scRootNow; scRoot.TextChanged += delegate { scRootNow = scRoot.Text.Trim(); scRoot.ToolTip = scRootNow; };
            // v83: pick-only - the path comes from the Explorer folder picker, so it's always a real directory
            // v84: plain display text (no box, not clickable) - Browse... is the way to change it
            scRoot.IsReadOnly = true; scRoot.IsHitTestVisible = false; scRoot.Focusable = false; scRoot.Background = Brushes.Transparent; scRoot.BorderThickness = new Thickness(0);
            scRoot.FontFamily = Ui.Font; scRoot.FontSize = Ui.FsDetail; scRoot.Foreground = Ui.Text;
            Border browse = Btn("Browse...", Ui.Card2, Ui.Text, false, delegate { PickScFolder(); });
            browse.Padding = new Thickness(14, 0, 14, 0); browse.Height = 28; browse.Margin = new Thickness(18, 0, 0, 0); browse.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(browse, Dock.Right); scRow.Children.Add(browse); scRow.Children.Add(scRoot);
            StackPanel body; DockPanel head;
            Border general = CardShell(out body, out head, "\uE713", "General", "how StarMaster starts");
            SettingRows(body, SettingRow("Start with Windows", "Opens StarMaster when you sign in.", Toggle(StartWithWindowsOn(), delegate (bool v) { SetStartWithWindows(v); })),
                SettingRow("Start hidden", "Opens in the tray, next to the clock.", Toggle(startMinimized, delegate (bool v) { startMinimized = v; SaveConfig(); })));
            // colour theme picker (v91) - switches live, no restart
            StackPanel thr = new StackPanel { Orientation = Orientation.Horizontal };
            thr.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = Ui.Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            string[] tn = new string[Ui.Themes.Length]; for (int i = 0; i < tn.Length; i++) tn[i] = Ui.Themes[i].Name;
            Dropdown th = new Dropdown(tn, Ui.Current.Name, 160);
            th.OnChange = delegate (string v) { Ui.ApplyTheme(Ui.FindTheme(v)); RefreshAppIcons(); SaveConfig(); };
            thr.Children.Add(th);
            Border look = CardShell(out body, out head, "\uE790", "Appearance", "colours");
            SettingRows(body, SettingRow("Theme", "Colours of StarMaster and the binding editor.", thr));
            updBtn = Btn("\uE72C  Check for updates", Ui.Card2, Ui.Text, false, delegate { if (portableUpdate != null) OpenPage(portableUpdate); else CheckUpdate(false); }); updBtnLbl = (TextBlock)updBtn.Child; updBtn.Height = 28;
            Border upd = CardShell(out body, out head, "\uE895", "Updates", "new versions");
            SettingRows(body, SettingRow("Version " + Version, "Released " + VersionDate + ". New versions install by themselves.", updBtn));
            Border game = CardShell(out body, out head, "\uE7FC", "Star Citizen", "the game");
            SettingRows(body, SettingRowWide("Star Citizen folder", "The folder that holds LIVE, HOTFIX and so on.", scRow),
                // the same setting as on the Telemetry tab, kept in sync by TelRefresh
                SettingRow("Game telemetry", "Live flight data for second screens and voice alerts. More on the Telemetry tab.", Toggle(false, delegate (bool v) { TelWrite(v, true); }, out telHeaderSet)));
            StackPanel left = new StackPanel { Margin = new Thickness(0, 0, 9, 0) };
            general.Margin = new Thickness(0, 0, 0, 18); look.Margin = new Thickness(0, 0, 0, 18);
            left.Children.Add(general); left.Children.Add(look); left.Children.Add(upd);
            game.Margin = new Thickness(9, 0, 0, 0);
            Grid g = new Grid { Visibility = Visibility.Collapsed };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(left); Grid.SetColumn(game, 1); g.Children.Add(game);
            return g;
        }
        // rows with a 1 px line between them, none above the first (design guide)
        static void SettingRows(StackPanel body, params UIElement[] rows) {
            for (int i = 0; i < rows.Length; i++) { if (i == 0) ((Border)rows[i]).BorderThickness = new Thickness(0); body.Children.Add(rows[i]); }
        }
        // a control that needs the width goes under the label (design guide)
        UIElement SettingRowWide(string label, string help, FrameworkElement control) {
            StackPanel t = new StackPanel();
            t.Children.Add(new TextBlock { Text = label, Foreground = Ui.Text, FontSize = Ui.FsBody });
            t.Children.Add(new TextBlock { Text = help, Foreground = Ui.Dim, FontSize = Ui.FsNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) });
            t.Children.Add(control);
            return new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 12), Child = t };
        }
        UIElement SettingRow(string label, string help, FrameworkElement control) {
            Grid g = new Grid { MinHeight = 34 };   // #254: the label and its note on the left, the control at the right edge
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
            t.Children.Add(new TextBlock { Text = label, Foreground = Ui.Text, FontSize = Ui.FsBody });
            t.Children.Add(new TextBlock { Text = help, Foreground = Ui.Dim, FontSize = Ui.FsNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(t);
            control.HorizontalAlignment = HorizontalAlignment.Right; control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1); g.Children.Add(control);
            return new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 12), Child = g };
        }
        Border HeaderPill() { return new Border { Height = 38, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(12), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center }; }
        // ---------- in-app modal overlay (replaces every OS popup / MessageBox) ----------
        UIElement BuildOverlay() {
            // #251, design guide: the page behind at black 50 %, the box raised with the menu shadow, radius 15, padding 24, at most 420 wide
            overlayHost = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)), Visibility = Visibility.Collapsed };
            overlayHost.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; };   // modal: swallow background clicks
            overlayCard = new Border { Background = Ui.Card2, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(15), Padding = new Thickness(24), MaxWidth = DialogMax, MinWidth = 300, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Effect = Ui.MenuShadow() };
            KeyboardNavigation.SetTabNavigation(overlayCard, KeyboardNavigationMode.Cycle);   // the focus stays inside while it is open
            KeyboardNavigation.SetDirectionalNavigation(overlayCard, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetTabNavigation(overlayHost, KeyboardNavigationMode.Cycle);
            overlayHost.KeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Escape && overlayHost.Visibility == Visibility.Visible) { e.Handled = true; HideOverlay(); } };   // Esc closes every dialog
            overlayHost.Children.Add(overlayCard);
            return overlayHost;
        }
        const double DialogMax = 420;
        IInputElement overlayBack; UIElement overlayFocus;   // what had the focus before the dialog; what gets it first (Cancel for a destroy)
        void HideOverlay() {
            bool was = overlayHost.Visibility == Visibility.Visible;
            overlayHost.Visibility = Visibility.Collapsed; overlayCard.Child = null; overlayCard.MaxWidth = DialogMax;
            UIElement back = overlayBack as UIElement; overlayBack = null;
            if (was && back != null && back.IsVisible) back.Focus();   // the focus goes back to what opened it
        }
        StackPanel DialogShell(string title, double width) {
            StackPanel s = new StackPanel(); if (width > 0) s.Width = width;
            s.Children.Add(new TextBlock { Text = title, Foreground = Ui.Text, FontSize = Ui.FsDialog, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
            return s;
        }
        void ShowOverlay(UIElement content) {
            if (overlayHost.Visibility != Visibility.Visible) overlayBack = Keyboard.FocusedElement;
            UIElement first = overlayFocus; overlayFocus = null;
            overlayCard.Child = content; overlayCard.MaxWidth = DialogMax; overlayHost.Visibility = Visibility.Visible;   // a message over a wide list is 420 again
            Dispatcher.BeginInvoke(new Action(delegate {   // the focus moves into the dialog (a form may then put it in its own field)
                if (overlayCard.Child != content || overlayCard.IsKeyboardFocusWithin) return;
                if (first != null) first.Focus(); else overlayCard.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }), DispatcherPriority.Input);
        }
        // the action on the left and Cancel on the right, equally wide (design guide)
        static Grid DialogButtons(Border action, Border cancel) {
            Grid g = new Grid { Margin = new Thickness(0, 20, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
            action.Margin = new Thickness(0, 0, 5, 0); g.Children.Add(action);
            if (cancel != null) { cancel.Margin = new Thickness(5, 0, 0, 0); Grid.SetColumn(cancel, 1); g.Children.Add(cancel); }
            return g;
        }
        // an action that destroys something: solid red with white text (design guide)
        static Border DestroyBtn(string text, Action onClick) { Border b = Btn(text, Ui.SolidRed, Ui.OnSolidRed, true, onClick); b.BorderBrush = Ui.SolidRed; b.BorderThickness = new Thickness(1); return b; }
        // a yes/no confirm, in-app
        void ShowConfirm(string title, string msg, string okText, Action onOk) { ShowConfirm(title, msg, okText, onOk, false); }
        // destroy: the action deletes or overwrites something - solid red, and the focus starts on Cancel
        void ShowConfirm(string title, string msg, string okText, Action onOk, bool destroy) {
            StackPanel s = DialogShell(title, 0);
            s.Children.Add(new TextBlock { Text = msg, Foreground = Ui.Dim, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 0, 16, 0);
            Action go = delegate { HideOverlay(); if (onOk != null) onOk(); };
            Border ok = destroy ? DestroyBtn(okText, go) : Btn(okText, Ui.AccentGrad(), Ui.Ink, true, go); ok.Padding = new Thickness(16, 0, 16, 0);
            s.Children.Add(DialogButtons(ok, cancel));
            if (destroy) overlayFocus = cancel;
            ShowOverlay(s);
        }
        // an OK-only message, in-app
        void ShowAlert(string title, string msg) {
            StackPanel s = DialogShell(title, 0);
            s.Children.Add(new TextBlock { Text = msg, Foreground = Ui.Dim, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
            Border ok = Btn("OK", Ui.AccentGrad(), Ui.Ink, true, delegate { HideOverlay(); }); ok.Padding = new Thickness(16, 0, 16, 0);
            s.Children.Add(DialogButtons(ok, null)); ShowOverlay(s);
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
            TextBlock err = new TextBlock { Foreground = Ui.DangerFg, FontSize = Ui.FsNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            s.Children.Add(err);
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 0, 16, 0);
            Border save = Btn("Save", Ui.AccentGrad(), Ui.Ink, true, null); save.Padding = new Thickness(20, 0, 20, 0);
            Ui.Keyboard(save);
            save.MouseLeftButtonUp += delegate {
                string k = key.Text.Trim();
                if (Vk.Map(k) == 0) { err.Text = "Key '" + k + "' not recognized. Use A-Z, 0-9, F1-F12, Space, Enter, Tab, Esc, [ or ]."; err.Visibility = Visibility.Visible; return; }
                int iv; if (!int.TryParse(interval.Text.Trim(), out iv)) iv = 600; if (iv < 1) iv = 1; if (iv > 3600) iv = 3600;
                Cmd r = new Cmd { Label = label.Text.Trim().Length > 0 ? label.Text.Trim() : "Command", Shift = sh[0], Ctrl = ct[0], Alt = al[0], Key = k, Interval = iv, Enabled = true };
                HideOverlay(); if (onSave != null) onSave(r);
            };
            s.Children.Add(DialogButtons(save, cancel));
            ShowOverlay(s);
        }
        TextBlock FormLbl(string t) { return new TextBlock { Text = t, Foreground = Ui.Dim, FontSize = Ui.FsNote, Margin = new Thickness(0, 8, 0, 4) }; }
        TextBox FormTb(string v) { return new TextBox { Text = v, Background = Ui.Bg, Foreground = Ui.Text, CaretBrush = Ui.Accent, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Padding = new Thickness(7, 5, 7, 5), FontSize = Ui.FsDetail }; }
        UIElement ModBtn(string t, bool[] state) { Border b = Btn(t, state[0] ? (Brush)Ui.AccentGrad() : Ui.Card2, state[0] ? Ui.Ink : Ui.Text, false, null); b.Margin = new Thickness(0, 0, 8, 0); b.Padding = new Thickness(14, 0, 14, 0); b.MouseLeftButtonUp += delegate { state[0] = !state[0]; b.Background = state[0] ? (Brush)Ui.AccentGrad() : Ui.Card2; ((TextBlock)b.Child).Foreground = state[0] ? Ui.Ink : Ui.Text; }; return b; }

        UIElement Cards() {
            // 2 x 2 tiles that fill the window (v215: System Monitor moved to the Overlay tab)
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            FrameworkElement ka = MacrosCard(); Grid.SetRow(ka, 0); Grid.SetColumn(ka, 0); ka.Margin = new Thickness(0, 0, 9, 18); ka.VerticalAlignment = VerticalAlignment.Stretch; g.Children.Add(ka);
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
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "\uEDA2", "Windows page file", "—");
            head.Margin = new Thickness(0);
            // the page file reading is the card subtitle; dropdown + Set sit on the right of the header row
            pageFileTxt = (TextBlock)((StackPanel)head.Children[1]).Children[1];
            pageFileTxt.FontFamily = Ui.Mono; pageFileTxt.FontSize = Ui.FsDetail; pageFileTxt.Margin = new Thickness(0, 2, 0, 0);
            pageFileTxt.ToolTip = "Windows page file (virtual memory). Star Citizen uses a lot of memory - a small page file can cause crashes.\nGreen: 32 GB or more. Yellow: 16-32 GB. Red: under 16 GB or none.\nSet changes it (admin); Windows applies it after a restart.";
            StackPanel pfRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            List<string> pfItems = new List<string>(); pfItems.Add(PageFileCfg.Label(0)); foreach (int g in PageFileCfg.SizesGb) pfItems.Add(PageFileCfg.Label(g));
            string pfDrive; int pfNow = PageFileCfg.Describe(ReadPagingFiles(), out pfDrive);
            pfDrop = new Dropdown(pfItems.ToArray(), PageFileCfg.Label(PageFileCfg.Nearest(pfNow)), 130); pfRow.Children.Add(pfDrop);
            pfSetBtn = Btn("Set", Ui.Card2, Ui.Text, false, delegate { PageFileSet(); }); pfSetBtn.Padding = new Thickness(14, 0, 14, 0);   // 32, as the drop-down beside it
            pfSetBtn.Margin = new Thickness(8, 0, 0, 0); pfRow.Children.Add(pfSetBtn);
            DockPanel.SetDock(pfRow, Dock.Right); head.Children.Add(pfRow);
            UpdatePageFile();
            return card;
        }
        // ---------- shader cache card (half-width tile) ----------
        FrameworkElement ShaderCacheCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "\uE790", "Shader Cache", "cache clear + VFX texture streaming tweaks");
            shaderSizeTxt = new TextBlock { Text = "Cache size: checking...", Foreground = Ui.Text, FontSize = Ui.FsDetail, FontFamily = Ui.Mono, Margin = new Thickness(0, 0, 28, 0) };
            shaderClrBtn = Btn("\uE74D  Clear shader cache", Ui.Danger, Ui.DangerFg, true, delegate { if (shaderBtnEnabled) ClearShaderCache(); }); shaderClrBtn.Padding = new Thickness(18, 0, 18, 0); shaderClrBtn.HorizontalAlignment = HorizontalAlignment.Left;
            shaderClrBtn.ToolTip = "Deletes the shader cache at %LOCALAPPDATA%\\Star Citizen - safe, the game rebuilds it on next launch. Close Star Citizen first.";
            StackPanel clrRow = new StackPanel { Orientation = Orientation.Horizontal }; clrRow.Children.Add(shaderClrBtn);
            shaderSizeTxt.Margin = new Thickness(16, 0, 0, 0); shaderSizeTxt.VerticalAlignment = VerticalAlignment.Center; clrRow.Children.Add(shaderSizeTxt); body.Children.Add(clrRow);
            shaderRunNote = new TextBlock { Text = "Star Citizen is running - close it to clear the cache or apply tweaks.", Foreground = Ui.Warn, FontSize = Ui.FsNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed }; body.Children.Add(shaderRunNote);
            shaderStatus = new TextBlock { Text = "", Foreground = Ui.Dim, FontSize = Ui.FsNote, FontFamily = Ui.Mono, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) }; body.Children.Add(shaderStatus);
            // --- VFX texture streaming (user.cfg CVars from the CVars catalog) ---
            body.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 12, 0, 10) });
            DockPanel capRow = new DockPanel { LastChildFill = false };
            TextBlock cvCap = Caps("VFX streaming - user.cfg"); DockPanel.SetDock(cvCap, Dock.Left); capRow.Children.Add(cvCap);
            cvCurrent = new TextBlock { Text = "", Foreground = Ui.Dim, FontSize = Ui.FsNote, FontFamily = Ui.Mono, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(cvCurrent, Dock.Right); capRow.Children.Add(cvCurrent);
            body.Children.Add(capRow);
            cvMipsDef = CVars.Find("r_texturesStreamingVFXDesiredMips"); cvPreDef = CVars.Find("e_ParticleTexturePreLoading");
            cvMipChoices = new string[cvMipsDef.Max - cvMipsDef.Min + 1]; for (int i = 0; i < cvMipChoices.Length; i++) cvMipChoices[i] = CVars.ValueLabel(cvMipsDef, cvMipsDef.Min + i);
            cvMips = new Dropdown(cvMipChoices, CVars.ValueLabel(cvMipsDef, cvMipsDef.Def), 168); cvMips.OnChange = delegate (string v) { cvDirty = true; };
            StackPanel mipsRow = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Margin = new Thickness(0, 8, 0, 0), ToolTip = CvTip(cvMipsDef) };
            mipsRow.Children.Add(cvMips);
            mipsRow.Children.Add(new TextBlock { Text = cvMipsDef.Label, Foreground = Ui.Text, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) });
            body.Children.Add(mipsRow);
            DockPanel preRow = SwitchRow(cvPreDef.Label, Toggle(cvPreload, delegate (bool v) { cvPreload = v; cvDirty = true; }, out setCvPreloadVisual), 0);   // #219: label left, switch right
            preRow.Margin = new Thickness(0, 8, 0, 0); preRow.Background = Brushes.Transparent; preRow.ToolTip = CvTip(cvPreDef);
            body.Children.Add(preRow);
            StackPanel applyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            string[] chans = BackupOps.DetectChannels(scRoot != null ? scRoot.Text.Trim() : ""); if (chans.Length == 0) chans = new string[] { "LIVE", "HOTFIX" };
            cvChannel = new Dropdown(chans, Pick(chans, "LIVE"), 92); cvChannel.OnChange = delegate (string v) { cvDirty = false; CvRefresh(); };   // switching channel deliberately loads that channel's state
            applyRow.Children.Add(cvChannel); applyRow.Children.Add(Sp(9));
            cvApplyBtn = Btn("Apply to user.cfg", Ui.Card2, Ui.Text, false, delegate { if (cvBtnEnabled) CvApply(); }); cvApplyBtn.Padding = new Thickness(14, 0, 14, 0); applyRow.Children.Add(cvApplyBtn);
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
            Ui.Say(cvCurrent, (justApplied ? "\uE73E " : "") + (hasMips || hasPre
                ? "mips " + (hasMips ? mips.ToString() : "unset") + " · pre " + (hasPre ? (pre != 0 ? "on" : "off") : "unset")
                : "not set (game defaults)"));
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
            StackPanel body; DockPanel head; Border stats = CardShell(out body, out head, "\uE9D9", "Live stats", "what the overlay shows, and where each number comes from");
            body.Children.Add(StatGrid());   // v94: the CPU sensors / PresentMon boxes are gone - their status is in these tiles
            stats.Margin = new Thickness(9, 0, 0, 0); stats.VerticalAlignment = VerticalAlignment.Stretch; Grid.SetColumn(stats, 1); g.Children.Add(stats);
            return g;
        }
        FrameworkElement OverlayCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "\uE7F4", "Overlay", "live CPU / RAM / GPU / FPS over the game (no injection)");
            // overlay controls (in the body - the narrow column header has no room for them)
            DockPanel ov = SwitchRow("Show Overlay", Toggle(monOverlayOn, delegate (bool v) { monOverlayOn = v; ApplyOverlay(); }, out setOverlayToggleVisual), 8);
            body.Children.Add(ov);
            // global hotkey to show/hide the overlay - toggles it without alt-tabbing out of the game
            DockPanel hk = SwitchRow("Toggle overlay with a hotkey", Toggle(monHotkeyOn, delegate (bool v) { monHotkeyOn = v; HotkeyChanged(); }, out hkDashSet), 8);   // v102: shared with the Bindings tab
            body.Children.Add(hk);
            StackPanel hkr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            hkr.Children.Add(new TextBlock { Text = "Hotkey", Width = 64, Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center });
            monHotkeyDrop = new Dropdown(HotkeyChoices, HkLabel(monHotkey), 130) { IsEnabled = monHotkeyOn, Opacity = monHotkeyOn ? 1.0 : 0.4 };
            monHotkeyDrop.OnChange = delegate (string k) { monHotkey = HkKey(k); HotkeyChanged(); };
            hkr.Children.Add(monHotkeyDrop);
            body.Children.Add(hkr);
            DockPanel lk = SwitchRow("Lock Position", Toggle(monLocked, delegate (bool v) { monLocked = v; if (monWin != null) monWin.SetLocked(v); }), 8);
            body.Children.Add(lk);
            // only display the overlay while Star Citizen is the foreground window (hidden on the desktop / Alt-Tab / other apps)
            DockPanel ao = SwitchRow("Only show over Star Citizen", Toggle(monActiveOnly, delegate (bool v) { monActiveOnly = v; ApplyOverlay(); }), 8);
            body.Children.Add(ao);
            DockPanel cl = SwitchRow("Show Colours", Toggle(monColors, delegate (bool v) { monColors = v; if (monWin != null) monWin.SetColors(v); }), 8);
            body.Children.Add(cl);
            // custom CPU/GPU display names
            DockPanel no = SwitchRow("Override names (blank = detected)", Toggle(monNameOvr, delegate (bool v) { monNameOvr = v; if (monCpuNameBox != null) monCpuNameBox.IsEnabled = v; if (monGpuNameBox != null) monGpuNameBox.IsEnabled = v; }), 8);
            body.Children.Add(no);
            monCpuNameBox = TextField(monCpuName); monCpuNameBox.IsEnabled = monNameOvr; monCpuNameBox.TextChanged += delegate { monCpuName = monCpuNameBox.Text; };
            body.Children.Add(NameOverrideRow("CPU name", monCpuNameBox, monCpuNameCol, delegate (string h) { monCpuNameCol = h; }));
            monGpuNameBox = TextField(monGpuName); monGpuNameBox.IsEnabled = monNameOvr; monGpuNameBox.TextChanged += delegate { monGpuName = monGpuNameBox.Text; };
            body.Children.Add(NameOverrideRow("GPU name", monGpuNameBox, monGpuNameCol, delegate (string h) { monGpuNameCol = h; }));
            // FPS via PresentMon (reads frames via ETW). The Show-FPS toggle; PresentMon's health/status lives in its own box at the bottom (mirrors the CPU sensors box).
            DockPanel fp = SwitchRow("Show FPS", Toggle(monFpsOn, delegate (bool v) { ToggleFps(v); }), 14);
            body.Children.Add(fp);
            // box + text opacity sliders (10% steps)
            body.Children.Add(OpacityRow("Box Opacity", monOvAlpha, delegate (int v) { monOvAlpha = v; SetOverlayStyle(); }));
            body.Children.Add(OpacityRow("Text Opacity", monTextAlpha, delegate (int v) { monTextAlpha = v; SetOverlayStyle(); }));
            // overlay box colour (v88: "Box Colour" to match Box Opacity; wider swatches, each named underneath -
            // the colours are deliberately dark (it's a backdrop), so the names do the distinguishing)
            StackPanel coR = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 16) };
            coR.Children.Add(new TextBlock { Text = "Box Colour", Width = 96, Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) });
            string[] swatches = { "000000", "0a0e18", "10131c", "141a2b", "0a1a14", "1a0e12", "140a1e", "20242e" };
            string[] swNames = { "Black", "Navy", "Charcoal", "Slate", "Forest", "Wine", "Plum", "Graphite" };
            List<Border> swBorders = new List<Border>(); List<TextBlock> swLabels = new List<TextBlock>();
            for (int si = 0; si < swatches.Length; si++) {
                string h = swatches[si]; bool selNow = string.Equals(h, monOvColor, StringComparison.OrdinalIgnoreCase);
                StackPanel cell = new StackPanel { Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                Border sw = new Border { Width = 48, Height = 26, CornerRadius = new CornerRadius(7), Background = Ui.B(h), BorderBrush = selNow ? Ui.Accent : Ui.Line2, BorderThickness = new Thickness(selNow ? 2 : 1) };
                TextBlock nm = new TextBlock { Text = swNames[si], FontSize = Ui.FsNote, Foreground = selNow ? Ui.Accent : Ui.Faint, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
                cell.Children.Add(sw); cell.Children.Add(nm);
                swBorders.Add(sw); swLabels.Add(nm);
                Ui.Keyboard(cell);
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
                st.Val = new TextBlock { Text = "—", Foreground = Ui.Text, FontSize = Ui.FsDetail, FontWeight = FontWeights.SemiBold, FontFamily = Ui.Mono };
                DockPanel.SetDock(st.Val, Dock.Right); top.Children.Add(st.Val);
                top.Children.Add(new TextBlock { Text = StatNames[i], Foreground = Ui.Dim, FontSize = Ui.FsNote, VerticalAlignment = VerticalAlignment.Center });
                inner.Children.Add(top);
                StackPanel src = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
                st.Dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.Faint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                src.Children.Add(st.Dot);
                st.Src = new TextBlock { Text = "", Foreground = Ui.Faint, FontSize = Ui.FsNote, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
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
        const string SetupTip = "One Windows prompt: installs StarMaster's small sensor service and the PawnIO sensor driver (signed, open source). Covers CPU temperature, CPU watts and FPS.";
        // what both share: is the sensor service there and answering? True = yes, r is its newest reading
        bool ServiceStatus(string what, out SensorReading r, out int state, out string sub, out string tip, out bool setup) {
            setup = false; tip = null; state = 0; sub = ""; r = SensorLink.Latest;
            if (sensorSetupBusy) { state = 2; sub = "setting up..."; tip = "Approve the Windows prompt to finish the setup."; return false; }
            if (r != null) return true;
            bool old = SensorLink.OtherVersion;
            if (!old && SensorLink.Installed) {
                if (SensorLink.WaitingMs < 10000 || SensorLink.Booting()) { state = 2; sub = "starting..."; tip = "Waiting for StarMaster's sensor service..."; return false; }
                sub = "service not answering"; tip = "StarMaster's sensor service isn't answering. Restart the PC, or set it up again."; setup = RunningFromInstallDir(); return false;
            }
            if (RunningFromInstallDir()) { sub = "needs setup - click"; tip = (old ? "StarMaster's sensor service is from another version." : what + " needs a one-time setup.") + "\n" + SetupTip; setup = true; }
            else { sub = "needs setup"; tip = what + " needs StarMaster's sensor service, which the installed StarMaster sets up. This isn't the installed copy."; }
            return false;
        }
        void SensorStatus(out int state, out string sub, out string tip, out bool setup) {
            SensorReading r; if (!ServiceStatus("Reading the CPU's sensors", out r, out state, out sub, out tip, out setup)) return;
            if (r.State == "nodriver") { setup = RunningFromInstallDir(); sub = setup ? "PawnIO missing - click" : "PawnIO missing"; tip = "The PawnIO sensor driver isn't installed. Setting up installs it."; return; }
            if (r.State == "failed") { setup = RunningFromInstallDir(); sub = setup ? "library failed - click" : "library failed"; tip = "The sensor library failed to start: " + r.StateText; return; }
            if (r.State != "ok") { state = 2; sub = "starting..."; tip = "Starting the sensors..."; return; }
            state = 1; sub = SenSrc;
        }
        void FpsStatus(out int state, out string sub, out string tip, out bool setup) {
            setup = false; tip = null; sub = "PresentMon"; state = -1;
            if (!monFpsOn) { tip = "Off - turn on Show FPS above."; return; }
            SensorReading r; if (!ServiceStatus("FPS capture", out r, out state, out sub, out tip, out setup)) return;
            sub = "PresentMon";
            if (r.FpsState == "failed") { setup = RunningFromInstallDir(); sub = setup ? "failed - click" : "failed to start"; tip = r.FpsText; return; }
            if (FpsMon.GotFrames) { string tn = FpsMon.TargetName; state = 1; tip = string.IsNullOrEmpty(tn) || tn == "<unknown>" ? null : "FPS of " + tn; return; }
            if (!ScRunning()) { state = 1; tip = "Ready - shows the FPS of the game in front."; return; }
            state = 2; sub = "waiting for frames"; tip = "Game running - waiting for frames. Stuck? Close RTSS / Afterburner.";
        }
        void UpdateStats(SysMon.Sample smp, int cpuWattsLhm) {
            int fs; string fsub, ftip; bool fset; FpsStatus(out fs, out fsub, out ftip, out fset);
            SetStat(0, !monFpsOn ? "off" : FpsMon.GotFrames && FpsMon.Fps > 0 ? FpsMon.Fps.ToString() : "—", fsub, fs, ftip, fset);
            int ss; string ssub, stip; bool sset; SensorStatus(out ss, out ssub, out stip, out sset);
            bool cpuOk = smp.CpuTotal >= 0;
            SetStat(1, cpuOk ? (int)(smp.CpuTotal + 0.5) + "%" : "—", "Windows", cpuOk ? 1 : 0);
            SetStat(2, smp.GpuOk ? smp.GpuPct + "%" : "n/a", "NVIDIA driver", smp.GpuOk ? 1 : 0);
            if (screenOn && SecondScreen.NeedsSetup && !sset && !sensorSetupBusy && RunningFromInstallDir()) SetStat(3, smp.CpuTempC >= 0 ? smp.CpuTempC + "°C" : "—", "screen setup - click", 2, "The second screen needs the one-time setup again: Windows doesn't let StarMaster use port " + SecondScreen.Port + " yet.\n" + SetupTip, true);
            else if (ss == 1 && SensorLink.Outdated && !sensorSetupBusy && RunningFromInstallDir()) SetStat(3, smp.CpuTempC >= 0 ? smp.CpuTempC + "°C" : "—", "update - click", 2, "StarMaster's sensor service has a newer version.\n" + SetupTip, true);
            else if (smp.CpuTempC >= 0) SetStat(3, smp.CpuTempC + "°C", SenSrc, 1);
            else if (ss == 1) SetStat(3, "—", "no sensor found", 0, "LibreHardwareMonitor doesn't recognise this CPU's temperature sensor yet.", false);
            else SetStat(3, "—", ssub, ss, stip, sset);
            bool gt = smp.GpuOk && smp.GpuTempC > 0;
            SetStat(4, gt ? smp.GpuTempC + "°C" : "n/a", "NVIDIA driver", gt ? 1 : 0);
            bool ram = smp.RamTotalGB > 0;
            SetStat(5, ram ? smp.RamUsedGB.ToString("0.0") + "/" + smp.RamTotalGB.ToString("0") + "GB" : "—", "Windows", ram ? 1 : 0);
            SetStat(6, smp.GpuOk ? smp.VramUsedGB.ToString("0.0") + "/" + smp.VramTotalGB.ToString("0") + "GB" : "n/a", "NVIDIA driver", smp.GpuOk ? 1 : 0);
            // CPU watts: the sensor service's when it reads, else Windows' RAPL counter
            if (cpuWattsLhm >= 0) SetStat(7, cpuWattsLhm + "W", SenSrc, 1);
            else if (smp.CpuPowerW >= 0) SetStat(7, smp.CpuPowerW + "W", "Windows", 1, "From Windows' Energy Meter counter (LibreHardwareMonitor isn't reading: " + (ss == 1 ? "no package sensor" : ssub) + ").", false);
            else if (ss == 1) SetStat(7, "—", "no sensor found", 0, "Neither LibreHardwareMonitor nor Windows reports this CPU's package power.", false);
            else SetStat(7, "—", ssub, ss, stip, sset);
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
            if (hookStarted || (hookVk == 0 && !AutoRun.On) || Seam.Headless) return;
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
            if (nCode >= 0 && (want != 0 || AutoRun.On)) {
                int vk = Marshal.ReadInt32(lParam), flags = Marshal.ReadInt32(lParam, 8), m = wParam.ToInt32();
                if (AutoRun.On && vk == AutoRun.W && (flags & 0x10) == 0)
                    AutoRun.Key(vk, m == 0x100 || m == 0x104, GetAsyncKeyState(0x12) >= 0 && GetAsyncKeyState(0x5B) >= 0 && GetAsyncKeyState(0x5C) >= 0, Environment.TickCount);
                if (want != 0 && vk == want && (flags & 0x10) == 0) {   // 0x10 = LLKHF_INJECTED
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
            r.Children.Add(new TextBlock { Text = label, Width = 96, Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center });
            TextBlock val = new TextBlock { Text = initial + "%", Width = 44, Foreground = Ui.Text, FontSize = Ui.FsDetail, FontFamily = Ui.Mono, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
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
            r.Children.Add(new TextBlock { Text = k, Foreground = Ui.Dim, FontSize = Ui.FsDetail, Width = 72, VerticalAlignment = VerticalAlignment.Center });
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
        void ToggleFps(bool on) {
            monFpsOn = on;
            if (on) FpsMon.Start(); else FpsMon.Stop();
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
                    sensorSetupBusy = false; SensorLink.LookAgain();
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
        Border hdrDot; TextBlock hdrText; int hdrTicks;
        // the header's state: the game closed, running, or running and sending live data (telemetry)
        void HeaderState() {
            if (hdrText == null) return;
            bool run = ScRunning(), live = run && LiveState.Connected;
            hdrText.Text = !run ? "Star Citizen closed" : live ? "Star Citizen \u00b7 live data" : "Star Citizen running";
            hdrDot.Background = run ? Ui.Good : Ui.Faint; hdrText.Foreground = run ? Ui.Text : Ui.Dim;
        }
        void MonTick(object s, EventArgs e) {
            if (++hdrTicks % 2 == 0) HeaderState();   // #219: every 2 s
            try { DressEditor(); } catch { }
            SpawnTick();   // v160: hide chat / visor HUD once after spawning in
            ApplyOverlay();   // keep the overlay's visibility in sync (active-only foreground tracking + the tray "only while the game runs" rule)
            bool overlay = monWin != null && monOverlayOn && monWin.Visibility == Visibility.Visible;
            bool screen = SecondScreen.Running && SecondScreen.Watching;   // v106: a second screen / iPad is showing the stats
            bool wanted = IsVisible || overlay || screen;
            if (!Seam.Headless) SensorLink.Want(wanted);   // the sensor service only works while we listen
            if (!wanted) return;   // nothing on screen - skip the sample
            SensorReading sen = SensorLink.Latest;
            FpsMon.Pick(sen, Native.ActivePid());
            SysMon.Sample smp = SysMon.Read();
            smp.Fps = monFpsOn ? FpsMon.Fps : -1;
            smp.CpuBrand = smp.CpuName; smp.GpuBrand = smp.GpuName;
            if (monNameOvr) { if (!string.IsNullOrEmpty(monCpuName)) smp.CpuName = monCpuName; if (!string.IsNullOrEmpty(monGpuName)) smp.GpuName = monGpuName; smp.CpuNameColor = monCpuNameCol; smp.GpuNameColor = monGpuNameCol; }
            // CPU temperature (+ package watts) from the sensor service; -1 = no reading, drawn as "—". Watts fall back to Windows' RAPL counter.
            int w = sen == null ? -1 : sen.Watts;
            smp.CpuTempC = sen == null ? -1 : sen.TempC;
            if (w >= 0) smp.CpuPowerW = w;
            if (IsVisible) {
                UpdateShaderCard();
                lastSmp = smp; lastLhmW = w;
                UpdateStats(smp, w);
            }
            if (overlay) monWin.Update(smp);
            if (screen) LiveState.SetPerf(PerfDict(smp));
        }
        Border CardShell(out StackPanel body, out DockPanel head, string icon, string title, string sub) {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(20, 18, 20, 18), VerticalAlignment = VerticalAlignment.Top };
            StackPanel s = new StackPanel();
            head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 15) };
            Border ic = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = Ui.IconBg, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Child = new TextBlock { Text = icon, FontFamily = Ui.Icons, FontSize = 16, Foreground = Ui.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            DockPanel.SetDock(ic, Dock.Left); head.Children.Add(ic);
            StackPanel tt = new StackPanel { Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            tt.Children.Add(new TextBlock { Text = title, Foreground = Ui.Text, FontSize = Ui.FsTitle, FontWeight = FontWeights.SemiBold });
            tt.Children.Add(new TextBlock { Text = sub, Foreground = Ui.Faint, FontSize = Ui.FsNote });
            DockPanel.SetDock(tt, Dock.Left); head.Children.Add(tt);
            s.Children.Add(head); card.Child = s; body = s; return card;
        }
        StackPanel StatusBadge(out Border dot, out TextBlock txt, string text, Brush color) {
            StackPanel st = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
            txt = new TextBlock { Text = text, Foreground = color, FontSize = Ui.FsNote, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            st.Children.Add(dot); st.Children.Add(txt); return st;
        }

        // ---------- macros card (called Keep-Alive before v243) ----------
        TextBlock autoRunLine, guardLine;
        FrameworkElement MacrosCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "\uE765", "Macros", "timed keys · auto run");
            StackPanel kaBadge = StatusBadge(out statusDot, out statusText, "Stopped", Ui.Dim); statusDot.Background = Ui.Faint; kaBadge.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(kaBadge, Dock.Right); head.Children.Add(kaBadge);
            cmdPanel = new StackPanel(); body.Children.Add(cmdPanel); RefreshCommands();
            Border add = new Border { Margin = new Thickness(0, 2, 0, 0), Padding = new Thickness(10), CornerRadius = new CornerRadius(11), BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = new TextBlock { Text = "+  Add timed key", Foreground = Ui.Dim, FontSize = Ui.FsBody, HorizontalAlignment = HorizontalAlignment.Center } };
            Ui.Keyboard(add);
            add.MouseLeftButtonUp += delegate { AddKey(); }; body.Children.Add(add);
            body.Children.Add(AutoRunRow());
            // safety switch: covers the timed keys and auto run
            DockPanel fg = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };   // #219: the line left, its switch at the right edge
            Border fgSw = Toggle(focusGuard, delegate (bool v) { focusGuard = v; AutoRun.Always = !v; GuardLine(); }); fgSw.Margin = new Thickness(16, 0, 0, 0); DockPanel.SetDock(fgSw, Dock.Right); fg.Children.Add(fgSw);
            guardLine = new TextBlock { FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }; GuardLine(); fg.Children.Add(guardLine); body.Children.Add(fg);
            StackPanel au = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            au.Children.Add(new TextBlock { Text = "Start timed keys on launch", Foreground = Ui.Text, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) }); au.Children.Add(Toggle(autostart, delegate (bool v) { autostart = v; }));   // #219: label left of its switch
            startBtn = Btn("\uE768  Start timed keys", Ui.AccentGrad(), Ui.Ink, true, delegate { ToggleRun(); }); startLbl = (TextBlock)startBtn.Child;
            DockPanel last = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(startBtn, Dock.Right); last.Children.Add(startBtn); DockPanel.SetDock(au, Dock.Left); last.Children.Add(au);
            body.Children.Add(last);
            return card;
        }
        void GuardLine() {
            guardLine.Text = focusGuard ? "Only while Star Citizen is in front" : "Off: macros work in every window, also while you type";
            guardLine.Foreground = focusGuard ? Ui.Text : Ui.Warn;
        }
        UIElement AutoRunRow() {
            Border row = new Border { Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(12, 9, 10, 9), CornerRadius = new CornerRadius(11), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), ToolTip = "StarMaster holds W for you. It doesn't need Start timed keys. In a ship or vehicle W is the throttle, so it works there too." };
            DockPanel d = new DockPanel { LastChildFill = false }; StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = "Auto run", Foreground = Ui.Text, FontSize = Ui.FsDetail, FontWeight = FontWeights.SemiBold });
            autoRunLine = new TextBlock { FontSize = Ui.FsNote, FontFamily = Ui.Mono }; left.Children.Add(autoRunLine); DockPanel.SetDock(left, Dock.Left); d.Children.Add(left);
            Border tg = Toggle(AutoRun.On, delegate (bool v) { AutoRun.Set(v); row.Opacity = v ? 1.0 : 0.6; ApplyHotkey(); SaveConfig(); }); tg.Margin = new Thickness(0, 0, 32, 0); DockPanel.SetDock(tg, Dock.Right); d.Children.Add(tg);
            row.Opacity = AutoRun.On ? 1.0 : 0.6; row.Child = d; AutoRunLine();
            AutoRun.Changed = delegate { Dispatcher.BeginInvoke(new Action(AutoRunLine)); };
            return row;
        }
        void AutoRunLine() {
            bool r = AutoRun.Holding; autoRunLine.Text = r ? "running · tap W 3 times to stop" : "tap W 3 times to start, 3 times to stop";
            autoRunLine.Foreground = r ? Ui.Good : Ui.Dim;
        }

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
            left.Children.Add(new TextBlock { Text = c.Label, Foreground = Ui.Text, FontSize = Ui.FsDetail, FontWeight = FontWeights.SemiBold });
            left.Children.Add(new TextBlock { Text = Combo(c) + " · every " + c.Interval + "s", Foreground = Ui.Dim, FontSize = Ui.FsNote, FontFamily = Ui.Mono });
            Ui.Keyboard(left);
            left.MouseLeftButtonUp += delegate { EditKey(cc); };
            DockPanel.SetDock(left, Dock.Left); d.Children.Add(left);
            StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            Border tg = Toggle(c.Enabled, delegate (bool v) { cc.Enabled = v; row.Opacity = v ? 1.0 : 0.6; }); tg.Margin = new Thickness(0, 0, 10, 0); right.Children.Add(tg);
            if (c.Locked) {
                // built-in default: no delete button, just a lock glyph so it's clear why
                right.Children.Add(new TextBlock { Text = "🔒", Foreground = Ui.Faint, FontSize = Ui.FsNote, Width = 22, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Built-in keystroke (can't be removed)" });
            } else {
                Border del = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Ui.Card2, Child = new TextBlock { Text = "\uE711", FontFamily = Ui.Icons, Foreground = Ui.Dim, FontSize = Ui.FsNote, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                Ui.Keyboard(del);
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
            if (running) { foreach (Cmd c in commands) c.LastFire = DateTime.Now; timer.Start(); Ui.Say(startLbl, "\uE71A  Stop timed keys"); startBtn.Background = Ui.Danger; startLbl.Foreground = Ui.DangerFg; statusText.Text = "Running"; statusText.Foreground = Ui.Good; statusDot.Background = Ui.Good; }
            else { timer.Stop(); Ui.Say(startLbl, "\uE768  Start timed keys"); startBtn.Background = Ui.AccentGrad(); startLbl.Foreground = Ui.Ink; statusText.Text = "Stopped"; statusText.Foreground = Ui.Dim; statusDot.Background = Ui.Faint; }
        }
        void Tick(object s, EventArgs e) {
            foreach (Cmd c in commands) {
                if (!c.Enabled) continue;
                if ((DateTime.Now - c.LastFire).TotalSeconds < c.Interval) continue;
                if (focusGuard && !Native.GameInFront()) continue;   // the program in front, not its title: a terminal can be called "Star Citizen" too
                c.LastFire = DateTime.Now;
                List<byte> mods = new List<byte>(); if (c.Shift) mods.Add(0xA0); if (c.Ctrl) mods.Add(0xA2); if (c.Alt) mods.Add(0xA4);
                byte vk = Vk.Map(c.Key); if (vk == 0) continue;
                byte[] mm = mods.ToArray(); System.Threading.ThreadPool.QueueUserWorkItem(delegate { Native.Press(mm, vk); });   // send off the UI thread (Press sleeps 40ms)
            }
        }

        // ---------- backup card ----------
        FrameworkElement BackupCard() {
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "\uE777", "Backup / Restore", "settings · bindings · StarStrings");
            StackPanel checks = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
            checks.Children.Add(Check("User settings & bindings (user\\)", wUser, delegate (bool v) { wUser = v; }));
            checks.Children.Add(Check("StarStrings text mod (data\\Localization\\)", wLoc, delegate (bool v) { wLoc = v; }));
            checks.Children.Add(Check("Game settings (user.cfg - whole file)", wCfg, delegate (bool v) { wCfg = v; }));
            body.Children.Add(checks);
            StackPanel r1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            bkChannel = new Dropdown(new string[] { "LIVE", "HOTFIX" }, "LIVE", 120); r1.Children.Add(bkChannel); r1.Children.Add(Sp(9));
            Border bk = Btn("Back up now", Ui.AccentGrad(), Ui.Ink, true, delegate { DoBackup(); }); bk.Padding = new Thickness(15, 0, 15, 0); r1.Children.Add(bk);
            body.Children.Add(r1);
            StackPanel r2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            cpFrom = new Dropdown(new string[] { "LIVE (current)" }, "LIVE (current)", 150); r2.Children.Add(cpFrom);
            r2.Children.Add(new TextBlock { Text = "  →  ", Foreground = Ui.Accent, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            cpTo = new Dropdown(new string[] { "HOTFIX" }, "HOTFIX", 110); r2.Children.Add(cpTo);
            body.Children.Add(r2);
            // button on its own line so it never overflows the (now narrower) card
            Border cp = Btn("Copy / Restore", Ui.Card2, Ui.Text, false, delegate { DoCopy(); }); cp.Padding = new Thickness(15, 0, 15, 0); cp.HorizontalAlignment = HorizontalAlignment.Left; cp.Margin = new Thickness(0, 0, 0, 12); body.Children.Add(cp);
            bkStatus = new TextBlock { Foreground = Ui.Dim, FontSize = Ui.FsNote, FontFamily = Ui.Mono, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }; body.Children.Add(bkStatus);
            DockPanel rb = new DockPanel { LastChildFill = false }; TextBlock rc = Caps("Recent backups"); DockPanel.SetDock(rc, Dock.Left); rb.Children.Add(rc);
            Border openFld = new Border { Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right, Child = OpenFolderText() };
            Ui.Keyboard(openFld);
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
            foreach (string s in snaps) { if (shown++ >= 4) break; bkChips.Children.Add(new TextBlock { Text = s, Foreground = Ui.Dim, FontSize = Ui.FsNote, FontFamily = Ui.Mono, Margin = new Thickness(0, 2, 0, 2) }); }
            if (snaps.Length == 0) bkChips.Children.Add(new TextBlock { Text = "(none yet)", Foreground = Ui.Faint, FontSize = Ui.FsNote });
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
            }, true);   // overwrites files: the destroy look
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
            }, true);   // deletes the cache: the destroy look
        }
        static TextBlock OpenFolderText() {   // #255: the "opens elsewhere" mark is a Segoe Fluent Icons glyph
            TextBlock t = new TextBlock { Foreground = Ui.Accent2, FontSize = Ui.FsNote };
            t.Inlines.Add(new Run("Open folder  ")); t.Inlines.Add(new Run("\uE8A7") { FontFamily = Ui.Icons, FontSize = 10, BaselineAlignment = BaselineAlignment.Center });
            return t;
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
            StackPanel body; DockPanel head; Border card = CardShell(out body, out head, "\uE8C1", "StarStrings", "");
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
            Border ck = Btn("\uE72C Check", Ui.Card2, Ui.Text, false, delegate { SSCheck(true); }); ck.Padding = new Thickness(14, 0, 14, 0); ctl.Children.Add(ck); ctl.Children.Add(Sp(9));
            ssUpdateBtn = Btn("\uE73E Up to date", Ui.AccentGrad(), Ui.Ink, true, delegate { if (ssBtnEnabled) SSInstall(); }); ssUpdateBtn.Padding = new Thickness(14, 0, 14, 0); ssUpdateLbl = (TextBlock)ssUpdateBtn.Child; ctl.Children.Add(ssUpdateBtn);
            foreach (UIElement el in ctl.Children) DockPanel.SetDock(el, Dock.Left);
            Grid ver = new Grid { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ver.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); ver.ColumnDefinitions.Add(new ColumnDefinition());
            ver.RowDefinitions.Add(new RowDefinition()); ver.RowDefinitions.Add(new RowDefinition());
            ssInstalled = VerCell(ver, 0, "Installed", Ui.Text); ssLatest = VerCell(ver, 1, "Latest", Ui.Accent);
            ssInstalled.Text = "(not installed)"; if (ssInstalledBuild.Length > 0) SetBuildText(ssInstalled, ssInstalledBuild);
            ssLatest.Text = "(check)";
            ctl.Children.Add(ver);
            body.Children.Add(ctl);
            ssRunNote = new TextBlock { Text = "Star Citizen is running - close it to install/update.", Foreground = Ui.Warn, FontSize = Ui.FsNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed }; body.Children.Add(ssRunNote);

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
            ohl.Children.Add(new TextBlock { Text = "NAME OVERRIDES", Foreground = Ui.Dim, FontSize = Ui.FsNote, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            ovrCount = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; ohl.Children.Add(ovrCount);
            DockPanel.SetDock(ohl, Dock.Left); oh.Children.Add(ohl);
            ovrStatus = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsNote, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(ovrStatus, Dock.Right); oh.Children.Add(ovrStatus);
            Grid.SetRow(ohb, 1); g.Children.Add(ohb);
            ovrPager = new Pager(); Grid.SetRow(ovrPager, 2); g.Children.Add(ovrPager);
            Border add = new Border { Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10), CornerRadius = new CornerRadius(11), BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = new TextBlock { Text = "+  Add override", Foreground = Ui.Dim, FontSize = Ui.FsBody, HorizontalAlignment = HorizontalAlignment.Center } };
            Ui.Keyboard(add);
            add.MouseLeftButtonUp += delegate { ShowOverrideGroups(); };
            Grid.SetRow(add, 3); g.Children.Add(add);
            card.Child = g;
            RefreshOverrides();
            return card;
        }

        TextBlock VerCell(Grid g, int row, string cap, Brush fg) {
            TextBlock c = new TextBlock { Text = cap, Foreground = Ui.Faint, FontSize = Ui.FsNote, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetRow(c, row); g.Children.Add(c);
            TextBlock v = new TextBlock { Foreground = fg, FontSize = Ui.FsNote, FontFamily = Ui.Mono, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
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
        Pager ovrPager; TextBlock ovrStatus, ovrCount; bool ovrBusy = false;

        string LocPath() {
            try { return Path.Combine(scRoot.Text.Trim(), ssChannel.Value, "data", "Localization", "english", "global.ini"); } catch { return null; }
        }
        // global.ini is UTF-8 (with a BOM as StarStrings ships it); keep whichever it had
        static string ReadLoc(string p, out bool bom) {
            byte[] b = File.ReadAllBytes(p);
            bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
            int o = bom ? 3 : 0; return new UTF8Encoding(false).GetString(b, o, b.Length - o);
        }
        void SetOvrStatus(string t, Brush fg) { if (ovrStatus != null) { Ui.Say(ovrStatus, t); ovrStatus.Foreground = fg; ovrStatus.ToolTip = t; } }

        void RefreshOverrides() {
            if (ovrPager == null) return;
            ovrCount.Text = overrides.Count > 0 ? "· " + overrides.Count : "";
            if (overrides.Count == 0) {
                ovrPager.Set(new UIElement[] { new TextBlock { Text = "None yet - e.g. shorten long ship names.", Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(2, 0, 2, 4), ToolTip = "Your renames are layered on top of StarStrings and re-applied automatically after every StarStrings update." } });
                return;
            }
            List<LocOverride> sorted = new List<LocOverride>(overrides);
            sorted.Sort(delegate (LocOverride a, LocOverride b) { return string.Compare(a.Original, b.Original, StringComparison.OrdinalIgnoreCase); });
            List<UIElement> rows = new List<UIElement>(); foreach (LocOverride o in sorted) rows.Add(OverrideRow(o));
            ovrPager.Set(rows, true);
        }
        UIElement OverrideRow(LocOverride o) {
            LocOverride oo = o;
            Border row = new Border { Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(11, 5, 9, 5), CornerRadius = new CornerRadius(11), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
            DockPanel d = new DockPanel();
            Border del = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Ui.Card2, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Remove - puts the original name back", Child = new TextBlock { Text = "\uE711", FontFamily = Ui.Icons, Foreground = Ui.Dim, FontSize = Ui.FsNote, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            Ui.Keyboard(del);
            del.MouseLeftButtonUp += delegate { RemoveOverride(oo); };
            DockPanel.SetDock(del, Dock.Right); d.Children.Add(del);
            Border grp = new Border { CornerRadius = new CornerRadius(6), Background = Ui.Card2, Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = o.Group, Foreground = Ui.Faint, FontSize = Ui.FsNote } };
            DockPanel.SetDock(grp, Dock.Right); d.Children.Add(grp);
            StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Click to edit  ·  " + o.Key };
            left.Children.Add(new TextBlock { Text = o.Name, Foreground = Ui.Text, FontSize = Ui.FsDetail, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock orig = new TextBlock { FontSize = Ui.FsNote, Foreground = Ui.Faint, TextTrimming = TextTrimming.CharacterEllipsis };
            orig.Inlines.Add(new Run("original  ")); orig.Inlines.Add(new Run(o.Original) { Foreground = Ui.Dim });
            left.Children.Add(orig);
            Ui.Keyboard(left);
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
                    res = n > 0 ? "\uE73E applied to " + ch + " - restart Star Citizen to see it" : (work.Count > 0 ? "\uE73E all applied (" + ch + ")" : "\uE73E original restored (" + ch + ")");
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


        // step 1: pick a group (only Ships today; more groups slot into LocOverrides.Groups)
        void ShowOverrideGroups() {
            StackPanel s = DialogShell("Add override", 0);
            s.Children.Add(new TextBlock { Text = "What do you want to rename?", Foreground = Ui.Dim, FontSize = Ui.FsDetail, Margin = new Thickness(0, 0, 0, 10) });
            foreach (string grp in LocOverrides.Groups) {
                string gg = grp;
                Border b = new Border { Padding = new Thickness(14, 11, 14, 11), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(11), Background = Ui.Inset, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                DockPanel d = new DockPanel();
                TextBlock arr = new TextBlock { Text = "›", Foreground = Ui.Accent, FontSize = 15.5, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(arr, Dock.Right); d.Children.Add(arr);
                StackPanel t = new StackPanel();
                t.Children.Add(new TextBlock { Text = gg, Foreground = Ui.Text, FontSize = Ui.FsDetail, FontWeight = FontWeights.SemiBold });
                t.Children.Add(new TextBlock { Text = gg == "Ships" ? "Ship and vehicle names (fleet manager, hangars, HUD)" : "", Foreground = Ui.Faint, FontSize = Ui.FsNote });
                d.Children.Add(t); b.Child = d;
                b.MouseEnter += delegate { b.BorderBrush = Ui.Accent; }; b.MouseLeave += delegate { b.BorderBrush = Ui.Line2; };
                Ui.Keyboard(b);
                b.MouseLeftButtonUp += delegate { ShowGroupList(gg); };
                s.Children.Add(b);
            }
            s.Children.Add(new TextBlock { Text = "More groups (weapons, items...) can be added later.", Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(0, 2, 0, 0) });
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 0, 16, 0); btns.Children.Add(cancel);
            s.Children.Add(btns);
            ShowOverlay(s);
        }

        // step 2: the full list for a group, read live from the channel's global.ini, with search
        void ShowGroupList(string group) {
            string p = LocPath(); string ch = ssChannel.Value;
            if (p == null || !File.Exists(p)) { ShowAlert("StarStrings not installed", "There's no localization file for " + ch + " yet:\n\n" + p + "\n\nInstall StarStrings for this channel first - overrides are layered on top of it."); return; }
            StackPanel wait = DialogShell("Add override - " + group, 560);
            wait.Children.Add(new TextBlock { Text = "Reading " + ch + " localization...", Foreground = Ui.Dim, FontSize = Ui.FsDetail });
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
            TextBox search = FormTb(""); search.FontSize = Ui.FsDetail;
            TextBlock count = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(0, 0, 0, 4) };
            DockPanel sh = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(count, Dock.Right); sh.Children.Add(count);
            sh.Children.Add(new TextBlock { Text = "Search  (name or part of a name)", Foreground = Ui.Dim, FontSize = Ui.FsNote });
            s.Children.Add(sh); s.Children.Add(search);
            List<KeyValuePair<Border, string>> rows = new List<KeyValuePair<Border, string>>();
            foreach (LocEntry e in items) {
                LocEntry ee = e; LocOverride ex = FindOverride(e.Key);
                string original = ex != null ? ex.Original : e.Value;   // once applied, the file holds our override - show the remembered original
                Border r = new Border { Padding = new Thickness(11, 7, 11, 7), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                DockPanel d = new DockPanel();
                if (ex != null) { TextBlock tag = new TextBlock { Text = "→ " + ex.Name, Foreground = Ui.Accent, FontSize = Ui.FsNote, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) }; DockPanel.SetDock(tag, Dock.Right); d.Children.Add(tag); }
                StackPanel t = new StackPanel();
                t.Children.Add(new TextBlock { Text = original, Foreground = Ui.Text, FontSize = Ui.FsDetail });
                t.Children.Add(new TextBlock { Text = e.Key, Foreground = Ui.Faint, FontSize = Ui.FsNote, FontFamily = Ui.Mono });
                d.Children.Add(t); r.Child = d;
                Ui.RowHoverPress(r);
                r.MouseLeftButtonUp += delegate { ShowRenameForm(group, ee.Key, original, FindOverride(ee.Key)); };
                rows.Add(new KeyValuePair<Border, string>(r, (original + " " + e.Key).ToLowerInvariant()));
            }
            Border box = new Border { Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(4), CornerRadius = new CornerRadius(10), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
            Pager pg = new Pager { RowsHeight = Math.Max(240, Math.Min(460, ActualHeight - 330)) - 40, Uid = "rename-list" };
            box.Child = pg; s.Children.Add(box);
            Action filter = delegate {
                string[] toks = search.Text.Trim().ToLowerInvariant().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int shown = 0; List<UIElement> list = new List<UIElement>();
                foreach (KeyValuePair<Border, string> kv in rows) {
                    bool ok = true; foreach (string tk in toks) if (kv.Value.IndexOf(tk, StringComparison.Ordinal) < 0) { ok = false; break; }
                    if (ok) { shown++; list.Add(kv.Key); }
                }
                pg.Set(list);
                count.Text = shown == rows.Count ? rows.Count + " " + group.ToLowerInvariant() : shown + " of " + rows.Count;
            };
            search.TextChanged += delegate { filter(); };
            filter();
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            Border back = Btn("‹ Back", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); ShowOverrideGroups(); }); back.Padding = new Thickness(16, 0, 16, 0); btns.Children.Add(back); btns.Children.Add(Sp(10));
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 0, 16, 0); btns.Children.Add(cancel);
            s.Children.Add(btns);
            ShowWide(s, 620);
            Dispatcher.BeginInvoke(new Action(delegate { search.Focus(); }), DispatcherPriority.Input);
        }

        // step 3: rename - always shows the original; the override starts as the original (or the current override)
        void ShowRenameForm(string group, string key, string original, LocOverride existing) {
            StackPanel s = DialogShell(existing != null ? "Edit override" : "Rename " + (group == "Ships" ? "ship" : group.ToLowerInvariant()), 520);
            s.Children.Add(FormLbl("Original name"));
            s.Children.Add(new Border { Padding = new Thickness(8, 6, 8, 6), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Child = new TextBlock { Text = original, Foreground = Ui.Dim, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap } });
            s.Children.Add(new TextBlock { Text = key, Foreground = Ui.Faint, FontSize = Ui.FsNote, FontFamily = Ui.Mono, Margin = new Thickness(0, 4, 0, 0) });
            s.Children.Add(FormLbl("Override name"));
            TextBox tb = FormTb(existing != null ? existing.Name : original); s.Children.Add(tb);
            TextBlock len = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(0, 6, 0, 0) }; s.Children.Add(len);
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
            tb.KeyDown += delegate (object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; save(); }  };   // Esc closes every dialog (BuildOverlay)
            DockPanel btns = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 16, 0, 0) };
            Border reset = Btn("Reset to original", Ui.Card2, Ui.Text, false, delegate { tb.Text = original; tb.Focus(); tb.SelectAll(); }); reset.Padding = new Thickness(14, 0, 14, 0); DockPanel.SetDock(reset, Dock.Left); btns.Children.Add(reset);
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 0, 16, 0); cancel.MinWidth = 96; DockPanel.SetDock(cancel, Dock.Right); btns.Children.Add(cancel);
            Border ok = Btn("Save", Ui.AccentGrad(), Ui.Ink, true, delegate { save(); }); ok.Padding = new Thickness(16, 0, 16, 0); ok.MinWidth = 96; ok.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(ok, Dock.Right); btns.Children.Add(ok);   // #251: Save, then Cancel, equally wide
            s.Children.Add(btns);
            ShowWide(s, 620);
            Dispatcher.BeginInvoke(new Action(delegate { tb.Focus(); tb.SelectAll(); }), DispatcherPriority.Input);
        }
        void ShowWide(UIElement content, double maxW) { ShowOverlay(content); overlayCard.MaxWidth = maxW; }
        // a stacked label + wrapping mono value (for the half-width tile)
        StackPanel BuildRow(string cap, out TextBlock val, string v, Brush fg) { StackPanel s = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; s.Children.Add(Caps(cap)); val = new TextBlock { Text = v, Foreground = fg, FontSize = Ui.FsDetail, FontFamily = Ui.Mono, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap }; s.Children.Add(val); return s; }
        void SSCheck(bool announce) {
            if (announce) ssLatest.Text = "checking...";
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                StarStrings.Info info = StarStrings.CheckLatest();
                Dispatcher.BeginInvoke(new Action(delegate {
                    ssLatestInfo = info;
                    if (info == null) { ssLatest.Text = "(offline)"; SetSsBadge("offline", Ui.Dim, Ui.Faint, false); return; }
                    SetBuildText(ssLatest, info.Build);
                    bool cur = ssInstalledBuild.Length > 0 && ssInstalledBuild == info.Build;
                    if (ssInstalledBuild.Length == 0) { Ui.Say(ssUpdateLbl, "\uE896 Install"); SetSsBadge("Not installed", Ui.Ink, Ui.Ink, true); }
                    else if (cur) { Ui.Say(ssUpdateLbl, "\uE73E Re-install"); SetSsBadge("Up to date", Ui.Good, Ui.Good, false); }
                    else { Ui.Say(ssUpdateLbl, "\uE896 Update"); SetSsBadge("Update available", Ui.Ink, Ui.Ink, true); }
                }));
            });
        }
        // StarStrings status pill: 'highlight' turns it into a bold filled accent chip so "update available" / "not installed" really stand out
        void SetSsBadge(string text, Brush fg, Brush dot, bool highlight) {
            if (ssStatus == null) return;
            ssStatus.Text = text; ssStatus.Foreground = fg; ssDot.Background = dot;
            ssBadgePill.Background = highlight ? (Brush)Ui.AccentGrad() : Brushes.Transparent;
            ssBadgePill.Padding = highlight ? new Thickness(11, 5, 11, 5) : new Thickness(0);
            ssStatus.FontSize = highlight ? Ui.FsDetail : Ui.FsNote;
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
                        if (ok) { ssInstalledBuild = build; SetBuildText(ssInstalled, build); SetSsBadge("Installed - restart SC", Ui.Good, Ui.Good, false); Ui.Say(ssUpdateLbl, "\uE73E Re-install"); SaveConfig(); if (overrides.Count > 0) RunOverrides(null); }   // the install just overwrote global.ini - put the user's renames back on top
                        else { SetSsBadge("failed: " + msg, Ui.DangerFg, Ui.Crit, false); }
                    }));
                });
            });
        }

        // ---------- self-update ----------
        void SetUpdBtn(string text, Brush fg) { if (updBtnLbl != null) { Ui.Say(updBtnLbl, text); updBtnLbl.Foreground = fg; } }
        // after a successful "up to date" check, revert the label to the default prompt after 30 s
        void RevertUpdBtnAfter(int seconds) {
            if (updRevertTimer != null) updRevertTimer.Stop();
            updRevertTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            updRevertTimer.Tick += delegate { updRevertTimer.Stop(); SetUpdBtn("\uE72C  Check for updates", Ui.Text); };
            updRevertTimer.Start();
        }
        void CheckUpdate(bool auto) {
            // auto (launch) checks back off if one ran in the last 5 minutes - avoids hammering GitHub's anon rate limit
            double since = (DateTime.Now - lastUpdateCheck).TotalMinutes; if (auto && since >= 0 && since < 5) return;   // below 0: the PC's clock was ahead then, so that check doesn't count
            if (updating) return;
            if (updRevertTimer != null) updRevertTimer.Stop();
            SetUpdBtn("\uE72C  Checking...", Ui.Dim);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                Updater.Info info = Updater.CheckLatest();
                lastUpdateCheck = DateTime.Now;
                Dispatcher.BeginInvoke(new Action(delegate {
                    if (info == null) SetUpdBtn("\uE7BA  " + (Updater.LastError.Length > 0 ? Updater.LastError : "Check failed"), Ui.DangerFg);
                    else if (WholeVersion.Compare(info.Version, CurrentVer) > 0) StartAutoUpdate(info);
                    else { SetUpdBtn("\uE73E  Up to date", Ui.Good); RevertUpdBtnAfter(30); }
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
                SetUpdBtn("\uE74A  " + info.Tag + " available - open Releases", Ui.Accent);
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
            if (portableUpdate == null) SetUpdBtn("\uE72C  Check for updates", Ui.Text);   // the check itself is done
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
            TextBlock tb = new TextBlock { Foreground = fg, FontSize = Ui.FsBody, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center };
            Ui.Say(tb, text);
            // #256, design guide: buttons are 32 high (28 in headings and rows), radius 10; callers set only the side padding
            tb.VerticalAlignment = VerticalAlignment.Center;
            Border b = new Border { Background = bg, CornerRadius = new CornerRadius(10), Height = 32, Padding = new Thickness(13, 0, 13, 0), Cursor = Cursors.Hand, Child = tb, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (bg == Ui.Card2) { b.BorderBrush = Ui.Line2; b.BorderThickness = new Thickness(1); }
            Ui.Keyboard(b);
            if (onClick != null) b.MouseLeftButtonUp += delegate { onClick(); };
            Ui.HoverPress(b);
            return b;
        }
        Border Toggle(bool on, Action<bool> changed) { Action<bool> ignore; return Toggle(on, changed, out ignore); }
        // setState lets callers flip the switch's visuals programmatically (without firing `changed`) - used by the overlay show/hide hotkey to keep this switch in sync
        Border Toggle(bool on, Action<bool> changed, out Action<bool> setState) {
            // #219: the design guide's switch - 40x22, gradient when on, no words; the label sits to its left
            Border track = new Border { Width = 40, Height = 22, CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Uid = "switch" };
            Ellipse knob = new Ellipse { Width = 16, Height = 16, Fill = Ui.Knob, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
            track.Child = knob; bool[] st = { on }; track.Tag = st;
            Action<bool> apply = delegate (bool v) {
                st[0] = v; track.Background = v ? (Brush)Ui.AccentGrad() : Ui.Line2;
                knob.HorizontalAlignment = v ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            };
            apply(on);
            Ui.Keyboard(track);
            track.MouseLeftButtonUp += delegate { apply(!st[0]); if (changed != null) changed(st[0]); };
            setState = apply;
            return track;
        }
        // label on the left, switch at the right edge (design guide)
        DockPanel SwitchRow(string text, Border sw, double below) {
            DockPanel d = new DockPanel { Margin = new Thickness(0, 0, 0, below), LastChildFill = true };
            sw.Margin = new Thickness(16, 0, 0, 0); DockPanel.SetDock(sw, Dock.Right); d.Children.Add(sw);
            d.Children.Add(new TextBlock { Text = text, Foreground = Ui.Text, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            return d;
        }
        UIElement Check(string text, bool on, Action<bool> changed) {
            return SwitchRow(text, Toggle(on, changed), 7);
        }
        TextBox TextField(string v) { return new TextBox { Text = v, Background = Ui.Bg, Foreground = Ui.Text, CaretBrush = Ui.Accent, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), Padding = new Thickness(10, 7, 10, 7), FontSize = Ui.FsNote, FontFamily = Ui.Mono }; }
        TextBlock Caps(string t) { return new TextBlock { Text = t.ToUpper(), Foreground = Ui.Faint, FontSize = Ui.FsNote }; }
        FrameworkElement Sp(int w) { return new Border { Width = w }; }

        // ---------- tray + lifecycle ----------
        void BuildTray() {
            trayIcon = new System.Windows.Forms.NotifyIcon();
            try { trayIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }
            if (trayIcon.Icon == null) trayIcon.Icon = System.Drawing.SystemIcons.Application;   // a Visible NotifyIcon with no icon never appears -> app would be unreachable
            trayIcon.Text = "StarMaster"; trayIcon.Visible = true;
            System.Windows.Forms.ContextMenuStrip m = new System.Windows.Forms.ContextMenuStrip();
            m.ShowImageMargin = false; m.Renderer = new TrayRenderer();   // #219: drawn like the app's own menus, in the current theme
            // #254, design guide: "Open StarMaster", "Settings", then "Exit", with a line between the groups
            m.Items.Add("Open StarMaster", null, delegate { Restore(); });
            m.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            m.Items.Add("Settings", null, delegate { Restore(); Dispatcher.BeginInvoke(new Action(delegate { ShowScreen("Settings"); })); });
            m.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            m.Items.Add("Exit", null, delegate { exiting = true; Close(); });
            m.Opening += delegate { ScaleTrayMenu(m); m.BackColor = TrayRenderer.C(Ui.Card2); m.ForeColor = TrayRenderer.C(Ui.Text); };
            m.Opened += delegate { System.Drawing.Region old = m.Region; m.Region = TrayRenderer.Round(m.Size, trayMenuScale); if (old != null) old.Dispose(); };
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
            timer.Stop(); if (monTimer != null) monTimer.Stop(); if (monWin != null) { monWin.Close(); monWin = null; }
            hookVk = 0;   // the hook thread is a background thread and ends with the process
            if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); }
        }

        // ---------- config ----------
        static bool IsColour(string hex) { return Regex.IsMatch(hex, "^#*[0-9A-Fa-f]{6}"); }   // what Ui.C can read; anything else keeps the default
        void LoadConfig() {
            commands = new List<Cmd>(); overrides = new List<LocOverride>(); autostart = false; focusGuard = true; startMinimized = false; bool run = false;
            try {
                if (File.Exists(cfgPath)) foreach (string line in File.ReadAllLines(cfgPath)) {
                    string ln = line.Trim(); if (ln.Length == 0 || ln.StartsWith("#")) continue;
                    if (line.StartsWith("ovr=")) { LocOverride o = LocOverrides.Decode(line.Substring(4).TrimEnd('\r', '\n')); if (o != null) overrides.Add(o); continue; }   // before the '|' command-row test: a name may contain '|'
                    if (ln.IndexOf('|') >= 0) { string[] f = ln.Split('|'); if (f.Length >= 7) { Cmd c = new Cmd(); c.Label = f[0]; c.Shift = f[1] == "1"; c.Ctrl = f[2] == "1"; c.Alt = f[3] == "1"; c.Key = f[4]; double iv; if (!double.TryParse(f[5], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out iv)) iv = 600; c.Interval = (int)Math.Max(1, Math.Min(3600, iv)); c.Enabled = f[6] == "1"; if (f.Length == 8 && f[7].StartsWith("enc.")) c.Label = UnEsc(f[7].Substring(4)); commands.Add(c); } }
                    else if (ln.IndexOf('=') > 0) { string[] kv = ln.Split(new char[] { '=' }, 2); string k = kv[0].Trim().ToLower(), v = kv[1].Trim(); if (k.StartsWith("enc.")) { k = k.Substring(4); v = UnEsc(v); } if (k == "autostart") autostart = v == "1"; else if (k == "bind_backups") bindBackupDir = v.Length > 0 ? v : null; else if (k == "focusguard") focusGuard = v == "1"; else if (k == "auto_run") run = v == "1"; else if (k == "startminimized") startMinimized = v == "1"; else if (k == "starstrings_build") ssInstalledBuild = v; else if (k == "starstrings_root") ssRootCfg = v; else if (k == "starstrings_channel") ssChannelCfg = v; else if (k == "lastcheck") { long t; if (long.TryParse(v, out t) && t > 0 && t <= DateTime.MaxValue.Ticks) lastUpdateCheck = new DateTime(t); } else if (k == "mon_overlay") monOverlayOn = v == "1"; else if (k == "mon_lock") monLocked = v == "1"; else if (k == "mon_activeonly") monActiveOnly = v == "1"; else if (k == "mon_ovx") { int x; if (int.TryParse(v, out x)) monOvX = x; } else if (k == "mon_ovy") { int y; if (int.TryParse(v, out y)) monOvY = y; } else if (k == "mon_ovalpha") { int a; if (int.TryParse(v, out a)) monOvAlpha = a; } else if (k == "mon_ovcolor") { if (IsColour(v)) monOvColor = v; } else if (k == "mon_colors") monColors = v == "1"; else if (k == "mon_nameovr") monNameOvr = v == "1"; else if (k == "mon_cpuname") monCpuName = v; else if (k == "mon_gpuname") monGpuName = v; else if (k == "mon_cpunamecol") { if (IsColour(v)) monCpuNameCol = v; } else if (k == "mon_gpunamecol") { if (IsColour(v)) monGpuNameCol = v; } else if (k == "mon_fps") monFpsOn = v == "1"; else if (k == "mon_textalpha") { int t; if (int.TryParse(v, out t)) monTextAlpha = t; } else if (k == "theme") Ui.ApplyTheme(Ui.FindTheme(v)); else if (k == "mon_hotkey_on") monHotkeyOn = v == "1"; else if (k == "mon_hotkey") { if (v.Length > 0) monHotkey = v; } else if (k == "migr_hotkey_right") migrHotkeyRight = v == "1"; else if (k == "screen_on") screenOn = v == "1"; else if (k == "screen_code") SecondScreen.Code = v; else if (k == "screen_nets") ScreenNets.Text = v; else if (k.StartsWith("voice_")) VoiceConfig(k, v); else if (k == "spawn_chat_off") spawnChatOff = v == "1"; else if (k == "spawn_hud_off") spawnHudOff = v == "1"; else if (k == "spawn_done") spawnDone = v; else if (k == "visor_auto") visorAutoDone = v; else if (k == "tel_auto") telAuto = v == "1"; else if (k == "doors_auto") doorsAutoDone = v; else if (k == "ahud_auto") ahudAutoDone = v; else if (k == "mfd_auto") mfdAutoDone = v; else if (k == "tel_pass") telPass = v; }
                }
            } catch { }
            AutoRun.Always = !focusGuard; AutoRun.Set(run);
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
                sb.AppendLine("auto_run=" + (AutoRun.On ? "1" : "0"));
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
                Put(sb, "screen_code", SecondScreen.Code); if (ScreenNets.Text != null) Put(sb, "screen_nets", ScreenNets.Text);   // absent = the first network isn't known yet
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
            Background = Ui.Bg; BorderBrush = Ui.Line2; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(10); Padding = new Thickness(11, 7, 9, 7); Cursor = Cursors.Hand; MinWidth = minW; VerticalAlignment = VerticalAlignment.Center;   // #256: radius 10 (design guide)
            DockPanel dp = new DockPanel();
            TextBlock arr = new TextBlock { Text = "\uE70D", FontFamily = Ui.Icons, Margin = new Thickness(6, 0, 0, 0), Foreground = Ui.Dim, FontSize = 10, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(arr, Dock.Right); dp.Children.Add(arr);
            label = new TextBlock { Foreground = Ui.Text, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center }; dp.Children.Add(label);
            Child = dp;
            list = new StackPanel();
            // #222: the guide's drop-down list - radius 8, raised, strong line, the menu shadow (the margin leaves it room), fades and slides in
            Border menu = new Border { Background = Ui.Card2, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = list, MinWidth = minW, Margin = new Thickness(16, 4, 16, 24), Effect = Ui.MenuShadow() };
            popup = new Popup { PlacementTarget = this, Placement = PlacementMode.Bottom, HorizontalOffset = -16, StaysOpen = false, AllowsTransparency = true, Child = menu };
            popup.Opened += delegate { Ui.Appear(menu, true); BorderBrush = Ui.Accent; };   // #256: the edge turns to the accent while the list is open
            popup.Closed += delegate { BorderBrush = Ui.Line2; };
            SetItems(items, initial);
            Ui.Keyboard(this);
            MouseLeftButtonUp += delegate { if (list.Children.Count > 0) popup.IsOpen = !popup.IsOpen; };
            // #223: opened from the keyboard, focus goes to the current choice; Esc closes the list and focus comes back here
            popup.Opened += delegate { if (IsKeyboardFocused) Dispatcher.BeginInvoke(new Action(delegate { foreach (UIElement c in list.Children) { Border rb = c as Border; if (rb != null && rb.Tag as string == Value) { rb.Focus(); break; } } })); };
            popup.PreviewKeyDown += delegate (object o, KeyEventArgs k) { if (k.Key == Key.Escape) { k.Handled = true; popup.IsOpen = false; Focus(); } };
        }
        public void SetItems(string[] items, string initial) {
            list.Children.Clear();
            string sel = null;
            if (!string.IsNullOrEmpty(initial)) foreach (string mm in items) if (mm == initial) { sel = initial; break; }
            if (sel == null && items.Length > 0) sel = items[0];
            Value = sel != null ? sel : "";
            foreach (string it in items) {
                string cur = it;
                Border row = new Border { Padding = new Thickness(12, 8, 12, 8), Cursor = Cursors.Hand, Child = new TextBlock { Text = cur, Foreground = Ui.Text, FontSize = Ui.FsDetail } };
                row.Tag = cur;
                Ui.RowHoverPress(row);
                row.MouseLeftButtonUp += delegate { bool kb = row.IsKeyboardFocused; Value = cur; label.Text = cur; popup.IsOpen = false; if (kb) Focus(); if (OnChange != null) OnChange(cur); };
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
            // #254, design guide: a 6 px track in the line colour, the gradient up to a white 20 px knob with a strong line
            Border track = new Border { Width = w, Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.Line };
            Canvas.SetTop(track, (h - 6) / 2); Canvas.SetLeft(track, 0); Children.Add(track);
            fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.AccentGrad() };
            Canvas.SetTop(fill, (h - 6) / 2); Canvas.SetLeft(fill, 0); Children.Add(fill);
            knob = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Ui.Knob, BorderBrush = Ui.Line2, BorderThickness = new Thickness(1) };
            Canvas.SetTop(knob, (h - 20) / 2); Children.Add(knob);
            MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { drag = true; CaptureMouse(); ApplyX(e.GetPosition(this).X); };
            MouseMove += delegate (object o, MouseEventArgs e) { if (drag) ApplyX(e.GetPosition(this).X); };
            MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { drag = false; ReleaseMouseCapture(); };
            // #252: Tab reaches it, the arrows move it one step, Home and End go to the ends, with the focus ring
            Focusable = true; FocusVisualStyle = Ui.FocusRing(11);
            KeyDown += delegate (object o, KeyEventArgs e) { int to = Key(e.Key); if (to < 0) return; e.Handled = true; if (to != val) Apply(to, true); };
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
            double kx = fw - 10; if (kx < 0) kx = 0; if (kx > w - 20) kx = w - 20; Canvas.SetLeft(knob, kx);
            if (fire && cb != null) cb(val);
        }
        public int KeyStep;   // one arrow press, when it isn't the snapping step (Field of View: one degree)
        int Key(System.Windows.Input.Key k) {
            int d = KeyStep > 0 ? KeyStep : step;
            switch (k) {
                case System.Windows.Input.Key.Left: case System.Windows.Input.Key.Down: return Math.Max(0, val - d);
                case System.Windows.Input.Key.Right: case System.Windows.Input.Key.Up: return Math.Min(100, val + d);
                case System.Windows.Input.Key.Home: return 0;
                case System.Windows.Input.Key.End: return 100;
                default: return -1;
            }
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
            if (s.Fps >= 0) { fpsCell.Text = (s.Fps > 0 ? s.Fps.ToString() : "—"); fpsCell.Visibility = Visibility.Visible; } else fpsCell.Visibility = Visibility.Collapsed;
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

    // #219: the tray menu as the design guide draws menus: the raised colour, the strong line, radius 8, the hover colour on the item
    // under the mouse, in the current theme. Windows adds the drop shadow (DropShadowEnabled).
    // #219: the design guide's long list - as many rows as fit, then "Newer" and "Older" (no scrolling inside a card)
    sealed class Pager : Grid {
        readonly Border host = new Border { ClipToBounds = true };
        readonly StackPanel rows = new StackPanel();
        readonly DockPanel bar = new DockPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        readonly Border newer, older; readonly TextBlock where = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsNote, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        List<UIElement> items = new List<UIElement>();
        readonly List<int> starts = new List<int> { 0 };   // the first row of each page seen so far
        int page, next; double lastH = -1; bool laidOut;
        public Pager() {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            host.Child = rows; Children.Add(host);
            newer = MainWindow.Btn("Newer", Ui.Card2, Ui.Text, false, delegate { Go(-1); }); older = MainWindow.Btn("Older", Ui.Card2, Ui.Text, false, delegate { Go(1); });
            foreach (Border b in new[] { newer, older }) { b.Padding = new Thickness(14, 0, 14, 0); b.Height = 28; b.Uid = "pager-" + ((TextBlock)b.Child).Text.ToLowerInvariant(); }
            DockPanel.SetDock(newer, Dock.Left); DockPanel.SetDock(older, Dock.Right);
            bar.Children.Add(newer); bar.Children.Add(older); bar.Children.Add(where);
            Grid.SetRow(bar, 1); Children.Add(bar);
            host.SizeChanged += delegate { laidOut = true; if (Math.Abs(host.ActualHeight - lastH) > 0.5) Fill(); };
            host.MouseWheel += delegate (object o, MouseWheelEventArgs e) { Go(e.Delta < 0 ? 1 : -1); e.Handled = true; };
        }
        // a fixed height for the rows, where the list sits in something that doesn't give it one (a dialog)
        public double RowsHeight { set { host.Height = value; } }
        // keepPage: the same list again after a change (a row removed or edited) stays on the page the user is on
        public void Set(IEnumerable<UIElement> list, bool keepPage = false) {
            items = new List<UIElement>(list);
            if (!keepPage) { starts.Clear(); starts.Add(0); page = 0; }
            while (page > 0 && starts[page] >= items.Count) page--;
            Fill();
        }
        public int Count { get { return items.Count; } }
        public List<UIElement> Shown { get { List<UIElement> l = new List<UIElement>(); foreach (UIElement e in rows.Children) l.Add(e); return l; } }
        public bool HasNewer { get { return page > 0; } }
        public bool HasOlder { get { return next < items.Count; } }
        public void Go(int d) {
            if (d > 0 && !HasOlder || d < 0 && !HasNewer) return;
            bool hadFocus = newer.IsKeyboardFocused || older.IsKeyboardFocused;
            page += d; if (page >= starts.Count) starts.Add(next); Fill();
            if (hadFocus) { Border b = d > 0 ? (HasOlder ? older : newer) : (HasNewer ? newer : older); if (b.Visibility == Visibility.Visible) b.Focus(); }   // keyboard users keep their place
        }
        void Fill() {
            rows.Children.Clear(); double h = host.ActualHeight, w = host.ActualWidth > 0 ? host.ActualWidth : double.PositiveInfinity; lastH = h;
            int i = starts[page]; double used = 0;
            for (; i < items.Count; i++) {
                UIElement e = items[i]; rows.Children.Add(e); e.Measure(new Size(w, double.PositiveInfinity));
                if (laidOut && used + e.DesiredSize.Height > h && rows.Children.Count > 1) { rows.Children.Remove(e); break; }
                used += e.DesiredSize.Height;
                if (!laidOut && rows.Children.Count >= 10) { i++; break; }   // not laid out yet: a first guess, refilled once it is
            }
            next = i; starts.RemoveRange(page + 1, starts.Count - page - 1);
            newer.Visibility = HasNewer ? Visibility.Visible : Visibility.Hidden; older.Visibility = HasOlder ? Visibility.Visible : Visibility.Hidden;
            where.Text = items.Count == 0 ? "" : (starts[page] + 1) + "\u2013" + next + " of " + items.Count;
            bar.Visibility = HasNewer || HasOlder ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    sealed class TrayRenderer : System.Windows.Forms.ToolStripProfessionalRenderer {
        internal static System.Drawing.Color C(Brush b) { Color c = ((SolidColorBrush)b).Color; return System.Drawing.Color.FromArgb(c.R, c.G, c.B); }
        static System.Drawing.Drawing2D.GraphicsPath Path(System.Drawing.RectangleF r, float rad) {
            System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath(); float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
        }
        internal static System.Drawing.Region Round(System.Drawing.Size z, double scale) { return new System.Drawing.Region(Path(new System.Drawing.RectangleF(0, 0, z.Width, z.Height), (float)(8 * Math.Max(1, scale)))); }
        protected override void OnRenderToolStripBackground(System.Windows.Forms.ToolStripRenderEventArgs e) {
            using (System.Drawing.SolidBrush b = new System.Drawing.SolidBrush(C(Ui.Card2))) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }
        protected override void OnRenderToolStripBorder(System.Windows.Forms.ToolStripRenderEventArgs e) {
            float rad = 8 * Math.Max(1f, e.ToolStrip.Font.Size / 14f);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (System.Drawing.Pen p = new System.Drawing.Pen(C(Ui.Line2), 1)) using (System.Drawing.Drawing2D.GraphicsPath g = Path(new System.Drawing.RectangleF(0.5f, 0.5f, e.ToolStrip.Width - 1.5f, e.ToolStrip.Height - 1.5f), rad)) e.Graphics.DrawPath(p, g);
        }
        protected override void OnRenderMenuItemBackground(System.Windows.Forms.ToolStripItemRenderEventArgs e) {
            if (!e.Item.Selected) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            System.Drawing.RectangleF r = new System.Drawing.RectangleF(2, 1, e.Item.Width - 4, e.Item.Height - 2);
            using (System.Drawing.SolidBrush b = new System.Drawing.SolidBrush(C(Ui.Hover))) using (System.Drawing.Drawing2D.GraphicsPath g = Path(r, 5)) e.Graphics.FillPath(b, g);
        }
        protected override void OnRenderItemText(System.Windows.Forms.ToolStripItemTextRenderEventArgs e) { e.TextColor = C(Ui.Text); base.OnRenderItemText(e); }
        protected override void OnRenderSeparator(System.Windows.Forms.ToolStripSeparatorRenderEventArgs e) {   // a 1 px line in the line colour
            int y = e.Item.Height / 2;
            using (System.Drawing.Pen p = new System.Drawing.Pen(C(Ui.Line), 1)) e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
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
        static bool Surface() { try { using (System.Threading.EventWaitHandle e = System.Threading.EventWaitHandle.OpenExisting(ActivateEvent)) return e.Set(); } catch (UnauthorizedAccessException) { return true; } catch { return false; } }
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
            // a click while an elevated copy is still doing the setup: that one has no window to show, so wait for the one that comes after it
            for (int i = 0; !createdNew && !MinimizedArg && i < 300 && !Surface(); i++) { System.Threading.Thread.Sleep(500); createdNew = TakeMutex(); }
            if (!createdNew) {                                  // already running
                // A --minimized launch means "start in the background" - it must never pull the live instance
                // to the foreground. On boot the Start-with-Windows Run key can fire alongside a Windows
                // "restart apps" relaunch; only a deliberate re-run (no --minimized) should surface the window.
                return;
            }
            if (!Elevate.CanDrop()) {   // not in the rare copy that had to stay elevated: any program can turn a folder in these into a link to another one
                Updater.Sweep();
                try { foreach (string f in Directory.GetFiles(Path.GetTempPath(), "StarMaster-Setup-*.exe")) { try { File.Delete(f); } catch { } } } catch { }   // where v228 and older put them
            }
            System.Windows.Application app = new System.Windows.Application();
            app.Resources[typeof(ToolTip)] = Ui.ToolTipStyle();   // #222: every tooltip takes the guide's look
            try { app.Run(new MainWindow()); } finally { AutoRun.Set(false); }   // never leave W held down
            GC.KeepAlive(mtx);
        }
    }
}
