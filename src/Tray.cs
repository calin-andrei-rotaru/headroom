using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Headroom
{
    // The optional helper: battery icon, shortcuts, automatic switching and game sounds.
    // It's a separate small process, so the main window never has to stay open.
    public sealed class TrayIcon : Form
    {
        const string QuitEvent = "Local\\Headroom.Tray.Quit", ReloadEvent = "Local\\Headroom.Tray.Reload";
        public static Func<ITransport> Find = HidTransport.Find; // tests use a simulated headset
        readonly Headset headset = new Headset(Find);
        readonly NotifyIcon icon = new NotifyIcon();
        readonly MenuItem mute = new MenuItem("Mute microphone");
        readonly Engine engine = new Engine();
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer(), engineTimer = new System.Windows.Forms.Timer(), gameTimer = new System.Windows.Forms.Timer(), usb = new System.Windows.Forms.Timer();
        readonly GameWatch games; readonly Switcher switcher = new Switcher(Settings.DefaultFolder), micSwitcher = new Switcher(Settings.DefaultFolder, true);
        readonly Steady steady = new Steady(); readonly DoublePress press = new DoublePress(); readonly MicWatch mics = new MicWatch(); readonly System.Windows.Forms.Timer again = new System.Windows.Forms.Timer();
        readonly Stopwatch clock = Stopwatch.StartNew(); MicLight light; long ownMute = -10000; int beat; bool matched;
        Settings settings = new Settings(Settings.DefaultFolder);
        double[] gameCurve; Process guard; string title = "Headset";
        IntPtr drawn; readonly System.Windows.Forms.Timer hold = new System.Windows.Forms.Timer { Interval = 30 }; bool holding, flat, wasOwn; int lastNoise = 2; string lastFormat; double[] onHeadset;
        bool warned, asked;
        string shown;

        // Turns the helper on, now and at every sign-in, or off altogether.
        public static void SetEnabled(bool on)
        {
            Startup.Set(on);
            if (on) Process.Start(Assembly.GetEntryAssembly().Location, "--tray"); else Signal(QuitEvent);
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
                Guardian.CrashQuickly();
                SetProcessDPIAware(); // keeps the microphone light sharp
                var t = new TrayIcon();
                ThreadPool.RegisterWaitForSingleObject(quit, delegate { t.BeginInvoke(new Action(Application.Exit)); }, null, -1, true);
                ThreadPool.RegisterWaitForSingleObject(reload, delegate { t.BeginInvoke(new Action(t.Reload)); }, null, -1, false);
                Application.ApplicationExit += delegate { t.icon.Visible = false; t.engineTimer.Stop(); t.Release(); t.games.Dispose(); if (t.flat) { t.ToggleFlat(); Thread.Sleep(300); } if (t.light != null) t.light.Dispose(); t.engine.Dispose(); Thread.Sleep(200); t.headset.Dispose(); };
                Application.Run();
            }
        }

        TrayIcon()
        {
            ShowInTaskbar = false;
            var open = new MenuItem("Open Headroom", delegate { Open(); }); open.DefaultItem = true;
            mute.Click += delegate { ToggleMute(); };
            var close = new MenuItem("Close", delegate { Application.Exit(); });
            icon.ContextMenu = new ContextMenu(new[] { open, mute, new MenuItem("Use the other microphone", delegate { OtherMic(); }), new MenuItem("-"), close });
            icon.ContextMenu.Popup += delegate { close.Text = Startup.On ? "Close until next sign-in" : "Close"; };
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
            engineTimer.Tick += delegate { Guard(delegate { engine.Tick(settings); }); if (settings.SyncMute || settings.Light > 0 || headset.State.MicMuted == null) Guard(delegate { Microphone(++beat % 4 == 0); }); };
            again.Tick += delegate { again.Stop(); Render(); };
            engineTimer.Start();
            hold.Tick += delegate { if ((GetAsyncKeyState(settings.Keys[Shortcut.HoldMute] & 0xFFFF) & 0x8000) == 0) Release(); };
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
            else if (s.EqAllowed) { flat = false; onHeadset = curve; headset.SetEq(curve ?? s.Current ?? new double[10], null); }
        }

        double[] Curve() { return settings.EqOff ? null : gameCurve ?? Fresh().PcCurve(headset.State.Model); }

        // While sound runs through the helper, a second copy waits in case the helper crashes. See Guardian.
        void Watch()
        {
            if (engine.Active && (guard == null || guard.HasExited)) guard = Process.Start(new ProcessStartInfo(Assembly.GetEntryAssembly().Location, "--guard " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
            else if (!engine.Active && guard != null) { try { if (!guard.HasExited) guard.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } guard.Dispose(); guard = null; }
        }

        void Reload() { Release(); Keys(false); Fresh(); Keys(true); Render(); }

        public static bool Running { get { EventWaitHandle e; if (!EventWaitHandle.TryOpenExisting(QuitEvent, out e)) return false; e.Dispose(); return true; } }

        // Audio devices can vanish at any moment; the next change or tick tries again.
        static void Guard(Action a)
        {
            try { a(); }
            catch (Exception e) { if (!(e is COMException || e is InvalidCastException || e is IOException || e is UnauthorizedAccessException)) throw; }
        }

        void Keys(bool on)
        {
            int[] keys = settings.Keys;
            for (int i = 0; i < keys.Length; i++)
            {
                if (!on) UnregisterHotKey(Handle, i + 1);
                else if (keys[i] != 0 && !RegisterHotKey(Handle, i + 1, (uint)(keys[i] >> 16) | 0x4000, (uint)(keys[i] & 0xFFFF)))
                    icon.ShowBalloonTip(5000, "Shortcut not available", Shortcut.Text(keys[i]) + " is already used by another app. Pick a different one in Headroom.", ToolTipIcon.None);
            }
        }

        void ToggleMute() { holding = false; hold.Stop(); var now = MutedNow(); if (now != null) { Mute(now != true); Chime(now == true); } }

        bool? MutedNow()
        {
            var now = headset.State.MicMuted; if (now != null) return now;
            Guard(delegate { mics.Look(); now = mics.Silent(null); }); return now;
        }

        void Mute(bool on)
        {
            ownMute = clock.ElapsedMilliseconds; var s = headset.State;
            // A headset that can't be muted by a PC, or that's off, is muted in Windows instead.
            if (s.MicMuted != null && s.Model.Can(Topic.Mute)) headset.SetMicMute(on); else Guard(delegate { mics.Look(); mics.Toggle(on); Render(); });
        }

        void Hold() { if (holding || MutedNow() != false) return; holding = true; Mute(true); hold.Start(); }
        void Release() { hold.Stop(); if (!holding) return; holding = false; Mute(false); }

        void Say(string text, string more = null) { icon.ShowBalloonTip(1500, text, more ?? title, ToolTipIcon.None); }
        void Switched(string what, bool on) { Say(what + (on ? " on" : " off")); Chime(on); }

        void ToggleVoice()
        {
            var s = headset.State; if (s.Sidetone == null || !s.Model.Can(Topic.Sidetone)) { Say("Can't change that now", "The headset is off, or doesn't offer it."); return; }
            headset.SetSidetone(s.Sidetone != true); Switched("Hearing your own voice:", s.Sidetone != true);
        }

        void ToggleFlat()
        {
            var state = headset.State; var s = Fresh(); bool pc = s.ShapeOnPc(state.Model);
            if (!Endpoint.Ready(state)) return;
            if (s.Current == null || !pc && !s.EqAllowed) { Say("Pick a sound in Headroom first"); return; }
            if (pc) { s.EqOff = !s.EqOff; Keep(s); Render(); Switched("Equaliser", !s.EqOff); return; }
            flat = !flat; headset.SetEq(flat ? new double[10] : onHeadset ?? s.Current, null); Switched("Equaliser", !flat);
        }

        void ToggleNoise()
        {
            var s = Fresh(); bool any = false; Guard(delegate { any = Virtual.HasCable; });
            if (!any) { Say("Set up the clean microphone first", "It's on the Microphone page in Headroom."); return; }
            if (s.Mic.Noise > 0) { lastNoise = s.Mic.Noise; s.Mic.Noise = 0; } else s.Mic.Noise = lastNoise;
            Keep(s); Render(); Switched("Noise removal", s.Mic.Noise > 0);
        }

        void ToggleSurround()
        {
            var s = Fresh();
            try
            {
                if (s.OwnSurround) { wasOwn = true; s.OwnSurround = false; Keep(s); Render(); Switched("Surround", false); return; }
                var ep = Endpoint.Find(false); if (ep == null) return;
                string now = Spatial.Read(ep.Id), next = Spatial.Off;
                if (now != Spatial.Off) { lastFormat = now; wasOwn = false; }
                else if (wasOwn) { wasOwn = false; s.OwnSurround = true; Keep(s); Render(); Switched("Surround", true); return; }
                else
                {
                    var first = Spatial.Available(ep.Id).Find(delegate(SpatialFormat f) { return f.Id != Spatial.Off; });
                    next = lastFormat ?? (first == null ? null : first.Id); if (next == null) { Say("No surround format to turn on"); return; }
                }
                Spatial.Set(ep.Id, next, delegate(string problem) { BeginInvoke(new Action(delegate { if (problem != null) Say("Surround didn't change", problem); else Switched("Surround", next != Spatial.Off); })); });
            }
            catch (Exception) { Say("Surround didn't change", "Windows wouldn't switch it."); } // the device went away while we were asking
        }

        static void Keep(Settings s) { try { s.Save(); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        static void Chime(bool rising)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { var e = Endpoint.Find(false); if (e != null) Sound.Play(e.Id, Sound.Chime(rising), 2); }
                catch (IOException) { } // the change still happened; only the chime is missing
            });
        }

        // Moves apps between the headset's microphone and your other one.
        void OtherMic()
        {
            string name = null; bool to = false;
            Guard(delegate { Microphone(true); to = !mics.OnHeadset; name = micSwitcher.Swap(to); if (to) engine.Reclaim(); Microphone(true); });
            icon.ShowBalloonTip(1500, name == null ? "No other microphone to use" : "Microphone: " + name, name == null ? "Pick one in Windows' sound settings first, and Headroom will remember it." : title, ToolTipIcon.None);
        }

        // Matches the mute with Windows if you want that, and updates the light.
        void Microphone(bool look)
        {
            var s = headset.State; if (look) mics.Look();
            if (settings.SyncMute && s.Linked && s.MicMuted != null)
            {
                bool? want = mics.Match(s.MicMuted == true, clock.ElapsedMilliseconds);
                matched = true;
                if (want != null && clock.ElapsedMilliseconds - ownMute > 1000) { ownMute = clock.ElapsedMilliseconds; headset.SetMicMute(want.Value); }
            }
            else if (!s.Linked && matched)
            {
                matched = false; mics.Forget();
                if (!mics.OnHeadset && mics.Silent(null) == true) icon.ShowBalloonTip(5000, "Your microphone is still muted", "The headset is off. Right-click this icon to unmute it.", ToolTipIcon.None);
            }
            bool? silent = settings.Light > 0 || s.MicMuted == null ? mics.Silent(s.MicMuted) : null;
            bool on = silent != null && (settings.Light == 2 || settings.Light == 1 && silent == true);
            if (on) { if (light == null) light = new MicLight(); light.Set(silent.Value, settings.Corner); }
            else if (light != null) { light.Dispose(); light = null; }
            if (s.MicMuted == null) { mute.Enabled = silent != null; mute.Checked = silent == true; }
        }

        void NextSound()
        {
            var state = headset.State; var s = Fresh(); bool pc = s.ShapeOnPc(state.Model);
            if (!Endpoint.Ready(state)) return;
            if (!pc && !s.EqAllowed) { icon.ShowBalloonTip(5000, "Pick a sound in Headroom first", "It will explain what happens to the sound stored on your headset.", ToolTipIcon.None); return; }
            var p = s.Presets[(s.Presets.FindIndex(delegate(Preset x) { return x.Name == s.Active; }) + 1) % s.Presets.Count];
            if (!pc) { flat = false; onHeadset = null; headset.SetEq(p.Gains, null); }
            s.EqOff = false; s.Active = p.Name; s.Current = (double[])p.Gains.Clone();
            Keep(s);
            if (pc) Render();
            icon.ShowBalloonTip(1500, "Sound: " + p.Name, title, ToolTipIcon.None);
        }

        protected override void SetVisibleCore(bool v) { base.SetVisibleCore(false); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x219) { if (!headset.State.Dongle) { usb.Stop(); usb.Start(); } headset.DevicesChanged(); }
            if (m.Msg == 0x312) new Action[] { ToggleMute, NextSound, Hold, ToggleVoice, ToggleFlat, ToggleNoise, ToggleSurround }[m.WParam.ToInt32() - 1]();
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
                int wait; ready = steady.Step(ready, s.Dongle, clock.ElapsedMilliseconds, out wait);
                again.Stop(); if (wait > 0) { again.Interval = wait + 20; again.Start(); }
                if (!ready) Guard(delegate { engine.Apply(Fresh(), false, null); });
                Guard(delegate { switcher.Update(ready, Fresh().AutoSwitch); });
                Guard(delegate { micSwitcher.Update(ready, settings.AutoMic); });
                if (ready) Guard(delegate { engine.Apply(Fresh(), true, Curve()); });
                Guard(Watch);
                if (press.Step(s.MicMuted, clock.ElapsedMilliseconds - ownMute < 1500, clock.ElapsedMilliseconds) && settings.PressTwice) OtherMic();
                Guard(delegate { Microphone(true); });
                Guard(delegate { var e = Endpoint.Find(false); title = s.Model != null ? s.Model.Name : e != null ? e.Short : "Headset"; });
            }
            int? b = s.Linked ? s.Battery : null;
            bool charging = s.Charging == 1, muted = s.MicMuted == true;
            string tip = title + (b != null ? ": " + b + "%" + (charging ? ", charging" : "") + (muted ? ", mic muted" : "") : s.Dongle && !s.Linked ? ": not connected" : "");
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip; // Windows allows no more
            if (s.MicMuted != null) { mute.Enabled = true; mute.Checked = muted; }
            string label = b == null ? "–" : b >= 100 ? "F" : b.ToString();
            string key = label + (b <= 15) + muted;
            if (key != shown) { shown = key; Draw(label, b <= 15, muted); }
            int floor = settings.LowBattery;
            if (b > floor + 5 || charging) warned = false;
            if (floor > 0 && b <= floor && !charging && !warned) { warned = true; icon.ShowBalloonTip(5000, "Headset battery low", "Your " + title + " is at " + b + "%.", ToolTipIcon.None); }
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
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr w, int id, uint mods, uint key);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr w, int id);
    }

    // Runs as a separate process while the helper carries your sound. If the helper crashes, Windows would keep
    // sending sound to a device nobody reads, so this puts the real headset back and starts the helper again.
    public static class Guardian
    {
        // Windows can hold a crashed app for 20 seconds to write a report, with your sound gone. End at once instead.
        public static void CrashQuickly()
        {
            AppDomain.CurrentDomain.UnhandledException += delegate { Process.GetCurrentProcess().Kill(); };
        }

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
            foreach (string f in new[] { "settings.txt", "settings.txt.new", "speakers.txt", "othermic.txt", "microphone.txt", "cable.txt" }) File.Delete(Path.Combine(folder, f));
            if (Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder);
        }
    }
}
