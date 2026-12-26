using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Headroom
{
    // One app that has sound open, with its Windows volume.
    public sealed class AppVolume
    {
        static readonly string[] chat = { "discord", "discordptb", "discordcanary", "ms-teams", "teams", "zoom", "slack", "skype", "telegram", "whatsapp", "ts3client_win64", "teamspeak", "signal", "mumble", "element" };
        public string Name, Exe;
        internal readonly List<ISimpleAudioVolume> Parts = new List<ISimpleAudioVolume>();

        public bool IsChat { get { return Array.IndexOf(chat, Exe.ToLowerInvariant()) >= 0 || Exe.StartsWith("WhatsApp", StringComparison.OrdinalIgnoreCase); } }

        public double Level
        {
            get { float f; return Parts[0].GetMasterVolume(out f) == 0 ? f * 100 : 0; }
            set { foreach (var p in Parts) { Guid g = Guid.Empty; p.SetMasterVolume((float)Math.Max(0, Math.Min(1, value / 100)), ref g); } }
        }
    }

    public static class Mixer
    {
        // Apps playing through the default output or the headset.
        public static List<AppVolume> Read()
        {
            var apps = new List<AppVolume>();
            var ids = new List<string> { Endpoint.DefaultId(0) };
            var headset = Endpoint.Find(false);
            if (headset != null && !headset.IsDefault) ids.Add(headset.Id);
            foreach (string id in ids)
            {
                IMMDevice d = id == null ? null : Endpoint.Open(id);
                object o; Guid iid = typeof(IAudioSessionManager2).GUID; IAudioSessionEnumerator list; int n;
                if (d == null || d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) continue;
                if (((IAudioSessionManager2)o).GetSessionEnumerator(out list) != 0 || list.GetCount(out n) != 0) continue;
                for (int i = 0; i < n; i++)
                {
                    IAudioSessionControl2 c; int state, pid;
                    if (list.GetSession(i, out c) != 0 || c.GetState(out state) != 0 || state == 2) continue;
                    if (c.IsSystemSoundsSession() == 0 || c.GetProcessId(out pid) < 0 || pid == 0 || pid == Process.GetCurrentProcess().Id) continue;
                    string exe;
                    try { using (var p = Process.GetProcessById(pid)) exe = p.ProcessName; }
                    catch (ArgumentException) { continue; } // it has just closed
                    var app = apps.Find(delegate(AppVolume a) { return a.Exe == exe; });
                    if (app == null) apps.Add(app = new AppVolume { Exe = exe, Name = Nice(exe) });
                    app.Parts.Add((ISimpleAudioVolume)c);
                }
            }
            apps.Sort(delegate(AppVolume a, AppVolume b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            return apps;
        }

        // True while an app has a running stream on this device.
        public static bool InUse(string endpointId)
        {
            IMMDevice d = Endpoint.Open(endpointId); object o; Guid iid = typeof(IAudioSessionManager2).GUID; IAudioSessionEnumerator list; int n;
            if (d == null) return false;
            try { if (d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return false; } finally { Com.Free(d); }
            list = null;
            try
            {
                if (((IAudioSessionManager2)o).GetSessionEnumerator(out list) != 0 || list.GetCount(out n) != 0) return false;
                for (int i = 0; i < n; i++)
                {
                    IAudioSessionControl2 c; int state; if (list.GetSession(i, out c) != 0) continue;
                    try { if (c.GetState(out state) == 0 && state == 1) return true; } finally { Com.Free(c); }
                }
                return false;
            }
            finally { Com.Free(list); Com.Free(o); }
        }

        // -1 is all game, +1 is all chat.
        public static void Balance(List<AppVolume> apps, double x)
        {
            foreach (var a in apps) a.Level = 100 * (a.IsChat ? Math.Min(1, 1 + x) : Math.Min(1, 1 - x));
        }

        public static string Nice(string exe) { return exe.Length < 2 ? exe : char.ToUpper(exe[0]) + exe.Substring(1); }
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        void A(); void B();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetSession(int i, out IAudioSessionControl2 c);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int s);
        void B(); void C(); void D(); void E(); void F(); void G(); void H(); void I(); void J(); void K();
        [PreserveSig] int GetProcessId(out int pid);
        [PreserveSig] int IsSystemSoundsSession();
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float v, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float v);
    }
}
