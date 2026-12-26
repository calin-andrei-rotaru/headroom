using System;
using System.Runtime.InteropServices;

namespace Headroom
{
    // The headset's Windows playback or microphone device.
    public sealed class Endpoint
    {
        public string Id, Name;
        public bool IsDefault, Disabled, IsUsb, Picked; // IsUsb: a dongle or cable, not Bluetooth
        public int Match; // how sure we are that it's a HyperX headset
        internal IAudioEndpointVolume Volume;

        public double Level
        {
            get { float f; return Volume.GetMasterVolumeLevelScalar(out f) == 0 ? f * 100 : 0; }
            set { Guid g = Guid.Empty; Volume.SetMasterVolumeLevelScalar((float)Math.Max(0, Math.Min(1, value / 100)), ref g); }
        }

        public bool Muted
        {
            get { bool m; return Volume.GetMute(out m) == 0 && m; }
            set { Guid g = Guid.Empty; Volume.SetMute(value, ref g); }
        }

        internal static void Hide(string id) { ((IPolicyConfig)new PolicyConfigClient()).SetEndpointVisibility(id, 0); }

        // Finds a device whose name contains 'text', optionally turning it back on if it was disabled.
        public static Endpoint Named(bool microphone, string text, bool enable = true)
        {
            IMMDeviceCollection all; int n;
            if (((IMMDeviceEnumerator)new MMDeviceEnumerator()).EnumAudioEndpoints(microphone ? 1 : 0, 3, out all) != 0 || all.GetCount(out n) != 0) return null;
            for (int i = 0; i < n; i++)
            {
                IMMDevice d; string id, name; object v; Guid iid = typeof(IAudioEndpointVolume).GUID;
                if (all.Item(i, out d) != 0 || (name = NameOf(d)).IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 || d.GetId(out id) != 0) continue;
                int state; // a disabled device still answers most calls, so ask directly
                if (d.GetState(out state) != 0 || state != 1)
                {
                    if (!enable) return new Endpoint { Id = id, Name = name, Disabled = true };
                    ((IPolicyConfig)new PolicyConfigClient()).SetEndpointVisibility(id, 1);
                    System.Threading.Thread.Sleep(300); d = Open(id);
                    if (d == null || d.GetState(out state) != 0 || state != 1) continue;
                }
                if (d.Activate(ref iid, 23, IntPtr.Zero, out v) != 0) continue;
                return new Endpoint { Id = id, Name = name, Volume = (IAudioEndpointVolume)v };
            }
            return null;
        }

        // Your own choice of headset and microphone, by device id. Null picks a HyperX headset by itself.
        public static string PickedOutput, PickedMic;

        // True when the headset can play sound now. A dongle stays listed in Windows while its headset is off, so that alone doesn't count.
        public static bool Ready(HeadsetState s)
        {
            if (s.Linked) return true;
            if (s.Dongle) return false;
            var e = Find(false); return e != null && (e.Picked || e.IsUsb);
        }

        // A short name such as "Cloud III S" or whatever Windows calls the device.
        public string Short { get { int a = Name.IndexOf('('), b = Name.LastIndexOf(')'); return a > 0 && b > a ? Name.Substring(a + 1, b - a - 1) : Name; } }

