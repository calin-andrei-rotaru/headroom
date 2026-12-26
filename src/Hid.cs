using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Headroom
{
    public interface ITransport : IDisposable
    {
        void Write(byte[] packet);
        byte[] Read(); // blocks; throws once closed or unplugged
        Model Model { get; }
    }

    // Talks to the dongle through Windows' built-in HID driver.
    public sealed class HidTransport : ITransport
    {
        readonly FileStream reader, writer;
        readonly int inLen, outLen;
        readonly SafeFileHandle feature; readonly BlockingCollection<byte[]> answers = new BlockingCollection<byte[]>(); // wired headsets only

        public Model Model { get; private set; }

        HidTransport(string path, int inputLength, int outputLength, Model model)
        {
            inLen = inputLength; outLen = outputLength; Model = model;
            if (model.Wired) { feature = Open(path, 0xC0000000, 0); return; }
            // Separate handles so a waiting read never holds up a write.
            reader = new FileStream(Open(path, 0x80000000, 0x40000000), FileAccess.Read, 1, true);
            try { writer = new FileStream(Open(path, 0x40000000, 0), FileAccess.Write, 1, false); }
            catch { reader.Dispose(); throw; }
        }

        public void Write(byte[] packet)
        {
            Trace.Add(true, packet);
            if (Model.Wired) { Feature(packet); return; }
            if (Model.Prime != 0) { var r = new byte[inLen]; r[0] = Model.Prime; HidD_GetInputReport(writer.SafeFileHandle, r, r.Length); } // failing is fine
            var b = new byte[outLen];
            Array.Copy(packet, b, Math.Min(packet.Length, outLen));
            writer.Write(b, 0, b.Length);
            writer.Flush();
        }

        // For wired headsets every length is that of the feature report.
        void Feature(byte[] packet)
        {
            var b = new byte[outLen]; Array.Copy(packet, b, Math.Min(packet.Length, outLen));
            if (!HidD_SetFeature(feature, b, b.Length)) throw new IOException("The headset didn't take the command");
            if ((packet[1] & 0x80) != 0) return; // a change, not a question
            Thread.Sleep(500); // it needs this long to prepare an answer
            var r = new byte[outLen]; r[0] = packet[0];
            if (!HidD_GetFeature(feature, r, r.Length)) throw new IOException("The headset didn't answer");
            r[1] = packet[1]; Trace.Add(false, r); answers.Add(r); // the answer doesn't say what it's about
        }

        public byte[] Read()
        {
            if (Model.Wired) return answers.Take();
            var b = new byte[inLen];
            if (reader.Read(b, 0, inLen) <= 0) throw new IOException("Dongle closed");
            Trace.Add(false, b);
            return b;
        }

        public void Dispose()
        {
            if (Model.Wired) { answers.CompleteAdding(); feature.Dispose(); return; }
            try { reader.Dispose(); } catch (IOException) { }
            try { writer.Dispose(); } catch (IOException) { }
        }

        // Returns null when no supported headset is plugged in.
        public static ITransport Find()
        {
            Model model = null; var maybe = new List<string[]>();
            foreach (string path in Paths())
            {
                Model m = Model.From(path);
                if (m == null || model != null && m != model) continue;
                Caps caps; if (!Read(path, out caps)) continue;
                if (m.Wired) { if (caps.Feature == 62 && caps.UsagePage == m.Page && caps.Usage == m.Usage) return new HidTransport(path, 62, 62, m); continue; }
                if (caps.Out < 5 || caps.In < 4) continue;
                if (m.Page != 0 && caps.UsagePage == m.Page && caps.Usage == m.Usage) return new HidTransport(path, caps.In, caps.Out, m);
                if (m.Tested || caps.UsagePage < 0xFF00) continue; // only ever try the maker's own controls, never a keyboard or volume wheel
                model = m; maybe.Add(new[] { path, caps.In.ToString(), caps.Out.ToString() });
            }
            // Several places to look: use the one that answers a harmless question.
            for (int i = 0; i < maybe.Count; i++)
            {
                HidTransport t;
                try { t = new HidTransport(maybe[i][0], int.Parse(maybe[i][1]), int.Parse(maybe[i][2]), model); } catch (IOException) { continue; }
                if (i == maybe.Count - 1 || t.Answers()) return t;
                t.Dispose();
            }
            return null;
        }

        static bool Read(string path, out Caps caps)
        {
            caps = new Caps();
            using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                IntPtr data; if (h.IsInvalid || !HidD_GetPreparsedData(h, out data)) return false;
                int ok = HidP_GetCaps(data, out caps); HidD_FreePreparsedData(data); return ok == 0x110000;
            }
        }

        // For the technical report: what HyperX's vendor numbers offer, without serial numbers or paths.
        public static List<string> Describe()
        {
            var found = new List<string>();
            foreach (string path in Paths())
            {
                var id = System.Text.RegularExpressions.Regex.Match(path.ToLowerInvariant(), "vid_(03f0|0951)&pid_([0-9a-f]{4})(&mi_[0-9a-f]{2})?(&col[0-9a-f]{2})?"); Caps c;
                if (id.Success) found.Add(id.Value + (Read(path, out c) ? string.Format("  page {0:X4} usage {1:X4}  in {2} out {3} feature {4}", c.UsagePage, c.Usage, c.In, c.Out, c.Feature) : "  can't be read"));
            }
            found.Sort(StringComparer.Ordinal); return found;
        }

        bool Answers()
        {
            try
            {
                Write(Model.Ask(Topic.Link) ?? Model.Ask(Topic.Battery));
                var b = new byte[inLen]; var wait = reader.BeginRead(b, 0, inLen, null, null);
                if (!wait.AsyncWaitHandle.WaitOne(400)) return false;
                reader.EndRead(wait); return Model.Parse(b, new HeadsetState()) != Topic.None;
            }
            catch (IOException) { return false; }
        }

        static SafeFileHandle Open(string path, uint access, uint flags)
        {
            var h = CreateFile(path, access, 3, IntPtr.Zero, 3, flags, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException("Can't open the dongle (error " + Marshal.GetLastWin32Error() + ")");
            return h;
        }

        static List<string> Paths()
        {
            var found = new List<string>();
            Guid hid; HidD_GetHidGuid(out hid);
            IntPtr set = SetupDiGetClassDevs(ref hid, null, IntPtr.Zero, 0x12);
            if (set == new IntPtr(-1)) return found;
            try
            {
                var d = new InterfaceData(); d.Size = Marshal.SizeOf(typeof(InterfaceData));
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref d); i++)
                {
                    int need;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref d, buf, need, out need, IntPtr.Zero))
                            found.Add(Marshal.PtrToStringUni(IntPtr.Add(buf, 4)));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return found;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct Caps
        {
            public ushort Usage, UsagePage, In, Out, Feature;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr d);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_FreePreparsedData(IntPtr d);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr d, out Caps c);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr w, int f);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr i, ref Guid g, int n, ref InterfaceData d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref InterfaceData d, IntPtr b, int n, out int need, IntPtr i);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr p, uint c, uint f, IntPtr t);
    }
}
