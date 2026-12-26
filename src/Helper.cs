using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace Headroom
{
    // A key combination stored as modifiers << 16 | key code (Alt 1, Ctrl 2, Shift 4).
    public static class Shortcut
    {
        public const int Mute = 0, NextSound = 1, HoldMute = 2, Voice = 3, Flat = 4, Noise = 5, Surround = 6; // places in Settings.Keys
        public static readonly string[] Names = { "Mute microphone", "Next sound", "Hold to mute", "Hear your own voice", "Equaliser on or off", "Noise removal on or off", "Surround on or off" };
        public static readonly string[] Notes = { "Press again to unmute.", "Steps through your sounds.", "Mutes only while you hold it, for a cough or a word to someone nearby.", "Turns it on or off.", "Compares your sound with a flat one.", "For the clean microphone.", "Goes back to the format you used last." };

        public static string Text(int k)
        {
            if (k == 0) return "Not set";
            int m = k >> 16; string name = KeyInterop.KeyFromVirtualKey(k & 0xFFFF).ToString();
            if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1])) name = name.Substring(1);
            return ((m & 2) != 0 ? "Ctrl + " : "") + ((m & 1) != 0 ? "Alt + " : "") + ((m & 4) != 0 ? "Shift + " : "") + name;
        }

        // 0 while only modifiers are held or the combination would get in the way of typing.
        public static int From(Key key, ModifierKeys mods)
        {
            if (key >= Key.LeftShift && key <= Key.RightAlt || key == Key.LWin || key == Key.RWin || key == Key.None) return 0;
            bool function = key >= Key.F1 && key <= Key.F24;
            if ((mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && !function) return 0;
            int m = ((mods & ModifierKeys.Alt) != 0 ? 1 : 0) | ((mods & ModifierKeys.Control) != 0 ? 2 : 0) | ((mods & ModifierKeys.Shift) != 0 ? 4 : 0);
            return m << 16 | KeyInterop.VirtualKeyFromKey(key);
        }
    }

    // Moves Windows sound (or the microphone) to the headset when it turns on, and back when it turns off.
    public sealed class Switcher
    {
        readonly string file; readonly bool mic;
        bool? last;
        public Switcher(string folder, bool microphone = false) { mic = microphone; file = Path.Combine(folder, mic ? "othermic.txt" : "speakers.txt"); }

        string[] Saved { get { var s = File.Exists(file) ? File.ReadAllLines(file) : new string[0]; return s.Length == 3 ? s : null; } } // one line per role

        // The device to use without the headset: the one used before it, or the only other one there is.
        public Endpoint Other()
        {
            var h = Endpoint.Find(mic); var rest = Endpoint.All(mic).FindAll(delegate(Endpoint e) { return h == null || e.Id != h.Id; }); var s = Saved;
            return (s == null ? null : rest.Find(delegate(Endpoint e) { return e.Id == s[0]; })) ?? (rest.Count == 1 ? rest[0] : null);
        }

        void Remember()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllLines(file, new[] { Endpoint.DefaultId(0, mic) ?? "", Endpoint.DefaultId(1, mic) ?? "", Endpoint.DefaultId(2, mic) ?? "" });
        }

        // Changes to the headset or away from it at once. Returns the device's name, or null if there is no other.
        public string Swap(bool toHeadset)
        {
            var e = toHeadset ? Endpoint.Find(mic) : Other(); if (e == null) return null;
            if (toHeadset) Remember();
            Endpoint.MakeDefault(e.Id); return e.Short;
        }

        public static string Decide(bool linked, bool? last, bool headsetIsDefault, string speakers)
        {
            if (linked) return last != true && !headsetIsDefault ? "headset" : null;
            return last != false && headsetIsDefault && speakers != null ? "speakers" : null;
        }

        public void Update(bool linked, bool enabled)
        {
            if (last == linked) return;
            bool? was = last; last = linked;
            if (!enabled) return;
            var h = Endpoint.Find(mic);
            if (h == null || !h.IsUsb) return; // leaves Bluetooth to Windows
            var other = linked ? null : Other();
            string act = Decide(linked, was, h.IsDefault, other == null ? null : other.Id);
            if (act == "headset") { Remember(); Endpoint.MakeDefault(h.Id); }
            else if (act == "speakers")
            {
                Endpoint.MakeDefault(other.Id); var saved = Saved; var all = Endpoint.All(mic);
                for (int role = 1; saved != null && saved[0] == other.Id && role < 3; role++)
                    if (saved[role] != h.Id && all.Exists(delegate(Endpoint e) { return e.Id == saved[role]; })) Endpoint.MakeDefault(saved[role], role);
            }
        }
    }

    // Applies a game's sound when its window comes to the front, and undoes it when the game closes.
    // Only asks Windows which app is in front; it never touches the game itself.
    public sealed class GameWatch : IDisposable
    {
        delegate void Callback(IntPtr hook, uint ev, IntPtr w, int obj, int child, uint thread, uint time);
        readonly Callback callback; readonly IntPtr hook;
        readonly Func<Settings> settings; readonly Action<double[]> play;
        string playing, surroundBefore; bool soundChanged;

        // 'play' gets a game's curve, and null when your own should come back.
        public GameWatch(Action<double[]> p, Func<Settings> s)
        {
            play = p; settings = s;
            callback = delegate(IntPtr a, uint b, IntPtr w, int c, int d, uint e, uint f) { Front(w); };
            hook = SetWinEventHook(3, 3, IntPtr.Zero, callback, 0, 0, 0);
        }

        public bool Playing { get { return playing != null; } }

        public void Front(IntPtr window)
        {
            int pid; GetWindowThreadProcessId(window, out pid);
            string exe;
            try { using (var p = Process.GetProcessById(pid)) exe = p.ProcessName; } catch (ArgumentException) { return; }
            if (exe == playing) return;
            var g = settings().FindGame(exe);
            if (g == null) return;
            Stop();
            playing = exe;
            var sound = g.Sound == null ? null : settings().Find(g.Sound);
            if (sound != null) { play(sound.Gains); soundChanged = true; }
            var ep = g.Surround == null || settings().OwnSurround ? null : Endpoint.Find(false);
            if (ep == null) return;
            string now = Spatial.Read(ep.Id);
            if (now != g.Surround) { surroundBefore = now; Spatial.Set(ep.Id, g.Surround, delegate { }); }
        }

        // Called now and then while a game is open.
        public void Check()
        {
            if (playing == null) return;
            var still = Process.GetProcessesByName(playing);
            foreach (var p in still) p.Dispose();
            if (still.Length == 0) Stop();
        }

        void Stop()
        {
            if (playing == null) return;
            playing = null;
            if (soundChanged) play(null);
            soundChanged = false;
            var ep = surroundBefore == null ? null : Endpoint.Find(false);
            if (ep != null) Spatial.Set(ep.Id, surroundBefore, delegate { });
            surroundBefore = null;
        }

        public void Dispose() { Stop(); UnhookWinEvent(hook); }

        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint a, uint b, IntPtr m, Callback c, uint p, uint t, uint f);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr w, out int pid);
    }
}
