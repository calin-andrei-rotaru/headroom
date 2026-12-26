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
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer(), engineTimer = new System.Windows.Forms.Timer(), gameTimer = new System.Windows.Forms.Timer();
        readonly GameWatch games; readonly Switcher switcher = new Switcher(Settings.DefaultFolder);
        Settings settings = new Settings(Settings.DefaultFolder);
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
                Application.ApplicationExit += delegate { t.icon.Visible = false; t.engineTimer.Stop(); t.engine.Dispose(); t.games.Dispose(); Thread.Sleep(200); t.headset.Dispose(); };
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
            CreateHandle(); // hidden window that hears USB changes and shortcuts
            headset.Changed += delegate { BeginInvoke(new Action(Render)); };
            games = new GameWatch(headset, delegate { return Fresh(); });
            poll.Interval = 5 * 60 * 1000;
            poll.Tick += delegate { if (headset.State.Dongle) headset.RefreshBattery(); };
            poll.Start();
            gameTimer.Interval = 10 * 1000;
            gameTimer.Tick += delegate { games.Check(); };
            gameTimer.Start();
            engineTimer.Interval = 500;
            engineTimer.Tick += delegate { Guard(delegate { engine.Tick(settings); }); };
            engineTimer.Start();
            Guard(delegate { Virtual.Release(true); Virtual.Release(false); }); // in case the last run ended badly
            Render(); icon.Visible = true;
            asked = true;
            Keys(true);
            headset.Refresh();
        }

        Settings Fresh() { if (settings.Outdated) settings = new Settings(Settings.DefaultFolder); return settings; }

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
            if (!headset.State.Linked) return;
            var s = Fresh();
            var p = s.Presets[(s.Presets.FindIndex(delegate(Preset x) { return x.Name == s.Active; }) + 1) % s.Presets.Count];
            headset.SetEq(p.Gains, null);
            s.Active = p.Name; s.Current = (double[])p.Gains.Clone();
            try { s.Save(); } catch (IOException) { }
            icon.ShowBalloonTip(1500, "Sound: " + p.Name, "Cloud III S", ToolTipIcon.None);
        }

        protected override void SetVisibleCore(bool v) { base.SetVisibleCore(false); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x219 && !headset.State.Dongle) headset.Refresh();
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
                if (!s.Linked) Guard(delegate { engine.Apply(Fresh(), false); });
                Guard(delegate { switcher.Update(s.Linked, Fresh().AutoSwitch); });
                if (s.Linked) Guard(delegate { engine.Apply(Fresh(), true); });
            }
            int? b = s.Linked ? s.Battery : null;
            bool charging = s.Charging == 1, muted = s.MicMuted == true;
            icon.Text = b == null ? "Cloud III S: not connected" : "Cloud III S: " + b + "%" + (charging ? ", charging" : "") + (muted ? ", mic muted" : "");
            mute.Enabled = s.MicMuted != null; mute.Checked = muted;
            string label = b == null ? "–" : b >= 100 ? "F" : b.ToString();
            string key = label + (b <= 15) + muted;
            if (key != shown) { shown = key; Draw(label, b <= 15, muted); }
            if (b > 20 || charging) warned = false;
            if (b <= 15 && !charging && !warned) { warned = true; icon.ShowBalloonTip(5000, "Headset battery low", "Your Cloud III S is at " + b + "%.", ToolTipIcon.None); }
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
}
