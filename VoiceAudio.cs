// Voice alerts: clips, radio effect, mixer, sound card and the host that ties the engine to them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace StarMaster
{
    public class VoiceInfo { public string Id, Name; }

    // Clip file: "SMV1", int32 samples, int16 predictor, byte step index, byte 0, then IMA ADPCM, low nibble first.
    public static class VoxCodec
    {
        public const int Rate = 24000;
        const int Head = 12, MaxSamples = Rate * 30;
        static readonly int[] Turn = { -1, -1, -1, -1, 2, 4, 6, 8 };
        static readonly int[] Steps =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
            130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060,
            1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132,
            7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
        };

        static void Next(int nibble, ref int value, ref int index)
        {
            int step = Steps[index], d = step >> 3;
            if ((nibble & 4) != 0) d += step;
            if ((nibble & 2) != 0) d += step >> 1;
            if ((nibble & 1) != 0) d += step >> 2;
            value = Math.Max(-32768, Math.Min(32767, (nibble & 8) != 0 ? value - d : value + d));
            index = Math.Max(0, Math.Min(88, index + Turn[nibble & 7]));
        }

        public static byte[] Encode(short[] pcm)
        {
            if (pcm == null) pcm = new short[0];
            if (pcm.Length > MaxSamples) throw new ArgumentException("A clip can be 30 seconds at most.");
            var b = new byte[Head + (pcm.Length + 1) / 2];
            b[0] = (byte)'S'; b[1] = (byte)'M'; b[2] = (byte)'V'; b[3] = (byte)'1';
            for (int i = 0; i < 4; i++) b[4 + i] = (byte)(pcm.Length >> 8 * i);
            int value = pcm.Length > 0 ? pcm[0] : 0, index = 0;
            int first = pcm.Length > 1 ? Math.Abs(pcm[1] - pcm[0]) : 0;
            while (index < 88 && Steps[index] < first) index++;      // start with a step that fits
            b[8] = (byte)value; b[9] = (byte)(value >> 8); b[10] = (byte)index;
            for (int i = 0; i < pcm.Length; i++)
            {
                int diff = pcm[i] - value, step = Steps[index], n = 0;
                if (diff < 0) { n = 8; diff = -diff; }
                if (diff >= step) { n |= 4; diff -= step; }
                if (diff >= step >> 1) { n |= 2; diff -= step >> 1; }
                if (diff >= step >> 2) n |= 1;
                Next(n, ref value, ref index);
                b[Head + i / 2] |= (byte)(i % 2 == 0 ? n : n << 4);
            }
            return b;
        }

        // null = not a clip, or a damaged one
        public static short[] Decode(byte[] b)
        {
            if (b == null || b.Length < Head || b[0] != 'S' || b[1] != 'M' || b[2] != 'V' || b[3] != '1') return null;
            int count = b[4] | b[5] << 8 | b[6] << 16 | b[7] << 24, value = (short)(b[8] | b[9] << 8), index = b[10];
            if (count < 0 || count > MaxSamples || index > 88 || b[11] != 0 || b.Length < Head + (count + 1) / 2) return null;
            var pcm = new short[count];
            for (int i = 0; i < count; i++)
            {
                Next(i % 2 == 0 ? b[Head + i / 2] & 15 : b[Head + i / 2] >> 4, ref value, ref index);
                pcm[i] = (short)value;
            }
            return pcm;
        }
    }

    // A clip's sound work, all at 48 kHz, mono, -1..1.
    static class VoiceDsp
    {
        const int Rate = VoiceAudio.Rate, Side = 16;
        static readonly double[] Half = MakeHalf();

        // Windowed sinc (Blackman) for the sample halfway between two others.
        static double[] MakeHalf()
        {
            var h = new double[Side]; double sum = 0;
            for (int k = 0; k < Side; k++)
            {
                double x = k + 0.5, w = x / Side;
                h[k] = Math.Sin(Math.PI * x) / (Math.PI * x) * (0.42 + 0.5 * Math.Cos(Math.PI * w) + 0.08 * Math.Cos(2 * Math.PI * w));
                sum += 2 * h[k];
            }
            for (int k = 0; k < Side; k++) h[k] /= sum;
            return h;
        }

        // 24 -> 48 kHz: the samples themselves, and between each two the sinc of the 32 around it.
        public static float[] Upsample(short[] s)
        {
            var o = new float[s.Length * 2];
            for (int i = 0; i < s.Length; i++)
            {
                o[2 * i] = s[i] / 32768f;
                double v = 0;
                for (int k = 0; k < Side; k++) v += Half[k] * ((i - k >= 0 ? s[i - k] : 0) + (i + 1 + k < s.Length ? s[i + 1 + k] : 0));
                o[2 * i + 1] = (float)(v / 32768);
            }
            return o;
        }

        static void Biquad(double[] x, double b0, double b1, double b2, double a0, double a1, double a2)
        {
            double z1 = 0, z2 = 0;
            for (int i = 0; i < x.Length; i++)
            {
                double v = x[i], y = b0 / a0 * v + z1;
                z1 = b1 / a0 * v - a1 / a0 * y + z2;
                z2 = b2 / a0 * v - a2 / a0 * y;
                if (Math.Abs(z1) + Math.Abs(z2) < 1e-20) z1 = z2 = 0;   // a decaying tail of tiny numbers is very slow to compute
                x[i] = y;
            }
        }

        static void Pass(double[] x, double hz, double q, bool high)
        {
            double w = 2 * Math.PI * hz / Rate, c = Math.Cos(w), a = Math.Sin(w) / (2 * q), g = high ? 1 + c : 1 - c;
            Biquad(x, g / 2, high ? -g : g, g / 2, 1 + a, -2 * c, 1 - a);
        }

        static void Lift(double[] x, double hz, double q, double db)
        {
            double w = 2 * Math.PI * hz / Rate, c = Math.Cos(w), a = Math.Sin(w) / (2 * q), A = Math.Pow(10, db / 40);
            Biquad(x, 1 + a * A, -2 * c, 1 - a * A, 1 + a / A, -2 * c, 1 - a / A);
        }

        public static double Rms(float[] x)
        {
            double s = 0;
            foreach (float v in x) s += (double)v * v;
            return x.Length == 0 ? 0 : Math.Sqrt(s / x.Length);
        }

        public static float[] Radio(float[] clean)
        {
            var x = new double[clean.Length];
            for (int i = 0; i < x.Length; i++) x[i] = clean[i];
            foreach (double q in new[] { 0.5412, 1.3066 }) { Pass(x, 320, q, true); Pass(x, 3600, q, false); }   // Butterworth, 4th order a side
            double env = 0, k = 1 - Math.Exp(-2 * Math.PI * 18 / Rate);
            for (int i = 0; i < x.Length; i++)
            {
                env += k * (Math.Abs(x[i]) - env);
                x[i] *= Math.Pow(Math.Max(env, 0.02) / 0.12, -0.45);
            }
            Lift(x, Math.Sqrt(1200.0 * 2400), Math.Sqrt(1200.0 * 2400) / 1200, 2);
            var o = new float[x.Length];
            for (int i = 0; i < x.Length; i++) o[i] = (float)x[i];
            double was = Rms(clean), now = Rms(o), g = now > 1e-9 ? Math.Min(8, was / now) : 0;   // limit: don't blow up a sound that is all outside the band
            for (int i = 0; i < o.Length; i++) o[i] = (float)(o[i] * g);
            return o;
        }

        // Peak level per block of 64 samples, always at or above the sound itself and changing slowly.
        // The limiter works from this, so it turns down before a peak arrives.
        public const int Block = 64;
        public static float[] Peaks(float[] x)
        {
            int n = x.Length / Block + 2;
            var p = new float[n]; var e = new float[n];
            for (int i = 0; i < x.Length; i++) p[i / Block] = Math.Max(p[i / Block], Math.Abs(x[i]));
            for (int i = 0; i < n; i++) for (int j = Math.Max(0, i - 2); j <= Math.Min(n - 1, i + 2); j++) e[i] = Math.Max(e[i], p[j]);
            for (int i = 1; i < n; i++) e[i] = Math.Max(e[i], e[i - 1] * 0.97f);        // about 45 ms down
            for (int i = n - 2; i >= 0; i--) e[i] = Math.Max(e[i], e[i + 1] * 0.8f);    // about 6 ms up
            return e;
        }

        const double Knee = 0.7, Room = 0.27;
        public static double Limit(double level) { return level <= Knee ? level : Knee + Room * (1 - Math.Exp(-(level - Knee) / Room)); }

        // Two short tones, for an alert whose clips are missing.
        public static float[] Chime()
        {
            const int part = Rate * 14 / 100;
            var o = new float[2 * part];
            for (int i = 0; i < o.Length; i++)
            {
                double t = (double)(i % part) / part, hz = i < part ? 880 : 660;
                o[i] = (float)(0.3 * Math.Sin(Math.PI * t) * Math.Sin(2 * Math.PI * hz * (i % part) / Rate));
            }
            return o;
        }
    }

    // The sound card, or a fake one in the tests. Every call can throw; the audio thread deals with it.
    abstract class WaveDevice
    {
        public const int Count = 4, Frames = VoiceAudio.Rate / 50;   // 4 buffers of 20 ms
        public abstract void Open();
        public abstract bool Free(int i);
        public abstract void Write(int i, short[] stereo);
        public abstract void Wait(int ms);
        public abstract void Close();
    }

    sealed class WinmmDevice : WaveDevice
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSec; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct Header { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }

        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, uint device, ref Format f, IntPtr callback, IntPtr user, uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

        const int Bytes = Frames * 4, Done = 1, CallbackEvent = 0x50000;
        static readonly int Size = Marshal.SizeOf(typeof(Header)), FlagsAt = (int)Marshal.OffsetOf(typeof(Header), "Flags");
        readonly IntPtr[] head = new IntPtr[Count];
        readonly bool[] used = new bool[Count];
        readonly AutoResetEvent ready = new AutoResetEvent(false);
        IntPtr h;

        static void Check(int code, string what) { if (code != 0) throw new InvalidOperationException("Sound device: " + what + " failed (" + code + ")"); }

        public override void Open()
        {
            var f = new Format { Tag = 1, Channels = 2, Rate = VoiceAudio.Rate, BytesPerSec = VoiceAudio.Rate * 4, Align = 4, Bits = 16 };
            IntPtr dev;
            Check(waveOutOpen(out dev, 0xFFFFFFFF, ref f, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent), "open");
            h = dev;
            for (int i = 0; i < Count; i++)
            {
                IntPtr m = Marshal.AllocHGlobal(Size + Bytes);   // header and its sound in one block, which never moves
                Marshal.StructureToPtr(new Header { Data = m + Size, Length = Bytes }, m, false);
                int code = waveOutPrepareHeader(h, m, Size);
                if (code != 0) Marshal.FreeHGlobal(m);
                Check(code, "prepare");
                head[i] = m;
            }
        }

        public override bool Free(int i) { return !used[i] || (Marshal.ReadInt32(head[i], FlagsAt) & Done) != 0; }

        public override void Write(int i, short[] stereo)
        {
            Marshal.Copy(stereo, 0, head[i] + Size, Frames * 2);
            Check(waveOutWrite(h, head[i], Size), "write");
            used[i] = true;
        }

        public override void Wait(int ms) { ready.WaitOne(ms); }

        public override void Close()
        {
            if (h != IntPtr.Zero)
            {
                waveOutReset(h);
                for (int i = 0; i < Count; i++)   // memory the driver won't give back is left alone: freeing it could crash the app
                    if (head[i] != IntPtr.Zero && waveOutUnprepareHeader(h, head[i], Size) == 0) Marshal.FreeHGlobal(head[i]);
                if (waveOutClose(h) != 0) { h = IntPtr.Zero; return; }   // the driver may still signal the event
                h = IntPtr.Zero;
            }
            ready.Close();
        }
    }

    public class VoiceAudio
    {
        public const int Rate = 48000;
        const int JoinGap = Rate * 40 / 1000, Fade = Rate / 100, Edge = Rate * 3 / 1000, MaxClips = 8, MaxFile = 1 << 20, MaxMissing = 300;

        public static readonly VoiceInfo[] Voices =
        {
            new VoiceInfo { Id = "us_f", Name = "American woman" }, new VoiceInfo { Id = "us_m", Name = "American man" },
            new VoiceInfo { Id = "gb_f", Name = "British woman" }, new VoiceInfo { Id = "gb_m", Name = "British man" },
            new VoiceInfo { Id = "au_f", Name = "Australian woman" }, new VoiceInfo { Id = "au_m", Name = "Australian man" },
            new VoiceInfo { Id = "robot1", Name = "Robot 1" }, new VoiceInfo { Id = "robot2", Name = "Robot 2" }
        };

        sealed class Wave { public float[] X, Peak; }
        // One spoken line, made ready in full (clean and with the radio effect) before it plays.
        sealed class Line { public string Id; public bool Test; public Wave Clean, Radio; public int Pos; public double Fade = 1, Gain = -1; }

        readonly string folder;
        // Locks, always taken in this order: load (files, clips of this voice), then mix (what plays, volumes).
        readonly object load = new object(), mix = new object();
        readonly Dictionary<string, short[]> clips = new Dictionary<string, short[]>();
        readonly HashSet<string> missing = new HashSet<string>();
        readonly Dictionary<string, double> volume = new Dictionary<string, double>();
        readonly HashSet<string> muted = new HashSet<string>();
        string voice = "us_f";
        Line cur, old;                      // old = a line that was cut and is fading out
        double radioMix = 1;
        Thread thread;
        internal Func<WaveDevice> NewDevice = () => new WinmmDevice();

        public volatile bool Silent, Radio = true;
        public double Master = 1;
        public volatile string LastError;

        public VoiceAudio(string folder) { this.folder = folder ?? ""; }

        public string Voice
        {
            get { lock (load) return voice; }
            set
            {
                string v = Array.Exists(Voices, i => i.Id == value) ? value : "us_f";
                lock (load) { if (v == voice) return; voice = v; clips.Clear(); missing.Clear(); }
            }
        }

        static double Sane(double v) { return double.IsNaN(v) ? 1 : Math.Max(0, Math.Min(2, v)); }

        public void SetVolume(string id, double v) { if (id != null) lock (mix) volume[id] = Sane(v); }
        public bool IsMuted(string id) { lock (mix) return id != null && muted.Contains(id); }
        public string[] MissingFiles { get { lock (load) { var a = new string[missing.Count]; missing.CopyTo(a); Array.Sort(a, StringComparer.Ordinal); return a; } } }
        public string Playing { get { lock (mix) return cur == null ? null : cur.Id; } }

        public void SetMute(string id, bool m)
        {
            if (id == null) return;
            lock (mix)
            {
                if (!m) { muted.Remove(id); return; }
                muted.Add(id);
                if (cur != null && cur.Id == id && !cur.Test) End();
            }
        }

        // cut = false: only when nothing plays. Something that plays is stopped only by cut = true.
        public void Play(string id, string[] names, bool cut) { if (id != null && !Busy(id, cut)) Start(id, names, cut, false); }
        public void Test(VoiceAlert a) { if (a != null && a.Id != null) Start(a.Id, a.TestClips, true, true); }
        public void Stop() { lock (mix) End(); }

        bool Busy(string id, bool cut) { lock (mix) return muted.Contains(id) || cur != null && !cut; }

        void End() { if (cur != null) { old = cur; cur = null; } }   // fades out; Playing is null at once

        void Start(string id, string[] names, bool cut, bool test)
        {
            Line line = Prepare(names);   // reads files, so outside the mixer's lock
            line.Id = id; line.Test = test;
            lock (mix)
            {
                if (!test && Busy(id, cut)) return;   // may have changed meanwhile
                if (cur != null) { End(); line.Fade = 0; }
                cur = line;
                if (Silent || thread != null) return;
                try
                {
                    thread = new Thread(Pump) { IsBackground = true, Name = "Voice alerts sound", Priority = ThreadPriority.AboveNormal };
                    thread.Start();
                }
                catch (Exception e) { LastError = e.Message; thread = null; cur = old = null; }
            }
        }

        Line Prepare(string[] names)
        {
            var parts = new List<float[]>();
            lock (load)
                for (int i = 0; names != null && i < names.Length && i < MaxClips; i++)
                {
                    short[] c = Clip(names[i]);
                    if (c != null) parts.Add(VoiceDsp.Upsample(c));
                }
            if (parts.Count == 0) parts.Add(VoiceDsp.Chime());
            int total = (parts.Count - 1) * JoinGap, at = 0;
            foreach (float[] p in parts) total += p.Length;
            var x = new float[total];
            foreach (float[] p in parts)
            {
                for (int i = 0; i < Edge && i < p.Length; i++) { p[i] *= i / (float)Edge; p[p.Length - 1 - i] *= i / (float)Edge; }   // no click where a clip starts or ends
                p.CopyTo(x, at);
                at += p.Length + JoinGap;
            }
            return new Line { Clean = MakeWave(x), Radio = MakeWave(VoiceDsp.Radio(x)) };
        }

        static Wave MakeWave(float[] x) { return new Wave { X = x, Peak = VoiceDsp.Peaks(x) }; }

        // One clip of the current voice at 24 kHz, or null. Called with the load lock held.
        short[] Clip(string name)
        {
            short[] c = null;
            if (name != null && clips.TryGetValue(name, out c)) return c;
            string file = voice + "\\" + (name == null ? "?" : name.Length > 64 ? name.Substring(0, 64) : name) + ".vox";
            try
            {
                if (name != null && name.Length <= 64 && System.Text.RegularExpressions.Regex.IsMatch(name, @"\A[A-Za-z0-9_\-]+\z"))   // a clip name, never a path
                {
                    var f = new FileInfo(Path.Combine(folder, voice, name + ".vox"));
                    if (f.Exists && f.Length <= MaxFile) c = VoxCodec.Decode(File.ReadAllBytes(f.FullName));
                    if (f.Exists && c == null) LastError = "Damaged voice clip: " + file;
                }
            }
            catch (Exception e) { LastError = file + ": " + e.Message; }
            if (c != null && c.Length > 0) { clips[name] = c; missing.Remove(file); return c; }
            if (missing.Count < MaxMissing) missing.Add(file);
            return null;
        }

        public void Render(short[] stereo)
        {
            if (stereo == null) return;
            lock (mix)
            {
                int n = stereo.Length / 2;
                double master = Sane(Master), curTo = Want(cur, master), oldTo = Want(old, master), radioTo = Radio ? 1 : 0;
                for (int i = 0; i < n; i++)
                {
                    radioMix = Toward(radioMix, radioTo);
                    double v = Sample(cur, curTo, 1, n - i) + Sample(old, oldTo, 0, n - i);
                    if (cur != null && cur.Pos >= cur.Clean.X.Length) cur = null;
                    if (old != null && (old.Fade <= 0 || old.Pos >= old.Clean.X.Length)) old = null;
                    stereo[2 * i] = stereo[2 * i + 1] = (short)Math.Round(Math.Max(-1, Math.Min(1, v)) * 32767);
                }
                if (stereo.Length % 2 == 1) stereo[stereo.Length - 1] = 0;
                if (cur == null && old == null) radioMix = radioTo;
            }
        }

        double Want(Line l, double master)
        {
            double v;
            if (l == null) return 0;
            double g = master * (volume.TryGetValue(l.Id, out v) ? v : 1);
            if (l.Gain < 0) l.Gain = g;
            return g;
        }

        static double Toward(double v, double to) { return v < to ? Math.Min(to, v + 1.0 / Fade) : Math.Max(to, v - 1.0 / Fade); }

        // The next sample of a line; its volume and fade glide, so a change never clicks.
        double Sample(Line l, double gainTo, double fadeTo, int left)
        {
            if (l == null || l.Pos >= l.Clean.X.Length) return 0;
            l.Gain += (gainTo - l.Gain) / left;
            l.Fade = Toward(l.Fade, fadeTo);
            double v = 0;
            if (radioMix < 1) v += (1 - radioMix) * Limited(l.Clean, l.Pos, l.Gain);
            if (radioMix > 0) v += radioMix * Limited(l.Radio, l.Pos, l.Gain);
            l.Pos++;
            return v * l.Fade;
        }

        static double Limited(Wave w, int i, double gain)
        {
            int b = i / VoiceDsp.Block;
            double t = (double)(i % VoiceDsp.Block) / VoiceDsp.Block, level = (w.Peak[b] * (1 - t) + w.Peak[b + 1] * t) * gain;
            return level < 1e-9 ? 0 : w.X[i] * gain * (VoiceDsp.Limit(level) / level);
        }

        // The audio thread: starts with a line, ends after 3 s of silence or on a device error. The next line starts a new one.
        void Pump()
        {
            WaveDevice dev = null;
            try
            {
                dev = NewDevice();
                dev.Open();
                if ((LastError ?? "").StartsWith("Sound device", StringComparison.Ordinal)) LastError = null;
                var buf = new short[WaveDevice.Frames * 2];
                int quiet = 0;
                var since = Stopwatch.StartNew();
                while (true)
                {
                    bool wrote = false;
                    for (int i = 0; i < WaveDevice.Count; i++)
                    {
                        if (!dev.Free(i)) continue;
                        lock (mix)
                        {
                            quiet = cur == null && old == null ? quiet + 1 : 0;
                            // Decided under the lock: a line that starts after this gets a thread of its own.
                            if (quiet > 3 * Rate / WaveDevice.Frames) { thread = null; return; }
                        }
                        Render(buf);
                        dev.Write(i, buf);
                        wrote = true;
                    }
                    if (wrote) { since.Restart(); continue; }
                    if (since.ElapsedMilliseconds > 2000) throw new InvalidOperationException("Sound device: stopped answering");
                    dev.Wait(50);
                }
            }
            catch (Exception e)
            {
                lock (mix)
                {
                    LastError = e.Message.StartsWith("Sound device", StringComparison.Ordinal) ? e.Message : "Sound device: " + e.Message;
                    thread = null; cur = old = null;   // drop the line: a warning that comes minutes late is worse than none
                }
            }
            finally { try { if (dev != null) dev.Close(); } catch { } }
        }
    }

    public static class VoiceHost
    {
        public static VoiceAudio Audio;
        public static volatile string LastError;
        public static Func<string, string> GunName;

        static readonly object sync = new object();
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static VoiceEngine engine;
        static volatile bool on;
        static int run;                        // number of the ticker that may live
        static double lastFrame = double.NegativeInfinity;
        internal static int Tickers;           // for the tests: how many are alive

        public static bool On { get { return on; } }

        public static void Init(string folder)
        {
            var audio = new VoiceAudio(folder);
            var e = new VoiceEngine(cls => { var f = GunName; return f == null ? null : f(cls); }, Slugs(folder));
            e.Muted = id => { var a = Audio; return a != null && a.IsMuted(id); };
            lock (sync)
            {
                if (Audio != null) Audio.Stop();
                Audio = audio; engine = e;
            }
        }

        // The guns we have clips for, from the file names.
        static List<string> Slugs(string folder)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (VoiceInfo v in VoiceAudio.Voices)
                {
                    string dir = Path.Combine(folder ?? "", v.Id);
                    if (!Directory.Exists(dir)) continue;
                    foreach (string f in Directory.EnumerateFiles(dir, "gun_*.vox"))
                        if (found.Count < 1000) found.Add(Path.GetFileNameWithoutExtension(f).Substring(4));
                }
            }
            catch (Exception e) { LastError = e.Message; }
            return new List<string>(found);
        }

        public static void SetOn(bool v)
        {
            lock (sync)
            {
                if (v == on) return;
                run++; on = v;
                lastFrame = double.NegativeInfinity;
                if (engine != null) engine.Reset();
                Monitor.PulseAll(sync);        // an old ticker wakes up, sees its number is gone and ends
                if (!v) { if (Audio != null) Audio.Stop(); return; }
                try { int mine = run; new Thread(() => Ticker(mine)) { IsBackground = true, Name = "Voice alerts" }.Start(); }
                catch (Exception e) { LastError = e.Message; on = false; }
            }
        }

        static void Ticker(int mine)
        {
            lock (sync)
            {
                Tickers++;
                while (on && run == mine)
                {
                    try { Tick(); }
                    catch (Exception e) { LastError = e.Message; }
                    Monitor.Wait(sync, 50);    // gives the lock away meanwhile
                }
                Tickers--;
            }
        }

        static void Tick()
        {
            VoiceAudio a = Audio;
            if (engine == null || a == null) return;
            Say s = engine.Next(clock.Elapsed.TotalSeconds, a.Playing);
            if (s != null) a.Play(s.Id, s.Clips, s.Cut);
        }

        public static void OnFrame(Dictionary<string, object> frame)
        {
            if (!on || frame == null) return;
            lock (sync)
            {
                if (!on || engine == null) return;
                try { lastFrame = clock.Elapsed.TotalSeconds; engine.OnFrame(frame, lastFrame); }
                catch (Exception e) { LastError = e.Message; }
            }
        }

        public static bool Snapshot(out string ship, out string groundOff, out List<string> active)
        {
            ship = groundOff = null; active = new List<string>();
            lock (sync)
            {
                if (!on || engine == null) return false;
                try
                {
                    double now = clock.Elapsed.TotalSeconds;
                    active = engine.Active(now); ship = engine.Ship; groundOff = engine.GroundOff;
                    return now - lastFrame < 3;
                }
                catch (Exception e) { LastError = e.Message; return false; }
            }
        }
    }
}
