using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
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

        public Model Model { get; private set; }

        HidTransport(string path, int inputLength, int outputLength, Model model)
        {
            inLen = inputLength; outLen = outputLength; Model = model;
            // Separate handles so a waiting read never holds up a write.
            reader = new FileStream(Open(path, 0x80000000, 0x40000000), FileAccess.Read, 1, true);
            try { writer = new FileStream(Open(path, 0x40000000, 0), FileAccess.Write, 1, false); }
            catch { reader.Dispose(); throw; }
        }

        public void Write(byte[] packet)
        {
            if (Model.Prime != 0) { var r = new byte[inLen]; r[0] = Model.Prime; HidD_GetInputReport(writer.SafeFileHandle, r, r.Length); } // failing is fine
            var b = new byte[outLen];
            Array.Copy(packet, b, Math.Min(packet.Length, outLen));
            writer.Write(b, 0, b.Length);
            writer.Flush();
        }

        public byte[] Read()
        {
            var b = new byte[inLen];
            if (reader.Read(b, 0, inLen) <= 0) throw new IOException("Dongle closed");
            return b;
        }

        public void Dispose()
        {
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
                Caps caps;
                using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    IntPtr data;
                    if (h.IsInvalid || !HidD_GetPreparsedData(h, out data)) continue;
                    int ok = HidP_GetCaps(data, out caps);
                    HidD_FreePreparsedData(data);
                    if (ok != 0x110000) continue;
                }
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
