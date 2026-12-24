using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace StarMaster {
    // v146: the sound output for the voice alerts - SC Betty's two-layer MixerPlayer (betty/sound.py) on Windows' own
    // waveOut (winmm.dll), so no audio library is needed. Background layer = the looping warning (missile / lock), voice
    // layer = the callout, mixed together so a callout talks OVER the missile tone. Clips are decoded once to 48 kHz
    // stereo floats. The output device is opened when something plays and closed again after a few quiet seconds, so an
    // idle StarMaster holds no audio stream open.
    public class VoiceAudio : VPlayer {
        public const int Rate = 48000;
        const int BufFrames = 960, BufCount = 4;      // 20 ms buffers, 80 ms queued
        const double LoopVolume = 1.0, VoiceVolume = 1.0;   // settings.toml [sound]
        public readonly string Folder;
        readonly object gate = new object();
        readonly Dictionary<string, float[]> clips = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        float[] beep;
        float[] loopClip; int loopPos; float[] voiceClip; int voicePos; double testGain = -1;
        internal bool Silent;   // tests: never open the sound device
        Thread thread; volatile bool run;
        public volatile string LastError;
        readonly HashSet<string> missing = new HashSet<string>();
        public string[] MissingFiles { get { lock (clips) return new List<string>(missing).ToArray(); } }   // a copy: the UI reads it while the telemetry thread adds
        static readonly Stopwatch clock = Stopwatch.StartNew();
        public static double Now { get { return clock.Elapsed.TotalSeconds; } }

        public VoiceAudio(string folder) { Folder = folder; }

        // ---- engine-facing (VPlayer)
        public override void Loop(string name, string file, double now) {
            float[] c = Clip(file);
            lock (gate) { loopClip = c; loopPos = 0; }
            LoopName = name; Wake();
        }
        public override void StopLoop() { lock (gate) loopClip = null; LoopName = null; }
        public override void PlayOnce(string name, List<string> files, double now) {
            if (IsMuted(name)) return;
            float[] c = files.Count == 1 ? Clip(files[0]) : Sentence(files);
            lock (gate) { voiceClip = c; voicePos = 0; testGain = -1; }
            VoiceName = name; VoiceUntil = now + c.Length / 2 / (double)Rate; Wake();
        }
        public override void Stop() { lock (gate) { loopClip = null; voiceClip = null; } LoopName = null; VoiceName = null; }

        // The Test button: plays even when the alert is muted, at its slider volume (betty/ui.py test_sound)
        public void Test(VAlert a) {
            List<string> files = a.Name == "weapon_inop" ? new List<string> { "weapons/size_5.wav", "weapons/m7a.wav", "weapons/inop.wav" } : new List<string> { a.Sound };
            float[] c = files.Count == 1 ? Clip(files[0]) : Sentence(files);
            double g = Volume(a.Name) * Master;
            lock (gate) { voiceClip = c; voicePos = 0; testGain = g; }
            VoiceName = a.Name; VoiceUntil = Now + c.Length / 2 / (double)Rate; Wake();
        }

        // ---- clips
        public float[] Clip(string file) {
            lock (clips) {
                float[] c;
                if (clips.TryGetValue(file, out c)) return c;
                string path = Path.Combine(Folder, file.Replace('/', Path.DirectorySeparatorChar));
                try { c = File.Exists(path) ? Decode(File.ReadAllBytes(path), Rate) : null; } catch { c = null; }
                if (c == null) {   // missing or unreadable: a beep instead (sound.py make_beep)
                    missing.Add(file);
                    if (beep == null) beep = Decode(MakeBeep(1000, 0.35, 22050), Rate);
                    c = beep;
                }
                clips[file] = c;
                return c;
            }
        }
        float[] Sentence(List<string> files) {   // clips back to back with an 80 ms pause ("Size 2" + "Tarantula" + "INOP")
            int gap = (int)(0.08 * Rate) * 2;
            List<float[]> parts = new List<float[]>(); int n = 0;
            foreach (string f in files) { float[] c = Clip(f); parts.Add(c); n += c.Length; }
            n += gap * Math.Max(0, parts.Count - 1);
            float[] o = new float[n]; int p = 0;
            for (int i = 0; i < parts.Count; i++) { Array.Copy(parts[i], 0, o, p, parts[i].Length); p += parts[i].Length + (i < parts.Count - 1 ? gap : 0); }
            return o;
        }

        // RIFF WAV (8/16/24/32-bit PCM or 32-bit float) -> interleaved stereo floats at `rate` (linear resample like np.interp)
        public static float[] Decode(byte[] b, int rate) {
            if (b.Length < 12 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F' || b[8] != 'W' || b[9] != 'A' || b[10] != 'V' || b[11] != 'E') return null;
            int fmt = 0, ch = 0, src = 0, bits = 0, dataOff = -1, dataLen = 0, p = 12;
            while (p + 8 <= b.Length) {
                string id = System.Text.Encoding.ASCII.GetString(b, p, 4); int len = BitConverter.ToInt32(b, p + 4);
                if (len < 0) return null;
                if (id == "fmt " && len >= 16) {
                    fmt = BitConverter.ToUInt16(b, p + 8); ch = BitConverter.ToUInt16(b, p + 10); src = BitConverter.ToInt32(b, p + 12); bits = BitConverter.ToUInt16(b, p + 22);
                    if (fmt == 0xFFFE && len >= 40) fmt = BitConverter.ToUInt16(b, p + 32);   // WAVE_FORMAT_EXTENSIBLE: sub-format
                } else if (id == "data") { dataOff = p + 8; dataLen = Math.Min(len, b.Length - dataOff); break; }
                p += 8 + len + (len & 1);
            }
            if (dataOff < 0 || ch < 1 || src < 1 || (fmt != 1 && fmt != 3)) return null;
            int bps = bits / 8; if (bps < 1 || bps > 4 || (fmt == 3 && bps != 4)) return null;
            int frames = dataLen / (bps * ch);
            float[] st = new float[frames * 2];
            for (int i = 0; i < frames; i++)
                for (int c = 0; c < 2; c++) {
                    int o = dataOff + (i * ch + Math.Min(c, ch - 1)) * bps; float v;
                    if (fmt == 3) v = BitConverter.ToSingle(b, o);
                    else if (bps == 1) v = (b[o] - 128) / 128f;
                    else if (bps == 2) v = BitConverter.ToInt16(b, o) / 32768f;
                    else if (bps == 3) { int x = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16); if (x >= 1 << 23) x -= 1 << 24; v = x / (float)(1 << 23); }
                    else v = BitConverter.ToInt32(b, o) / 2147483648f;
                    st[i * 2 + c] = v;
                }
            if (src == rate || frames < 2) return st;
            int nOut = (int)Math.Round(frames * (double)rate / src);
            float[] r = new float[nOut * 2];
            for (int i = 0; i < nOut; i++) {
                // double first: i * (frames - 1) in int overflows past ~1.3 s at 24 kHz (v149)
                double x = nOut > 1 ? i * (double)(frames - 1) / (nOut - 1) : 0; int i0 = (int)x; int i1 = Math.Min(i0 + 1, frames - 1); float f = (float)(x - i0);
                r[i * 2] = st[i0 * 2] + (st[i1 * 2] - st[i0 * 2]) * f;
                r[i * 2 + 1] = st[i0 * 2 + 1] + (st[i1 * 2 + 1] - st[i0 * 2 + 1]) * f;
            }
            return r;
        }

        // sound.py make_beep: a 1 kHz beep with a short fade + 0.15 s gap, 16-bit mono
        public static byte[] MakeBeep(double freq, double seconds, int rate) {
            int n = (int)(seconds * rate), gap = (int)(0.15 * rate);
            MemoryStream ms = new MemoryStream(); BinaryWriter w = new BinaryWriter(ms);
            int data = (n + gap) * 2;
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + data); w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(data);
            for (int i = 0; i < n; i++) { double env = Math.Min(1.0, Math.Min(i / 200.0, (n - i) / 200.0)); w.Write((short)(int)(12000 * env * Math.Sin(2 * Math.PI * freq * i / rate))); }
            for (int i = 0; i < gap; i++) w.Write((short)0);
            w.Flush(); return ms.ToArray();
        }

        // ---- the mixing (sound.py MixerPlayer.render)
        internal bool Render(short[] outBuf) {
            float[] mix = new float[outBuf.Length]; bool any = false;
            lock (gate) {
                if (loopClip != null && loopClip.Length > 0) {
                    float g = (float)(LoopVolume * Gain(LoopName)); int pos = loopPos;
                    for (int i = 0; i < mix.Length; i++) { mix[i] += loopClip[pos] * g; pos++; if (pos >= loopClip.Length) pos = 0; }
                    loopPos = pos; any = true;
                }
                if (voiceClip != null) {
                    float g = (float)(VoiceVolume * (testGain >= 0 ? testGain : Gain(VoiceName)));
                    int take = Math.Min(mix.Length, voiceClip.Length - voicePos);
                    for (int i = 0; i < take; i++) mix[i] += voiceClip[voicePos + i] * g;
                    voicePos += take; any = true;
                    if (voicePos >= voiceClip.Length) { voiceClip = null; testGain = -1; }
                }
            }
            for (int i = 0; i < mix.Length; i++) { float v = Math.Max(-1f, Math.Min(1f, mix[i])); outBuf[i] = (short)(v * 32767); }   // never overload
            return any;
        }

        // ---- waveOut
        [StructLayout(LayoutKind.Sequential)] struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }
        [StructLayout(LayoutKind.Sequential)] struct WAVEHDR { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public uint dwFlags, dwLoops; public IntPtr lpNext, reserved; }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, IntPtr dev, ref WAVEFORMATEX f, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
        const uint CALLBACK_EVENT = 0x50000, WHDR_DONE = 1;

        void Wake() {
            lock (gate) {
                if (run || Silent) return;
                run = true;
                thread = new Thread(Pump) { IsBackground = true, Name = "StarMaster voice", Priority = ThreadPriority.AboveNormal };
                thread.Start();
            }
        }
        public void Close() { run = false; }

        void Pump() {
            IntPtr h = IntPtr.Zero; AutoResetEvent ev = new AutoResetEvent(false);
            int hsz = Marshal.SizeOf(typeof(WAVEHDR)); int flagsOff = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
            IntPtr[] hdrs = new IntPtr[BufCount]; IntPtr[] data = new IntPtr[BufCount];
            short[] buf = new short[BufFrames * 2];
            try {
                WAVEFORMATEX f = new WAVEFORMATEX { wFormatTag = 1, nChannels = 2, nSamplesPerSec = Rate, wBitsPerSample = 16, nBlockAlign = 4, nAvgBytesPerSec = Rate * 4 };
                int r = waveOutOpen(out h, new IntPtr(-1), ref f, ev.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
                if (r != 0) { LastError = "No sound output (waveOut error " + r + ")"; h = IntPtr.Zero; return; }
                LastError = null;
                for (int i = 0; i < BufCount; i++) {
                    data[i] = Marshal.AllocHGlobal(buf.Length * 2);
                    hdrs[i] = Marshal.AllocHGlobal(hsz);
                    WAVEHDR wh = new WAVEHDR { lpData = data[i], dwBufferLength = (uint)(buf.Length * 2) };
                    Marshal.StructureToPtr(wh, hdrs[i], false);
                    waveOutPrepareHeader(h, hdrs[i], hsz);
                    Render(buf); Marshal.Copy(buf, 0, data[i], buf.Length);
                    waveOutWrite(h, hdrs[i], hsz);
                }
                int quiet = 0;
                while (run) {
                    ev.WaitOne(100);
                    for (int i = 0; i < BufCount; i++) {
                        if ((Marshal.ReadInt32(hdrs[i], flagsOff) & WHDR_DONE) == 0) continue;
                        bool any = Render(buf);
                        quiet = any ? 0 : quiet + 1;
                        Marshal.Copy(buf, 0, data[i], buf.Length);
                        waveOutWrite(h, hdrs[i], hsz);
                    }
                    if (quiet > 3 * Rate / BufFrames) {   // ~3 s of silence: let the device go
                        lock (gate) { if (loopClip == null && voiceClip == null) { run = false; break; } quiet = 0; }
                    }
                }
            } catch (Exception e) { LastError = "Sound output failed: " + e.Message; }
            finally {
                if (h != IntPtr.Zero) {
                    waveOutReset(h);
                    for (int i = 0; i < BufCount; i++) if (hdrs[i] != IntPtr.Zero) waveOutUnprepareHeader(h, hdrs[i], hsz);
                    waveOutClose(h);
                }
                for (int i = 0; i < BufCount; i++) { if (hdrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(hdrs[i]); if (data[i] != IntPtr.Zero) Marshal.FreeHGlobal(data[i]); }
                ev.Dispose();
                lock (gate) { if (thread == Thread.CurrentThread) run = false; }   // (after an idle exit a newer thread may already own `run`)
            }
        }
    }
}

