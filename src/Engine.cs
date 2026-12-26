using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Headroom
{
    // NGENUITY's virtual audio device, which carries processed sound to and from other apps.
    // It works on its own; NGENUITY doesn't have to run.
    // Surround uses the output that NGENUITY installs. The microphone uses VB-CABLE, because HyperX's virtual
    // microphone adds hiss on purpose whenever NGENUITY isn't connected to it.
    public static class Virtual
    {
        const string sink = "NGENUITY - 8 Channel", old = "NGENUITY - Microphone (";
        public static string CableIn = "CABLE Input (", CableOut = "CABLE Output (";
        // Remembers which defaults we changed, so that your own use of VB-CABLE is left alone.
        public static string Marker = Path.Combine(Settings.DefaultFolder, "microphone.txt");

        public static bool Installed { get { return Endpoint.Named(false, sink, false) != null; } }
        public static bool HasCable { get { return MicInput != null && MicOutput != null; } }
        public static bool Is(string name)
        {
            foreach (string s in new[] { "NGENUITY", "CABLE In", "CABLE Out" }) if (name.StartsWith(s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // NGENUITY's own engine uses the same device, so leave it alone while that runs.
        public static bool Busy
        {
            get { var p = Process.GetProcessesByName("hxn-srv-audio-engine"); foreach (var x in p) x.Dispose(); return p.Length > 0; }
        }

        public static Endpoint MicInput { get { return On(false, CableIn); } }
        public static Endpoint MicOutput { get { return On(true, CableOut); } }
        public static Endpoint Surround { get { return Endpoint.Named(false, sink); } }
        static Endpoint On(bool microphone, string name) { var e = Endpoint.Named(microphone, name, false); return e == null || e.Disabled ? null : e; }

        // Puts the real headset back, so sound isn't sent nowhere if the helper stopped unexpectedly.
        public static void Release(bool microphone)
        {
            if (!microphone) { if (!Busy) Back(false, sink, "012"); return; }
            if (!Busy) Back(true, old, "012"); // chosen by Headroom 0.9
            if (!File.Exists(Marker) || !Back(true, CableOut, File.ReadAllText(Marker))) return;
            File.Delete(Marker); var clean = MicOutput; if (clean != null && clean.Muted) clean.Muted = false; // muted along with the headset
        }

        static bool Back(bool microphone, string name, string roles)
        {
            var v = Endpoint.Named(microphone, name, false); if (v == null) return true;
            var real = Endpoint.Find(microphone); if (real == null) return false;
            for (int role = 0; role < 3; role++) if (roles.IndexOf((char)('0' + role)) >= 0 && Endpoint.DefaultId(role, microphone) == v.Id) Endpoint.MakeDefault(real.Id, role);
            return true;
        }

        public static void Take(bool microphone)
        {
            var v = microphone ? MicOutput : Surround; var real = Endpoint.Find(microphone);
            if (v == null || real == null) return;
            string roles = ""; for (int role = 0; role < 3; role++) if (Endpoint.DefaultId(role, microphone) == real.Id) roles += role;
            if (microphone && roles != "") { Directory.CreateDirectory(Path.GetDirectoryName(Marker)); File.WriteAllText(Marker, (File.Exists(Marker) ? File.ReadAllText(Marker) : "") + roles); }
            foreach (char role in roles) Endpoint.MakeDefault(v.Id, role - '0');
        }
    }

    // One Windows audio stream in 48 kHz floating point.
    sealed class AudioStream : IDisposable
    {
        public readonly AutoResetEvent Ready = new AutoResetEvent(false);
        readonly IAudioClient client; IAudioClient3 pacer; bool hurrying, quick; readonly IAudioCaptureClient cap; readonly IAudioRenderClient ren; readonly int channels, size;

        // direct: small blocks on this stream itself, which virtual cables need. Falls back to a normal stream.
        public AudioStream(string id, int channelCount, bool render, bool loopback, bool direct = false)
        {
            channels = channelCount;
            if (direct && Fast && (client = Small(id, channelCount)) != null)
            {
                quick = true;
                Check(client.SetEventHandle(Ready.SafeWaitHandle.DangerousGetHandle())); Check(client.GetBufferSize(out size));
                object s; Guid g = render ? typeof(IAudioRenderClient).GUID : typeof(IAudioCaptureClient).GUID; Check(client.GetService(ref g, out s));
                if (render) ren = (IAudioRenderClient)s; else cap = (IAudioCaptureClient)s;
                return;
            }
            IMMDevice d = Endpoint.Open(id); object o; Guid iid = typeof(IAudioClient).GUID;
            if (d == null) throw new IOException("Audio device not found");
            try { Check(d.Activate(ref iid, 23, IntPtr.Zero, out o)); } finally { Com.Free(d); } client = (IAudioClient)o;
            // shared, event driven, let Windows convert the format
            int flags = unchecked((int)0x80000000) | 0x08000000 | 0x00040000 | (loopback ? 0x00020000 : 0);
            Check(client.Initialize(0, flags, 200000, 0, Format(channels), IntPtr.Zero));
            Check(client.SetEventHandle(Ready.SafeWaitHandle.DangerousGetHandle()));
            Check(client.GetBufferSize(out size));
            iid = render ? typeof(IAudioRenderClient).GUID : typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref iid, out o));
            if (render) ren = (IAudioRenderClient)o; else cap = (IAudioCaptureClient)o;
        }

        public void Start() { Check(client.Start()); }
        public void Stop() { client.Stop(); client.Reset(); }

        // Windows moves sound in 10 ms blocks unless an app on the device asks for less, where the driver allows it.
        // On real headsets a second, silent stream can ask for every stream on the device.
        public static bool Fast = true; // off only in tests
        public bool Quick { get { return pacer != null || quick; } }
        public void Prepare(string id, int block = 144) { if (Fast) pacer = (IAudioClient3)Open(id, block, 0); }
        static IAudioClient Small(string id, int channels) { return (IAudioClient)Open(id, 144, channels); }

        // Opens a stream with blocks of this many frames at 48 kHz, or returns null.
        static object Open(string id, int block, int channels)
        {
            object o; Guid iid = typeof(IAudioClient3).GUID; IntPtr format = IntPtr.Zero; int normal, step, min, max; var d = Endpoint.Open(id); bool ok = false;
            if (d == null) return null;
            try { if (d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return null; } finally { Com.Free(d); }
            var c = (IAudioClient3)o;
            try
            {
                if (c.GetMixFormat(out format) != 0 || c.GetSharedModeEnginePeriod(format, out normal, out step, out min, out max) != 0 || min >= normal || step < 1) return null;
                int rate = Marshal.ReadInt32(format, 4); if (channels > 0 && (rate != 48000 || Marshal.ReadInt16(format, 2) != channels || Marshal.ReadInt16(format, 14) != 32)) return null;
                int want = Math.Max(min, (int)((long)block * rate / 48000)); want = (want + step - 1) / step * step;
                ok = want < normal && c.InitializeSharedAudioStream(channels > 0 ? 0x00040000 : 0, want, format, IntPtr.Zero) == 0;
                return ok ? c : null;
            }
            finally { if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format); if (!ok) Marshal.ReleaseComObject(c); }
        }
        public void Hurry(bool on)
        {
            if (pacer == null || on == hurrying) return;
            hurrying = on; if (on) pacer.Start(); else pacer.Stop();
        }

        // Returns the number of frames copied, 0 when nothing is waiting.
        public int Read(ref float[] buf)
        {
            int n; Check(cap.GetNextPacketSize(out n)); if (n == 0) return 0;
            IntPtr p; int flags; long a, b; Check(cap.GetBuffer(out p, out n, out flags, out a, out b));
            if (buf.Length < n * channels) buf = new float[n * channels];
            if ((flags & 2) != 0) Array.Clear(buf, 0, n * channels); else if (n > 0) Marshal.Copy(p, buf, 0, n * channels);
            Check(cap.ReleaseBuffer(n));
            return n;
        }

        public int Space { get { int used; Check(client.GetCurrentPadding(out used)); return size - used; } }
        // Frames to write so that no more than this many wait to be played
        public int Room(int queue, out int used) { Check(client.GetCurrentPadding(out used)); return Math.Max(0, Math.Min(size, queue) - used); }

        public void Write(float[] buf, int frames)
        {
            IntPtr p; Check(ren.GetBuffer(frames, out p)); Marshal.Copy(buf, 0, p, frames * channels); Check(ren.ReleaseBuffer(frames, 0));
        }

        static byte[] Format(int channels)
        {
            var w = new BinaryWriter(new MemoryStream());
            w.Write((ushort)0xFFFE); w.Write((ushort)channels); w.Write(48000); w.Write(48000 * channels * 4); w.Write((ushort)(channels * 4)); w.Write((ushort)32); w.Write((ushort)22);
            w.Write((ushort)32); w.Write(channels == 8 ? 0x63F : channels == 2 ? 3 : 4);
            w.Write(new Guid("00000003-0000-0010-8000-00aa00389b71").ToByteArray());
            return ((MemoryStream)w.BaseStream).ToArray();
        }

        static void Check(int hr) { if (hr < 0) throw new IOException("Audio error 0x" + hr.ToString("X8")); }
        public void Dispose() { if (pacer != null) { pacer.Stop(); Marshal.ReleaseComObject(pacer); } client.Stop(); Marshal.ReleaseComObject((object)cap ?? ren); Marshal.ReleaseComObject(client); Ready.Dispose(); } // anything left open would keep the device on small blocks
    }

    // Joins two devices whose clocks run at slightly different speeds, by stretching the sound by up to 0.5%.
    public sealed class ClockBridge
    {
        readonly float[] ring; readonly int channels, frames; int target; long written; double read, average; bool filling = true;
        // burst: how much more arrives at once than leaves. We start just after a delivery, so half of it is extra for now.
        readonly int extra;
        public ClockBridge(int channelCount, int targetFrames, int burst = 0) { extra = burst / 2; channels = channelCount; target = targetFrames; frames = 16384; ring = new float[frames * channels]; average = target; }
        public int Dropouts;
        public bool Running { get { return !filling; } }
        public int Target { get { return target; } }

        public void Write(float[] frame) // one frame
        {
            int at = (int)(written % frames) * channels; for (int c = 0; c < channels; c++) ring[at + c] = frame[c];
            written++;
            if (written - read > frames - 8) read = written - target;
        }

        public void Read(float[] output, int count)
        {
            double have = written - read; int o = 0;
            if (filling && have >= target + count + extra) { filling = false; read = written - target - count - extra; average = target; have = written - read; }
            average += (have - count - average) * 0.02;
            double step = 1 + Math.Max(-0.005, Math.Min(0.005, (average - target) * 0.000014)); // gentle, so the pitch never wavers
            for (int i = 0; i < count; i++)
            {
                if (filling || written - read < 4) { if (!filling) { filling = true; Dropouts++; target = Math.Min(target + 96, 1440); /* this PC needs a bigger cushion */ } for (int c = 0; c < channels; c++) output[o++] = 0; continue; }
                long whole = (long)read; float f = (float)(read - whole);
                for (int c = 0; c < channels; c++)
                {
                    float a = At(whole - 1, c), b = At(whole, c), d = At(whole + 1, c), e = At(whole + 2, c);
                    output[o++] = b + 0.5f * f * (d - a + f * (2 * a - 5 * b + 4 * d - e + f * (3 * (b - d) + e - a)));
                }
                read += step;
            }
        }
        float At(long i, int c) { return i < 0 ? 0 : ring[(int)(i % frames) * channels + c]; }
    }

    // Moves sound from one device to another through a processor, on its own high-priority thread.
    public sealed class Pipe : IDisposable
    {
        public delegate void Processor(float[] input, int at, float[] output);
        readonly string from, to; readonly bool loopback; readonly int inCh, outCh; readonly Processor process; readonly Thread thread;
        volatile bool stop; public volatile string Problem; public int Dropouts;
        // Extra frames kept in hand. Grows when this PC can't keep up, and stays that way while Headroom runs.
        public static int Spare;
        public static bool? SmallCable; // for tests. VB-CABLE takes small blocks cleanly, but HyperX's cable crackles
        readonly bool cable, vb;

        public Pipe(string source, bool isLoopback, int inputChannels, string destination, int outputChannels, Processor p)
        {
            from = source; loopback = isLoopback; inCh = inputChannels; to = destination; outCh = outputChannels; process = p;
            var d = Endpoint.Open(to); string name = d == null ? "" : Endpoint.NameOf(d); Com.Free(d); cable = Virtual.Is(name); vb = name.StartsWith("CABLE", StringComparison.OrdinalIgnoreCase);
            thread = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "sound" }; thread.Start();
        }

        void Work()
        {
            int task = 0; AvSetMmThreadCharacteristics("Pro Audio", ref task);
            while (!stop)
            {
                try { Run(); Problem = null; }
                catch (IOException e) { Problem = e.Message; }
                catch (COMException e) { Problem = e.Message; }
                for (int i = 0; i < 10 && !stop; i++) Thread.Sleep(100); // a device changed; try again
            }
        }

        void Run() { while (!stop) Session(); }

        // Devices that lose sound when asked for small blocks, whatever their driver claims
        public static readonly System.Collections.Generic.List<string> Plain = new System.Collections.Generic.List<string>();
        static bool Small(string id) { lock (Plain) return !Plain.Contains(id); }
        // True when a second held much less than a second of sound. A wireless hiccup costs about 5%, a bad block size 25%.
        public static bool Loses(long frames, double ms) { return frames < ms * 48 * 0.88; }

        void Session()
        {
            using (var cap = new AudioStream(from, inCh, false, loopback))
            using (var ren = new AudioStream(to, outCh, true, false, cable && (SmallCable ?? vb)))
            {
                // Never for microphones: the Cloud III S accepts small blocks, then sometimes loses a quarter or half of the sound
                if (!cable && Small(to)) ren.Prepare(to);
                Stopwatch flow = null; long left = 0; bool watched = false;
                int blockOut = ren.Quick ? 144 : 480; ClockBridge bridge = null;
                float[] input = new float[4800 * inCh], one = new float[outCh], output = new float[4800 * outCh];
                bool playing = false; var quiet = Stopwatch.StartNew(); int late = 0, gaps = 0;
                cap.Start();
                while (!stop)
                {
                    // Nothing playing: sleep until Windows has sound for us, and let the headset rest.
                    if (!playing) { if (!cap.Ready.WaitOne(500)) continue; }
                    else if (!ren.Ready.WaitOne(1000)) throw new IOException("The headset stopped responding");
                    int n;
                    while ((n = cap.Read(ref input)) > 0)
                    {
                        bool sound = false; for (int i = 0; i < n * inCh && !sound; i++) sound = input[i] != 0;
                        if (sound) quiet.Restart(); else if (!playing) continue; // apps often keep sending silence
                        if (bridge == null)
                        {
                            int blockIn = loopback ? 480 : Math.Min(n, 480); // Windows copies an output only in 10 ms blocks
                            bridge = new ClockBridge(outCh, 240 + (blockIn + blockOut) / 2 + Spare, Math.Max(0, blockIn - blockOut));
                        }
                        for (int i = 0; i < n; i++) { process(input, i * inCh, one); bridge.Write(one); }
                        if (!playing) { playing = true; ren.Hurry(true); ren.Start(); }
                    }
                    if (!playing) continue;
                    if (flow != null && flow.ElapsedMilliseconds > 1000)
                    {
                        double ms = flow.Elapsed.TotalMilliseconds; if (!cable && ren.Quick && Loses(left, ms)) { lock (Plain) Plain.Add(to); return; } // start again with normal blocks
                        flow = null; watched = true;
                    }
                    if (quiet.ElapsedMilliseconds > 5000) { playing = false; flow = null; gaps += bridge.Dropouts; bridge = null; ren.Stop(); ren.Hurry(false); continue; }
                    int used, space = Math.Min(ren.Room((blockOut == 144 ? 384 : 720) + Spare, out used), output.Length / outCh);
                    if (space == 0) continue;
                    int before = bridge.Dropouts;
                    if (used == 0 && bridge.Running) { late++; Spare = Math.Min(Spare + 96, 960); }
                    bridge.Read(output, space); ren.Write(output, space);
                    if (flow != null) left += space; else if (!watched && bridge.Running) flow = Stopwatch.StartNew();
                    if (bridge.Dropouts > before) Spare = Math.Min(Spare + 96, 960);
                    Dropouts = gaps + bridge.Dropouts + late;
                }
            }
        }

        public void Dispose() { stop = true; thread.Join(1500); }

        [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristics(string name, ref int task);
    }

    // Lives in the helper. Starts each pipe only while it's needed and keeps Windows' default devices in step.
    public sealed class Engine : IDisposable
    {
        Pipe micPipe, surroundPipe; MicChain chain; Virtualizer room; PcEq eq; bool wide; Endpoint sink, headset; string micSave, output, cleanMic; double lastSink = -1; bool lastMute;
        bool micWanted, surroundWanted, linkedNow; double[] curveNow;
        public bool Active { get { return micWanted || surroundWanted; } } // true while Windows sends sound through the virtual device
        readonly Stopwatch age = Stopwatch.StartNew(); long settled;

        // Call when the headset turns on or off, or a setting changes.
        // curve: the equaliser to apply on the PC, or null.
        public void Apply(Settings s, bool linked, double[] curve)
        {
            linkedNow = linked; curveNow = curve; bool free = !Virtual.Busy;
            bool mic = s.Mic.Any && linked && Virtual.HasCable && Endpoint.Find(true) != null;
            if (mic && micSave != s.Mic.Save()) { micSave = s.Mic.Save(); StopMic(); }
            if (mic && !micWanted) { Virtual.Take(true); var clean = Virtual.MicOutput; cleanMic = clean == null ? null : clean.Id; }
            if (!mic) { StopMic(); Virtual.Release(true); }
            micWanted = mic;

            headset = Endpoint.Find(false); sink = free && (s.OwnSurround || curve != null) && linked ? Virtual.Surround : null;
            bool sur = sink != null && headset != null;
            if (sur)
            {
                Virtual.Take(false);
                if (room == null) room = new Virtualizer(s.Width, s.Distance); else room.Set(s.Width, s.Distance);
                bool flat = curve == null; if (flat) eq = null; else if (eq == null) eq = new PcEq(curve); else eq.Set(curve);
                if (surroundPipe != null && (wide != !s.OwnSurround || output != headset.Id)) { surroundPipe.Dispose(); surroundPipe = null; }
                if (surroundPipe == null)
                {
                    sink.Level = headset.Level; sink.Muted = headset.Muted; lastSink = -1;
                    var v = room; wide = !s.OwnSurround; output = headset.Id;
                    // With another surround format, all eight channels go on to Windows so that it still works.
                    surroundPipe = wide ? new Pipe(sink.Id, true, 8, headset.Id, 8, delegate(float[] x, int at, float[] y) { var e = eq; if (e != null) e.Run(x, at, y, 8); else Array.Copy(x, at, y, 0, 8); })
                        : new Pipe(sink.Id, true, 8, headset.Id, 2, delegate(float[] x, int at, float[] y) { v.Run(x, at, out y[0], out y[1]); var e = eq; if (e != null) e.Run(y, 0, y, 2); });
                }
            }
            else { if (surroundPipe != null) { surroundPipe.Dispose(); surroundPipe = null; room = null; eq = null; } Virtual.Release(false); }
            surroundWanted = sur;
        }

        // Call after making the headset's microphone the default again.
        public void Reclaim() { if (micWanted) Virtual.Take(true); }

        // Call about twice a second.
        public void Tick(Settings s)
        {
            // NGENUITY leaves a task that switches the virtual device off shortly after sign-in. Win it back.
            if ((micWanted || surroundWanted) && age.ElapsedMilliseconds - settled > 5000 && (age.Elapsed.TotalMinutes < 2 || surroundPipe != null && surroundPipe.Problem != null))
            {
                settled = age.ElapsedMilliseconds; micWanted = false; Apply(s, linkedNow, curveNow);
            }
            if (micWanted)
            {
                // Only listen to the mic while some app is recording from the virtual one.
                bool used = cleanMic != null && Mixer.InUse(cleanMic);
                if (used && micPipe == null)
                {
                    var raw = Endpoint.Find(true); var into = Virtual.MicInput;
                    if (raw == null || into == null || Mixer.InUse(into.Id)) return; // another app is already using the cable
                    chain = new MicChain(s.Mic); var c = chain;
                    micPipe = new Pipe(raw.Id, false, 1, into.Id, 2, delegate(float[] x, int at, float[] y) { y[0] = y[1] = c.Run(x[at]); });
                }
                else if (!used) StopMic();
            }
            if (surroundWanted && sink != null && headset != null)
            {
                // Volume keys act on the virtual device, so pass them on to the headset.
                double v = sink.Level; bool m = sink.Muted;
                if (Math.Abs(v - lastSink) > 0.4 || m != lastMute) { if (lastSink >= 0) { headset.Level = v; headset.Muted = m; } lastSink = v; lastMute = m; }
                else if (Math.Abs(headset.Level - v) > 0.9) { sink.Level = headset.Level; lastSink = sink.Level; }
            }
        }

        void StopMic() { if (micPipe != null) { micPipe.Dispose(); micPipe = null; } }

        public void Dispose()
        {
            StopMic(); if (surroundPipe != null) surroundPipe.Dispose(); surroundPipe = null;
            Virtual.Release(true); Virtual.Release(false);
        }
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, int flags, long buffer, long period, [MarshalAs(UnmanagedType.LPArray)] byte[] format, IntPtr session);
        [PreserveSig] int GetBufferSize(out int frames);
        [PreserveSig] int GetStreamLatency(out long t);
        [PreserveSig] int GetCurrentPadding(out int frames);
        [PreserveSig] int IsFormatSupported(int mode, [MarshalAs(UnmanagedType.LPArray)] byte[] format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long a, out long b);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr e);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }
    // Windows 10 and later: smaller blocks of sound for less delay, where the device allows it.
    [ComImport, Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient3
    {
        [PreserveSig] int Initialize(int mode, int flags, long buffer, long period, [MarshalAs(UnmanagedType.LPArray)] byte[] format, IntPtr session);
        [PreserveSig] int GetBufferSize(out int frames);
        [PreserveSig] int GetStreamLatency(out long t);
        [PreserveSig] int GetCurrentPadding(out int frames);
        [PreserveSig] int IsFormatSupported(int mode, [MarshalAs(UnmanagedType.LPArray)] byte[] format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long a, out long b);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr e);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(IntPtr p);
        [PreserveSig] int GetBufferSizeLimits(IntPtr format, int events, out long min, out long max);
        [PreserveSig] int GetSharedModeEnginePeriod(IntPtr format, out int normal, out int step, out int min, out int max);
        [PreserveSig] int GetCurrentSharedModeEnginePeriod(out IntPtr format, out int period);
        [PreserveSig] int InitializeSharedAudioStream(int flags, int period, IntPtr format, IntPtr session);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long position, out long time);
        [PreserveSig] int ReleaseBuffer(int frames);
        [PreserveSig] int GetNextPacketSize(out int frames);
    }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(int frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(int frames, int flags);
    }
}
