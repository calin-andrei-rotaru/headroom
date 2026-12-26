using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Headroom
{
    // The optional helper: battery icon, shortcuts, automatic switching and game sounds.
    // It's a separate small process, so the main window never has to stay open.
    public sealed class TrayIcon : Form
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", QuitEvent = "Local\\Headroom.Tray.Quit", ReloadEvent = "Local\\Headroom.Tray.Reload";
        readonly Headset headset = new Headset(HidTransport.Find);
        readonly NotifyIcon icon = new NotifyIcon();
        readonly MenuItem mute = new MenuItem("Mute microphone");
        readonly Engine engine = new Engine();
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer(), engineTimer = new System.Windows.Forms.Timer(), gameTimer = new System.Windows.Forms.Timer(), usb = new System.Windows.Forms.Timer();
        readonly GameWatch games; readonly Switcher switcher = new Switcher(Settings.DefaultFolder);
        Settings settings = new Settings(Settings.DefaultFolder);
        double[] gameCurve; Process guard; string title = "Headset";
        IntPtr drawn;
        bool warned, asked;
        string shown;

        public static bool StartsWithWindows
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("Headroom") != null; }
        }

        public static void SetEnabled(bool on)
        {
            string exe = Assembly.GetEntryAssembly().Location;
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("Headroom", "\"" + exe + "\" --tray"); else k.DeleteValue("Headroom", false);
            }
            if (on) Process.Start(exe, "--tray"); else Signal(QuitEvent);
        }

        public static void SettingsChanged() { Signal(ReloadEvent); }

        static void Signal(string name)
        {
            EventWaitHandle e;
            if (EventWaitHandle.TryOpenExisting(name, out e)) using (e) e.Set();
        }

        public static void Run()
        {
            bool first, ignore;
            using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEvent, out first))
            using (var reload = new EventWaitHandle(false, EventResetMode.AutoReset, ReloadEvent, out ignore))
            {
                if (!first) return;
                var t = new TrayIcon();
                ThreadPool.RegisterWaitForSingleObject(quit, delegate { t.BeginInvoke(new Action(Application.Exit)); }, null, -1, true);
                ThreadPool.RegisterWaitForSingleObject(reload, delegate { t.BeginInvoke(new Action(t.Reload)); }, null, -1, false);
                Application.ApplicationExit += delegate { t.icon.Visible = false; t.engineTimer.Stop(); t.games.Dispose(); t.engine.Dispose(); Thread.Sleep(200); t.headset.Dispose(); };
                Application.Run();
            }
        }

        TrayIcon()
        {
            ShowInTaskbar = false;
            var open = new MenuItem("Open Headroom", delegate { Open(); }); open.DefaultItem = true;
            mute.Click += delegate { ToggleMute(); };
            icon.ContextMenu = new ContextMenu(new[] { open, mute, new MenuItem("-"), new MenuItem("Close until next sign-in", delegate { Application.Exit(); }) });
            icon.DoubleClick += delegate { Open(); };
            settings.UseDevices();
            CreateHandle(); // hidden window that hears USB changes and shortcuts
            headset.Changed += delegate { BeginInvoke(new Action(Render)); };
            games = new GameWatch(Play, delegate { return Fresh(); });
            poll.Interval = 5 * 60 * 1000;
            poll.Tick += delegate { if (headset.State.Dongle) headset.RefreshBattery(); };
            poll.Start();
            gameTimer.Interval = 10 * 1000;
            gameTimer.Tick += delegate { games.Check(); };
            gameTimer.Start();
            engineTimer.Interval = 500;
            engineTimer.Tick += delegate { Guard(delegate { engine.Tick(settings); }); };
            engineTimer.Start();
            usb.Interval = 1500; usb.Tick += delegate { usb.Stop(); Render(); }; // Windows needs a moment to list a new sound device
            Guard(delegate { Cable.PutBack(Settings.DefaultFolder); });
            Guard(delegate { Virtual.Release(true); Virtual.Release(false); }); // in case the last run ended badly
            Render(); icon.Visible = true;
            asked = true;
            Keys(true);
            headset.Refresh();
        }

        Settings Fresh() { if (settings.Outdated) { settings = new Settings(Settings.DefaultFolder); settings.UseDevices(); } return settings; }

        // Plays a game's curve, or your own again when it's null.
        void Play(double[] curve)
        {
            var s = Fresh(); var m = headset.State.Model; gameCurve = s.ShapeOnPc(m) ? curve : null;
            if (s.ShapeOnPc(m)) Render();
            else if (s.EqAllowed) headset.SetEq(curve ?? s.Current ?? new double[10], null);
        }

        double[] Curve() { return gameCurve ?? Fresh().PcCurve(headset.State.Model); }

        // While sound runs through the helper, a second copy waits in case the helper crashes. See Guardian.
        void Watch()
        {
            if (engine.Active && (guard == null || guard.HasExited)) guard = Process.Start(new ProcessStartInfo(Assembly.GetEntryAssembly().Location, "--guard " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
            else if (!engine.Active && guard != null) { try { if (!guard.HasExited) guard.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } guard.Dispose(); guard = null; }
        }

        void Reload() { Keys(false); Fresh(); Keys(true); Render(); }

        public static bool Running { get { EventWaitHandle e; if (!EventWaitHandle.TryOpenExisting(QuitEvent, out e)) return false; e.Dispose(); return true; } }

        // Audio devices can vanish at any moment; the next change or tick tries again.
        static void Guard(Action a)
        {
            try { a(); }
            catch (Exception e) { if (!(e is COMException || e is InvalidCastException || e is IOException || e is UnauthorizedAccessException)) throw; }
        }

        void Keys(bool on)
        {
            int[] keys = { settings.MuteKey, settings.SoundKey };
            for (int i = 0; i < 2; i++)
            {
                if (!on) UnregisterHotKey(Handle, i + 1);
                else if (keys[i] != 0 && !RegisterHotKey(Handle, i + 1, (uint)(keys[i] >> 16) | 0x4000, (uint)(keys[i] & 0xFFFF)))
                    icon.ShowBalloonTip(5000, "Shortcut not available", Shortcut.Text(keys[i]) + " is already used by another app. Pick a different one in Headroom.", ToolTipIcon.None);
            }
        }

        void ToggleMute()
        {
            if (headset.State.MicMuted == null) return;
            bool on = headset.State.MicMuted != true;
            headset.SetMicMute(on);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { var e = Endpoint.Find(false); if (e != null) Sound.Play(e.Id, Sound.Chime(!on), 2); }
                catch (IOException) { } // the mute still happened; only the chime is missing
            });
        }

        void NextSound()
        {
            var state = headset.State; var s = Fresh(); bool pc = s.ShapeOnPc(state.Model);
            if (!Endpoint.Ready(state)) return;
            if (!pc && !s.EqAllowed) { icon.ShowBalloonTip(5000, "Pick a sound in Headroom first", "It will explain what happens to the sound stored on your headset.", ToolTipIcon.None); return; }
            var p = s.Presets[(s.Presets.FindIndex(delegate(Preset x) { return x.Name == s.Active; }) + 1) % s.Presets.Count];
            if (!pc) headset.SetEq(p.Gains, null);
            s.Active = p.Name; s.Current = (double[])p.Gains.Clone();
            try { s.Save(); } catch (IOException) { }
            if (pc) Render();
            icon.ShowBalloonTip(1500, "Sound: " + p.Name, title, ToolTipIcon.None);
        }

        protected override void SetVisibleCore(bool v) { base.SetVisibleCore(false); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x219 && !headset.State.Dongle) { headset.Refresh(); usb.Stop(); usb.Start(); }
            if (m.Msg == 0x312) { if (m.WParam.ToInt32() == 1) ToggleMute(); else NextSound(); }
            base.WndProc(ref m);
        }

        static void Open() { Process.Start(Assembly.GetEntryAssembly().Location); }

        void Render()
        {
            var s = headset.State;
            if (asked)
            {
                // The headset must be the default before the engine takes over, and again before switching away from it.
                bool ready = false; Guard(delegate { ready = Endpoint.Ready(s); });
                if (!ready) Guard(delegate { engine.Apply(Fresh(), false, null); });
                Guard(delegate { switcher.Update(ready, Fresh().AutoSwitch); });
                if (ready) Guard(delegate { engine.Apply(Fresh(), true, Curve()); });
                Guard(Watch);
                Guard(delegate { var e = Endpoint.Find(false); title = s.Model != null ? s.Model.Name : e != null ? e.Short : "Headset"; });
            }
            int? b = s.Linked ? s.Battery : null;
            bool charging = s.Charging == 1, muted = s.MicMuted == true;
            string tip = title + (b != null ? ": " + b + "%" + (charging ? ", charging" : "") + (muted ? ", mic muted" : "") : s.Dongle && !s.Linked ? ": not connected" : "");
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip; // Windows allows no more
            mute.Enabled = s.MicMuted != null; mute.Checked = muted;
            string label = b == null ? "–" : b >= 100 ? "F" : b.ToString();
            string key = label + (b <= 15) + muted;
            if (key != shown) { shown = key; Draw(label, b <= 15, muted); }
            if (b > 20 || charging) warned = false;
            if (b <= 15 && !charging && !warned) { warned = true; icon.ShowBalloonTip(5000, "Headset battery low", "Your " + title + " is at " + b + "%.", ToolTipIcon.None); }
        }

        void Draw(string text, bool low, bool muted)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var font = new Font("Segoe UI", 20, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fill = new SolidBrush(low ? Color.FromArgb(185, 28, 28) : Color.FromArgb(22, 22, 23)))
                using (var bar = new SolidBrush(low ? Color.White : Color.FromArgb(220, 38, 38)))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.FillRectangle(fill, 0, 0, 32, 32);
                    if (muted) g.FillRectangle(bar, 0, 27, 32, 5); // bar: mic muted
                    var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(text, font, Brushes.White, new RectangleF(0, muted ? -3 : 0, 32, 32), f);
                }
                IntPtr old = drawn;
                drawn = bmp.GetHicon();
                icon.Icon = Icon.FromHandle(drawn);
                if (old != IntPtr.Zero) DestroyIcon(old);
            }
        }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr w, int id, uint mods, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr w, int id);
    }

    // Runs as a separate process while the helper carries your sound. If the helper crashes, Windows would keep
    // sending sound to a device nobody reads, so this puts the real headset back and starts the helper again.
    public static class Guardian
    {
        public static void Run(string pid)
        {
            if (Wait(pid)) Process.Start(Assembly.GetEntryAssembly().Location, "--tray");
        }

        // Returns true when the helper crashed and should be started again.
        public static bool Wait(string pid)
        {
            int id, code; if (!int.TryParse(pid, out id)) return false;
            var began = Stopwatch.StartNew();
            try { using (var p = Process.GetProcessById(id)) { var keep = p.Handle; p.WaitForExit(); code = p.ExitCode; } }
            catch (ArgumentException) { code = -1; } // already gone
            if (code == 0) return false; // closed properly, and tidied up by itself
            var s = new Settings(Settings.DefaultFolder); s.UseDevices();
            Restore();
            // 1 means someone ended it in Task Manager. After a crash within seconds, don't get stuck in a loop.
            return code != 1 && began.Elapsed.TotalSeconds > 20;
        }

        public static void Restore()
        {
            for (int i = 0; i < 5; i++)
            {
                try { Virtual.Release(true); Virtual.Release(false); return; }
                catch (COMException) { Thread.Sleep(500); }
                catch (InvalidCastException) { return; }
            }
        }
    }

    // Takes Headroom off the PC, apart from the program file itself, which Windows won't delete while it runs.
    public static class Removal
    {
        public static void Run(string folder)
        {
            TrayIcon.SetEnabled(false);
            for (int i = 0; i < 50 && TrayIcon.Running; i++) Thread.Sleep(100);
            Guardian.Restore();
            DeleteFiles(folder);
        }

        // Only ever deletes the files Headroom makes.
        public static void DeleteFiles(string folder)
        {
            if (!Directory.Exists(folder)) return;
            foreach (string f in new[] { "settings.txt", "settings.txt.new", "speakers.txt", "microphone.txt", "cable.txt" }) File.Delete(Path.Combine(folder, f));
            if (Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder);
        }
    }
}