namespace StarMaster {
    // v146: runs the voice alerts in the background (betty/__main__.py cmd_run): every telemetry frame goes through the
    // game state + engine on the telemetry thread, and a 20 Hz ticker keeps the timers running between frames.
    public static class VoiceHost {
        static readonly object gate = new object();
        static VGameState state; static VEngine engine; static ShipClasses ships; static List<KeyValuePair<string, string>> weaponNames;
        public static VoiceAudio Audio;
        public static readonly List<VAlert> Catalog = VAlerts.Catalog();
        static volatile bool on; static double lastFrame = -1; static int tickGen;
        public static volatile string LastError;

        public static void Init(string folder) {
            ships = ShipClasses.Standard(ShipClasses.LoadDb(Path.Combine(folder, "ships.txt")));
            weaponNames = ShipClasses.LoadWeapons(Path.Combine(folder, "weapons.txt"));
            Audio = new VoiceAudio(folder);   // last: Audio != null means everything loaded
        }
        public static bool On { get { return on; } }
        public static void SetOn(bool v) {
            if (Audio == null) return;
            lock (gate) {
                if (v == on) return;
                on = v;
                if (v) {
                    state = new VGameState(ShipClasses.WingGuns, weaponNames) { ProtoZeros = true };
                    engine = new VEngine(Audio, ships, Catalog);
                    lastFrame = -1;
                    int g = ++tickGen;   // a fast off/on must not leave the old ticker running beside the new one
                    new Thread(delegate () { Ticker(g); }) { IsBackground = true, Name = "StarMaster voice alerts" }.Start();
                } else { state = null; engine = null; Audio.Stop(); }
            }
        }
        public static void OnFrame(Dictionary<string, object> m) {
            if (!on) return;
            lock (gate) {
                if (engine == null) return;
                double t = VoiceAudio.Now;
                try { state.Update(m, t); engine.Tick(state, t); lastFrame = t; } catch (Exception e) { LastError = e.GetType().Name + ": " + e.Message; }
            }
        }
        static void Ticker(int g) {
            while (on) {
                Thread.Sleep(50);
                lock (gate) {
                    if (engine == null || g != tickGen) return;
                    double t = VoiceAudio.Now;
                    try { state.Tick(t); engine.Tick(state, t); } catch (Exception e) { LastError = e.GetType().Name + ": " + e.Message; }
                }
            }
        }
        // for the UI: ship, its size class, why ground alerts are off, the alerts sounding now
        public static bool Snapshot(out string ship, out string cls, out string groundOff, out List<string> active) {
            lock (gate) {
                ship = null; cls = null; groundOff = null; active = new List<string>();
                if (engine == null) return false;
                ship = engine.ShipModel; cls = engine.ShipClass; groundOff = engine.GroundOff; active = engine.ActiveAlerts();
                return lastFrame >= 0 && VoiceAudio.Now - lastFrame < 3;
            }
        }
    }
}
