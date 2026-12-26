using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Headroom
{
    // Short test sounds and the microphone test. Nothing here runs unless you press a button.
    public static class Sound
    {
        public const int Rate = 48000;
        public static readonly string[] Speakers = { "Front left", "Front right", "Centre", "Bass", "Back left", "Back right", "Left", "Right" };

        // Three soft puffs of noise from one of the 7.1 speakers. Noise is much easier to locate than a beep.
        public static short[] Burst(int speaker)
        {
            int n = Rate * 6 / 10; var pcm = new short[n * 8]; var rnd = new Random(7); double low = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)(i % (n / 3)) / Rate;
                low += 0.35 * (rnd.NextDouble() * 2 - 1 - low);
                pcm[i * 8 + speaker] = (short)(low * 9000 * Math.Min(1, t / 0.004) * Math.Exp(-t * 22));
            }
            return pcm;
        }

        // Falling notes for muted, rising for live.
        public static short[] Chime(bool rising)
        {
            int n = Rate / 5; var pcm = new short[n * 2];
            for (int i = 0; i < n; i++)
            {
                bool second = i >= n / 2; double t = (double)(i % (n / 2)) / Rate;
                double hz = second == rising ? 880 : 587;
                pcm[i * 2] = pcm[i * 2 + 1] = (short)(Math.Sin(2 * Math.PI * hz * t) * 3000 * Math.Min(1, t / 0.005) * Math.Exp(-t * 30));
            }
            return pcm;
        }

        // Blocks until it has finished.
        public static void Play(string endpointId, short[] pcm, int channels)
        {
            IntPtr h;
            Check(waveOutOpen(out h, Device(endpointId, false), Format(channels), IntPtr.Zero, IntPtr.Zero, 0));
            var b = new Buffer(pcm.Length * 2);
            try
            {
                Marshal.Copy(pcm, 0, b.Data, pcm.Length);
                Check(waveOutPrepareHeader(h, b.Header, 48)); Check(waveOutWrite(h, b.Header, 48));
                int limit = (int)(pcm.Length * 1000L / channels / Rate) + 2000;
                for (int waited = 0; !b.Done && waited < limit; waited += 15) Thread.Sleep(15);
            }
            finally { waveOutReset(h); waveOutUnprepareHeader(h, b.Header, 48); waveOutClose(h); b.Free(); }
        }

        // Records mono sound, reporting the level (0 to 1) ten times a second.
        public static short[] Record(string endpointId, int seconds, Action<double> level)
        {
            IntPtr h; int slice = Rate / 10; var bufs = new List<Buffer>(); var all = new short[slice * 10 * seconds];
            Check(waveInOpen(out h, Device(endpointId, true), Format(1), IntPtr.Zero, IntPtr.Zero, 0));
            try
            {
                for (int i = 0; i < seconds * 10; i++)
                {
                    var b = new Buffer(slice * 2); bufs.Add(b);
                    Check(waveInPrepareHeader(h, b.Header, 48)); Check(waveInAddBuffer(h, b.Header, 48));
                }
                Check(waveInStart(h));
                for (int i = 0; i < bufs.Count; i++)
                {
                    for (int waited = 0; !bufs[i].Done; waited += 10) { if (waited > 2000) throw new IOException("The microphone sent no sound."); Thread.Sleep(10); }
                    Marshal.Copy(bufs[i].Data, all, i * slice, slice);
                    level(Peak(all, i * slice, slice));
                }
            }
            finally { waveInReset(h); foreach (var b in bufs) { waveInUnprepareHeader(h, b.Header, 48); b.Free(); } waveInClose(h); }
            return all;
        }

        public static double Peak(short[] pcm, int from, int count)
        {
            int p = 0; for (int i = from; i < from + count; i++) p = Math.Max(p, Math.Abs((int)pcm[i]));
            return p / 32768.0;
        }

        // Finds the old-style device number for a Windows audio device.
        static int Device(string endpointId, bool mic)
        {
            int n = mic ? waveInGetNumDevs() : waveOutGetNumDevs(); IntPtr buf = Marshal.AllocHGlobal(1024);
            try
            {
                for (int i = 0; i < n; i++)
                {
                    int r = mic ? waveInMessage(new IntPtr(i), 0x811, buf, new IntPtr(1024)) : waveOutMessage(new IntPtr(i), 0x811, buf, new IntPtr(1024));
                    if (r == 0 && Marshal.PtrToStringUni(buf) == endpointId) return i;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            throw new IOException("Windows can't find that audio device.");
        }

        static byte[] Format(int channels)
        {
            var w = new BinaryWriter(new MemoryStream());
            w.Write((ushort)0xFFFE); w.Write((ushort)channels); w.Write(Rate); w.Write(Rate * channels * 2); w.Write((ushort)(channels * 2)); w.Write((ushort)16); w.Write((ushort)22);
            w.Write((ushort)16); w.Write(channels == 8 ? 0x63F : channels == 2 ? 3 : 4);
            w.Write(new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray());
            return ((MemoryStream)w.BaseStream).ToArray();
        }

        static void Check(int r) { if (r != 0) throw new IOException("Windows couldn't use the audio device (error " + r + ")."); }

        sealed class Buffer
        {
            public readonly IntPtr Data, Header = Marshal.AllocHGlobal(48);
            public Buffer(int bytes)
            {
                Data = Marshal.AllocHGlobal(bytes);
                for (int i = 0; i < 48; i += 8) Marshal.WriteInt64(Header, i, 0);
                Marshal.WriteIntPtr(Header, Data); Marshal.WriteInt32(Header, 8, bytes);
            }
            public bool Done { get { return (Marshal.ReadInt32(Header, 24) & 1) != 0; } }
            public void Free() { Marshal.FreeHGlobal(Data); Marshal.FreeHGlobal(Header); }
        }

        [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll")] static extern int waveOutMessage(IntPtr h, int m, IntPtr a, IntPtr b);
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int id, byte[] f, IntPtr c, IntPtr i, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr b, int n);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr b, int n);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr b, int n);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll")] static extern int waveInMessage(IntPtr h, int m, IntPtr a, IntPtr b);
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int id, byte[] f, IntPtr c, IntPtr i, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr b, int n);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr b, int n);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr b, int n);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
    }
}
