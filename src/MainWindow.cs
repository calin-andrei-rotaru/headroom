using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Headroom
{
    public sealed class MainWindow
    {
        public readonly Window Window;
        readonly Headset headset;
        Settings settings;
        readonly Slider[] bands = new Slider[10];
        readonly TextBlock[] gains = new TextBlock[10];
        readonly Dictionary<int, RadioButton> autoOff = new Dictionary<int, RadioButton>();
        readonly DispatcherTimer eqTimer = new DispatcherTimer(), audioTimer = new DispatcherTimer(), roomTimer = new DispatcherTimer(), sideTimer = new DispatcherTimer();
        readonly bool live; // false in tests: leaves Windows audio settings alone
        Endpoint speaker, mic; Model model; bool present, removed; Action afterAsking;
        bool updating, fresh, comparing, busy, offerHelper, virtualDevice, cable;
        string error, page = "Home", tab = "Home"; Version newer; bool telling;

        static readonly string[] pages = { "Home", "Sound", "Surround", "Mic", "Apps", "Settings" };

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

        public MainWindow(Headset h, Settings s, bool liveAudio, bool? dark)
        {
            headset = h; settings = s; live = liveAudio;
            using (Stream x = typeof(MainWindow).Assembly.GetManifestResourceStream("MainWindow.xaml")) Window = (Window)XamlReader.Load(x);
            Theme(dark ?? WindowsIsDark());
            BuildBands(); BuildChips(); BuildAutoOff(); BuildRoom(); BuildKeys();
            foreach (string p in pages) { string name = p; Get<RadioButton>("Nav" + p).Checked += delegate { Show(name); }; }
            Get<RadioButton>("NavDevice").Click += delegate { Show(tab); };

            foreach (string b in new[] { "Mute", "MicMute" })
                Get<Button>(b).Click += delegate { ToggleMute(); };
            OnToggle("Sidetone", headset.SetSidetone);
            OnToggle("Prompts", headset.SetPrompts);
            OnToggle("ToTray", delegate(bool on) { settings.ToTray = on; SaveSettings(); });
            Window.StateChanged += delegate { if (Window.WindowState == WindowState.Minimized && settings.ToTray) Tuck(); };
            Window.Closed += delegate { Polling.Stop(); if (tucked != null) tucked.Dispose(); };
            Polling.Tick += delegate { if (headset.State.Dongle) headset.RefreshBattery(); }; Polling.Start(); // most headsets only tell when asked
            OnToggle("AutoSwitch", delegate(bool on) { settings.AutoSwitch = on; SaveSettings(); });
            OnToggle("AutoMic", delegate(bool on) { settings.AutoMic = on; SaveSettings(); });
            OnToggle("SyncMute", delegate(bool on) { settings.SyncMute = on; SaveSettings(); });
            OnToggle("PressTwice", delegate(bool on) { settings.PressTwice = on; SaveSettings(); });
            Choices("LowBattery", "Low battery warning ", new[] { "Off", "10%", "15%", "20%", "30%" }, delegate(int i) { settings.LowBattery = levels[i]; });
            Choices("Light", "Microphone light ", new[] { "Off", "While muted", "Always" }, delegate(int i) { settings.Light = i; });
            Choices("Corner", "Light in the corner at the ", new[] { "Top left", "Top right", "Bottom left", "Bottom right" }, delegate(int i) { settings.Corner = i; });
            OnToggle("Tray", SetTray); OnToggle("StartUp", SetStartUp);
            OnToggle("EqOnPc", SetEqOnPc);
            Get<Button>("PickOutput").Click += delegate { PickDevice(false); };
            Get<Button>("PickMic").Click += delegate { PickDevice(true); };
            Get<Button>("GetCable").Click += delegate { SetUpCable(); };
            Get<Button>("StartClean").Click += delegate { error = null; offerHelper = false; SetTray(true); };
            Get<Button>("Donate").Click += delegate { Launch("https://vb-audio.com/Cable/"); };
            Get<Button>("Report").Click += delegate { Launch("https://github.com/calin-andrei-rotaru/headroom/issues/new"); };
            Get<Button>("Remove").Click += delegate { Remove(); };
            Get<Button>("NoticeButton2").Click += delegate { NoticeAction2(); };
            settings.UseDevices();
            Get<Button>("Picture").Click += delegate { ChoosePicture(); };
            Get<Button>("Compare").Click += delegate { Compare(!comparing); };
            Get<Button>("Share").Click += delegate
            {
                var m = new ContextMenu(); Item(m, "Copy sound code", CopyCode); Item(m, "Paste sound code", PasteCode);
                var p = settings.Active == null ? null : settings.Find(settings.Active); if (p != null && !p.BuiltIn) Item(m, "Delete “" + p.Name + "”", DeletePreset);
                Open(m, Get<Button>("Share"));
            };
            var version = typeof(MainWindow).Assembly.GetName().Version; Get<TextBlock>("Version").Text = "v" + version.Major + "." + version.Minor;
            Get<Button>("Circle").Click += delegate { if (busy) busy = false; else PlaySpeakers(new[] { 0, 2, 1, 7, 5, 4, 6, 0 }); };
            Get<Button>("MicTest").Click += delegate { TestMic(); };
            OnToggle("Rumble", delegate(bool on) { settings.Mic.Rumble = on; SaveClean(); });
            OnToggle("Level", delegate(bool on) { settings.Mic.Level = on; SaveClean(); });
            OnToggle("Sharp", delegate(bool on) { settings.Mic.Sharp = on; SaveClean(); });
            OnToggle("Clarity", delegate(bool on) { settings.Mic.Clarity = on; SaveClean(); });
            string[] strengths = { "Off", "Light", "Strong" };
            for (int i = 0; i < 3; i++)
            {
                int n = i; var c = Chip(strengths[i], "noise"); AutomationProperties.SetName(c, "Noise removal " + strengths[i].ToLower());
                c.Click += delegate { settings.Mic.Noise = n; SaveClean(); };
                Get<WrapPanel>("NoiseChips").Children.Add(c);
            }
            roomTimer.Interval = TimeSpan.FromMilliseconds(200);
            roomTimer.Tick += delegate { roomTimer.Stop(); SaveSettings(); };
            Get<Slider>("Width").ValueChanged += delegate { if (updating) return; settings.Width = Get<Slider>("Width").Value / 100; roomTimer.Stop(); roomTimer.Start(); };
            Get<Slider>("Distance").ValueChanged += delegate { if (updating) return; settings.Distance = Get<Slider>("Distance").Value / 100; roomTimer.Stop(); roomTimer.Start(); };
            if (live) try { virtualDevice = Virtual.Installed; cable = Virtual.HasCable; Cable.PutBack(settings.Folder); if (!TrayIcon.Running) { Virtual.Release(true); Virtual.Release(false); } } catch (System.Runtime.InteropServices.COMException) { }
            Get<Button>("AddGame").Click += delegate { AddGame(); };
            Get<Button>("GameHelper").Click += delegate { SetTray(true); };
            Get<Slider>("Balance").ValueChanged += delegate { if (!updating) { Mixer.Balance(apps, Get<Slider>("Balance").Value); ShowAppLevels(); } };
            Get<Slider>("SideLevel").ValueChanged += delegate { if (updating) return; sideTimer.Stop(); sideTimer.Start(); };
            sideTimer.Interval = TimeSpan.FromMilliseconds(150);
            sideTimer.Tick += delegate { sideTimer.Stop(); error = null; headset.SetSideLevel((int)Math.Round(Get<Slider>("SideLevel").Value)); };
            OnToggle("CheckUpdates", delegate(bool on) { settings.CheckUpdates = on; SaveSettings(); });
            Get<Button>("UpdateNow").Click += delegate { LookForUpdate(true); };
            Get<Button>("CopyReport").Click += delegate { CopyReport(); };
            if (live && settings.CheckUpdates) LookForUpdate(false);
            Get<Button>("Save").Click += delegate { SavePreset(); };
            Get<TextBox>("SaveName").KeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Enter) SavePreset(); };
            Get<Button>("NoticeButton").Click += delegate { NoticeAction(); };
            Get<Slider>("Volume").ValueChanged += delegate { SetLevel(speaker, "Volume", "VolumeText"); };
            Get<Slider>("MicLevel").ValueChanged += delegate { SetLevel(mic, "MicLevel", "MicText"); };

            eqTimer.Interval = TimeSpan.FromMilliseconds(140);
            eqTimer.Tick += delegate { eqTimer.Stop(); WithEq(SendEq); };
            audioTimer.Interval = TimeSpan.FromMilliseconds(900);
            audioTimer.Tick += delegate { audioTimer.Stop(); ReadAudio(); };

            headset.Changed += delegate { Window.Dispatcher.BeginInvoke(new Action(Render)); };
            headset.Failed += delegate(string m) { Window.Dispatcher.BeginInvoke(new Action(delegate { error = m; Render(); })); };
            Window.SourceInitialized += delegate
            {
                var src = (HwndSource)PresentationSource.FromVisual(Window);
                src.AddHook(Hook);
            };
            Window.Activated += delegate { fresh = false; Reload(); ReadAudio(); };
            Window.Closing += delegate { busy = false; if (roomTimer.IsEnabled) { roomTimer.Stop(); SaveSettings(); } if (comparing) Compare(false); if (eqTimer.IsEnabled) { eqTimer.Stop(); if (settings.EqAllowed || settings.ShapeOnPc(model)) SendEq(); } };
            Get<RadioButton>("NavHome").IsChecked = true;
            ReadAudio();
            headset.Refresh();
        }

        public void Show(string name)
        {
            page = name;
            foreach (string p in pages) Get<StackPanel>(p).Visibility = p == name ? Visibility.Visible : Visibility.Collapsed;
            Get<RadioButton>("Nav" + name).IsChecked = true;
            bool device = name != "Apps" && name != "Settings"; if (device) tab = name;
            Get<RadioButton>("NavDevice").IsChecked = device;
            Get<Border>("Tabs").Visibility = Get<TextBlock>("Title").Visibility = Get<TextBlock>("Status").Visibility = Seen(device);
            Get<TextBlock>("PageTitle").Visibility = Seen(!device); Get<TextBlock>("PageTitle").Text = name == "Apps" ? "Apps and games" : "Settings";
            Get<StackPanel>("HeadBattery").Visibility = Seen(name != "Home" && headset.State.Battery != null); // Home shows it large
            Get<ScrollViewer>("Scroll").ScrollToTop();
            if (SystemParameters.ClientAreaAnimation)
                Get<StackPanel>(name).BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            if (name == "Apps") ReadApps();
        }

        // The helper can change the sound through a shortcut while this window is open.
        void Reload()
        {
            if (!settings.Outdated) return;
            settings = new Settings(settings.Folder); settings.UseDevices();
            ShowGains(settings.Current ?? new double[10]);
            BuildChips(); showKeys();
        }

        // Windows announces every plug and unplug, so there's no need to keep checking.
        IntPtr Hook(IntPtr w, int msg, IntPtr a, IntPtr b, ref bool handled)
        {
            if (msg == 0x219) { headset.DevicesChanged(); audioTimer.Stop(); audioTimer.Start(); }
            return IntPtr.Zero;
        }

        void OnToggle(string name, Action<bool> act)
        {
            var c = Get<CheckBox>(name);
            c.Click += delegate { if (updating) return; error = null; act(c.IsChecked == true); };
        }

        // ---- By the clock --------------------------------------------------

        TuckIcon tucked;
        public readonly DispatcherTimer Polling = new DispatcherTimer { Interval = TimeSpan.FromSeconds(300) };
        public string TuckLabel { get { return tucked == null ? null : tucked.Label; } }
        public bool Tucked { get { return tucked != null; } }

        void Tuck()
        {
            // The helper already has an icon that opens Headroom, so the window can close and free its memory.
            if (live && TrayIcon.Running && !settingUp && !busy) { Window.Close(); return; }
            if (tucked == null) tucked = new TuckIcon(Untuck, ToggleMute, delegate { Window.Close(); });
            ShowTucked(); Window.Hide();
        }

        public void Untuck()
        {
            if (tucked != null) { tucked.Dispose(); tucked = null; Window.Show(); }
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            Window.Activate();
        }

        void ShowTucked() { var s = headset.State; tucked.Show(TuckTip(), s.Model != null && !s.Model.Wired, s.Battery, Muted(s)); }

        string TuckTip() { var s = headset.State; return (model != null ? model.Name : "Headroom") + (s.Quiet ? ": waiting for battery" : s.Battery == null ? "" : ": " + s.Battery + "%" + (s.Charging == 1 ? ", charging" : "")) + (Muted(s) == true ? ", mic muted" : ""); }

        // ---- Status -------------------------------------------------------

        void Render()
        {
            updating = true;
            var s = headset.State; var wait = TimeSpan.FromSeconds(s.PollSeconds); if (Polling.Interval != wait) Polling.Interval = wait;
            bool on = s.Linked; model = s.Model;
            // Without a supported dongle, a cable or your own pick still gets everything Windows can do.
            present = on || !s.Dongle && speaker != null && (speaker.Picked || speaker.IsUsb);
            Get<TextBlock>("Title").Text = model != null ? model.Name : speaker != null ? speaker.Short : "Headroom";
            Get<TextBlock>("Status").Text = s.Quiet ? "Connected, but the headset isn't answering. Switch it off and on if this stays." : on ? (model.Wired ? "Connected by cable" : "Connected through the dongle") : s.Dongle ? "Headset is off or out of range"
                : present ? "Connected" : speaker != null ? "Connected over Bluetooth" : "Not connected";
            Get<Grid>("RingBox").Visibility = Get<StackPanel>("BatteryBox").Visibility = Seen(model != null ? !model.Wired : !present);
            foreach (string b in new[] { "Mute", "MicMute" }) Get<Button>(b).Visibility = Seen(model == null ? mic != null || !present : model.Can(Topic.Mute) || mic != null);
            Get<CheckBox>("Sidetone").Visibility = Seen(Offers(Topic.Sidetone)); Get<CheckBox>("Prompts").Visibility = Seen(Offers(Topic.Prompts)); Get<StackPanel>("AutoOffPanel").Visibility = Seen(Offers(Topic.AutoOff));
            Get<Border>("DeviceCard").Visibility = Seen(Offers(Topic.Prompts) || Offers(Topic.AutoOff));
            Get<StackPanel>("Untested").Visibility = Seen(model != null && !model.Tested);
            Get<Button>("PickOutput").Content = settings.Output == null ? "Automatic" : speaker != null && speaker.Picked ? Cut(speaker.Short) : "Not plugged in";
            Get<Button>("PickMic").Content = settings.Microphone == null ? "Automatic" : mic != null && mic.Picked ? Cut(mic.Short) : "Not plugged in";
            Get<TextBlock>("Battery").Text = s.Battery == null ? "–" : s.Battery + "%";
            Get<TextBlock>("Charging").Text = s.Charging == 1 ? "Charging" : s.Charging == 2 ? "Fully charged" : s.Battery == null ? "Battery" : s.Battery <= 15 ? "Charge soon" : "Battery";
            DrawRing(s.Battery ?? 0); ShowPicture();
            Get<StackPanel>("HeadBattery").Visibility = Seen(page != "Home" && s.Battery != null);
            if (s.Battery != null) { Get<TextBlock>("HeadText").Text = s.Battery + "%"; ((ScaleTransform)Get<Border>("HeadLevel").RenderTransform).ScaleX = Math.Min(100, s.Battery.Value) / 100.0; }
            Get<TextBlock>("Life").Text = s.Battery == null ? ""
                : model.Hours == 0 ? "" : "About " + Math.Round(model.Hours * s.Battery.Value / 100) + " hours left";
            foreach (string name in new[] { "Mute", "MicMute" }) RenderMute(Get<Button>(name), s);

            bool pc = settings.ShapeOnPc(model), eqReady = present && (!pc || virtualDevice || !live);
            Get<Border>("SoundCard").IsEnabled = Get<WrapPanel>("QuickChips").IsEnabled = eqReady;
            Get<CheckBox>("EqOnPc").IsChecked = settings.EqOnPc; Get<CheckBox>("EqOnPc").IsEnabled = present; Get<Border>("EqCard").Visibility = Seen(model != null && model.HasEq && (virtualDevice || !live || settings.EqOnPc));
            Get<StackPanel>("DevicePanel").IsEnabled = on;
            Get<StackPanel>("SidePanel").Visibility = Seen(s.Sidetone == true && s.SideLevel != null && model.SideMax > model.SideMin);
            if (s.SideLevel != null && !sideTimer.IsEnabled && !Get<Slider>("SideLevel").IsMouseCaptureWithin) { var v = Get<Slider>("SideLevel"); v.Minimum = model.SideMin; v.Maximum = model.SideMax; v.Value = s.SideLevel.Value; }
            Get<CheckBox>("CheckUpdates").IsChecked = settings.CheckUpdates;
            Check("Sidetone", s.Sidetone); Check("Prompts", s.Prompts);
            foreach (var p in autoOff) p.Value.IsChecked = s.AutoOff == p.Key;
            bool starts = live && Startup.On, helper = live && TrayIcon.Running;
            Get<CheckBox>("StartUp").IsChecked = starts;
            Get<CheckBox>("Tray").IsChecked = helper;
            Get<StackPanel>("HelperOptions").Visibility = Seen(helper || starts || !live);
            Get<Border>("KeyCard").Visibility = Get<Border>("MuteCard").Visibility = Seen(helper || starts || !live); Get<StackPanel>("MuteButtonOptions").Visibility = Seen(model == null || model.Can(Topic.Mute));
            Get<CheckBox>("AutoMic").IsChecked = settings.AutoMic; Get<CheckBox>("SyncMute").IsChecked = settings.SyncMute; Get<CheckBox>("PressTwice").IsChecked = settings.PressTwice;
            Chosen("LowBattery", Array.IndexOf(levels, settings.LowBattery)); Chosen("Light", settings.Light); Chosen("Corner", settings.Corner); Get<StackPanel>("CornerPanel").Visibility = Seen(settings.Light > 0);
            Get<CheckBox>("AutoSwitch").IsChecked = settings.AutoSwitch; Get<CheckBox>("ToTray").IsChecked = settings.ToTray;
            if (tucked != null) ShowTucked();
            Get<Button>("GameHelper").Visibility = Get<TextBlock>("GameHint").Visibility = helper || settings.Games.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            Get<TextBlock>("SoundHint").Text = present && !eqReady ? "This headset has no equaliser of its own, so your PC has to shape the sound. That needs the virtual audio device that comes with NGENUITY."
                : pc && present ? (live && !TrayIcon.Running ? "Your PC shapes the sound. The helper is off, so you won't hear a change yet." : "Your PC shapes the sound, and the headset's own stays as it is.")
                : settings.Current == null
                ? "Pick a sound to start. It's kept on the headset, so your PC does no extra work."
                : "Kept on the headset, so your PC does no extra work.";
            bool audible = speaker != null && (present || !s.Dongle); // the dongle stays listed while the headset is off
            Get<Border>("SurroundTest").IsEnabled = Get<Border>("MicTestCard").IsEnabled = audible;
            RenderClean();
            RenderNotice(s);
            RenderEqButtons();
            updating = false;
        }

        void RenderClean()
        {
            var o = settings.Mic; int i = 0;
            foreach (RadioButton c in Get<WrapPanel>("NoiseChips").Children) c.IsChecked = i++ == o.Noise;
            Get<CheckBox>("Rumble").IsChecked = o.Rumble; Get<CheckBox>("Level").IsChecked = o.Level;
            Get<CheckBox>("Sharp").IsChecked = o.Sharp; Get<CheckBox>("Clarity").IsChecked = o.Clarity;
            Get<Button>("StartClean").Visibility = Seen(live && cable && o.Any && !TrayIcon.Running);
            bool ready = cable || !live, waiting = !ready && Cable.Waiting(settings.Folder);
            Get<StackPanel>("CleanOptions").Visibility = Seen(ready); Get<Button>("GetCable").Visibility = Seen(!ready && !waiting);
            Get<Button>("GetCable").IsEnabled = !settingUp; Get<Button>("GetCable").Content = settingUp ? "Setting up…" : "Set up clean microphone";
            Get<TextBlock>("CleanHint").Text = waiting ? "Almost done. Restart your PC to finish setting up the clean microphone."
                : !ready ? "Gives Discord and games a second microphone, without the noise around you. Windows will ask for permission to add it."
                : o.Any && live && !TrayIcon.Running ? "Not on yet: other apps still hear your plain mic. The clean one needs Headroom's helper, which starts with Windows and sits by the clock."
                : "In Discord and games, choose the Default mic or \"CABLE Output\".";
        }

        void SaveClean()
        {
            error = null; SaveSettings();
            if (settings.Mic.Any) NeedHelper("Cleaning up your voice for other apps"); 
            Render();
        }

        // Returns true, and offers to turn the helper on, when it isn't running.
        bool NeedHelper(string what)
        {
            if (!live || TrayIcon.Running) return false;
            error = what + " needs the helper, which starts with Windows."; offerHelper = true;
            return true;
        }

        void RenderMute(Button b, HeadsetState s)
        {
            bool? muted = Muted(s);
            b.IsEnabled = muted != null;
            b.Content = muted == true ? "Mic muted. Unmute" : "Mute microphone";
            b.SetResourceReference(Control.BackgroundProperty, muted == true ? "Accent" : "Raised");
            b.SetResourceReference(Control.ForegroundProperty, muted == true ? "OnAccent" : "Ink");
        }

        static Visibility Seen(bool v) { return v ? Visibility.Visible : Visibility.Collapsed; }
        static string Cut(string s) { return s.Length > 28 ? s.Substring(0, 27).TrimEnd() + "…" : s; }
        bool Offers(Topic t) { return model == null ? !present : model.Can(t); } // shows the usual controls until we know which headset it is

        // Headsets that can't be told to mute are muted in Windows instead.
        bool MuteInWindows(HeadsetState s) { return mic != null && present && (s.Model == null || !s.Model.Can(Topic.Mute)); }
        bool? Muted(HeadsetState s) { return MuteInWindows(s) ? mic.Muted : s.MicMuted; }
        void ToggleMute()
        {
            error = null; var s = headset.State;
            if (MuteInWindows(s)) { mic.Muted = !mic.Muted; Render(); } else headset.SetMicMute(s.MicMuted != true);
        }

        void Check(string name, bool? v) { var c = Get<CheckBox>(name); c.IsChecked = v == true; c.IsEnabled = v != null; }

        void RenderNotice(HeadsetState s)
        {
            string text = null, button = null, second = null; bool calm = false; // calm: a hint, not a problem
            if (afterAsking != null) { text = Question(); button = "Replace it"; second = virtualDevice || !live ? "Use my PC instead" : "Leave it alone"; }
            else if (error != null) { text = error; button = offerHelper ? "Turn on the helper" : "OK"; }
            else if (present && !s.Dongle) { }
            else if (!s.Dongle)
            {
                calm = true;
                text = speaker != null
                    ? "Bluetooth carries sound only. Plug in the headset's USB dongle to change its settings."
                    : "No HyperX headset found. Plug in its USB dongle and switch it on, or pick another headset.";
                button = "Check again"; if (speaker == null) second = "Pick a headset";
            }
            else if (!s.Linked) { calm = true; text = "Switch your headset on, in wireless (2.4 GHz) mode."; button = "Check again"; }
            if (text == null && live && present && speaker != null && !speaker.IsDefault && !UsingOwn())
            {
                text = "Windows is sending sound to " + Endpoint.DefaultName() + ", not your headset.";
                button = "Use headset";
            }
            telling = text == null && newer != null;
            if (telling) { calm = true; text = "Headroom " + newer.ToString(newer.Build > 0 ? 3 : 2) + " is out."; button = "See what's new"; second = "Not now"; }
            Get<Border>("Notice").SetResourceReference(Border.BackgroundProperty, calm ? "Panel" : "NoticeBg");
            Get<Border>("Notice").Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            Get<TextBlock>("NoticeText").Text = text ?? "";
            Get<Button>("NoticeButton").Content = button;
            Get<Button>("NoticeButton2").Content = second; Get<Button>("NoticeButton2").Visibility = Seen(second != null);
        }

        // ---- The sound stored on the headset ------------------------------

        string Question()
        {
            var old = live ? Ngenuity.Selected() : null;
            return "This replaces the sound stored on your headset, which can't be read back. "
                + (old == null ? "If you made it in NGENUITY, note it down first." : "“" + old.Name + "” from NGENUITY will be kept in your sounds, so you can go back.");
        }

        // Runs the action, but asks first if it would replace a sound the headset already holds.
        void WithEq(Action act)
        {
            if (settings.ShapeOnPc(model) || settings.EqAllowed) { act(); return; }
            afterAsking = act; Render(); Get<ScrollViewer>("Scroll").ScrollToTop();
        }

        void AllowEq()
        {
            var act = afterAsking; afterAsking = null; settings.EqAllowed = true;
            var old = live ? Ngenuity.Selected() : null;
            if (old != null && settings.Find(old.Name) == null) settings.Add(new Preset(old.Name, false, old.Gains));
            SaveSettings(); BuildChips(); act();
        }

        void NoticeAction2()
        {
            if (telling) { newer = null; Render(); return; }
            if (afterAsking == null) { Show("Settings"); return; }
            var act = afterAsking; afterAsking = null;
            if (virtualDevice || !live) { SetEqOnPc(true); act(); }
            else { ShowGains(settings.Current ?? new double[10]); settings.Active = null; SelectChip(); Render(); }
        }

        void SetEqOnPc(bool on)
        {
            settings.EqOnPc = on; settings.EqOff = false; SaveSettings();
            if (on) NeedHelper("Shaping the sound on your PC");
            Render();
        }

        // ---- The clean microphone -----------------------------------------

        bool settingUp;
        void SetUpCable()
        {
            settingUp = true; error = null; Render();
            var t = new System.Threading.Thread(delegate()
            {
                string problem = null;
                try { if (Cable.Install(settings.Folder) == Cable.Result.Failed) problem = "VB-CABLE's installer didn't start or finish. You can get it from vb-cable.com instead."; }
                catch (Exception e)
                {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception || e is System.Runtime.InteropServices.COMException)) throw;
                    problem = "Couldn't set up the clean microphone: " + e.Message;
                }
                Window.Dispatcher.BeginInvoke(new Action(delegate { settingUp = false; error = problem; cable = Virtual.HasCable; ReadAudio(); Render(); }));
            }) { IsBackground = true };
            t.SetApartmentState(System.Threading.ApartmentState.MTA); t.Start();
        }

        // ---- Choosing devices ---------------------------------------------

        void PickDevice(bool microphone)
        {
            var under = Get<Button>(microphone ? "PickMic" : "PickOutput"); var m = new ContextMenu();
            Item(m, "Automatic", delegate { Picked(microphone, null); });
            try { foreach (var e in Endpoint.All(microphone)) { string id = e.Id; Item(m, e.Name, delegate { Picked(microphone, id); }); } }
            catch (System.Runtime.InteropServices.COMException) { } // a device vanished mid-read
            Open(m, under);
        }

        void Picked(bool microphone, string id)
        {
            if (microphone) settings.Microphone = id; else settings.Output = id;
            settings.UseDevices(); error = null; SaveSettings(); ReadAudio();
        }

        // ---- Removing the app ---------------------------------------------

        void Remove()
        {
            if (MessageBox.Show(Window, "This deletes your saved sounds and settings for good. Export any sound you want to keep with “Copy sound code” first.\n\nRemove Headroom from this PC?",
                "Remove Headroom", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            bool cableToo = Cable.Ours(settings.Folder) && (cable || Cable.Waiting(settings.Folder)) && MessageBox.Show(Window, "Headroom also installed VB-CABLE, the clean microphone. Do other apps still need it?\n\nYes keeps it. No removes it, and Windows will ask for permission.",
                "Remove Headroom", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.No;
            try { removed = true; if (cableToo) { TrayIcon.SetEnabled(false); if (!Cable.Uninstall(settings.Folder)) throw new IOException("VB-CABLE wasn't removed."); } Removal.Run(settings.Folder); }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException)) throw;
                removed = false; error = "Couldn't remove everything: " + e.Message; Render(); return;
            }
            MessageBox.Show(Window, "Headroom is off your PC. The last step is yours: delete Headroom.exe. Its folder opens now.", "Remove Headroom");
            Process.Start("explorer.exe", "/select,\"" + System.Reflection.Assembly.GetEntryAssembly().Location + "\"");
            Window.Close();
        }

        void NoticeAction()
        {
            if (afterAsking != null) { AllowEq(); return; }
            if (error != null) { bool turnOn = offerHelper; error = null; offerHelper = false; if (turnOn) SetTray(true); else Render(); return; }
            if (telling) { Launch(Updates.Page); newer = null; Render(); return; }
            if (!present) { headset.Refresh(); ReadAudio(); return; }
            try { if (speaker != null) Endpoint.MakeDefault(speaker.Id); }
            catch (System.Runtime.InteropServices.COMException) { Launch("ms-settings:sound"); }
            ReadAudio();
        }

        string shown = "";
        void ShowPicture()
        {
            string name = model == null ? null : model.Name, now = name + "|" + settings.Picture;
            if (now == shown) return;
            shown = now; var photo = Pictures.Load(Pictures.Pick(name, settings.Picture));
            Get<Image>("PhotoImage").Source = photo; Get<Grid>("Photo").Visibility = Seen(photo != null); Get<Canvas>("Drawn").Visibility = Seen(photo == null);
        }

        void ChoosePicture()
        {
            var m = new ContextMenu(); string name = model == null ? null : model.Name;
            foreach (var p in Pictures.Of(name)) { string colour = p.Key; Item(m, colour == "" ? "Photo" : colour == "Gray" ? "Grey" : colour, delegate { SetPicture(colour); }); }
            Item(m, "Drawing", delegate { SetPicture(Pictures.Drawing); });
            Item(m, "Choose your own picture…", delegate
            {
                var d = new OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" };
                if (d.ShowDialog(Window) != true) return;
                if (Pictures.Load(d.FileName) == null) { error = "Headroom can't open that picture. Try a PNG or JPG."; Render(); } else SetPicture(d.FileName);
            });
            Open(m, Get<Button>("Picture"));
        }

        void SetPicture(string choice) { error = null; settings.Picture = choice; SaveSettings(); Render(); }

        void DrawRing(int percent)
        {
            var ring = Get<System.Windows.Shapes.Path>("Ring");
            if (percent <= 0) { ring.Data = null; return; }
            double a = Math.Min(percent, 99.9) / 100 * 2 * Math.PI, r = 115;
            var f = new PathFigure { StartPoint = new Point(118, 3) };
            f.Segments.Add(new ArcSegment(new Point(118 + r * Math.Sin(a), 118 - r * Math.Cos(a)), new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true));
            ring.Data = new PathGeometry(new[] { f });
        }

        // ---- Equaliser ----------------------------------------------------

        const double BandHeight = 220, BandEnd = 9; // half a slider's knob, which can't go past the end

        // A smooth line through the ten knobs, filled down to zero.
        void DrawCurve()
        {
            double w = Get<Canvas>("CurveBox").ActualWidth, zero = BandHeight / 2; if (w <= 0) return;
            var p = new Point[12];
            for (int i = 0; i < 10; i++) p[i + 1] = new Point((i + 0.5) * w / 10, zero - bands[i].Value / Protocol.MaxGain * (zero - BandEnd));
            p[0] = new Point(0, p[1].Y); p[11] = new Point(w, p[10].Y);
            foreach (bool fill in new[] { true, false })
            {
                var f = new PathFigure { StartPoint = fill ? new Point(0, zero) : p[0], IsClosed = fill, IsFilled = fill };
                if (fill) f.Segments.Add(new LineSegment(p[0], false));
                for (int i = 1; i < 12; i++) { double half = (p[i].X - p[i - 1].X) / 2; f.Segments.Add(new BezierSegment(new Point(p[i - 1].X + half, p[i - 1].Y), new Point(p[i].X - half, p[i].Y), p[i], true)); }
                if (fill) f.Segments.Add(new LineSegment(new Point(w, zero), false));
                Get<System.Windows.Shapes.Path>(fill ? "CurveFill" : "CurveLine").Data = new PathGeometry(new[] { f });
            }
        }

        void BuildBands()
        {
            var grid = Get<System.Windows.Controls.Primitives.UniformGrid>("Bands");
            for (int i = 0; i < 10; i++)
            {
                int n = i;
                var g = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
                g.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
                var s = new Slider { Orientation = Orientation.Vertical, Minimum = -Protocol.MaxGain, Maximum = Protocol.MaxGain, Height = BandHeight,
                    SmallChange = 0.5, LargeChange = 1, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4) };
                AutomationProperties.SetName(s, Protocol.BandNames[i] + " hertz");
                s.ValueChanged += delegate
                {
                    gains[n].Text = s.Value.ToString("+0.0;-0.0;0", CultureInfo.CurrentCulture);
                    if (updating) return;
                    DrawCurve(); settings.Active = null; SelectChip();
                    eqTimer.Stop(); eqTimer.Start();
                };
                s.MouseDoubleClick += delegate { s.Value = 0; };
                var name = new TextBlock { Text = Protocol.BandNames[i], HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
                var p = new StackPanel(); p.Children.Add(g); p.Children.Add(s); p.Children.Add(name);
                grid.Children.Add(p);
                bands[i] = s; gains[i] = g; g.Text = "0";
            }
            ShowGains(settings.Current ?? new double[10]);
            Get<Canvas>("CurveBox").SizeChanged += delegate { DrawCurve(); };
        }

        void ShowGains(double[] g)
        {
            bool was = updating; updating = true;
            for (int i = 0; i < 10; i++) bands[i].Value = g[i];
            updating = was; DrawCurve();
        }

        double[] Gains() { return Array.ConvertAll(bands, delegate(Slider s) { return Math.Round(s.Value, 2); }); }

        void BuildChips()
        {
            foreach (string where in new[] { "Chips", "QuickChips" })
            {
                var panel = Get<WrapPanel>(where);
                panel.Children.Clear();
                foreach (var preset in settings.Presets)
                {
                    var p = preset;
                    var c = Chip(p.Name, where); c.Tag = p.Name; if (where == "Chips") c.HorizontalContentAlignment = HorizontalAlignment.Left;
                    c.Click += delegate { SelectChip(); WithEq(delegate { Apply(p); }); };
                    panel.Children.Add(c);
                }
            }
            SelectChip();
        }

        static readonly int[] levels = { 0, 10, 15, 20, 30 };

        // A row of chips where exactly one is on. The text before it is read out by screen readers.
        void Choices(string panel, string spoken, string[] names, Action<int> pick)
        {
            for (int i = 0; i < names.Length; i++)
            {
                int n = i; var c = Chip(names[i], panel); AutomationProperties.SetName(c, spoken + names[i].ToLower());
                c.Click += delegate { pick(n); SaveSettings(); Render(); };
                Get<WrapPanel>(panel).Children.Add(c);
            }
        }
        void Chosen(string panel, int which) { int i = 0; foreach (RadioButton c in Get<WrapPanel>(panel).Children) c.IsChecked = i++ == which; }

        RadioButton Chip(string text, string group)
        {
            return new RadioButton { Content = text, Style = (Style)Window.FindResource("Chip"), GroupName = group };
        }

        void SelectChip()
        {
            foreach (string where in new[] { "Chips", "QuickChips" })
                foreach (RadioButton c in Get<WrapPanel>(where).Children) c.IsChecked = (string)c.Tag == settings.Active;
            RenderEqButtons();
        }

        void Apply(Preset p)
        {
            error = null; comparing = false;
            eqTimer.Stop();
            ShowGains(p.Gains);
            settings.Active = p.Name; settings.Current = (double[])p.Gains.Clone();
            Send(p.Gains, null);
            SaveSettings(); SelectChip(); Render();
        }

        // Goes to the headset, or to the helper through the saved settings.
        void Send(double[] g, double[] before)
        {
            settings.EqOff = false;
            if (!settings.ShapeOnPc(model)) headset.SetEq(g, before);
            else if (Array.Exists(g, delegate(double x) { return x != 0; })) NeedHelper("Shaping the sound on your PC");
        }

        void SendEq()
        {
            var g = Gains();
            Send(g, fresh && !comparing ? settings.Current : null); // a game sound may have replaced ours
            fresh = true; comparing = false;
            settings.Current = g;
            SaveSettings(); RenderEqButtons();
        }

        void Compare(bool on)
        {
            if (settings.Current == null) return;
            if (eqTimer.IsEnabled) { eqTimer.Stop(); SendEq(); }
            comparing = on;
            if (settings.ShapeOnPc(model)) { settings.EqOff = on; SaveSettings(); } else headset.SetEq(on ? new double[10] : settings.Current, null);
            RenderEqButtons();
        }

        void CopyCode()
        {
            try { Clipboard.SetText(Settings.Join(Gains())); Flash("Share", "Copied"); }
            catch (System.Runtime.InteropServices.COMException) { error = "Another app is using the clipboard. Try again."; Render(); }
        }

        void PasteCode()
        {
            double[] g; string text = "";
            try { text = Clipboard.GetText(); } catch (System.Runtime.InteropServices.COMException) { }
            if (!Settings.Parse(text.Trim(), out g)) { error = "That isn't a sound code. It should be ten numbers separated by commas."; Render(); return; }
            error = null; ShowGains(g); settings.Active = null; SelectChip(); WithEq(SendEq); Render();
        }

        void Flash(string button, string text)
        {
            var b = Get<Button>(button); object was = b.Content; if ((string)was == text) return;
            b.Content = text;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += delegate { t.Stop(); b.Content = was; }; t.Start();
        }

        void RenderEqButtons()
        {
            var cmp = Get<Button>("Compare"); cmp.IsEnabled = settings.Current != null;
            cmp.Content = comparing ? "Playing flat. Go back" : "Compare with flat";
            var p = settings.Active == null ? null : settings.Find(settings.Active);
            bool custom = settings.Active == null && (settings.Current != null || eqTimer.IsEnabled);
            Get<WrapPanel>("SaveRow").Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("Share").Content = p != null && !p.BuiltIn ? "Share or delete…" : "Share…";
        }

        void SavePreset()
        {
            var box = Get<TextBox>("SaveName");
            var made = settings.Add(new Preset(box.Text, false, Gains()));
            if (made == null) { error = "Type a different name. The built-in names are taken."; Render(); return; }
            settings.Active = made.Name; box.Text = ""; error = null;
            SaveSettings(); BuildChips(); Render();
        }

        void DeletePreset()
        {
            var p = settings.Find(settings.Active ?? "");
            if (p == null || p.BuiltIn) return;
            settings.Presets.Remove(p); settings.Active = null;
            SaveSettings(); BuildChips();
        }

        void SaveSettings()
        {
            if (removed) return;
            try { settings.Save(); if (live) TrayIcon.SettingsChanged(); }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException)) throw;
                error = "Couldn't save your sounds: " + e.Message; Render();
            }
        }

        // ---- Headset options ----------------------------------------------

        void BuildAutoOff()
        {
            var panel = Get<WrapPanel>("AutoOff");
            foreach (int seconds in new[] { 0, 600, 1200, 1800 })
            {
                int v = seconds;
                var c = Chip(v == 0 ? "Never" : v / 60 + " min", "auto");
                c.Click += delegate { error = null; headset.SetAutoOff(v); };
                panel.Children.Add(c); autoOff[v] = c;
            }
        }

        // Turning this on also starts the helper, since that's what Windows will start. Turning it off leaves the helper running.
        void SetStartUp(bool on)
        {
            if (on && !TrayIcon.Running) { SetTray(true); return; }
            try { Startup.Set(on); }
            catch (Exception e) { error = "Couldn't change what starts with Windows: " + e.Message; }
            Render();
        }

        void SetTray(bool on)
        {
            try { TrayIcon.SetEnabled(on); for (int i = 0; i < 30 && TrayIcon.Running != on; i++) System.Threading.Thread.Sleep(100); }
            catch (Exception e) { error = "Couldn't change the helper: " + e.Message; }
            Render();
        }

        // ---- Windows audio ------------------------------------------------

        void ReadAudio()
        {
            if (live)
            {
                try { speaker = Endpoint.Find(false); mic = Endpoint.Find(true); }
                catch (System.Runtime.InteropServices.COMException) { speaker = mic = null; } // device vanished mid-read
            }
            bool was = updating; updating = true;
            ShowLevel(speaker, "VolumePanel", "Volume", "VolumeText");
            ShowLevel(mic, "MicPanel", "MicLevel", "MicText");
            updating = was;
            ReadSurround();
            Render();
            if (page == "Apps") ReadApps();
        }

        void ShowLevel(Endpoint e, string panel, string slider, string text)
        {
            Get<StackPanel>(panel).Visibility = e == null ? Visibility.Collapsed : Visibility.Visible;
            if (e == null) return;
            Get<Slider>(slider).Value = e.Level;
            Get<TextBlock>(text).Text = Math.Round(e.Level) + "%";
        }

        void SetLevel(Endpoint e, string slider, string text)
        {
            if (updating || e == null) return;
            e.Level = Get<Slider>(slider).Value;
            Get<TextBlock>(text).Text = Math.Round(Get<Slider>(slider).Value) + "%";
        }

        // ---- Surround -----------------------------------------------------

        static bool UsingOwn()
        {
            var v = Endpoint.Named(false, "NGENUITY - 8 Channel", false);
            return v != null && Endpoint.DefaultId(0) == v.Id;
        }

        RadioButton FormatRow(string name, string note)
        {
            var row = Chip(null, "format"); row.HorizontalContentAlignment = HorizontalAlignment.Left; row.Margin = new Thickness(0, 0, 0, 8);
            var text = new StackPanel(); text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = note, FontSize = 13 }); row.Content = text;
            AutomationProperties.SetName(row, name);
            return row;
        }

        void SetOwn()
        {
            error = null;
            if (NeedHelper("Headroom surround")) { ReadSurround(); Render(); return; }
            settings.OwnSurround = true; SaveSettings();
            SetSurround(Spatial.Off, true); // two surround effects on top of each other would blur everything
        }

        void ReadSurround()
        {
            bool own = settings.OwnSurround; updating = true;
            Get<Slider>("Width").Value = settings.Width * 100; Get<Slider>("Distance").Value = settings.Distance * 100; updating = false;
            Get<Border>("OwnCard").Visibility = own ? Visibility.Visible : Visibility.Collapsed;
            var formats = new List<SpatialFormat>(); string now = null;
            try { if (speaker != null) { formats = Spatial.Available(speaker.Id); now = Spatial.Read(speaker.Id); } }
            catch (Exception) { formats.Clear(); } // the device went away while we were asking
            ShowFormats(formats, now, own);
        }

        public void ShowFormats(List<SpatialFormat> formats, string now, bool own)
        {
            var list = Get<StackPanel>("Formats"); var quick = Get<WrapPanel>("QuickSurround"); var links = Get<WrapPanel>("FormatApps");
            list.Children.Clear(); quick.Children.Clear(); links.Children.Clear();
            foreach (var format in formats)
            {
                var f = format;
                var row = FormatRow(f.Name, f.Note);
                var chip = Chip(f.Name, "quickformat");
                foreach (var c in new[] { row, chip }) { c.IsChecked = !own && f.Id == now; c.Click += delegate { SetSurround(f.Id, false); }; }
                list.Children.Add(row); quick.Children.Add(chip);
                if (f.App != null)
                {
                    var b = new Button { Content = "Open " + (f.App.StartsWith("Dolby") ? "Dolby Access" : "DTS Sound Unbound"), Margin = new Thickness(0, 0, 8, 8) };
                    b.Click += delegate { Launch("shell:AppsFolder\\" + f.App); };
                    links.Children.Add(b);
                }
            }
            if (formats.Count > 0 && virtualDevice)
            {
                var row = FormatRow("Headroom surround", "Set your own width and distance. Adds a short delay, so DTS suits fast shooters better."); var chip = Chip("Headroom surround", "quickformat");
                foreach (var c in new[] { row, chip }) { c.IsChecked = own; c.Click += delegate { SetOwn(); }; }
                list.Children.Add(row); quick.Children.Add(chip);
            }
            if (formats.Count == 0) list.Children.Add(new TextBlock { Text = "Connect the headset to choose a surround format.", Style = (Style)Window.FindResource("Hint"), Margin = new Thickness(0, 0, 0, 8) });
            Get<TextBlock>("QuickSurroundHint").Visibility = formats.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void SetSurround(string format, bool own)
        {
            if (speaker == null) return;
            error = null; offerHelper = false;
            if (!own && settings.OwnSurround) { settings.OwnSurround = false; SaveSettings(); }
            try
            {
                Spatial.Set(speaker.Id, format, delegate(string problem)
                {
                    Window.Dispatcher.BeginInvoke(new Action(delegate { error = problem; ReadSurround(); Render(); }));
                });
            }
            catch (Exception e) { error = "Windows wouldn't change it: " + e.Message; ReadSurround(); Render(); }
        }

        readonly Dictionary<int, Button> room = new Dictionary<int, Button>();

        void BuildRoom()
        {
            var canvas = Get<Canvas>("Room");
            var head = new TextBlock { Text = "\uE7F6", Style = (Style)Window.FindResource("Icon"), FontSize = 56 };
            head.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
            Canvas.SetLeft(head, 192); Canvas.SetTop(head, 112); canvas.Children.Add(head);
            int[] ids = { 2, 1, 7, 5, 4, 6, 0 }, angles = { 0, 50, 90, 135, 225, 270, 310 };
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i]; double a = angles[i] * Math.PI / 180;
                var b = new Button { Width = 96, Height = 40, Padding = new Thickness(4), Content = Sound.Speakers[id] };
                b.Click += delegate { if (!busy) PlaySpeakers(new[] { id }); };
                Canvas.SetLeft(b, 220 + 168 * Math.Sin(a) - 48); Canvas.SetTop(b, 140 - 116 * Math.Cos(a) - 20);
                canvas.Children.Add(b); room[id] = b;
            }
            LightSpeaker(-1);
        }

        void LightSpeaker(int id)
        {
            foreach (var p in room)
            {
                p.Value.SetResourceReference(Control.BackgroundProperty, p.Key == id ? "Accent" : "Raised");
                p.Value.SetResourceReference(Control.ForegroundProperty, p.Key == id ? "OnAccent" : "Ink");
            }
            Get<Button>("Circle").Content = busy ? "Stop" : "Play all around me";
        }

        void PlaySpeakers(int[] order)
        {
            if (speaker == null || busy) return;
            busy = true; error = null; string to = speaker.Id;
            if (live && settings.OwnSurround && UsingOwn()) to = Virtual.Surround.Id;
            Background(delegate
            {
                foreach (int id in order)
                {
                    if (!busy) break;
                    int now = id;
                    Ui(delegate { LightSpeaker(now); });
                    Sound.Play(to, Sound.Burst(id), 8);
                }
            }, delegate { LightSpeaker(-1); });
        }

        void Ui(Action a) { Window.Dispatcher.BeginInvoke(a); }

        // Runs audio work off the window's thread and always tidies up afterwards.
        void Background(Action work, Action after)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string problem = null;
                try { work(); } catch (IOException e) { problem = e.Message; }
                Ui(delegate { busy = false; after(); if (problem != null) { error = problem; Render(); } });
            });
        }

        // ---- Microphone test ----------------------------------------------

        void TestMic()
        {
            if (busy) return;
            if (mic == null || speaker == null) { error = "Connect the headset first."; Render(); return; }
            busy = true; error = null;
            string from = mic.Id, to = speaker.Id, verdict = null; var clean = settings.Mic;
            var button = Get<Button>("MicTest"); var text = Get<TextBlock>("MicTestText"); var meter = (ScaleTransform)Get<Border>("Meter").RenderTransform;
            button.IsEnabled = false; button.Content = "Recording. Say something";
            Background(delegate
            {
                short[] pcm = Sound.Record(from, 4, delegate(double v) { Ui(delegate { meter.ScaleX = Math.Min(1, v); }); });
                double peak = Sound.Peak(pcm, 0, pcm.Length);
                verdict = peak < 0.01 ? "Nothing was heard. Check that the mic is attached and not muted."
                    : peak < 0.1 ? "That was quiet. Raise the microphone level or move the mic closer."
                    : peak > 0.98 ? "That was too loud and distorted. Lower the microphone level." : "That was a good level.";
                if (clean.Any)
                {
                    var chain = new MicChain(clean); int late = chain.DelaySamples;
                    for (int i = 0; i < pcm.Length + late; i++) { float y = chain.Run(i < pcm.Length ? pcm[i] / 32768f : 0); if (i >= late) pcm[i - late] = (short)(y * 32767); }
                }
                Ui(delegate { meter.ScaleX = 0; text.Text = verdict; button.Content = clean.Any ? "Playing the cleaned-up version" : "Playing it back"; });
                if (peak >= 0.01) Sound.Play(to, pcm, 1);
            }, delegate { meter.ScaleX = 0; button.IsEnabled = true; button.Content = "Record and play back"; });
        }

        // ---- Apps and games -----------------------------------------------

        List<AppVolume> apps = new List<AppVolume>();
        readonly List<Slider> appSliders = new List<Slider>();

        void ReadApps()
        {
            try { apps = live ? Mixer.Read() : new List<AppVolume>(); }
            catch (System.Runtime.InteropServices.COMException) { apps = new List<AppVolume>(); }
            var list = Get<StackPanel>("AppList"); list.Children.Clear(); appSliders.Clear();
            foreach (var app in apps)
            {
                var a = app;
                var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var name = new TextBlock { Text = a.Name, Width = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                var value = new TextBlock { Width = 48, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Window.FindResource("Hint") };
                DockPanel.SetDock(value, Dock.Right);
                var s = new Slider { Maximum = 100, SmallChange = 2, LargeChange = 10 };
                AutomationProperties.SetName(s, a.Name + " volume");
                s.ValueChanged += delegate { value.Text = Math.Round(s.Value) + "%"; if (!updating) a.Level = s.Value; };
                row.Children.Add(name); row.Children.Add(value); row.Children.Add(s);
                list.Children.Add(row); appSliders.Add(s);
            }
            ShowAppLevels();
            bool chat = apps.Exists(delegate(AppVolume v) { return v.IsChat; }), game = apps.Exists(delegate(AppVolume v) { return !v.IsChat; });
            Get<Slider>("Balance").IsEnabled = chat && game;
            Get<TextBlock>("BalanceText").Text = chat && game ? "Slide towards what you want to hear more of."
                : "Works when a chat app such as Discord and a game are both playing sound.";
            Get<TextBlock>("AppsHint").Text = apps.Count == 0 ? "Apps appear here when they play sound." : "The same volumes as Windows' own mixer.";
            BuildGames();
        }

        void ShowAppLevels()
        {
            bool was = updating; updating = true;
            for (int i = 0; i < apps.Count; i++) appSliders[i].Value = apps[i].Level;
            updating = was;
        }

        void BuildGames()
        {
            var list = Get<StackPanel>("GameList"); list.Children.Clear();
            foreach (var game in settings.Games)
            {
                var g = game;
                var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(buttons, Dock.Right);
                var format = g.Surround == null ? null : Spatial.Find(g.Surround);
                var sound = new Button { Content = g.Sound ?? "Same sound" }; AutomationProperties.SetName(sound, "Sound for " + g.Exe);
                var surround = new Button { Content = format == null ? "Same surround" : format.Id == Spatial.Off ? "Surround off" : format.Name, Margin = new Thickness(8, 0, 0, 0) };
                AutomationProperties.SetName(surround, "Surround for " + g.Exe);
                var remove = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0) }; AutomationProperties.SetName(remove, "Remove " + g.Exe);
                sound.Click += delegate
                {
                    var m = new ContextMenu(); Item(m, "Same sound", delegate { g.Sound = null; SaveGames(); });
                    foreach (var preset in settings.Presets) { var p = preset; Item(m, p.Name, delegate { WithEq(delegate { g.Sound = p.Name; SaveGames(); }); }); }
                    Open(m, sound);
                };
                surround.Click += delegate
                {
                    var m = new ContextMenu(); Item(m, "Same surround", delegate { g.Surround = null; SaveGames(); });
                    var available = new List<SpatialFormat>();
                    try { if (speaker != null) available = Spatial.Available(speaker.Id); } catch (Exception) { }
                    foreach (var format2 in available) { var f = format2; Item(m, f.Id == Spatial.Off ? "Surround off" : f.Name, delegate { g.Surround = f.Id; SaveGames(); }); }
                    Open(m, surround);
                };
                remove.Click += delegate { settings.Games.Remove(g); SaveGames(); };
                buttons.Children.Add(sound); buttons.Children.Add(surround); buttons.Children.Add(remove);
                row.Children.Add(buttons);
                row.Children.Add(new TextBlock { Text = Mixer.Nice(g.Exe), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                list.Children.Add(row);
            }
        }

        void SaveGames() { SaveSettings(); BuildGames(); Render(); }

        void Item(ContextMenu m, string text, Action act) { var i = new MenuItem { Header = text.Replace("_", "__") }; i.Click += delegate { act(); }; m.Items.Add(i); }

        void Open(ContextMenu m, Button under)
        {
            foreach (object k in new[] { "Raised", "Track", "Ink" }) m.Resources[k] = Window.Resources[k];
            m.Style = (Style)Window.FindResource(typeof(ContextMenu)); m.ItemContainerStyle = (Style)Window.FindResource(typeof(MenuItem));
            m.PlacementTarget = under; m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; m.IsOpen = true;
        }

        void AddGame()
        {
            var m = new ContextMenu();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    if (p.MainWindowHandle == IntPtr.Zero || p.MainWindowTitle == "" || p.Id == Process.GetCurrentProcess().Id) continue;
                    string exe = p.ProcessName;
                    if (exe == "explorer" || exe == "ApplicationFrameHost" || exe == "TextInputHost" || settings.FindGame(exe) != null) continue;
                    Item(m, Mixer.Nice(exe), delegate { AddGame(exe); });
                }
            Item(m, "Choose a game file…", delegate
            {
                var d = new OpenFileDialog { Filter = "Games and apps|*.exe" };
                if (d.ShowDialog(Window) == true) AddGame(Path.GetFileNameWithoutExtension(d.FileName));
            });
            Open(m, Get<Button>("AddGame"));
        }

        void AddGame(string exe)
        {
            if (settings.FindGame(exe) == null) settings.Games.Add(new Game { Exe = exe, Sound = settings.EqAllowed || settings.ShapeOnPc(model) ? "Footsteps" : null });
            SaveGames();
        }

        // ---- Shortcuts ----------------------------------------------------

        Action showKeys;

        void BuildKeys()
        {
            for (int i = 0; i < Shortcut.Names.Length; i++)
            {
                int n = i; var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
                var clear = new Button { Content = "Clear", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; var pick = new Button { MinWidth = 130, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(clear, Dock.Right); DockPanel.SetDock(pick, Dock.Right); row.Children.Add(clear); row.Children.Add(pick);
                AutomationProperties.SetName(clear, "Clear shortcut: " + Shortcut.Names[i]);
                var text = new StackPanel(); text.Children.Add(new TextBlock { Text = Shortcut.Names[i] }); text.Children.Add(new TextBlock { Text = Shortcut.Notes[i], Style = (Style)Window.FindResource("Hint"), TextWrapping = TextWrapping.Wrap });
                row.Children.Add(text); Get<StackPanel>("KeyList").Children.Add(row);
                OnShortcut(pick, clear, Shortcut.Names[i], delegate { return settings.Keys[n]; }, delegate(int k)
                {
                    for (int o = 0; k != 0 && o < settings.Keys.Length; o++) if (settings.Keys[o] == k) settings.Keys[o] = 0; // one job per shortcut
                    settings.Keys[n] = k;
                });
            }
        }

        void OnShortcut(Button b, Button clear, string name, Func<int> get, Action<int> set)
        {
            bool waiting = false;
            Action show = delegate { waiting = false; b.Content = Shortcut.Text(get()); clear.Visibility = Seen(get() != 0); };
            show(); showKeys += show;
            AutomationProperties.SetName(b, "Shortcut: " + name);
            b.Click += delegate { waiting = true; b.Content = "Press the keys"; };
            b.LostKeyboardFocus += delegate { show(); };
            b.PreviewKeyDown += delegate(object o, KeyEventArgs e)
            {
                if (!waiting) return;
                e.Handled = true;
                if (e.Key == Key.Escape) { show(); return; }
                int k = Shortcut.From(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
                if (k == 0) { b.Content = "Add Ctrl or Alt"; return; }
                set(k); SaveSettings(); showKeys();
            };
            clear.Click += delegate { set(0); SaveSettings(); show(); };
        }

        // ---- Help and updates ---------------------------------------------

        void LookForUpdate(bool asked)
        {
            var b = Get<Button>("UpdateNow"); b.IsEnabled = false; Version found = null; bool failed = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { found = Updates.Latest(); }
                catch (System.Net.WebException) { failed = true; } catch (IOException) { failed = true; }
                Ui(delegate
                {
                    b.IsEnabled = true; bool any = !failed && Updates.Newer(found, typeof(MainWindow).Assembly.GetName().Version);
                    if (any) newer = found;
                    if (asked) Get<TextBlock>("UpdateText").Text = failed ? "Couldn't reach GitHub. Try again later." : any ? "Headroom " + found + " is out. The bar at the top takes you there." : "You have the newest version.";
                    Render(); if (asked && any) Get<ScrollViewer>("Scroll").ScrollToTop();
                });
            });
        }

        void CopyReport()
        {
            try { Clipboard.SetText(Headroom.Report.Text(headset.State, live ? HidTransport.Describe() : new List<string>(), Trace.Lines)); Flash("CopyReport", "Copied"); }
            catch (System.Runtime.InteropServices.COMException) { error = "Another app is using the clipboard. Try again."; Render(); }
        }

        // ---- Looks --------------------------------------------------------

        static bool WindowsIsDark()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return v is int && (int)v == 0;
        }

        void Theme(bool dark)
        {
            string[] names = { "Bg", "Panel", "Raised", "Track", "Ink", "Soft", "Accent", "OnAccent", "Knob", "NoticeBg", "Ring" };
            string[] d = { "#0B0B0C", "#161617", "#262628", "#6B6B70", "#FAFAFA", "#A8A8AD", "#DC2626", "#FFFFFF", "#FFFFFF", "#3B0F12", "#FFFFFF" };
            string[] l = { "#F7F7F7", "#FFFFFF", "#EDEBEB", "#8C8585", "#1A1314", "#5F5657", "#C81E1E", "#FFFFFF", "#FFFFFF", "#FBE0E0", "#1A1314" };
            for (int i = 0; i < names.Length; i++)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString((dark ? d : l)[i])); b.Freeze();
                Window.Resources[names[i]] = b;
            }
            Window.SourceInitialized += delegate
            {
                int on = dark ? 1 : 0;
                var w = new WindowInteropHelper(Window).Handle;
                if (DwmSetWindowAttribute(w, 20, ref on, 4) != 0) DwmSetWindowAttribute(w, 19, ref on, 4); // older Windows 10
            };
        }

        void Launch(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception e) { error = "Couldn't open it: " + e.Message; Render(); }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);
    }
}
