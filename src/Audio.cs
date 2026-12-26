using System;
using System.Runtime.InteropServices;

namespace Headroom
{
    // Windows' audio objects hold open handles, and .NET may take hours to let go of them by itself.
    static class Com
    {
        public static void Free(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
    }

    // The headset's Windows playback or microphone device.
    public sealed class Endpoint
    {
        public string Id, Name;
        public bool IsDefault, Disabled, IsUsb, Picked; // IsUsb: a dongle or cable, not Bluetooth
        public int Match; // how sure we are that it's a HyperX headset
        IAudioEndpointVolume volume;

        // Opened on first use, because most lookups only need the name or id.
        IAudioEndpointVolume Volume
        {
            get
            {
                if (volume != null) return volume;
                var d = Open(Id); object v; Guid iid = typeof(IAudioEndpointVolume).GUID;
                try { if (d != null && d.Activate(ref iid, 23, IntPtr.Zero, out v) == 0) volume = (IAudioEndpointVolume)v; } finally { Com.Free(d); }
                return volume;
            }
        }

        public double Level
        {
            get { float f; var v = Volume; return v != null && v.GetMasterVolumeLevelScalar(out f) == 0 ? f * 100 : 0; }
            set { Guid g = Guid.Empty; var v = Volume; if (v != null) v.SetMasterVolumeLevelScalar((float)Math.Max(0, Math.Min(1, value / 100)), ref g); }
        }

        public bool Muted
        {
            get { bool m; var v = Volume; return v != null && v.GetMute(out m) == 0 && m; }
            set { Guid g = Guid.Empty; var v = Volume; if (v != null) v.SetMute(value, ref g); }
        }

        internal static void Hide(string id) { Show(id, 0); }
        static void Show(string id, int visible)
        {
            var p = (IPolicyConfig)new PolicyConfigClient(); try { p.SetEndpointVisibility(id, visible); } finally { Com.Free(p); }
        }

        // Every device in one of these states: 1 is ready to use, 3 also includes switched off. The caller frees them.
        static System.Collections.Generic.List<IMMDevice> Devices(bool microphone, int states)
        {
            var found = new System.Collections.Generic.List<IMMDevice>(); IMMDeviceCollection all = null; int n; IMMDevice d;
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                if (en.EnumAudioEndpoints(microphone ? 1 : 0, states, out all) == 0 && all.GetCount(out n) == 0)
                    for (int i = 0; i < n; i++) if (all.Item(i, out d) == 0) found.Add(d);
            }
            finally { Com.Free(all); Com.Free(en); }
            return found;
        }

        // Finds a device whose name contains 'text', optionally turning it back on if it was disabled.
        public static Endpoint Named(bool microphone, string text, bool enable = true)
        {
            var all = Devices(microphone, 3);
            try
            {
                foreach (var d in all)
                {
                    string id, name = NameOf(d);
                    if (name.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 || d.GetId(out id) != 0) continue;
                    if (!Works(d)) // a disabled device still answers most calls, so ask directly
                    {
                        if (!enable) return new Endpoint { Id = id, Name = name, Disabled = true };
                        Show(id, 1); System.Threading.Thread.Sleep(300);
                        var again = Open(id); bool works = again != null && Works(again); Com.Free(again);
                        if (!works) continue;
                    }
                    return new Endpoint { Id = id, Name = name };
                }
                return null;
            }
            finally { foreach (var d in all) Com.Free(d); }
        }

        static bool Works(IMMDevice d) { int state; return d.GetState(out state) == 0 && state == 1; }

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
            if (Virtual.Is(name)) return 0;
            if (Model.From(device) != null) return 3;
            bool cloud = name.IndexOf("Cloud", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (string s in new[] { "HyperX", "Cloud II", "Cloud Alpha", "Cloud Flight", "Cloud Stinger", "Cloud Mix" })
                if (cloud && name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            return 0;
        }

        // Everything that's switched on and plugged in, apart from virtual devices.
        public static System.Collections.Generic.List<Endpoint> All(bool microphone)
        {
            var found = new System.Collections.Generic.List<Endpoint>();
            string def = DefaultId(0, microphone), picked = microphone ? PickedMic : PickedOutput;
            foreach (var d in Devices(microphone, 1))
                try
                {
                    string id; if (d.GetId(out id) != 0) continue;
                    string name = NameOf(d), device = Text(d, 39, "b3f8fa53-0004-438e-9003-51a46e139bfc");
                    if (Virtual.Is(name)) continue;
                    found.Add(new Endpoint { Id = id, Name = name, IsDefault = id == def, Picked = id == picked, IsUsb = device.IndexOf(@"USB\VID_", StringComparison.OrdinalIgnoreCase) >= 0, Match = Score(name, device) });
                }
                finally { Com.Free(d); }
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
            var d = Default(0, false); try { return d == null ? "" : NameOf(d); } finally { Com.Free(d); }
        }

        static IMMDevice Default(int role, bool microphone)
        {
            IMMDevice d; var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try { return en.GetDefaultAudioEndpoint(microphone ? 1 : 0, role, out d) == 0 ? d : null; } finally { Com.Free(en); }
        }

        internal static string NameOf(IMMDevice d) { return Text(d, 14); }

        // Role 0 is normal sound, 1 is media, 2 is calls.
        public static string DefaultId(int role, bool microphone = false)
        {
            string id; var d = Default(role, microphone);
            try { return d != null && d.GetId(out id) == 0 ? id : null; } finally { Com.Free(d); }
        }

        // Same as picking the device in Windows' sound settings, for normal and call audio.
        public static void MakeDefault(string id)
        {
            for (int role = 0; role < 3; role++) MakeDefault(id, role);
        }

        public static void MakeDefault(string id, int role)
        {
            var p = (IPolicyConfig)new PolicyConfigClient();
            try { Marshal.ThrowExceptionForHR(p.SetDefaultEndpoint(id, role)); } finally { Com.Free(p); }
        }

        internal static IMMDevice Open(string id)
        {
            IMMDevice d; var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try { return en.GetDevice(id, out d) == 0 ? d : null; } finally { Com.Free(en); }
        }

        // Property 39 names the physical device. The bus name isn't enough: Intel laptops list USB headsets as "INTELAUDIO".
        static string Text(IMMDevice d, int pid, string set = "a45c254e-df1c-4efd-8020-67d146a850e0")
        {
            IPropertyStore s; if (d.OpenPropertyStore(0, out s) != 0) return "";
            var key = new PropertyKey { Id = new Guid(set), Pid = pid };
            PropVariant v;
            try
            {
                if (s.GetValue(ref key, out v) != 0) return "";
                string r = v.Type == 31 ? Marshal.PtrToStringUni(v.Ptr) : "";
                PropVariantClear(ref v);
                return r;
            }
            finally { Com.Free(s); }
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