        // A HyperX headset scores above 0. Their stand-alone microphones, such as the QuadCast, don't.
        public static int Score(string name, string device)
        {
            if (name.StartsWith("NGENUITY", StringComparison.OrdinalIgnoreCase)) return 0; // the virtual device
            if (Model.From(device) != null) return 3;
            bool cloud = name.IndexOf("Cloud", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (string s in new[] { "HyperX", "Cloud II", "Cloud Alpha", "Cloud Flight", "Cloud Stinger", "Cloud Mix" })
                if (cloud && name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            return 0;
        }

        // Everything that's switched on and plugged in, apart from the virtual device.
        public static System.Collections.Generic.List<Endpoint> All(bool microphone)
        {
            var found = new System.Collections.Generic.List<Endpoint>(); int flow = microphone ? 1 : 0, n;
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            string def = DefaultId(en, flow), picked = microphone ? PickedMic : PickedOutput;
            IMMDeviceCollection all;
            if (en.EnumAudioEndpoints(flow, 1, out all) != 0 || all.GetCount(out n) != 0) return found;
            for (int i = 0; i < n; i++)
            {
                IMMDevice d; string id; if (all.Item(i, out d) != 0 || d.GetId(out id) != 0) continue;
                string name = NameOf(d), device = Text(d, 39, "b3f8fa53-0004-438e-9003-51a46e139bfc");
                if (name.StartsWith("NGENUITY", StringComparison.OrdinalIgnoreCase)) continue;
                object v; Guid iid = typeof(IAudioEndpointVolume).GUID;
                if (d.Activate(ref iid, 23, IntPtr.Zero, out v) != 0) continue;
                found.Add(new Endpoint { Id = id, Name = name, IsDefault = id == def, Picked = id == picked, IsUsb = device.IndexOf(@"USB\VID_", StringComparison.OrdinalIgnoreCase) >= 0, Match = Score(name, device), Volume = (IAudioEndpointVolume)v });
            }
            return found;
        }

        // The device you picked, or else the best HyperX headset, or null.
        public static Endpoint Find(bool microphone)
        {
            Endpoint best = null; int top = 0;
            foreach (var e in All(microphone))
            {
                int score = e.Picked ? 100 : e.Match == 0 ? 0 : e.Match * 2 + (e.IsDefault ? 1 : 0);
                if (score > top) { best = e; top = score; }
            }
            return best;
        }

        public static string DefaultName()
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice d;
            return en.GetDefaultAudioEndpoint(0, 0, out d) == 0 ? NameOf(d) : "";
        }

        static string DefaultId(IMMDeviceEnumerator en, int flow)
        {
            IMMDevice d; string id;
            return en.GetDefaultAudioEndpoint(flow, 0, out d) == 0 && d.GetId(out id) == 0 ? id : null;
        }

        static string NameOf(IMMDevice d) { return Text(d, 14); }

        // Role 0 is normal sound, 1 is media, 2 is calls.
        public static string DefaultId(int role, bool microphone = false)
        {
            IMMDevice d; string id;
            return ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(microphone ? 1 : 0, role, out d) == 0 && d.GetId(out id) == 0 ? id : null;
        }

        // Same as picking the device in Windows' sound settings, for normal and call audio.
        public static void MakeDefault(string id)
        {
            for (int role = 0; role < 3; role++) MakeDefault(id, role);
        }

        public static void MakeDefault(string id, int role)
        {
            Marshal.ThrowExceptionForHR(((IPolicyConfig)new PolicyConfigClient()).SetDefaultEndpoint(id, role));
        }

        internal static IMMDevice Open(string id)
        {
            IMMDevice d;
            return ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDevice(id, out d) == 0 ? d : null;
        }

        // Property 39 names the physical device. The bus name isn't enough: Intel laptops list USB headsets as "INTELAUDIO".
        static string Text(IMMDevice d, int pid, string set = "a45c254e-df1c-4efd-8020-67d146a850e0")
        {
            IPropertyStore s; if (d.OpenPropertyStore(0, out s) != 0) return "";
            var key = new PropertyKey { Id = new Guid(set), Pid = pid };
            PropVariant v;
            if (s.GetValue(ref key, out v) != 0) return "";
            string r = v.Type == 31 ? Marshal.PtrToStringUni(v.Ptr) : "";
            PropVariantClear(ref v);
            return r;
        }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);
    }

    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Id; public int Pid; }
    [StructLayout(LayoutKind.Sequential)] struct PropVariant { public ushort Type, A, B, C; public IntPtr Ptr, Ptr2; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection c);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice d);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int Item(int i, out IMMDevice d);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore s);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetAt(int i, out PropertyKey k);
        [PreserveSig] int GetValue(ref PropertyKey k, out PropVariant v);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr p);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr p);
        [PreserveSig] int GetChannelCount(out int n);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void A(); void B(); void C(); void D();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
    }

    // Not documented by Microsoft, but it's what audio switchers use and has been stable since Windows 7.
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PolicyConfigClient { }
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void A(); void B(); void C(); void D(); void E(); void F(); void G(); void H(); void I(); void J();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
