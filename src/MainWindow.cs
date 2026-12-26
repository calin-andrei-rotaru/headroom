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
        readonly DispatcherTimer eqTimer = new DispatcherTimer(), audioTimer = new DispatcherTimer(), roomTimer = new DispatcherTimer();
        readonly bool live; // false in tests: leaves Windows audio settings alone
        Endpoint speaker, mic;
        bool updating, fresh, comparing, busy, offerHelper, virtualDevice;
        string error, page = "Home";

        static readonly string[] pages = { "Home", "Sound", "Surround", "Mic", "Apps", "Settings" };

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

        public MainWindow(Headset h, Settings s, bool liveAudio, bool? dark)
        {
            headset = h; settings = s; live = liveAudio;
            using (Stream x = typeof(MainWindow).Assembly.GetManifestResourceStream("MainWindow.xaml")) Window = (Window)XamlReader.Load(x);
            Theme(dark ?? WindowsIsDark());
            BuildBands(); BuildChips(); BuildAutoOff(); BuildRoom();
            foreach (string p in pages) { string name = p; Get<RadioButton>("Nav" + p).Checked += delegate { Show(name); }; }

            foreach (string b in new[] { "Mute", "MicMute" })
                Get<Button>(b).Click += delegate { error = null; headset.SetMicMute(headset.State.MicMuted != true); };
            OnToggle("Sidetone", headset.SetSidetone);
            OnToggle("Prompts", headset.SetPrompts);
            OnToggle("AutoSwitch", delegate(bool on) { settings.AutoSwitch = on; SaveSettings(); });
            OnToggle("Tray", SetTray);
            Get<Button>("Compare").Click += delegate { Compare(!comparing); };
            Get<Button>("Copy").Click += delegate { CopyCode(); };
            Get<Button>("Paste").Click += delegate { PasteCode(); };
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
            if (live) try { virtualDevice = Virtual.Installed; if (!TrayIcon.Running) { Virtual.Release(true); Virtual.Release(false); } } catch (System.Runtime.InteropServices.COMException) { }
            Get<Button>("AddGame").Click += delegate { AddGame(); };
            Get<Button>("GameHelper").Click += delegate { SetTray(true); };
            Get<Slider>("Balance").ValueChanged += delegate { if (!updating) { Mixer.Balance(apps, Get<Slider>("Balance").Value); ShowAppLevels(); } };
            OnShortcut("MuteKey", delegate { return settings.MuteKey; }, delegate(int k) { settings.MuteKey = k; });
            OnShortcut("SoundKey", delegate { return settings.SoundKey; }, delegate(int k) { settings.SoundKey = k; });
            Get<Button>("Save").Click += delegate { SavePreset(); };
            Get<TextBox>("SaveName").KeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Enter) SavePreset(); };
            Get<Button>("Delete").Click += delegate { DeletePreset(); };
            Get<Button>("NoticeButton").Click += delegate { NoticeAction(); };
            Get<Slider>("Volume").ValueChanged += delegate { SetLevel(speaker, "Volume", "VolumeText"); };
            Get<Slider>("MicLevel").ValueChanged += delegate { SetLevel(mic, "MicLevel", "MicText"); };

            eqTimer.Interval = TimeSpan.FromMilliseconds(140);
            eqTimer.Tick += delegate { eqTimer.Stop(); SendEq(); };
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
            Window.Closing += delegate { busy = false; if (roomTimer.IsEnabled) { roomTimer.Stop(); SaveSettings(); } if (comparing) Compare(false); if (eqTimer.IsEnabled) { eqTimer.Stop(); SendEq(); } };
            Get<RadioButton>("NavHome").IsChecked = true;
            ReadAudio();
            headset.Refresh();
        }

        public void Show(string name)
        {
            page = name;
            foreach (string p in pages) Get<StackPanel>(p).Visibility = p == name ? Visibility.Visible : Visibility.Collapsed;
            Get<RadioButton>("Nav" + name).IsChecked = true;
            Get<ScrollViewer>("Scroll").ScrollToTop();
            if (SystemParameters.ClientAreaAnimation)
                Get<StackPanel>(name).BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            if (name == "Apps") ReadApps();
        }

        // The helper can change the sound through a shortcut while this window is open.
        void Reload()
        {
            if (!settings.Outdated) return;
            settings = new Settings(settings.Folder);
            ShowGains(settings.Current ?? new double[10]);
            BuildChips();
        }

        // Windows announces every plug and unplug, so there's no need to keep checking.
        IntPtr Hook(IntPtr w, int msg, IntPtr a, IntPtr b, ref bool handled)
        {
            if (msg == 0x219) { if (!headset.State.Dongle) headset.Refresh(); audioTimer.Stop(); audioTimer.Start(); }
            return IntPtr.Zero;
        }

        void OnToggle(string name, Action<bool> act)
        {
            var c = Get<CheckBox>(name);
            c.Click += delegate { if (updating) return; error = null; act(c.IsChecked == true); };
        }

        // ---- Status -------------------------------------------------------

        void Render()
        {
            updating = true;
            var s = headset.State;
            bool on = s.Linked;
            Get<TextBlock>("Status").Text = on ? "Connected through the dongle" : s.Dongle ? "Headset is off or out of range"
                : speaker != null ? "Connected over Bluetooth" : "Not connected";
            Get<TextBlock>("Battery").Text = s.Battery == null ? "–" : s.Battery + "%";
            Get<TextBlock>("Charging").Text = s.Charging == 1 ? "Charging" : s.Charging == 2 ? "Fully charged" : s.Battery == null ? "Battery" : s.Battery <= 15 ? "Charge soon" : "Battery";
            DrawRing(s.Battery ?? 0);
            Get<TextBlock>("Life").Text = s.Battery == null ? "Settings appear here once the headset is on."
                : "Up to about " + Math.Round(1.2 * s.Battery.Value) + " hours left, based on HyperX's 120-hour rating.";
            foreach (string name in new[] { "Mute", "MicMute" }) RenderMute(Get<Button>(name), s);

            Get<Border>("SoundCard").IsEnabled = on; Get<WrapPanel>("QuickChips").IsEnabled = on;
            Get<StackPanel>("DevicePanel").IsEnabled = on;
            Check("Sidetone", s.Sidetone); Check("Prompts", s.Prompts);
            foreach (var p in autoOff) p.Value.IsChecked = s.AutoOff == p.Key;
            bool helper = live && TrayIcon.StartsWithWindows;
            Get<CheckBox>("Tray").IsChecked = helper;
            Get<StackPanel>("HelperOptions").IsEnabled = helper;
            Get<CheckBox>("AutoSwitch").IsChecked = settings.AutoSwitch;
            Get<Button>("GameHelper").Visibility = Get<TextBlock>("GameHint").Visibility = helper || settings.Games.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            Get<TextBlock>("SoundHint").Text = settings.Current == null
                ? "Pick a sound to start. It's kept on the headset, so your PC does no extra work."
                : "Kept on the headset, so your PC does no extra work.";
            bool audible = speaker != null && (on || !speaker.IsUsb); // the dongle stays listed while the headset is off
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
            Get<Border>("CleanCard").IsEnabled = virtualDevice || !live;
            Get<TextBlock>("CleanHint").Text = live && !virtualDevice ? "Needs the virtual audio device that comes with NGENUITY. NGENUITY itself can stay closed."
                : o.Any && live && !TrayIcon.Running ? "Saved, but the helper is off, so other apps still hear your plain mic."
                : "In Discord and games, choose the Default mic or \"NGENUITY - Microphone\". NGENUITY itself can stay closed.";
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
            b.IsEnabled = s.MicMuted != null;
            b.Content = s.MicMuted == true ? "Microphone is muted. Unmute" : "Mute microphone";
            b.SetResourceReference(Control.BackgroundProperty, s.MicMuted == true ? "Accent" : "Raised");
            b.SetResourceReference(Control.ForegroundProperty, s.MicMuted == true ? "OnAccent" : "Ink");
        }

        void Check(string name, bool? v) { var c = Get<CheckBox>(name); c.IsChecked = v == true; c.IsEnabled = v != null; }

        void RenderNotice(HeadsetState s)
        {
            string text = null, button = null;
            if (error != null) { text = error; button = offerHelper ? "Turn on the helper" : "OK"; }
            else if (!s.Dongle)
            {
                text = speaker != null
                    ? "Bluetooth carries sound only. Plug in the headset's USB dongle to change its settings."
                    : "Plug in the headset's USB dongle and switch the headset on.";
                button = "Check again";
            }
            else if (!s.Linked) { text = "The dongle is plugged in. Switch the headset on, in wireless (2.4 GHz) mode."; button = "Check again"; }
            else if (live && speaker != null && !speaker.IsDefault && !(settings.OwnSurround && UsingOwn()))
            {
                text = "Windows is sending sound to " + Endpoint.DefaultName() + ", not your headset.";
                button = "Use headset";
            }
            Get<Border>("Notice").Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            Get<TextBlock>("NoticeText").Text = text ?? "";
            Get<Button>("NoticeButton").Content = button;
        }

        void NoticeAction()
        {
            if (error != null) { bool turnOn = offerHelper; error = null; offerHelper = false; if (turnOn) SetTray(true); else Render(); return; }
            if (!headset.State.Linked) { headset.Refresh(); return; }
            try { if (speaker != null) Endpoint.MakeDefault(speaker.Id); }
            catch (System.Runtime.InteropServices.COMException) { Launch("ms-settings:sound"); }
            ReadAudio();
        }

        void DrawRing(int percent)
        {
            var ring = Get<System.Windows.Shapes.Path>("Ring");
            if (percent <= 0) { ring.Data = null; return; }
            double a = Math.Min(percent, 99.9) / 100 * 2 * Math.PI, r = 73;
            var f = new PathFigure { StartPoint = new Point(78, 5) };
            f.Segments.Add(new ArcSegment(new Point(78 + r * Math.Sin(a), 78 - r * Math.Cos(a)), new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true));
            ring.Data = new PathGeometry(new[] { f });
        }

        // ---- Equaliser ----------------------------------------------------

        void BuildBands()
        {
            var grid = Get<System.Windows.Controls.Primitives.UniformGrid>("Bands");
            for (int i = 0; i < 10; i++)
            {
                int n = i;
                var g = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
                g.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
                var s = new Slider { Orientation = Orientation.Vertical, Minimum = -Protocol.MaxGain, Maximum = Protocol.MaxGain, Height = 180,
                    SmallChange = 0.5, LargeChange = 1, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4) };
                AutomationProperties.SetName(s, Protocol.BandNames[i] + " hertz");
                s.ValueChanged += delegate
                {
                    gains[n].Text = s.Value.ToString("+0.0;-0.0;0", CultureInfo.CurrentCulture);
                    if (updating) return;
                    settings.Active = null; SelectChip();
                    eqTimer.Stop(); eqTimer.Start();
                };
                s.MouseDoubleClick += delegate { s.Value = 0; };
                var name = new TextBlock { Text = Protocol.BandNames[i], HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
                var p = new StackPanel(); p.Children.Add(g); p.Children.Add(s); p.Children.Add(name);
                grid.Children.Add(p);
                bands[i] = s; gains[i] = g; g.Text = "0";
            }
            ShowGains(settings.Current ?? new double[10]);
        }

        void ShowGains(double[] g)
        {
            bool was = updating; updating = true;
            for (int i = 0; i < 10; i++) bands[i].Value = g[i];
            updating = was;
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
                    var c = Chip(p.Name, where); c.Tag = p.Name;
                    c.Click += delegate { Apply(p); };
                    panel.Children.Add(c);
                }
            }
            SelectChip();
        }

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
            headset.SetEq(p.Gains, null);
            SaveSettings(); SelectChip(); Render();
        }

        void SendEq()
        {
            var g = Gains();
            headset.SetEq(g, fresh && !comparing ? settings.Current : null); // a game sound may have replaced ours
            fresh = true; comparing = false;
            settings.Current = g;
            SaveSettings(); RenderEqButtons();
        }

        void Compare(bool on)
        {
            if (settings.Current == null) return;
            if (eqTimer.IsEnabled) { eqTimer.Stop(); SendEq(); }
            comparing = on;
            headset.SetEq(on ? new double[10] : settings.Current, null);
            RenderEqButtons();
        }

        void CopyCode()
        {
            try { Clipboard.SetText(Settings.Join(Gains())); Flash("Copy", "Copied"); }
            catch (System.Runtime.InteropServices.COMException) { error = "Another app is using the clipboard. Try again."; Render(); }
        }

        void PasteCode()
        {
            double[] g; string text = "";
            try { text = Clipboard.GetText(); } catch (System.Runtime.InteropServices.COMException) { }
            if (!Settings.Parse(text.Trim(), out g)) { error = "That isn't a sound code. It should be ten numbers separated by commas."; Render(); return; }
            error = null; ShowGains(g); settings.Active = null; SelectChip(); SendEq(); Render();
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
            Get<StackPanel>("SaveRow").Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            var del = Get<Button>("Delete");
            del.Visibility = p != null && !p.BuiltIn ? Visibility.Visible : Visibility.Collapsed;
            if (p != null) del.Content = "Delete “" + p.Name + "”";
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

        void SetTray(bool on)
        {
            try { TrayIcon.SetEnabled(on); }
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
                    foreach (var preset in settings.Presets) { var p = preset; Item(m, p.Name, delegate { g.Sound = p.Name; SaveGames(); }); }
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
            if (settings.FindGame(exe) == null) settings.Games.Add(new Game { Exe = exe, Sound = "Footsteps" });
            SaveGames();
        }

        // ---- Shortcuts ----------------------------------------------------

        void OnShortcut(string name, Func<int> get, Action<int> set)
        {
            var b = Get<Button>(name); bool waiting = false;
            Action show = delegate { waiting = false; b.Content = Shortcut.Text(get()); };
            show();
            AutomationProperties.SetName(b, name == "MuteKey" ? "Shortcut to mute the microphone" : "Shortcut for the next sound");
            b.Click += delegate { waiting = true; b.Content = "Press the keys"; };
            b.LostKeyboardFocus += delegate { show(); };
            b.PreviewKeyDown += delegate(object o, KeyEventArgs e)
            {
                if (!waiting) return;
                e.Handled = true;
                if (e.Key == Key.Escape) { show(); return; }
                int k = Shortcut.From(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
                if (k == 0) { b.Content = "Add Ctrl or Alt"; return; }
                set(k); SaveSettings(); show();
            };
            Get<Button>(name + "Clear").Click += delegate { set(0); SaveSettings(); show(); };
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
                DwmSetWindowAttribute(new WindowInteropHelper(Window).Handle, 20, ref on, 4);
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
