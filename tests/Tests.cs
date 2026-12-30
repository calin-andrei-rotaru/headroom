using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: System.Reflection.AssemblyVersion("0.17.1.0")] // shown in the pictures
namespace Headroom
{
    // Answers like the real dongle.
    sealed class FakeHeadset : ITransport
    {
        public readonly List<byte[]> Written = new List<byte[]>();
        public bool On = true, Ignore, Closed, Silent;
        public byte Battery = 78, Charging = 0, Mic = 0, Side = 1, SideLevel = 2, Prompts = 1; public int Off = 1200;
        readonly BlockingCollection<byte[]> outbox = new BlockingCollection<byte[]>();

        public void Write(byte[] p)
        {
            lock (Written) Written.Add(p);
            byte op = p[5];
            if (p[3] == 0)
            {
                if (Ignore) return;
                if (op == 0x01) Mic = p[6]; if (op == 0x0D) Side = p[6]; if (op == 0x44) SideLevel = p[6]; if (op == 0x0B) Prompts = p[6];
                if (op == 0x4A) Off = p[6] << 8 | p[7];
                return;
            }
            if (Silent && op != 0x02) return; // the dongle answers for itself, the headset doesn't
            var r = (byte[])p.Clone();
            if (op == 0x02) r[6] = (byte)(On ? 2 : 1);
            else if (!On) r[6] = 0xFF;
            else if (op == 0x06) r[6] = Battery;
            else if (op == 0x48) r[6] = Charging;
            else if (op == 0x04) r[6] = Mic;
            else if (op == 0x16) r[6] = Side;
            else if (op == 0x45) r[6] = SideLevel;
            else if (op == 0x14) r[6] = Prompts;
            else if (op == 0x4B) { r[6] = (byte)(Off >> 8); r[7] = (byte)Off; }
            outbox.Add(r);
        }
        public void Event(byte type, byte v) { var e = new byte[64]; e[0] = 0x0D; e[1] = 2; e[2] = 3; e[4] = type; e[5] = v; outbox.Add(e); }
        public byte[] Read() { return outbox.Take(); }
        public Model Model { get { return Model.All[0]; } }
        public void Dispose() { if (!Closed) { Closed = true; outbox.CompleteAdding(); } }
    }

    // Any other model: answers from a table of request -> reply, and remembers what it was told.
    sealed class FakeModel : ITransport
    {
        public Model Model { get; private set; } public Headset Handle;
        public readonly List<string> Written = new List<string>();
        readonly Dictionary<string, string> answers = new Dictionary<string, string>(); readonly int show;
        readonly BlockingCollection<byte[]> outbox = new BlockingCollection<byte[]>();
        // Each pair is the start of a request and the full reply, in hex.
        public FakeModel(Model m, int bytes, params string[] pairs) { Model = m; show = bytes; for (int i = 0; i < pairs.Length; i += 2) answers[pairs[i]] = pairs[i + 1]; }
        public void Answer(string request, string reply) { lock (answers) answers[request] = reply; }
        public void Write(byte[] p)
        {
            string key = BitConverter.ToString(p, 0, show).Replace("-", " "); lock (Written) Written.Add(key);
            string a; lock (answers) if (answers.TryGetValue(key, out a)) Say(a);
        }
        public void Say(string hex) { var b = new byte[64]; string[] f = hex.Split(' '); for (int i = 0; i < f.Length; i++) b[i] = Convert.ToByte(f[i], 16); outbox.Add(b); }
        public byte[] Read() { return outbox.Take(); }
        public void Dispose() { outbox.CompleteAdding(); }
    }

    static class Tests
    {
        static int failed, passed;
        static void Is(object want, object got, string what)
        {
            if (Equals(want, got)) { passed++; return; }
            failed++; Console.WriteLine("FAIL " + what + ": wanted " + want + ", got " + got);
        }
        static string Hex(byte[] p, int n) { return BitConverter.ToString(p, 0, n).Replace("-", " "); }
        static bool Until(Func<bool> f) { for (int i = 0; i < 300; i++) { if (f()) return true; Thread.Sleep(10); } return false; }

        [STAThread]
        static int Main(string[] a)
        {
            if (a.Length > 0 && a[0] == "status") return Status();
            if (a.Length > 0 && a[0] == "live") return Live();
            if (a.Length > 0 && a[0] == "leaks") return Leaks();
            if (a.Length > 0 && a[0] == "mute") return RealMute();
            if (a.Length > 0 && a[0] == "keys") return RealKeys();
            if (a.Length > 0 && a[0] == "voice") return RealVoice();
            if (a.Length > 1 && a[0] == "light") return LightTest(a[1]);
            if (a.Length > 0 && a[0] == "dts") return Dts();
            if (a.Length > 0 && a[0] == "audio") return Audio();
            if (a.Length > 0 && a[0] == "eq") return Eq();
            if (a.Length > 0 && a[0] == "hold") return Hold();
            if (a.Length > 0 && a[0] == "periods") return Periods();
            if (a.Length > 0 && a[0] == "blocks") return Blocks();
            if (a.Length > 0 && a[0] == "cable") return CableTone();
            if (a.Length > 0 && a[0] == "crash") return Crash();
            if (a.Length > 0 && a[0] == "phase") return a.Length > 1 && a[1] == "quick" ? Phase(4, new[] { 0, 2 }) : a.Length > 1 ? Phase(24, new[] { 0, 2 }) : Phase(3, new[] { 0, 1, 2, 0, 1, 2, 0, 1, 2 }); if (a.Length > 0 && a[0] == "arrive") return Arrive(); if (a.Length > 0 && a[0] == "opening") return Opening(); if (a.Length > 0 && a[0] == "ends") return Ends(); if (a.Length > 0 && a[0] == "through") return Through();
            if (a.Length > 0 && a[0] == "handover") return Handover();
            if (a.Length > 0 && a[0] == "delay") return DelayTest(a);
            if (a.Length > 0 && a[0] == "engine") { if (a.Length > 1) micOnly = true; return EngineTest(); }
            string dir = Path.Combine(Path.GetTempPath(), "headroom-test-" + Guid.NewGuid().ToString("N"));
            if (a.Length > 1 && a[0] == "shots") { Shots(a[1], dir); Console.WriteLine(passed + " passed, " + failed + " failed"); return failed; }
            try { Packets(); Device(); Quiet(); Models(); Devices(); Equaliser(); Surround(); Presets(dir); Mute(dir); StartUp(dir); Safety(dir); Photos(dir); Games(dir); if (a.Length > 0) Shots(a[0], dir); }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        static void Packets()
        {
            Is("0C 02 03 01 00 06 00", Hex(Protocol.Get(0x06), 7), "battery request");
            Is("0C 02 03 00 00 0D 01", Hex(Protocol.Set(0x0D, 1), 7), "sidetone on");
            Is("0C 02 03 00 00 4A 04 B0", Hex(Protocol.AutoOff(1200), 8), "20 minutes");
            Is("0C 02 03 00 00 5F 03 02 58 00", Hex(Protocol.EqBand(3, 6, false), 10), "+6 dB");
            Is("0C 02 03 00 00 5F 09 FF 06 01", Hex(Protocol.EqBand(9, -2.5, true), 10), "-2.5 dB, last band");
            Is("03 20", Hex(Protocol.EqBand(0, 40, false), 9).Substring(21), "gain is limited to 8 dB");
            Is(64, Protocol.Get(6).Length, "packet length");
            bool threw = false; try { Protocol.AutoOff(45); } catch (ArgumentOutOfRangeException) { threw = true; }
            Is(true, threw, "odd timer values are refused");
        }

        static void Device()
        {
            var f = new FakeHeadset(); bool plugged = true; string fail = null;
            var h = new Headset(delegate { return plugged ? f : null; });
            h.Failed += delegate(string m) { fail = m; };
            h.Refresh();
            Is(true, Until(delegate { return h.State.AutoOff != null; }), "reads everything");
            var s = h.State;
            Is(78, s.Battery, "battery"); Is(false, s.MicMuted, "mic"); Is(true, s.Sidetone, "sidetone"); Is(1200, s.AutoOff, "timer");
            lock (f.Written) Is(false, f.Written.Exists(delegate(byte[] p) { return p[3] == 0; }), "connecting changes nothing");
            h.SetMicMute(true); Is(true, Until(delegate { return h.State.MicMuted == true; }), "mute"); Is((byte)1, f.Mic, "mute reached headset");
            Is(2, s.SideLevel, "own voice loudness"); foreach (int v in new[] { -1, -6, 6 }) { int want = v; h.SetSideLevel(want); Is(true, Until(delegate { return h.State.SideLevel == want; }), "own voice at " + want + " dB"); Is((byte)(sbyte)want, f.SideLevel, "loudness reached headset"); }
            h.SetAutoOff(0); Is(true, Until(delegate { return h.State.AutoOff == 0; }), "never switch off");
            f.Event(3, 0); Is(true, Until(delegate { return h.State.MicMuted == false; }), "button on the headset");
            f.Event(1, 14); Is(true, Until(delegate { return h.State.Battery == 14; }), "battery event");
            lock (f.Written) f.Written.Clear();
            var g = new double[10]; g[2] = 3;
            h.SetEq(g, new double[10]); Is(true, Until(delegate { lock (f.Written) return f.Written.Count == 1; }), "one slider sends one packet");
            h.SetEq(g, null); Is(true, Until(delegate { lock (f.Written) return f.Written.Count == 11; }), "a preset sends ten");
            lock (f.Written) Is((byte)1, f.Written[10][9], "last band is marked");
            f.Ignore = true; h.SetPrompts(false); Is(true, Until(delegate { return fail != null; }), "refused change is reported");
            f.Ignore = false; f.Event(12, 0); Is(true, Until(delegate { return !h.State.Linked && h.State.Dongle; }), "headset off");
            fail = null; h.SetSidetone(false); Is(true, Until(delegate { return fail != null; }), "no silent failure when off");
            f.Event(12, 1); Is(true, Until(delegate { return h.State.Linked && h.State.Battery == 78; }), "headset back on");
            plugged = false; f.Dispose(); Is(true, Until(delegate { return !h.State.Dongle; }), "unplugged");
            f = new FakeHeadset(); plugged = true; h.Refresh(); Is(true, Until(delegate { return h.State.Battery == 78; }), "plugged back in");
            h.Dispose();
        }

        // The dongle is connected, but the headset stays silent for a while after it's switched on.
        static void Quiet()
        {
            var f = new FakeHeadset { Silent = true }; int raised = 0; var h = new Headset(delegate { return f; }); h.Changed += delegate { raised++; }; h.Refresh();
            Is(true, Until(delegate { return raised > 0; }), "a silent headset doesn't hold things up"); var s = h.State;
            Is(true, s.Linked && s.Quiet && s.Battery == null, "connected without an answer"); Is(10, s.PollSeconds, "so it's asked again soon");
            f.Silent = false; h.RefreshBattery(); Is(true, Until(delegate { return h.State.AutoOff != null; }), "everything is read once it answers"); s = h.State;
            Is(78, s.Battery, "battery after the wait"); Is(false, s.Quiet, "answering"); Is(300, s.PollSeconds, "back to asking now and then"); h.Dispose();
        }

        static void Models()
        {
            Is("Cloud III S", Headroom.Model.From(@"\\?\hid#vid_03f0&pid_06be&mi_03#8").Name, "model from path"); Is(null, Headroom.Model.From(@"\\?\hid#vid_046d&pid_0ab5"), "other makes aren't touched");
            var ids = new HashSet<int>(); foreach (var m in Headroom.Model.All) foreach (int id in m.Ids) Is(true, ids.Add(id), "one model per id " + id.ToString("X8"));
            foreach (var m in Headroom.Model.All) { Is(!m.Wired, m.Ask(Topic.Battery) != null, m.Name + " has a battery"); if (!m.Tested) Is(false, m.HasEq, "no unproven equaliser commands"); }

            Model three = Headroom.Model.From("vid_03f0&pid_05b7"), two = Headroom.Model.From("vid_03f0&pid_0696"), old = Headroom.Model.From("vid_0951&pid_1718"), alpha = Headroom.Model.From("vid_03f0&pid_098d"), alpha2 = Headroom.Model.From("vid_03f0&pid_08be"), flight = Headroom.Model.From("vid_0951&pid_16c4");
            // Cloud III Wireless
            var f = new FakeModel(three, 3, "66 82 00", "66 82 01", "66 89 00", "66 89 01 00 3C", "66 8A 00", "66 8A 01", "66 86 00", "66 86 00", "66 84 00", "66 84 01", "66 85 00", "66 85 14", "66 88 00", "66 88 03");
            Family(f, "Cloud III Wireless", 60, 1, 1200, true);
            f.Answer("66 86 00", "66 86 01"); f.Handle.SetMicMute(true); Is(true, Until(delegate { return f.Handle.State.MicMuted == true; }), "mute reads back"); lock (f.Written) Is(true, f.Written.Contains("66 03 01"), "mute command");
            Is(3, f.Handle.State.SideLevel, "own voice loudness"); f.Answer("66 88 00", "66 88 05"); f.Handle.SetSideLevel(9); Thread.Sleep(300); lock (f.Written) Is(true, f.Written.Contains("66 05 05"), "loudness stays in range"); Is(null, Headroom.Model.From("vid_03f0&pid_0995").Set(Topic.SideLevel, 1), "not sent to a Cloud II Core");
            f.Say("66 0D 01 00 19"); Is(true, Until(delegate { return f.Handle.State.Battery == 25; }), "battery event"); f.Say("66 0B 00"); Is(true, Until(delegate { return !f.Handle.State.Linked && f.Handle.State.Dongle; }), "switched off"); f.Handle.Dispose();
            // Cloud II Wireless, HP and Kingston versions
            f = new FakeModel(two, 5, "06 FF BB 01 00", "06 FF BB 01 01", "06 FF BB 02 00", "06 FF BB 02 00 0F A0 5A", "06 FF BB 03 00", "06 FF BB 03 00", "06 FF BB 05 00", "06 FF BB 05 01", "06 FF BB 06 00", "06 FF BB 06 00", "06 FF BB 07 00", "06 FF BB 07 0A");
            Family(f, "Cloud II Wireless", 90, 0, 600, false); f.Answer("06 FF BB 07 00", "06 FF BB 07 1E"); f.Handle.SetAutoOff(1800); Is(true, Until(delegate { return f.Handle.State.AutoOff == 1800; }), "timer reads back"); lock (f.Written) Is(true, f.Written.Contains("06 FF BB 22 1E"), "timer in minutes"); f.Handle.Dispose();
            const string k = "06 00 02 00 9A 00 00 68 4A 8E 0A 00 00 00 BB ";
            const string ask = "06 00 00 00 FF 00 00 68 4A 8E 00 00 00 00 00 00 00";
            f = new FakeModel(old, 17, k + "02 00", "0B 00 BB 02 00 0F 00 2D", k + "03 00", "0B 00 BB 03 01", k + "1A 00", "0B 00 BB 1A 14", ask, "0A 00 00 03 10");
            Family(f, "Cloud II Wireless", 45, 1, 1200, true); f.Answer(ask, "0A 00 00 03 02"); f.Handle.SetSidetone(false); Is(true, Until(delegate { return f.Handle.State.Sidetone == false && f.Handle.State.MicMuted == true; }), "own voice off, mute seen"); lock (f.Written) Is(true, f.Written.Contains(k + "19 00"), "own voice command"); Is(false, Headroom.Model.From("vid_0951&pid_16ea").Can(Topic.Sidetone), "not sent to a Cloud Flight S"); Is(false, old.Can(Topic.Mute), "no mute command on this one"); f.Say("0B 00 BB 08 01"); Is(true, Until(delegate { return f.Handle.State.MicMuted == true; }), "its mute button is noticed"); f.Handle.Dispose();
            f = new FakeModel(alpha, 4, "21 BB 03 00", "21 BB 03 02", "21 BB 0B 00", "21 BB 0B 62", "21 BB 0C 00", "21 BB 0C 00", "21 BB 0A 00", "21 BB 0A 00", "21 BB 05 00", "21 BB 05 01", "21 BB 09 00", "21 BB 09 01", "21 BB 07 00", "21 BB 07 1E");
            Family(f, "Cloud Alpha Wireless", 98, 0, 1800, true); Is(true, f.Handle.State.Prompts, "voice prompts"); f.Say("21 BB 24 01"); Is(true, Until(delegate { return !f.Handle.State.Linked; }), "switched off"); f.Handle.Dispose();
            f = new FakeModel(alpha2, 2, "52 01", "53 01 01", "50 02", "51 02 47 01"); Family(f, "Cloud Alpha 2 Wireless", 71, 1, null, null); Is(false, alpha2.Can(Topic.AutoOff), "nothing is written to it"); f.Handle.Dispose();
            f = new FakeModel(flight, 3, "21 FF 05", "21 FF 05 0E D8"); Family(f, "Cloud Flight", 55, 0, null, null); f.Handle.Dispose(); // 3800 mV
            // Cloud III on a cable: a new one has no loudness yet
            var cable = Headroom.Model.From("vid_03f0&pid_089d"); f = new FakeModel(cable, 3, "20 06 00", "20 06 00", "20 05 00", "20 05 00"); var wired = new Headset(delegate { return f; }); wired.Refresh();
            Is(true, Until(delegate { return wired.State.Sidetone == false; }), "wired is read"); Is(true, wired.State.Linked, "wired counts as on"); Is(null, wired.State.Battery, "no battery"); Is(null, wired.State.SideLevel, "no loudness yet"); Thread.Sleep(50); lock (f.Written) Is(2, f.Written.Count, "wired isn't asked for more than it has");
            f.Answer("20 05 00", "20 05 F0"); f.Answer("20 06 00", "20 06 01"); wired.SetSidetone(true); Is(true, Until(delegate { return wired.State.Sidetone == true && wired.State.SideLevel == -16; }), "own voice on, at a usual loudness"); lock (f.Written) Is(true, f.Written.Contains("20 85 F0") && f.Written.Contains("20 86 01"), "wired commands"); wired.RefreshBattery(); Thread.Sleep(100); Is(true, wired.State.Linked, "still on after a battery check"); wired.Dispose();
            f = new FakeModel(flight, 3); var off = new Headset(delegate { return f; }); off.Refresh(); Is(true, Until(delegate { return off.State.Dongle; }), "dongle without an answer"); Thread.Sleep(1300); Is(false, off.State.Linked, "counts as switched off"); off.Dispose();
        }

        static void Family(FakeModel f, string name, int battery, int charging, int? timer, bool? sidetone)
        {
            var h = f.Handle = new Headset(delegate { return f; }); h.Refresh(); int last = -1;
            Is(true, Until(delegate { int n; lock (f.Written) n = f.Written.Count; bool still = n == last && n > 0 && h.State.Battery != null; last = n; if (!still) Thread.Sleep(60); return still; }), name + " is read");
            var s = h.State; Is(name, s.Model.Name, "name"); Is(true, s.Linked, name + " linked"); Is(battery, s.Battery, name + " battery"); Is(charging, s.Charging, name + " charging"); Is(timer, s.AutoOff, name + " timer"); Is(sidetone, s.Sidetone, name + " sidetone");
            lock (f.Written) foreach (string w in f.Written) foreach (Topic t in Enum.GetValues(typeof(Topic))) { if (t == Topic.None) continue; byte[] set = f.Model.Set(t, 1); if (set != null) Is(false, w == BitConverter.ToString(set, 0, w.Split(' ').Length).Replace("-", " "), name + " isn't changed by connecting"); }
        }

        static void Devices()
        {
            Is(3, Endpoint.Score("Headphones (HyperX Cloud III S Wireless)", @"{1}.USB\VID_03F0&PID_02CC&MI_00\7"), "known dongle"); Is(2, Endpoint.Score("Headphones (HyperX Cloud III S)", @"{1}.BTHENUM\X"), "Bluetooth"); Is(2, Endpoint.Score("Speakers (HyperX Cloud Alpha S)", @"USB\VID_0951&PID_16ED"), "wired HyperX");
            Is(0, Endpoint.Score("Microphone (HyperX QuadCast S)", @"USB\VID_03F0&PID_0F8B"), "a desk mic isn't a headset"); Is(0, Endpoint.Score("NGENUITY - Chat (HyperX Virtual Audio Device)", ""), "virtual device"); Is(0, Endpoint.Score("Speakers (Realtek)", ""), "speakers");
            Is(0, Endpoint.Score("CABLE Output (VB-Audio Virtual Cable)", ""), "virtual cable"); Is(true, Virtual.Is("CABLE Output (VB-Audio Virtual Cable)") && !Virtual.Is("Cable headset"), "cable by name");
            Is("Arctis 7", new Endpoint { Name = "Headphones (Arctis 7)" }.Short, "short name"); Is("Cloud", new Endpoint { Name = "Cloud" }.Short, "short name without brackets");
        }

        static double Level(PcEq e, double hz, double size = 0.1) { var x = new float[8]; var y = new float[8]; double sum = 0; for (int i = 0; i < 48000; i++) { x[0] = (float)(size * Math.Sin(2 * Math.PI * hz * i / 48000)); e.Run(x, 0, y, 8); if (i >= 24000) sum += y[0] * y[0]; } return 10 * Math.Log10(sum / 24000 / (size * size / 2)); }
        static void Equaliser()
        {
            var tone = Sine(440.8, 1, 1, -1); Is(0, Breaks(tone, 440), "a slightly bent tone counts as whole"); Array.Clear(tone, 20000, 200); Is(true, Breaks(tone, 440) >= 1, "a 4 ms gap is noticed");
            var g = new double[10]; g[5] = 6; g[8] = -6; var e = new PcEq(g); // 1 kHz up, 8 kHz down; everything sits 6 dB lower to leave room
            double mid = Level(e, 1000), high = Level(e, 8000), low = Level(e, 60);
            Is(true, Math.Abs(mid) < 0.5 && Math.Abs(high + 12) < 0.5 && Math.Abs(low + 6) < 0.5, "PC equaliser curve (" + mid.ToString("0.0") + ", " + high.ToString("0.0") + ", " + low.ToString("0.0") + " dB)");
            var loud = new double[10]; for (int i = 0; i < 10; i++) loud[i] = 8; e.Set(loud); var x = new float[8]; var y = new float[8]; float peak = 0; var r = new Random(2);
            for (int i = 0; i < 48000; i++) { for (int c = 0; c < 8; c++) x[c] = (float)(r.NextDouble() * 2 - 1); e.Run(x, 0, y, 8); foreach (float v in y) peak = Math.Max(peak, Math.Abs(v)); } Is(true, peak <= 0.971f, "PC equaliser never clips");
            foreach (var p in new Settings(Path.Combine(Path.GetTempPath(), "headroom-none")).Presets)
            {
                if (!p.BuiltIn) continue; double worst = 0;
                foreach (double hz in new double[] { 32, 63, 125, 1000, 2000, 4000 }) worst = Math.Max(worst, Math.Abs(Level(new PcEq(p.Gains), hz, 0.95) - Level(new PcEq(p.Gains), hz)));
                Is(true, worst < 0.1, p.Name + " sounds the same loud as quiet (" + worst.ToString("0.0") + " dB)");
            }
        }

        static void Safety(string dir)
        {
            string noteDir = Path.Combine(dir, "note"), note = Path.Combine(noteDir, "cable.txt"); Directory.CreateDirectory(noteDir);
            Is(false, Cable.Waiting(noteDir), "no restart is asked for before setup"); File.WriteAllText(note, "");
            if (!Virtual.HasCable) Is(true, Cable.Waiting(noteDir), "a restart is asked for after setup");
            File.SetLastWriteTimeUtc(note, DateTime.UtcNow.AddYears(-1)); Is(false, Cable.Waiting(noteDir), "a failed setup is offered again after a restart"); Directory.Delete(noteDir, true);
            Is(true, Pipe.Loses(36000, 1000), "a device that loses sound is noticed"); Is(false, Pipe.Loses(47500, 1000), "a healthy one isn't");
            var held = new List<FileStream>(); string box = Path.Combine(dir, "cable"); Cable.Unpack(box, held); string setup = Path.Combine(box, "VBCABLE_Setup_x64.exe");
            Is(31, held.Count, "VB-CABLE is unpacked whole"); Is(true, Cable.Signed(setup) && Cable.Signed(Path.Combine(box, "VBCABLE_Setup.exe")), "its installers are signed"); Is(false, Cable.Signed(System.Reflection.Assembly.GetEntryAssembly().Location), "an unsigned file is noticed");
            bool swapped = true; try { File.WriteAllText(setup, "x"); } catch (IOException) { swapped = false; } Is(false, swapped, "nobody can swap the installer"); foreach (var f in held) f.Dispose();
            var cut = File.ReadAllBytes(setup); cut[5000] ^= 1; File.WriteAllBytes(setup, cut); Is(false, Cable.Signed(setup), "a changed installer is refused"); Directory.Delete(box, true);
            var s = new Settings(Path.Combine(dir, "eq")); Model cloud = Headroom.Model.All[0], other = Headroom.Model.All[1];
            Is(false, s.EqAllowed, "a new user is asked first"); Is(false, s.ShapeOnPc(cloud), "headset shapes its own sound"); Is(true, s.ShapeOnPc(other), "others use the PC"); Is(true, s.ShapeOnPc(null), "so do other brands");
            Is(null, s.PcCurve(other), "nothing chosen, nothing applied"); s.Current = new double[10]; Is(null, s.PcCurve(other), "flat needs no work"); s.Current[2] = 3; Is(s.Current, s.PcCurve(other), "a curve is applied"); s.EqOff = true; Is(null, s.PcCurve(other), "comparing plays flat");
            s.EqOnPc = true; s.EqOff = false; s.Output = "{0.0.0}.{abc}"; s.Microphone = "{0.0.1}.{def}"; s.Save(); var r = new Settings(s.Folder); Is(true, r.EqOnPc && !r.EqOff && r.EqAllowed, "choices are kept"); Is("{0.0.0}.{abc}{0.0.1}.{def}", r.Output + r.Microphone, "picked devices are kept");
            var js = new System.Web.Script.Serialization.JavaScriptSerializer(); var bands = new List<string>(); for (int i = 0; i < 10; i++) bands.Add("{\"Gain\":" + i + ",\"Frequency\":" + (32 << i) + "}");
            string one = "{\"Guid\":\"A\",\"Name\":\"Gaming\",\"BandsCollection\":[[" + string.Join(",", bands) + "]]}";
            var found = Ngenuity.Selected(js.DeserializeObject("{\"P\":[" + one + "],\"C\":{\"SelectedOutputEqualizerPresetGuid\":\"A\"}}")); Is("Gaming", found == null ? null : found.Name, "NGENUITY's selected sound is found"); Is(9.0, found.Gains[9], "with its curve");
            Is(null, Ngenuity.Selected(js.DeserializeObject("{\"P\":[" + one + "]}")), "nothing selected");
            File.WriteAllText(Path.Combine(s.Folder, "speakers.txt"), ""); File.WriteAllText(Path.Combine(s.Folder, "mine.txt"), "keep"); Removal.DeleteFiles(s.Folder); Is(1, Directory.GetFiles(s.Folder).Length, "removal leaves files it didn't make"); File.Delete(Path.Combine(s.Folder, "mine.txt")); s.Save(); Removal.DeleteFiles(s.Folder); Is(false, Directory.Exists(s.Folder), "removal leaves nothing of its own");
        }

        static void Helping(string dir)
        {
            string old = Path.Combine(dir, "older"); Directory.CreateDirectory(old); File.WriteAllText(Path.Combine(old, "settings.txt"), "keys|196685|5\r\n"); var s = new Settings(old);
            Is(196685, s.Keys[0], "an older version's shortcut"); Is(5, s.Keys[1], "and its second one"); Is(0, s.Keys[2], "new ones start empty"); Is(false, s.CheckUpdates, "no update checks unless asked"); Is(Shortcut.Names.Length, Shortcut.Notes.Length, "every shortcut is explained");
            var mine = new Version(0, 14, 0, 0); Is(true, Updates.Newer(Updates.Read("{\"tag_name\": \"v0.15.0\"}"), mine), "newer"); Is(false, Updates.Newer(new Version(0, 14, 0), mine), "same"); Is(false, Updates.Newer(new Version(0, 9, 0), mine), "older"); Is(null, Updates.Read("{\"tag_name\":\"v1.0.0&calc\"}"), "odd names are refused");
            for (int i = 0; i < 200; i++) Trace.Add(i % 2 == 0, new byte[] { 0x0C, (byte)i, 0, 0 }); Is(150, Trace.Lines.Length, "messages don't pile up"); Is(true, Trace.Lines[149].EndsWith("< 0C C7"), "message as hex");
            string t = Report.Text(new HeadsetState(), new List<string>(), new string[0]); Is(true, t.Contains("none recognised") && !t.Contains(Environment.UserName) && !t.Contains(Environment.MachineName), "report has no names in it");
        }

        static void Surround()
        {
            foreach (int pair in new[] { 0, 4, 6 }) // left and right speakers must mirror each other
            {
                var a = new Virtualizer(0.5, 0.4); var b = new Virtualizer(0.5, 0.4); double diff = 0, near = 0, far = 0; int firstNear = -1, firstFar = -1;
                for (int i = 0; i < 4000; i++)
                {
                    var x = new float[8]; var z = new float[8]; if (i == 0) { x[pair] = 0.5f; z[pair + 1] = 0.5f; }
                    float l, r, l2, r2; a.Run(x, 0, out l, out r); b.Run(z, 0, out l2, out r2);
                    if (i < 300) diff = Math.Max(diff, Math.Abs(l - r2) + Math.Abs(r - l2));
                    near += l * l; far += r * r; if (firstNear < 0 && Math.Abs(l) > 1e-3) firstNear = i; if (firstFar < 0 && Math.Abs(r) > 1e-3) firstFar = i;
                }
                Is(true, diff < 1e-5, "left and right mirror, speaker " + pair); Is(true, near > far, "nearer ear is louder, speaker " + pair);
                Is(true, firstFar - firstNear >= 8 && firstFar - firstNear <= 36, "nearer ear hears first, speaker " + pair + " (" + (firstFar - firstNear) + " samples)");
            }
            var loud = new Virtualizer(1, 1); var full = new float[8]; float peak = 0; var rnd = new Random(1);
            for (int i = 0; i < 48000; i++) { for (int c = 0; c < 8; c++) full[c] = (float)(rnd.NextDouble() * 2 - 1); float l, r; loud.Run(full, 0, out l, out r); peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r))); }
            Is(true, peak <= 0.971f, "never clips");
            // Two clocks 0.1% apart, for five simulated minutes
            var bridge = new ClockBridge(1, 720); var one = new float[1]; var block = new float[480]; double owed = 0;
            for (int i = 0; i < 30000; i++) { owed += 480 * 1.001; while (owed >= 1) { owed--; bridge.Write(one); } bridge.Read(block, 480); }
            Is(0, bridge.Dropouts, "clock differences are absorbed");
        }

        static void Photos(string dir)
        {
            string old = Pictures.Folder, box = Path.Combine(dir, "photos"), colours = Path.Combine(box, @"Assets\Devices\Cloud3SWireless"); Directory.CreateDirectory(colours); Pictures.Folder = box;
            Is(null, Pictures.Pick("Cloud III S", null), "no photo: the drawing");
            string red = Path.Combine(colours, "Cloud3SWirelessRed.png"), white = Path.Combine(colours, "Cloud3SWirelessWhite.png"), own = Path.Combine(box, "own.png");
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[64], 16))); using (var o = File.Create(red)) png.Save(o);
            File.Copy(red, white); File.Copy(red, own);
            Is(2, Pictures.Of("Cloud III S").Count, "only colours that exist are offered"); Is(red, Pictures.Pick("Cloud III S", null), "a photo by itself"); Is(white, Pictures.Pick("Cloud III S", "White"), "your colour");
            Is(red, Pictures.Pick("Cloud III S", "Pink"), "a colour this headset lacks"); Is(own, Pictures.Pick("Cloud III S", own), "your own picture"); Is(red, Pictures.Pick("Cloud III S", own + "x"), "your own picture is gone");
            Is(null, Pictures.Pick("Cloud III S", Pictures.Drawing), "the drawing by choice"); Is(null, Pictures.Pick(null, "White"), "no headset"); Is(null, Pictures.Pick("Cloud Alpha 2 Wireless", null), "a model without a photo");
            Is(true, Pictures.Load(red) != null, "a photo opens"); File.WriteAllText(own, "x"); Is(null, Pictures.Load(own), "a file that isn't a picture"); File.Delete(own); Is(false, File.Exists(own), "it isn't left open");
            var s = new Settings(box) { Picture = own }; s.Save(); Is(own, new Settings(box).Picture, "the picture is kept"); Pictures.Folder = old;
        }

        static void Presets(string dir)
        {
            var s = new Settings(dir);
            foreach (string name in new[] { "Cloud III S Full", "Cloud III S Deep bass", "Cloud III S Clear" })
            {
                var p = s.Find(name); Is(true, p != null && p.BuiltIn && p.Gains.Length == 10, name + " is built in"); if (p == null) continue;
                Is(true, p.Gains[0] > 0 && p.Gains[1] > 0 && p.Gains[3] <= 0 && p.Gains[7] > 0 && p.Gains[8] < 0, name + " lifts bass and voices, not boom or hiss");
            }
            Is(null, s.Add(new Preset("flat", false, new double[10])), "built-in names are protected");
            Is(null, s.Add(new Preset("  ", false, new double[10])), "blank name");
            Is("a b", s.Add(new Preset("a|b", false, 1, 2, 3, 4, 5, -6, 7, 8, 0.25, 0)).Name, "separator is cleaned");
            s.Active = "a b"; s.Current = new double[10]; s.Save(); s.Save();
            var r = new Settings(dir);
            Is("a b", r.Active, "active is kept"); Is(-6.0, r.Find("a b").Gains[5], "gain is kept"); Is(0.25, r.Find("a b").Gains[8], "decimals are kept");
            r.AutoSwitch = true; r.OwnSurround = true; r.Width = 0.8; r.Mic.Noise = 2; r.Mic.Sharp = true; r.Keys[0] = 3 << 16 | 0x4D; r.Keys[6] = 0x77; r.CheckUpdates = true; r.Games.Add(new Game { Exe = "game", Sound = "Footsteps" }); r.Save();
            r = new Settings(dir);
            Is(true, r.AutoSwitch, "auto switch is kept"); Is("2,0010", r.Mic.Save(), "mic clean-up is kept"); Is(true, r.OwnSurround && r.Width == 0.8, "room is kept"); Is("Ctrl + Alt + M", Shortcut.Text(r.Keys[0]), "shortcut is kept"); Is("F8", Shortcut.Text(r.Keys[6]), "last shortcut is kept"); Is(true, r.CheckUpdates, "update choice is kept"); Helping(dir);
            Is("Footsteps", r.FindGame("GAME").Sound, "game sound is kept"); Is(null, r.FindGame("game").Surround, "game surround stays unset");
            double[] g; Is(true, Settings.Parse(Settings.Join(new double[] { 1, 2, 3, 4, 5, 6, 7, 8, -8, 0.5 }), out g), "sound code is read"); Is(-8.0, g[8], "sound code value");
            Is(false, Settings.Parse("hello", out g), "bad code is refused");
            Is("headset", Switcher.Decide(true, false, false, "spk"), "headset on: use it"); Is(null, Switcher.Decide(true, true, false, "spk"), "respects your own choice while on");
            Is("speakers", Switcher.Decide(false, true, true, "spk"), "headset off: speakers"); Is(null, Switcher.Decide(false, true, true, null), "no known speakers"); Is(null, Switcher.Decide(false, true, false, "spk"), "already on speakers");
            short[] tone = Sound.Burst(2); Is(0, Sound.Burst(2).Length % 8, "surround test has 8 channels"); int loud = 0, others = 0;
            for (int i = 0; i < tone.Length; i++) { int v = Math.Abs((int)tone[i]); if (i % 8 == 2) loud = Math.Max(loud, v); else others = Math.Max(others, v); }
            Is(0, others, "only the chosen speaker plays"); Is(true, loud > 1500 && loud < 9000, "test volume is moderate");
            File.WriteAllText(Path.Combine(dir, "settings.txt"), "junk\npreset|x|1,2\ncurrent|99,0,0,0,0,0,0,0,0,NaN\n");
            Is(null, new Settings(dir).Find("x"), "damaged lines are skipped");
        }

        static void Mute(string dir)
        {
            var r = new MuteRule(); bool[] live = { false }, off = { true };
            Is(false, r.Step(false, live, false, 0), "both live"); Is(true, r.Step(true, live, false, 5000), "headset button mutes Windows"); Is(true, r.Step(true, off, false, 5500), "and stays");
            Is(false, r.Step(false, off, false, 9000), "headset button unmutes Windows"); r.Step(false, live, false, 9500);
            Is(true, r.Step(false, off, false, 12000), "muting in Windows mutes the headset"); Is(true, r.Step(false, off, false, 12500), "waits while the headset follows"); Is(true, r.Step(true, off, false, 12900), "headset followed");
            Is(false, r.Step(true, live, false, 20000), "unmuting in Windows unmutes the headset"); Is(true, r.Step(true, live, false, 23000), "a headset that won't follow wins");
            r = new MuteRule(); Is(true, r.Step(false, off, false, 0), "a muted mic is never opened at the start"); r = new MuteRule(); Is(true, r.Step(true, live, false, 0), "nor a muted headset");
            Is(true, r.Step(true, new bool[0], false, 5000), "works without another mic"); Is(true, r.Step(true, live, true, 6000), "a new mic starts muted while you're muted");
            r = new MuteRule(); r.Step(false, live, false, 0); Is(true, r.Step(false, new[] { false, true }, false, 5000), "one of two mics is enough");

            var p = new DoublePress(); Is(false, p.Step(false, false, 0), "first look isn't a press"); Is(false, p.Step(true, false, 1000), "one press"); Is(true, p.Step(false, false, 1400), "two quick presses"); Is(false, p.Step(true, false, 1700), "a third starts again");
            Is(false, p.Step(false, false, 3000), "a slow second press is just a mute"); Is(false, p.Step(false, false, 3100), "no change, no press"); Is(false, p.Step(true, true, 3200), "Headroom's own mute doesn't count"); Is(false, p.Step(false, false, 3400), "nor as the first half");

            var s = new Steady(); int wait; Is(false, s.Step(false, true, 0, out wait), "off at the start is off"); Is(true, s.Step(true, true, 100, out wait), "on at once");
            Is(true, s.Step(false, true, 1000, out wait), "a short gap is ignored"); Is(2000, wait, "looks again after two seconds"); Is(true, s.Step(true, true, 2000, out wait), "back in time");
            s.Step(false, true, 5000, out wait); Is(false, s.Step(false, true, 7000, out wait), "really off after two seconds"); Is(0, wait, "nothing left to wait for");
            s.Step(true, true, 8000, out wait); s.Step(false, false, 9000, out wait); Is(5000, wait, "a resetting dongle gets longer"); Is(true, s.Step(false, false, 13000, out wait), "still waiting"); Is(false, s.Step(false, false, 14000, out wait), "unplugged");

            var a = new Settings(Path.Combine(dir, "mute")); Is(15, a.LowBattery, "battery warning as before"); Is(0, a.Light, "light is off at first"); Is(false, a.AutoMic || a.SyncMute || a.PressTwice, "nothing new switches itself on");
            a.AutoMic = a.SyncMute = a.PressTwice = true; a.Light = 2; a.Corner = 1; a.LowBattery = 0; a.Save(); a = new Settings(a.Folder); Is(true, a.AutoMic && a.SyncMute && a.PressTwice && a.Light == 2 && a.Corner == 1 && a.LowBattery == 0, "mute settings are kept");
            File.WriteAllText(Path.Combine(a.Folder, "settings.txt"), "light|9|x\nlowbattery|-4\n"); a = new Settings(a.Folder); Is(true, a.Light == 0 && a.Corner == 3 && a.LowBattery == 15, "bad values are ignored");
            using (var on = MicLight.Picture(44, false, 1)) using (var no = MicLight.Picture(44, true, 1)) { Is(true, on.GetPixel(22, 22).G > 150, "green while live"); Is(true, no.GetPixel(22, 22).B > 200 && no.GetPixel(26, 18).R > 200 && no.GetPixel(26, 18).G < 60, "red with a white line while muted"); Is(0, (int)no.GetPixel(1, 1).A, "see-through around it"); }
        }

        // Uses the real headset, with the clean microphone as the default. Restores everything.
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, int flags, IntPtr extra);
        static void Press(int f, bool down) { byte k = (byte)(0x7C + f); if (down) { keybd_event(0x11, 0, 0, IntPtr.Zero); keybd_event(0x12, 0, 0, IntPtr.Zero); keybd_event(k, 0, 0, IntPtr.Zero); } else { keybd_event(k, 0, 2, IntPtr.Zero); keybd_event(0x12, 0, 2, IntPtr.Zero); keybd_event(0x11, 0, 2, IntPtr.Zero); } }
        static void Tap(int f) { Press(f, true); Thread.Sleep(60); Press(f, false); }

        // Presses every shortcut (Ctrl+Alt+F13 to F19) with a real helper, a simulated headset and temporary settings.
        // Surround and the clean microphone are Windows' own, so those really change for a moment.
        static int RealKeys()
        {
            var own = Endpoint.Find(true); var clean = Virtual.MicOutput; if (TrayIcon.Running || own == null || Mixer.InUse(own.Id) || clean != null && Mixer.InUse(clean.Id)) { Console.WriteLine("The helper is running, there's no headset, or an app is listening. Nothing was changed."); return 1; }
            string dir = Path.Combine(Path.GetTempPath(), "headroom-test-" + Guid.NewGuid().ToString("N")); string[] before = new string[6]; for (int i = 0; i < 6; i++) before[i] = Endpoint.DefaultId(i % 3, i > 2);
            var ear = Endpoint.Find(false); string room = Spatial.Read(ear.Id); var f = new FakeHeadset(); var s = new Settings(Settings.OtherFolder = dir);
            for (int i = 0; i < s.Keys.Length; i++) s.Keys[i] = 3 << 16 | 0x7C + i; var curve = new double[10]; curve[1] = 3; s.Current = curve; s.EqAllowed = true; s.Save();
            TrayIcon.Find = delegate { return f; }; var t = new Thread(TrayIcon.Run); t.SetApartmentState(ApartmentState.STA); t.Start();
            try
            {
                Is(true, Until(delegate { return TrayIcon.Running && f.Written.Count >= 8; }), "helper is up"); Thread.Sleep(700);
                Tap(0); Is(true, Until(delegate { return f.Mic == 1; }), "mute"); Thread.Sleep(200); Press(2, true); Thread.Sleep(150); Press(2, false); Thread.Sleep(300); Is((byte)1, f.Mic, "holding doesn't unmute a mic that was muted already"); Tap(0); Is(true, Until(delegate { return f.Mic == 0; }), "unmute"); Thread.Sleep(300);
                Press(2, true); Is(true, Until(delegate { return f.Mic == 1; }), "hold to mute"); Thread.Sleep(700); Is((byte)1, f.Mic, "muted for as long as it's held"); Press(2, false); Is(true, Until(delegate { return f.Mic == 0; }), "live again on release"); Thread.Sleep(300);
                Tap(3); Is(true, Until(delegate { return f.Side == 0; }), "own voice off"); Thread.Sleep(300); Tap(3); Is(true, Until(delegate { return f.Side == 1; }), "own voice on");
                Func<int, byte> band = delegate(int b) { lock (f.Written) { var p = f.Written.FindLast(delegate(byte[] x) { return x[3] == 0 && x[5] == 0x5F && x[6] == b; }); return p == null ? (byte)99 : p[7]; } };
                Tap(4); Is(true, Until(delegate { return band(9) == 0 && band(1) == 0; }), "flat"); Thread.Sleep(300); Tap(4); Is(true, Until(delegate { return band(1) == 1; }), "sound back"); Thread.Sleep(200); // +3 dB is 01 2C
                Tap(1); Is(true, Until(delegate { return new Settings(dir).Active == "Flat"; }), "next sound"); Thread.Sleep(200);
                if (clean != null) { Tap(5); Is(true, Until(delegate { return new Settings(dir).Mic.Noise == 2; }), "noise removal on"); Thread.Sleep(900); Tap(5); Is(true, Until(delegate { return new Settings(dir).Mic.Noise == 0; }), "noise removal off"); Thread.Sleep(900); }
                Tap(6); Is(true, Until(delegate { return Spatial.Read(ear.Id) != room; }), "surround changes"); Thread.Sleep(500); Tap(6); Is(true, Until(delegate { return Spatial.Read(ear.Id) == room || room == Spatial.Off; }), "surround comes back"); Thread.Sleep(300);
                Tap(4); Thread.Sleep(400); Press(2, true); Thread.Sleep(300);
            }
            finally
            {
                EventWaitHandle q; if (EventWaitHandle.TryOpenExisting("Local\\Headroom.Tray.Quit", out q)) using (q) q.Set(); t.Join(4000); Press(2, false);
                Spatial.Set(ear.Id, room, delegate { }); for (int i = 0; i < 6; i++) if (before[i] != null && Endpoint.DefaultId(i % 3, i > 2) != before[i]) { Is(before[i], Endpoint.DefaultId(i % 3, i > 2), "device " + i + " was left changed"); Endpoint.MakeDefault(before[i], i % 3); }
            }
            Is((byte)0, f.Mic, "closing while holding leaves the mic live"); lock (f.Written) { var last = f.Written.FindLast(delegate(byte[] x) { return x[3] == 0 && x[5] == 0x5F; }); Is((byte)1, last[9], "closing while flat sends the whole sound again"); }
            Thread.Sleep(300); Is(room, Spatial.Read(ear.Id), "surround restored"); if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Console.WriteLine("Shortcuts: " + passed + " passed, " + failed + " failed"); return failed;
        }

        // Changes how loud your own voice is on the real headset, and puts it back.
        static int RealVoice()
        {
            using (var h = new Headset(HidTransport.Find))
            {
                string fail = null; h.Failed += delegate(string m) { fail = m; }; h.Refresh();
                if (!Until(delegate { return h.State.AutoOff != null; }) || h.State.SideLevel == null) { Console.WriteLine("No answer about loudness."); return 1; }
                int was = h.State.SideLevel.Value; bool? on = h.State.Sidetone; Console.WriteLine("Own voice " + on + " at " + was + " dB");
                try { foreach (int v in new[] { -6, -1, 0, 6 }) { int want = v; h.SetSideLevel(want); Is(true, Until(delegate { return h.State.SideLevel == want; }), "loudness " + want); } }
                finally { h.SetSideLevel(was); Thread.Sleep(600); }
                Is(was, h.State.SideLevel, "restored"); Is(on, h.State.Sidetone, "on or off is left alone"); Is(null, fail, "no complaints");
                string r = Report.Text(h.State, HidTransport.Describe(), Trace.Lines); Console.WriteLine(r.Substring(0, Math.Min(r.Length, 1500)));
            }
            try { Console.WriteLine("Newest on GitHub: " + Updates.Latest()); } catch (System.Net.WebException e) { Is("", e.Message, "GitHub answers"); }
            Console.WriteLine("Voice: " + passed + " passed, " + failed + " failed"); return failed;
        }

        static int RealMute()
        {
            var own = Endpoint.Find(true); var clean = Virtual.MicOutput; if (own == null || clean == null || Mixer.InUse(own.Id) || Mixer.InUse(clean.Id)) { Console.WriteLine("No headset and clean mic, or an app is listening. Nothing was changed."); return 1; }
            string[] before = { Endpoint.DefaultId(0, true), Endpoint.DefaultId(1, true), Endpoint.DefaultId(2, true) }; bool ownWas = own.Muted, cleanWas = clean.Muted; bool? was = null;
            string dir = Path.Combine(Path.GetTempPath(), "headroom-test-" + Guid.NewGuid().ToString("N")); var time = System.Diagnostics.Stopwatch.StartNew();
            using (var h = new Headset(HidTransport.Find))
                try
                {
                    h.Refresh(); if (!Until(delegate { return h.State.MicMuted != null; })) { Console.WriteLine("The headset is off."); return 1; }
                    was = h.State.MicMuted; h.SetMicMute(false); own.Muted = clean.Muted = false; Endpoint.MakeDefault(clean.Id); Until(delegate { return h.State.MicMuted == false; });
                    var m = new MicWatch(); long sent = -5000;
                    Func<Func<bool>, bool> settles = delegate(Func<bool> ok)
                    {
                        for (int i = 0; i < 12; i++) { m.Look(); bool? want = m.Match(h.State.MicMuted == true, time.ElapsedMilliseconds); if (want != null && time.ElapsedMilliseconds - sent > 1000) { sent = time.ElapsedMilliseconds; h.SetMicMute(want.Value); } if (i > 3 && ok()) return true; Thread.Sleep(250); }
                        return false;
                    };
                    Is(true, settles(delegate { return !clean.Muted && h.State.MicMuted == false; }), "both live"); Is(true, m.OnHeadset, "the clean mic counts as the headset's");
                    h.SetMicMute(true); Is(true, settles(delegate { return clean.Muted && h.State.MicMuted == true; }), "headset mute reaches Windows"); Is(true, m.Silent(true), "light would be red"); Is(false, own.Muted, "the headset's own switch is left alone");
                    clean.Muted = false; Is(true, settles(delegate { return !clean.Muted && h.State.MicMuted == false; }), "unmuting in Windows reaches the headset");
                    own.Muted = true; Is(true, settles(delegate { return clean.Muted && h.State.MicMuted == true; }), "muting the headset's mic in Windows reaches both");
                    h.SetMicMute(false); Is(true, settles(delegate { return !clean.Muted && !own.Muted && h.State.MicMuted == false; }), "the headset button clears both");
                    var sw = new Switcher(dir, true); var pc = sw.Other(); Console.WriteLine("Other microphone: " + (pc == null ? "none" : pc.Name));
                    if (pc != null)
                    {
                        bool pcWas = pc.Muted; try
                        {
                            sw.Swap(false); Is(pc.Id, Endpoint.DefaultId(2, true), "two presses move to the other mic"); settles(delegate { return true; }); Is(false, m.OnHeadset, "and it's noticed");
                            h.SetMicMute(true); Is(true, settles(delegate { return pc.Muted; }), "the headset button mutes the other mic"); h.SetMicMute(false); Is(true, settles(delegate { return !pc.Muted; }), "and unmutes it");
                            sw.Swap(true); Is(own.Id, Endpoint.DefaultId(2, true), "two presses move back");
                        }
                        finally { pc.Muted = pcWas; }
                    }
                }
                finally
                {
                    for (int i = 0; i < 3; i++) if (before[i] != null) Endpoint.MakeDefault(before[i], i);
                    own.Muted = ownWas; clean.Muted = cleanWas; Thread.Sleep(200); if (was != null) { h.SetMicMute(was.Value); Thread.Sleep(400); Is(was, h.State.MicMuted, "headset restored"); }
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            Is(string.Join(",", before), Endpoint.DefaultId(0, true) + "," + Endpoint.DefaultId(1, true) + "," + Endpoint.DefaultId(2, true), "microphones restored");
            Console.WriteLine("Mute: " + passed + " passed, " + failed + " failed"); return failed;
        }

        // Shows the light in each corner for a moment and saves what that corner of the screen looks like.
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        static int LightTest(string folder)
        {
            Directory.CreateDirectory(folder); SetProcessDPIAware(); // like the helper
            using (var l = new MicLight())
                for (int i = 0; i < 4; i++)
                {
                    l.Set(i % 2 == 0, i); for (int t = 0; t < 30; t++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(20); }
                    using (var b = new System.Drawing.Bitmap(l.Width, l.Height)) { using (var g = System.Drawing.Graphics.FromImage(b)) g.CopyFromScreen(l.Location, System.Drawing.Point.Empty, b.Size); b.Save(Path.Combine(folder, "light" + i + ".png")); int c = b.Width / 2; Is(i % 2 == 0, b.GetPixel(c, c).B > 150, "corner " + i + " at " + l.Location); }
                }
            Console.WriteLine("Light: " + passed + " passed, " + failed + " failed"); return failed;
        }

        static void StartUp(string dir)
        {
            string real = Startup.Root, mine = @"Software\HeadroomTest-" + Guid.NewGuid().ToString("N"); Startup.Root = mine + "\\";
            Func<string> entry = delegate { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(mine + @"\Run")) return k == null ? null : (string)k.GetValue("Headroom"); };
            try
            {
                Directory.CreateDirectory(dir); string a = Path.Combine(dir, "old place.exe"), b = Path.Combine(dir, "new place.exe"); File.WriteAllText(b, "");
                Is(false, Startup.On, "doesn't start at first"); Startup.Repair(b); Is(null, entry(), "repair never switches it on");
                Startup.Set(true, a); Is(true, Startup.On, "starts with Windows"); Is("\"" + a + "\" --tray", entry(), "starts by the clock, also from a folder with spaces");
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(mine + @"\Explorer\StartupApproved\Run")) { k.SetValue("Headroom", new byte[] { 3, 0, 0, 0 }); Is(false, Startup.On, "switched off in Task Manager"); k.SetValue("Headroom", new byte[] { 2, 0, 0, 0 }); Is(true, Startup.On, "allowed in Task Manager"); k.SetValue("Headroom", new byte[] { 3, 0, 0, 0 }); }
                Startup.Repair(b); Is("\"" + b + "\" --tray", entry(), "follows a moved file"); Is(false, Startup.On, "but keeps Task Manager's choice"); Startup.Set(true, b); Is(true, Startup.On, "switching it on here overrules Task Manager");
                File.WriteAllText(a, ""); Startup.Repair(a); Is("\"" + b + "\" --tray", entry(), "a second copy doesn't take over");
                Startup.Set(false, b); Is(false, Startup.On, "switched off"); Is(null, entry(), "nothing left behind");
            }
            finally { Startup.Root = real; Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(mine, false); }
        }

        // The helper runs for days, so nothing it repeats may leave handles open.
        static int Leaks()
        {
            StandIn(); var sp = Endpoint.Find(false); var watch = new MicWatch(); var me = System.Diagnostics.Process.GetCurrentProcess();
            Action all = delegate { var c = Virtual.MicOutput; if (c != null) Mixer.InUse(c.Id); if (sp != null) { bool m = sp.Muted; } Endpoint.Find(true); Endpoint.Find(false); Endpoint.DefaultName(); watch.Look(); watch.Silent(false); };
            all(); GC.Collect(); GC.WaitForPendingFinalizers(); me.Refresh(); int before = me.HandleCount; for (int i = 0; i < 200; i++) all(); me.Refresh();
            Console.WriteLine("Handles: " + before + " before, " + me.HandleCount + " after 200 rounds"); Is(true, me.HandleCount - before < 40, "no handles left open"); return failed;
        }

        static int Status()
        {
            Console.WriteLine("Imported presets: " + string.Join("; ", Ngenuity.Import().ConvertAll(delegate(Preset p) { return p.Name + " [" + string.Join(" ", p.Gains) + "]"; })));
            Endpoint sp = Endpoint.Find(false), mi = Endpoint.Find(true);
            Console.WriteLine("Playback: " + (sp == null ? "none" : sp.Name + ", default=" + sp.IsDefault + ", level=" + Math.Round(sp.Level)));
            Console.WriteLine("Microphone: " + (mi == null ? "none" : mi.Name + ", level=" + Math.Round(mi.Level)));
            Console.WriteLine("Windows default output: " + Endpoint.DefaultName());
            Console.WriteLine("Apps: " + string.Join(", ", Mixer.Read().ConvertAll(delegate(AppVolume v) { return v.Name + " " + Math.Round(v.Level) + "%"; })));
            try { Console.WriteLine("Surround: " + (sp == null ? "no headset" : Spatial.Read(sp.Id) + " from " + string.Join(", ", Spatial.Available(sp.Id).ConvertAll(delegate(SpatialFormat x) { return x.Name; })))); } catch (Exception e) { Console.WriteLine("DTS read failed: " + e.Message); }
            var h = new Headset(HidTransport.Find); int raised = 0;
            h.Failed += delegate(string m) { Console.WriteLine("Headset: " + m); };
            h.Changed += delegate { raised++; };
            h.Refresh(); Until(delegate { return raised > 0; });
            var s = h.State;
            Console.WriteLine("Dongle=" + s.Dongle + " Linked=" + s.Linked + " Battery=" + s.Battery + " Charging=" + s.Charging + " MicMuted=" + s.MicMuted + " Sidetone=" + s.Sidetone + " Prompts=" + s.Prompts + " AutoOff=" + s.AutoOff);
            h.Dispose();
            return 0;
        }

        static string SetDts(string id, bool on)
        {
            string result = "timed out"; var done = new ManualResetEvent(false);
            Spatial.Set(id, on ? Spatial.Dts : Spatial.Off, delegate(string m) { result = m ?? "ok"; done.Set(); });
            done.WaitOne(8000); Thread.Sleep(500);
            return result + ", now " + Spatial.Read(id);
        }

        // Each sample of a pure tone follows from the two before it, whatever its exact pitch. Counts the places where that fails.
        static string breaksAt = ""; static double usual;
        static int Breaks(short[] x, double hz)
        {
            // Compared with the usual error in the same recording, because devices add a little noise of their own.
            double c = 2 * Math.Cos(2 * Math.PI * hz / 48000); int found = 0; breaksAt = ""; var worst = new List<double>();
            for (int at = 480; at + 480 <= x.Length; at += 480) { double m = 0; for (int i = at; i < at + 480; i++) m = Math.Max(m, Math.Abs(x[i] - c * x[i - 1] + x[i - 2])); worst.Add(m); }
            var sorted = new List<double>(worst); sorted.Sort(); double limit = Math.Max(20, sorted[sorted.Count / 2] * 8); usual = sorted[sorted.Count / 2];
            for (int i = 5; i < worst.Count; i++) if (worst[i] > limit) { found++; if (found < 6) breaksAt += " @" + (i / 100.0).ToString("0.00") + "s(" + worst[i].ToString("0") + ")"; }
            return found;
        }
        static double Tone(short[] x, double hz) { double re = 0, im = 0; for (int n = 0; n < x.Length; n++) { re += x[n] * Math.Cos(2 * Math.PI * hz * n / 48000); im += x[n] * Math.Sin(2 * Math.PI * hz * n / 48000); } return 2 * Math.Sqrt(re * re + im * im) / x.Length / 32768; }
        static short[] Sine(double hz, int channels, int seconds, int only) { var p = new short[48000 * channels * seconds]; for (int n = 0; n < 48000 * seconds; n++) for (int k = 0; k < channels; k++) if (only < 0 || k == only) p[n * channels + k] = (short)(6000 * Math.Sin(2 * Math.PI * hz * n / 48000)); return p; }
        static void Later(Action a) { var t = new Thread(delegate() { try { a(); } catch (Exception e) { Console.WriteLine("  " + e.Message); } }); t.IsBackground = true; t.Start(); }

        // Milliseconds from writing a click to hearing it at the other end
        static double Click(string to, string from, bool copy = true, bool small = false, int pace = 0)
        {
            using (var r = new AudioStream(to, small ? 2 : 1, true, false, small)) using (var c = new AudioStream(from, 1, false, copy))
            {
                if (small) return ClickSmall(r, c, from, pace); if (pace > 0) { c.Prepare(from, pace); c.Hurry(true); }
                var quiet = new float[4800]; var click = new float[480]; for (int i = 0; i < 480; i++) click[i] = (float)Math.Sin(i * 0.2) * 0.5f;
                var buf = new float[9600]; var sum = 0.0; int heard = 0;
                r.Start(); c.Start(); var w = System.Diagnostics.Stopwatch.StartNew(); double sent = -1; int next = 1500;
                while (w.ElapsedMilliseconds < 5000 && heard < 5)
                {
                    r.Ready.WaitOne(50); int n;
                    while ((n = c.Read(ref buf)) > 0) for (int i = 0; i < n; i++) if (sent >= 0 && Math.Abs(buf[i]) > 0.1) { sum += w.Elapsed.TotalMilliseconds - sent; heard++; sent = -1; next = (int)w.ElapsedMilliseconds + 300; }
                    int space = r.Space; if (space < 480) continue;
                    if (sent < 0 && w.ElapsedMilliseconds > next) { r.Write(click, 480); sent = w.Elapsed.TotalMilliseconds; space -= 480; }
                    if (space > 0) r.Write(quiet, Math.Min(space, 4800));
                }
                return heard == 0 ? -1 : sum / heard;
            }
        }

        // The same with 8 ms queued in small blocks, as Headroom does. pace: a silent second listener asks the far end for this block size.
        static double ClickSmall(AudioStream r, AudioStream c, string from, int pace)
        {
            if (pace > 0) { c.Prepare(from, pace); c.Hurry(true); }
            var buf = new float[9600]; double sum = 0, sent = -1; int heard = 0, next = 1200, left = 0; r.Start(); c.Start(); var w = System.Diagnostics.Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < 4000 && heard < 6)
            {
                r.Ready.WaitOne(50); int n, used;
                while ((n = c.Read(ref buf)) > 0) for (int i = 0; i < n; i++) if (sent >= 0 && Math.Abs(buf[i]) > 0.1) { sum += w.Elapsed.TotalMilliseconds - sent; heard++; sent = -1; next = (int)w.ElapsedMilliseconds + 300; }
                int room = r.Room(384, out used); if (room == 0) continue; var y = new float[room * 2];
                if (sent < 0 && w.ElapsedMilliseconds > next) { sent = w.Elapsed.TotalMilliseconds; left = 480; }
                for (int i = 0; i < room && left > 0; i++, left--) y[i * 2] = y[i * 2 + 1] = (float)Math.Sin(left * 0.2) * 0.5f; r.Write(y, room);
            }
            return heard == 0 ? -1 : sum / heard;
        }

        // Delay through the cable for small and normal blocks at either end. Another app always listens in normal blocks.
        // With the real helper running: is the clean microphone the default, and does it carry the room? Prints levels, keeps no sound.
        static int Through()
        {
            var far = Endpoint.Named(true, "CABLE Output (", false); var mi = Endpoint.Find(true); string now = Endpoint.DefaultId(0, true);
            Console.WriteLine("Helper running: " + TrayIcon.Running + ", default mic: " + (now == far.Id ? "clean microphone" : now == mi.Id ? "headset" : "another"));
            short[] clean = null, raw = null; var t = new Thread(delegate() { raw = Sound.Record(mi.Id, 4, delegate { }); }); t.Start(); clean = Sound.Record(far.Id, 4, delegate { }); t.Join();
            foreach (var x in new[] { raw, clean }) { double all = 0; int zero = 0; foreach (short v in x) { all += (double)v * v; if (v == 0) zero++; } Console.WriteLine((x == raw ? "headset mic: " : "clean mic:   ") + (20 * Math.Log10(Math.Sqrt(all / x.Length) / 32768 + 1e-9)).ToString("0.0") + " dB, peak " + Sound.Peak(x, 0, x.Length).ToString("0.000") + ", " + zero * 100 / x.Length + "% empty samples"); }
            return 0;
        }

        static int Ends()
        {
            StandIn(); var into = Virtual.MicInput; var far = Virtual.MicOutput;
            for (int round = 0; round < 3; round++) foreach (bool small in new[] { false, true }) foreach (int pace in new[] { 0, 144, 240 })
                Console.WriteLine("in " + (small ? "small " : "normal") + ", far end " + (pace == 0 ? "normal" : "asked for " + pace / 48.0 + " ms") + ": " + Click(into.Id, far.Id, false, small, pace).ToString("0") + " ms");
            return 0;
        }

        // The block sizes each device allows. Opens nothing.
        static int Periods()
        {
            foreach (bool m in new[] { false, true }) foreach (string id in Ids(m))
            {
                object o; Guid iid = typeof(IAudioClient3).GUID; var d = Endpoint.Open(id); if (d == null || d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) continue;
                var c = (IAudioClient3)o; IntPtr f; c.GetMixFormat(out f); int n, s, lo, hi; int hr = c.GetSharedModeEnginePeriod(f, out n, out s, out lo, out hi); long a, b; c.GetDevicePeriod(out a, out b);
                Console.WriteLine((m ? "in  " : "out ") + Endpoint.NameOf(d).PadRight(60) + " " + System.Runtime.InteropServices.Marshal.ReadInt32(f, 4) + " Hz, " + System.Runtime.InteropServices.Marshal.ReadInt16(f, 2) + " ch, normal " + n + ", step " + s + ", min " + lo + ", max " + hi + " frames, exclusive min " + b / 10000.0 + " ms" + (hr == 0 ? "" : " 0x" + hr.ToString("X")));
            }
            return 0;
        }

        // A tone straight into the cable, with normal and small blocks: what does its far end hear?
        static int CableTone()
        {
            StandIn(); var into = Virtual.MicInput; var far = Virtual.MicOutput;
            foreach (int queue in new[] { 0, 288, 480, 960 }) foreach (bool readSmall in new[] { false, true })
            {
                bool small = queue != 0; bool stop = false; int dry = 0; int size = 0; AudioStream.Fast = true;
                var t = new Thread(delegate()
                {
                    using (var r = new AudioStream(into.Id, 2, true, false, small))
                    {
                        var b = new float[9600]; long at = 0; bool first = true; r.Start(); size = r.Space;
                        while (!Volatile.Read(ref stop)) { r.Ready.WaitOne(50); int used, n = r.Room(small ? queue : 720, out used); if (used == 0 && !first) dry++; first = false; for (int i = 0; i < n; i++, at++) b[i * 2] = b[i * 2 + 1] = (float)(0.183 * Math.Sin(2 * Math.PI * 440 * at / 48000)); if (n > 0) r.Write(b, n); }
                    }
                }) { Priority = ThreadPriority.Highest }; t.Start(); Thread.Sleep(500);
                var got = new List<short>(); using (var c = new AudioStream(far.Id, 2, false, false, readSmall)) { c.Start(); var buf = new float[9600]; var w = System.Diagnostics.Stopwatch.StartNew(); while (w.ElapsedMilliseconds < 2500) { c.Ready.WaitOne(50); int n; while ((n = c.Read(ref buf)) > 0) for (int i = 0; i < n; i++) got.Add((short)(buf[i * 2] * 32767)); } }
                Volatile.Write(ref stop, true); t.Join(); var x = got.GetRange(9600, 96000).ToArray(); double all = 0; foreach (short v in x) all += (double)v * v; all = Math.Sqrt(all / x.Length) / 32768; double tone = Tone(x, 440);
                Console.WriteLine((small ? "small blocks, queue " + queue : "normal blocks") + ", reader " + (readSmall ? "small" : "normal") + ": tone " + tone.ToString("0.000") + ", purity " + (tone / Math.Sqrt(2) / all).ToString("0.000") + ", ran dry " + dry + ", buffer " + size + ", read " + got.Count);
            }
            for (int i = 0; i < 4; i++) // without Headroom in between: does the cable itself crackle when an app starts listening?
            {
                Later(delegate { Sound.Play(into.Id, Sine(440, 2, 4, -1), 2); }); Thread.Sleep(1200); var got = Sound.Record(far.Id, 2, delegate { }); Console.WriteLine("The cable alone, new listener: breaks " + Breaks(got, 440) + breaksAt); Thread.Sleep(1500);
            }
            return 0;
        }

        // Does a device really move 48 frames a millisecond at each block size? Some take small blocks but lose sound. Silent.
        static int Arrive()
        {
            foreach (var e in new[] { Endpoint.Find(true), Endpoint.Find(false) }) foreach (int block in new[] { 480, 96, 144, 192, 240, 288, 384, 480 })
            {
                bool mic = e.Id == Endpoint.Find(true).Id; long first = -1, sum = 0; int wakes = 0; double t0 = 0, last = 0, lo = 0, hi = 0;
                using (var c = new AudioStream(e.Id, mic ? 1 : 2, !mic, false))
                {
                    AudioStream.Fast = block != 480; c.Prepare(e.Id, block); c.Hurry(true); c.Start(); var buf = new float[9600]; var w = System.Diagnostics.Stopwatch.StartNew();
                    while (w.ElapsedMilliseconds < 3600)
                    {
                        if (c.Ready.WaitOne(50)) wakes++; int n = 0, k; if (mic) while ((k = c.Read(ref buf)) > 0) n += k; else { n = c.Space; if (n > 0) c.Write(new float[n * 2], n); }
                        double now = w.Elapsed.TotalMilliseconds; if (now < 600 || n == 0) continue; if (first < 0) { first = 0; t0 = now; continue; } sum += n; last = now; double d = sum / 48.0 - (now - t0); lo = Math.Min(lo, d); hi = Math.Max(hi, d);
                    }
                    Console.WriteLine((mic ? "mic " : "out ") + (block / 48.0) + " ms, " + (c.Quick ? "granted" : "normal") + ": " + (wakes / 3.6).ToString("0") + " wakes a second, " + (sum / (last - t0)).ToString("0.00") + " frames/ms, unevenness " + (hi - lo).ToString("0.0") + " ms");
                }
            }
            return 0;
        }

        // The microphone's flow from the moment it opens, a quarter second at a time, in % of what it should be.
        static int Opening()
        {
            StandIn(); var e = Endpoint.Find(true); var into = Virtual.MicInput;
            foreach (int block in new[] { 480, 240, 240, 192, 480, 240, 480 }) foreach (bool feeding in new[] { false, true })
            {
                AudioStream r = null; if (feeding) { AudioStream.Fast = true; r = new AudioStream(into.Id, 2, true, false, true); r.Start(); }
                AudioStream.Fast = block != 480; var flow = new long[17]; var zero = new long[17]; double longest = 0, last = 0;
                using (var c = new AudioStream(e.Id, 1, false, false))
                {
                    c.Prepare(e.Id, block); c.Hurry(true); c.Start(); var buf = new float[9600]; var w = System.Diagnostics.Stopwatch.StartNew(); int n;
                    while (w.ElapsedMilliseconds < 3500)
                    {
                        c.Ready.WaitOne(50); double now = w.Elapsed.TotalMilliseconds; int at = (int)(now / 250);
                        while ((n = c.Read(ref buf)) > 0) { if (last > 0) longest = Math.Max(longest, now - last); last = now; flow[at] += n; for (int i = 0; i < n; i++) if (buf[i] == 0) zero[at]++; }
                        if (r != null) { int used, room = r.Room(384, out used); if (room > 0) r.Write(new float[room * 2], room); }
                    }
                }
                if (r != null) r.Dispose(); var line = ""; for (int i = 0; i < 14; i++) line += " " + (flow[i] / 120.0).ToString("0") + (zero[i] > flow[i] / 4 ? "z" : "");
                Console.WriteLine((block / 48.0) + " ms" + (feeding ? " + cable" : "        ") + ", longest wait " + longest.ToString("0") + " ms:" + line);
            }
            return 0;
        }

        // How far a tone slips, in ms, every quarter second: straight into the cable, and through Headroom with normal and small blocks.
        static int Phase(int seconds, int[] modes)
        {
            StandIn(); var chat = Endpoint.Named(false, "NGENUITY - Chat"); var into = Virtual.MicInput; var far = Virtual.MicOutput;
            foreach (int mode in modes)
            {
                Pipe.SmallCable = mode == 2; Pipe.Spare = 0; var first = mode == 0 ? into : chat;
                using (var p = mode == 0 ? null : new Pipe(chat.Id, true, 1, into.Id, 2, delegate(float[] x, int at, float[] y) { y[0] = y[1] = x[at]; }))
                {
                    Later(delegate { Sound.Play(first.Id, Sine(440, 2, seconds + 2, -1), 2); }); Thread.Sleep(1200); var got = Sound.Record(far.Id, seconds, delegate { });
                    var line = ""; double was = 0, turn = 0;
                    for (int k = 0; k + 12000 <= got.Length; k += seconds > 5 ? 48000 : 12000)
                    {
                        double c = 0, q = 0; for (int i = 0; i < 12000; i++) { double w = 2 * Math.PI * 440 * (k + i) / 48000; c += got[k + i] * Math.Cos(w); q += got[k + i] * Math.Sin(w); }
                        double at = Math.Atan2(c, q); if (k > 0) turn += Math.IEEERemainder(at - was, 2 * Math.PI); was = at; line += " " + (turn / 2 / Math.PI / 440 * 1000).ToString("0.00");
                    }
                    Console.WriteLine((mode == 0 ? "cable alone " : mode == 1 ? "normal blocks" : "small blocks") + ", breaks " + Breaks(got, 440) + breaksAt + ":" + line);
                }
                Thread.Sleep(900);
            }
            return 0;
        }

        // Which kinds of stream really get small blocks. Silent.
        static int Blocks()
        {
            var chat = Endpoint.Named(false, "NGENUITY - Chat"); var hs = Endpoint.Find(false); var mi = Endpoint.Find(true);
            foreach (var e in new[] { chat, hs, mi }) foreach (string kind in new[] { "plain", "plain+pacer", "small", "small,loop", "plain loop+small" })
            {
                bool mic = e == mi, loop = kind.Contains("loop"); if (mic && loop) continue;
                object o; Guid iid = typeof(IAudioClient3).GUID; Endpoint.Open(e.Id).Activate(ref iid, 23, IntPtr.Zero, out o); var c = (IAudioClient3)o; IntPtr f, g; c.GetMixFormat(out f); int a, st, lo, hi, now; c.GetSharedModeEnginePeriod(f, out a, out st, out lo, out hi); int want = a * 3 / 10 / st * st; long h1 = 0, h2;
                IAudioClient3 p = null; int flags = 0x40000 | (loop ? 0x20000 : 0); var bytes = new byte[40]; System.Runtime.InteropServices.Marshal.Copy(f, bytes, 0, 40);
                if (kind == "plain+pacer" || kind.EndsWith("+small")) { Endpoint.Open(e.Id).Activate(ref iid, 23, IntPtr.Zero, out o); p = (IAudioClient3)o; int hr = p.InitializeSharedAudioStream(0x40000, want, f, IntPtr.Zero); var pe = new AutoResetEvent(false); p.SetEventHandle(pe.SafeWaitHandle.DangerousGetHandle()); h1 = hr != 0 ? hr : p.Start(); }
                h2 = kind.StartsWith("small") ? c.InitializeSharedAudioStream(flags, want, f, IntPtr.Zero) : c.Initialize(0, flags, 200000, 0, bytes, IntPtr.Zero);
                if (h2 != 0) { Console.WriteLine(e.Short + " " + kind + ": refused 0x" + h2.ToString("X8")); continue; }
                var ev = new AutoResetEvent(false); c.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle()); c.Start(); int hits = 0; var w = System.Diagnostics.Stopwatch.StartNew(); IAudioRenderClient r = null; IAudioCaptureClient q = null; Guid cr = typeof(IAudioRenderClient).GUID, cc = typeof(IAudioCaptureClient).GUID;
                if (mic || loop) { c.GetService(ref cc, out o); q = (IAudioCaptureClient)o; } else { c.GetService(ref cr, out o); r = (IAudioRenderClient)o; } int size, packet = 0; c.GetBufferSize(out size);
                while (w.ElapsedMilliseconds < 600) { if (!ev.WaitOne(50)) continue; hits++; IntPtr d; int n, fl; long x, y; if (r != null) { int used; c.GetCurrentPadding(out used); if (size > used && r.GetBuffer(size - used, out d) == 0) r.ReleaseBuffer(size - used, 2); } else while (q.GetNextPacketSize(out n) == 0 && n > 0) { q.GetBuffer(out d, out n, out fl, out x, out y); packet = n; q.ReleaseBuffer(n); } }
                c.GetCurrentSharedModeEnginePeriod(out g, out now); c.Stop(); if (p != null) p.Stop();
                Console.WriteLine(e.Short + " " + kind + ": " + (hits / 0.6).ToString("0") + " wake-ups a second, packet " + packet + ", buffer " + size + ", engine at " + now + " (asked " + want + ")" + (h1 != 0 ? " pacer 0x" + h1.ToString("X") : ""));
            }
            return 0;
        }

        static List<string> Ids(bool microphone)
        {
            var found = new List<string>(); IMMDeviceCollection all; int n; ((IMMDeviceEnumerator)new MMDeviceEnumerator()).EnumAudioEndpoints(microphone ? 1 : 0, 1, out all); all.GetCount(out n);
            for (int i = 0; i < n; i++) { IMMDevice d; string id; if (all.Item(i, out d) == 0 && d.GetId(out id) == 0) found.Add(id); } return found;
        }

        // Records what Windows sends to an output.
        static short[] Hear(string id, int seconds)
        {
            var got = new List<short>(); var buf = new float[9600]; var w = System.Diagnostics.Stopwatch.StartNew();
            using (var c = new AudioStream(id, 1, false, true)) { c.Start(); while (got.Count < seconds * 48000 && w.ElapsedMilliseconds < seconds * 1000 + 1500) { c.Ready.WaitOne(50); int n; while ((n = c.Read(ref buf)) > 0) for (int i = 0; i < n; i++) got.Add((short)(buf[i] * 32767)); } }
            return got.ToArray();
        }

        // Delay and breaks in a tone for several buffer sizes ("240,960 ..."), with the processor idle and then busy on every thread.
        // Breaks are counted in what comes out at the far end, so gaps inside Windows show up too.
        static int DelayTest(string[] a)
        {
            // With VB-CABLE installed, this measures the real thing. HyperX's cable hisses, but its delay is just as good a guide.
            var chat = Endpoint.Named(false, "NGENUITY - Chat"); StandIn(); var into = Virtual.MicInput; var far = Virtual.MicOutput; double direct = Click(into.Id, far.Id, false);
            Console.WriteLine("Through " + far.Name + ", which takes " + direct.ToString("0") + " ms by itself");
            for (int k = 1; k < a.Length; k++)
            {
                AudioStream.Fast = !a[k].EndsWith("slow"); a[k] = a[k].Replace("slow", "");
Pipe.SmallCable = a[k].EndsWith("small"); a[k] = a[k].Replace("small", ""); Pipe.Spare = int.Parse(a[k]); var line = (AudioStream.Fast ? "Fast" : "Slow") + (Pipe.SmallCable == true ? ", small blocks into the cable" : "") + ", spare " + Pipe.Spare + ":";
                foreach (bool busy in new[] { false, true })
                {
                    bool stop = false; if (busy) for (int i = 0; i < Environment.ProcessorCount; i++) new Thread(delegate() { double x = 1; while (!Volatile.Read(ref stop)) x = Math.Sqrt(x + 1); }) { IsBackground = true }.Start();
                    using (var p = new Pipe(chat.Id, true, 1, into.Id, 2, delegate(float[] x, int at, float[] y) { y[0] = y[1] = x[at]; }))
                    {
                        double d = Click(chat.Id, far.Id, false) - direct; Later(delegate { Sound.Play(chat.Id, Sine(440, 2, 5, -1), 2); }); Thread.Sleep(900);
                        var got = Sound.Record(far.Id, 3, delegate { }); int breaks = Breaks(got, 440); breaksAt += " [spare now " + Pipe.Spare + ", dropouts " + p.Dropouts + "]";
                        line += (busy ? " | busy " : " idle ") + d.ToString("0") + " ms, breaks " + breaks + breaksAt;
                    }
                    Volatile.Write(ref stop, true);
                }
                Console.WriteLine(line);
            }
            return 0;
        }

        // Sends test tones through the real virtual device. Nothing reaches your ears or uses your mic.
        static bool micOnly; static int settle;
        static int EngineTest()
        {
            var chat = Endpoint.Named(false, "NGENUITY - Chat"); var sink = Virtual.Surround; StandIn(); var into = Virtual.MicInput; var far = Virtual.MicOutput;
            if (chat == null || sink == null || into == null) { Console.WriteLine("Virtual device missing"); return 1; }
            var cpu = System.Diagnostics.Process.GetCurrentProcess();

            // Mic path: a tone on an unused output stands in for the microphone.
            float seenPeak = 0; var chain = new MicChain(new MicOptions { Rumble = true });
            using (var p = new Pipe(chat.Id, true, 1, into.Id, 2, delegate(float[] x, int at, float[] y) { y[0] = y[1] = chain.Run(x[at]); }))
            {
                Later(delegate { Sound.Play(chat.Id, Sine(440, 2, 6 + settle, -1), 2); }); Thread.Sleep(900 + settle * 1000);
                TimeSpan c0 = cpu.TotalProcessorTime; int drops = p.Dropouts;
                var got = Sound.Record(far.Id, 4, delegate { }); cpu.Refresh();
                double tone = Tone(got, 440), all = 0; foreach (short s in got) all += (double)s * s; all = Math.Sqrt(all / got.Length) / 32768;
                Console.WriteLine("Mic path: tone " + tone.ToString("0.000") + " of 0.183 sent, purity " + (tone / Math.Sqrt(2) / all).ToString("0.000") + ", breaks " + Breaks(got, 440) + breaksAt + " (usual error " + usual.ToString("0") + "), dropouts " + (p.Dropouts - drops) + ", CPU " + ((cpu.TotalProcessorTime - c0).TotalSeconds / 4 * 100).ToString("0.0") + "% of a thread, problem " + p.Problem);
                Is(true, all * Math.Sqrt(2) > 0.17, "mic path carries sound"); Is(true, Breaks(got, 440) <= 3, "the tone arrives unbroken"); // the cable alone skips now and then too: see Phase Is(0, p.Dropouts - drops, "no dropouts");
            }
            if (micOnly) return failed;
            // Microphone blocks, with every processor thread busy half the time. HyperX's hissing microphone is a handy source.
            var hiss = Endpoint.Named(true, "NGENUITY - Microphone (");
            foreach (bool busy in new[] { false, true })
            {
                bool stop = false; if (busy) for (int i = 0; i < Environment.ProcessorCount; i++) new Thread(delegate() { double x = 1; while (!Volatile.Read(ref stop)) x = Math.Sqrt(x + 1); }) { IsBackground = true }.Start();
                var full = new MicChain(new MicOptions { Noise = 2, Rumble = true, Level = true });
                using (var p = new Pipe(hiss.Id, false, 1, chat.Id, 2, delegate(float[] x, int at, float[] y) { y[0] = y[1] = full.Run(x[at]); }))
                {
                    Thread.Sleep(800); int d0 = p.Dropouts; TimeSpan c0 = cpu.TotalProcessorTime; Thread.Sleep(5000); cpu.Refresh();
                    Console.WriteLine("Mic with everything on, " + (busy ? "busy PC" : "idle PC") + ": dropouts " + d0 + " at the start, " + (p.Dropouts - d0) + " after, spare " + Pipe.Spare + (busy ? "" : ", CPU " + ((cpu.TotalProcessorTime - c0).TotalSeconds / 5 * 100).ToString("0.0") + "% of a thread") + ", problem " + p.Problem);
                    Is(true, p.Dropouts - d0 <= (busy ? 1 : 0) && p.Problem == null, "microphone path keeps up");
                }
                Volatile.Write(ref stop, true);
            }
            // The real microphone, whose sound doesn't arrive as evenly as a virtual one's
            var real = Endpoint.Find(true); long inside = 0; Pipe.Spare = 0;
            if (real != null) using (var p = new Pipe(real.Id, false, 1, into.Id, 2, delegate(float[] x, int at, float[] y) { Interlocked.Increment(ref inside); y[0] = y[1] = chain.Run(x[at]); }))
            {
                Thread.Sleep(2000); int d0 = p.Dropouts; long f0 = Interlocked.Read(ref inside); var w = System.Diagnostics.Stopwatch.StartNew(); Thread.Sleep(5000); double rate = (Interlocked.Read(ref inside) - f0) / w.Elapsed.TotalMilliseconds;
                Console.WriteLine("Real microphone: " + rate.ToString("0.00") + " frames a ms, dropouts " + d0 + " at the start, " + (p.Dropouts - d0) + " after, spare " + Pipe.Spare + "");
                Is(true, rate > 47 && rate < 49, "no part of the voice goes missing"); Is(true, d0 < 3 && p.Dropouts == d0 && p.Problem == null, "the real microphone path keeps up");
            }
            // Delay added by the pipe: a click with and without it.
            double direct = Click(into.Id, far.Id, false), viaPipe;
            using (var p = new Pipe(chat.Id, true, 1, into.Id, 2, delegate(float[] x, int at, float[] y) { y[0] = y[1] = x[at]; })) viaPipe = Click(chat.Id, far.Id, false);
            Console.WriteLine("Delay added by moving the sound: " + (viaPipe - direct).ToString("0") + " ms, " + viaPipe.ToString("0") + " ms in all"); Is(true, direct > 0 && viaPipe > 0 && viaPipe - direct < 120, "delay is short");
            // Switched off by NGENUITY's sign-in task: we can bring it back
            Endpoint.Hide(chat.Id); Thread.Sleep(300); Is(true, Endpoint.Named(false, "NGENUITY - Chat", false).Disabled, "device is off"); Endpoint.Named(false, "NGENUITY - Chat"); Is(false, Endpoint.Named(false, "NGENUITY - Chat", false).Disabled, "device is back on"); Thread.Sleep(500);
            // Surround path: left speaker in, both ears out to a second unused output.
            var v = new Virtualizer(0.5, 0.3); double le = 0, re = 0; double level = sink.Level;
            try
            {
                using (var p = new Pipe(sink.Id, true, 8, chat.Id, 2, delegate(float[] x, int at, float[] y) { v.Run(x, at, out y[0], out y[1]); le += y[0] * y[0]; re += y[1] * y[1]; seenPeak = Math.Max(seenPeak, Math.Abs(x[at + 6])); }))
                {
                    Later(delegate { Sound.Play(sink.Id, Sine(1500, 8, 5, 6), 8); }); Thread.Sleep(1500);
                    float full = seenPeak; TimeSpan c0 = cpu.TotalProcessorTime; Thread.Sleep(1500); cpu.Refresh();
                    Console.WriteLine("Surround CPU " + ((cpu.TotalProcessorTime - c0).TotalSeconds / 1.5 * 100).ToString("0.0") + "% of a thread, dropouts " + p.Dropouts + ", problem " + p.Problem);
                    Console.WriteLine("Left speaker is " + (10 * Math.Log10(le / re)).ToString("0.0") + " dB louder in the left ear");
                    Is(true, le > re * 4, "left stays left");
                    sink.Level = 20; Thread.Sleep(400); seenPeak = 0; Thread.Sleep(300);
                    Console.WriteLine("Captured level at full volume setting " + level.ToString("0") + "%: " + full.ToString("0.000") + ", at 20%: " + seenPeak.ToString("0.000"));
                }
            }
            finally { sink.Level = level; }
            // PC equaliser: eight channels in and out, to the unused output and then, silenced, to the real headset.
            var gains = new double[10]; gains[2] = 6; gains[7] = 4;
            foreach (var target in new[] { chat, Endpoint.Find(false) })
            {
                if (target == null) continue; bool silent = target.Id != chat.Id; var eq = new PcEq(gains); float peak = 0;
                using (var p = new Pipe(sink.Id, true, 8, target.Id, 8, delegate(float[] x, int at, float[] y) { eq.Run(x, at, y, 8); peak = Math.Max(peak, Math.Abs(y[4])); if (silent) Array.Clear(y, 0, 8); }))
                {
                    Later(delegate { Sound.Play(sink.Id, Sine(1500, 8, 3, 4), 8); }); Thread.Sleep(1200); int gaps = p.Dropouts; TimeSpan c0 = cpu.TotalProcessorTime; Thread.Sleep(1500); cpu.Refresh();
                    Console.WriteLine("PC equaliser to " + (silent ? "the headset" : "an unused output") + ": CPU " + ((cpu.TotalProcessorTime - c0).TotalSeconds / 1.5 * 100).ToString("0.0") + "% of a thread, peak " + peak.ToString("0.00") + ", problem " + p.Problem);
                    Is(true, peak > 0.02 && p.Problem == null, "PC equaliser carries sound"); Is(gaps, p.Dropouts, "PC equaliser has no gaps");
                }
                Thread.Sleep(600);
            }
            Console.WriteLine("Engine: " + passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        // Runs the helper's engine against your real devices for a few seconds, then restores every default and volume.
        static void StandIn()
        {
            Virtual.Marker = Path.Combine(Path.GetTempPath(), "headroom-test-mic.txt"); if (!Virtual.HasCable) { Virtual.CableIn = "NGENUITY - Microphone Mix"; Virtual.CableOut = "NGENUITY - Microphone ("; Endpoint.Named(true, Virtual.CableOut); Endpoint.Named(false, Virtual.CableIn); }
        }

        static int Handover()
        {
            StandIn();
            var sp = Endpoint.Find(false); var mi = Endpoint.Find(true); var vmic = Virtual.MicOutput; var sink = Virtual.Surround;
            string[] before = Roles(), mics = { Endpoint.DefaultId(0, true), Endpoint.DefaultId(1, true), Endpoint.DefaultId(2, true) }; double level = sp.Level, sinkLevel = sink.Level;
            Console.WriteLine("Default mic is " + (mics[0] == mi.Id ? "the headset" : mics[0] == vmic.Id ? "the virtual mic" : "another mic"));
            var s = new Settings(Path.Combine(Path.GetTempPath(), "headroom-none")); s.Mic.Noise = 2; s.OwnSurround = true;
            try
            {
                Endpoint.MakeDefault(sp.Id); Endpoint.MakeDefault(mi.Id);
                using (var e = new Engine())
                {
                    e.Apply(s, true, null);
                    Is(vmic.Id, Endpoint.DefaultId(2, true), "calls use the clean mic"); Is(sink.Id, Endpoint.DefaultId(0), "sound goes through Headroom surround");
                    e.Tick(s); Is(false, Mixer.InUse(mi.Id), "real mic is left alone while nobody listens");
                    int at = 0; Later(delegate { Sound.Record(vmic.Id, 3, delegate { at++; }); });
                    bool opened = false; for (int i = 0; i < 5; i++) { Thread.Sleep(400); e.Tick(s); opened |= Mixer.InUse(mi.Id); }
                    Is(true, opened, "real mic opens when an app listens"); Thread.Sleep(1600); e.Tick(s); e.Tick(s); Thread.Sleep(300); Is(false, Mixer.InUse(mi.Id), "and closes afterwards");
                    sink.Level = 22; e.Tick(s); Is(22.0, Math.Round(sp.Level), "volume keys reach the headset");
                    var cpu = System.Diagnostics.Process.GetCurrentProcess(); var c0 = cpu.TotalProcessorTime; for (int i = 0; i < 12; i++) { Thread.Sleep(500); e.Tick(s); } cpu.Refresh();
                    Console.WriteLine("Idle with both switched on: " + ((cpu.TotalProcessorTime - c0).TotalSeconds / 6 * 100).ToString("0.0") + "% of a thread");
                    e.Apply(s, false, null); Is(sp.Id, Endpoint.DefaultId(0), "headset off: sound handed back"); Is(mi.Id, Endpoint.DefaultId(0, true), "headset off: mic handed back");
                }
            }
            finally
            {
                for (int i = 0; i < 3; i++) { if (before[i] != null) Endpoint.MakeDefault(before[i], i); if (mics[i] != null) Endpoint.MakeDefault(mics[i], i); }
                sp.Level = level; sink.Level = sinkLevel;
            }
            Is(string.Join(",", before), string.Join(",", Roles()), "outputs restored"); Is(string.Join(",", mics), Endpoint.DefaultId(0, true) + "," + Endpoint.DefaultId(1, true) + "," + Endpoint.DefaultId(2, true), "mics restored"); Is(Math.Round(level), Math.Round(sp.Level), "volume restored");
            Console.WriteLine("Handover: " + passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        // Takes over the sound like the helper does, then waits to be crashed by the test below.
        static int Hold()
        {
            StandIn();
            var s = new Settings(Path.Combine(Path.GetTempPath(), "headroom-none")); s.Mic.Noise = 2; s.OwnSurround = true;
            var e = new Engine(); e.Apply(s, true, null); Console.WriteLine("ready"); Console.ReadLine(); Guardian.CrashQuickly(); var t = new Thread(delegate() { throw new InvalidOperationException("Headroom crash test"); }); t.Start(); t.Join(); return 0;
        }

        static int Crash()
        {
            StandIn();
            var sp = Endpoint.Find(false); var mi = Endpoint.Find(true); string[] before = Roles(), mics = { Endpoint.DefaultId(0, true), Endpoint.DefaultId(1, true), Endpoint.DefaultId(2, true) }; double level = sp.Level;
            try
            {
                Endpoint.MakeDefault(sp.Id); Endpoint.MakeDefault(mi.Id);
                foreach (bool crash in new[] { true, false })
                {
                    var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetEntryAssembly().Location, "hold") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true });
                    p.StandardOutput.ReadLine(); Is(Virtual.Surround.Id, Endpoint.DefaultId(0), "sound was taken over"); Is(Virtual.MicOutput.Id, Endpoint.DefaultId(0, true), "mic was taken over");
                    bool restart = false; var w = new Thread(delegate() { restart = Guardian.Wait(p.Id.ToString()); }); w.Start(); if (crash) Thread.Sleep(21000); else Thread.Sleep(300);
                    var t = System.Diagnostics.Stopwatch.StartNew(); if (crash) p.StandardInput.WriteLine(); else p.Kill(); w.Join(20000);
                    Console.WriteLine((crash ? "Crash" : "Ended in Task Manager") + ": repaired after " + t.ElapsedMilliseconds + " ms, restart=" + restart);
                    Is(sp.Id, Endpoint.DefaultId(0), "sound is back on the headset"); Is(mi.Id, Endpoint.DefaultId(0, true), "mic is back"); Is(crash, restart, "only restarts after a crash"); Is(true, t.ElapsedMilliseconds < 3000, "sound is back within three seconds");
                }
            }
            finally { for (int i = 0; i < 3; i++) { if (before[i] != null) Endpoint.MakeDefault(before[i], i); if (mics[i] != null) Endpoint.MakeDefault(mics[i], i); } sp.Level = level; }
            Is(string.Join(",", before), string.Join(",", Roles()), "outputs restored"); Console.WriteLine("Crash: " + passed + " passed, " + failed + " failed"); return failed == 0 ? 0 : 1;
        }

        static string[] Roles() { return new[] { Endpoint.DefaultId(0), Endpoint.DefaultId(1), Endpoint.DefaultId(2) }; }

        // Uses real Windows audio: switches output there and back, tries each surround format, opens the test sounds. Restores everything.
        static int Audio()
        {
            var sp = Endpoint.Find(false); var mi = Endpoint.Find(true); string dir = Path.Combine(Path.GetTempPath(), "headroom-test-" + Guid.NewGuid().ToString("N"));
            string[] before = Roles(); string format = Spatial.Read(sp.Id);
            try
            {
                if (!sp.IsDefault)
                {
                    var sw = new Switcher(dir);
                    sw.Update(false, true); Is(before[0], Endpoint.DefaultId(0), "headset off at start changes nothing");
                    sw.Update(true, true); Is(sp.Id, Endpoint.DefaultId(0), "sound moves to the headset"); Is(sp.Id, Endpoint.DefaultId(2), "calls move too");
                    sw.Update(false, true); Is(string.Join(",", before), string.Join(",", Roles()), "sound goes back");
                }
                Sound.Play(sp.Id, Sound.Burst(6), 8); passed++;
                Sound.Play(sp.Id, Sound.Chime(true), 2); passed++;
                int calls = 0; var pcm = Sound.Record(mi.Id, 1, delegate { calls++; }); Is(10, calls, "mic levels arrive"); Console.WriteLine("Mic peak " + Sound.Peak(pcm, 0, pcm.Length).ToString("0.000"));
                foreach (var f in Spatial.Available(sp.Id))
                {
                    string result = "timed out"; var done = new ManualResetEvent(false);
                    Spatial.Set(sp.Id, f.Id, delegate(string m) { result = m ?? "ok"; done.Set(); }); done.WaitOne(6000); Thread.Sleep(300);
                    Console.WriteLine(f.Name + ": " + result + ", active=" + (Spatial.Read(sp.Id) == f.Id));
                }
            }
            finally
            {
                var done = new ManualResetEvent(false); Spatial.Set(sp.Id, format, delegate { done.Set(); }); done.WaitOne(6000); Thread.Sleep(300);
                for (int i = 0; i < 3; i++) if (before[i] != null && Endpoint.DefaultId(i) != before[i]) Endpoint.MakeDefault(before[i], i);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            Is(format, Spatial.Read(sp.Id), "surround restored"); Is(string.Join(",", before), string.Join(",", Roles()), "outputs restored");
            Console.WriteLine("Audio: " + passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        // Sends "Reddit EQ" to the real headset. Not restorable, so only run it when that's wanted.
        static int Eq()
        {
            var p = new Settings(Settings.DefaultFolder).Find("Reddit EQ"); var h = new Headset(HidTransport.Find); h.Refresh();
            if (p == null || !Until(delegate { return h.State.AutoOff != null; })) { Console.WriteLine("Not connected"); return 1; }
            h.SetEq(p.Gains, null); Thread.Sleep(1000); Console.WriteLine("Sent"); h.Dispose(); return 0;
        }

        static void Games(string dir)
        {
            var f = new FakeHeadset(); var h = new Headset(delegate { return f; }); h.Refresh();
            Until(delegate { return h.State.AutoOff != null; });
            string me = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            var s = new Settings(Path.Combine(dir, "games")); s.Games.Add(new Game { Exe = me, Sound = "Footsteps" }); s.Current = s.Find("Warm bass").Gains;
            var w = new Window { Width = 200, Height = 80, Left = 0, Top = 0, WindowStyle = WindowStyle.ToolWindow, Title = "Headroom test" };
            var g = new GameWatch(delegate(double[] c) { h.SetEq(c ?? s.Current, null); }, delegate { return s; });
            lock (f.Written) f.Written.Clear();
            w.Show(); w.Activate();
            for (int i = 0; i < 40 && !g.Playing; i++) { w.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); Thread.Sleep(15); }
            Console.WriteLine("Windows reported the front window by itself: " + g.Playing);
            g.Front(new System.Windows.Interop.WindowInteropHelper(w).Handle); w.Close();
            Is(true, g.Playing, "game noticed"); Is(true, Until(delegate { lock (f.Written) return f.Written.Count == 10; }), "game sound is sent once");
            lock (f.Written) Is((byte)0xFE, f.Written[0][7], "it's the game's sound (-3 dB bass)");
            g.Check(); Is(true, g.Playing, "keeps it while the game is open");
            g.Dispose(); Is(true, Until(delegate { lock (f.Written) return f.Written.Count == 20; }), "your sound comes back");
            lock (f.Written) Is((byte)0x01, f.Written[10][7], "it's your sound (+4 dB bass)");
            h.Dispose();
        }

        // Only switches DTS off once re-applying "on" is known to work, so it can always be restored.
        static int Dts()
        {
            string id = Endpoint.Find(false).Id;
            Console.WriteLine("Before: " + Spatial.Read(id));
            if (Spatial.Read(id) != Spatial.Dts) { Console.WriteLine("DTS isn't on; not touching it"); return 1; }
            string again = SetDts(id, true); Console.WriteLine("Re-apply on: " + again);
            if (!again.StartsWith("ok")) return 1;
            Console.WriteLine("Off: " + SetDts(id, false));
            string back = SetDts(id, true); Console.WriteLine("Back on: " + back);
            return back == "ok, now " + Spatial.Dts ? 0 : 1;
        }

        // Changes each setting on the real headset for a moment, then puts it back. Leaves the equaliser alone.
        static int Live()
        {
            var h = new Headset(HidTransport.Find);
            h.Failed += delegate(string m) { Console.WriteLine("Headset: " + m); };
            h.Refresh();
            if (!Until(delegate { return h.State.AutoOff != null; })) { Console.WriteLine("Headset not connected"); return 1; }
            var was = h.State;
            bool side = was.Sidetone.Value, prompts = was.Prompts.Value, muted = was.MicMuted.Value; int off = was.AutoOff.Value;
            int other = off == 600 ? 1800 : 600;
            try
            {
                h.SetSidetone(!side); Is(true, Until(delegate { return h.State.Sidetone == !side; }), "sidetone changes");
                h.SetPrompts(!prompts); Is(true, Until(delegate { return h.State.Prompts == !prompts; }), "voice prompts change");
                h.SetAutoOff(other); Is(true, Until(delegate { return h.State.AutoOff == other; }), "timer changes");
                h.SetMicMute(!muted); Is(true, Until(delegate { return h.State.MicMuted == !muted; }), "mic mute changes");
            }
            finally { h.SetMicMute(muted); h.SetSidetone(side); h.SetPrompts(prompts); h.SetAutoOff(off); Thread.Sleep(1500); }
            h.Refresh(); Thread.Sleep(1500);
            var now = h.State;
            Is(side, now.Sidetone, "sidetone restored"); Is(prompts, now.Prompts, "prompts restored"); Is(off, now.AutoOff, "timer restored"); Is(muted, now.MicMuted, "mic restored");
            h.Dispose();
            Console.WriteLine("Live: " + passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        static void Shots(string folder, string dir)
        {
            Directory.CreateDirectory(folder); Summon.Name += ".Test";
            var app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            foreach (string page in new[] { "Home", "Sound", "Surround", "Mic", "Apps", "Settings" }) Shot(folder, "real-" + page, dir, true, true, 1040, page);
            Shot(folder, "light-Home", dir, false, true, 1040, "Home");
            Shot(folder, "demo-Settings", dir, true, true, 1040, "Settings"); Shot(folder, "demo-Mute", dir, true, true, 1040, "Settings"); Shot(folder, "light-Mute", dir, false, true, 1040, "Settings");
            Shot(folder, "demo-Room", dir, true, true, 1040, "Surround");
            foreach (string page in new[] { "Home", "Sound", "Mic" }) Shot(folder, "demo-" + page, dir, true, true, 1040, page);
            Shot(folder, "light-Sound", dir, false, true, 1040, "Sound");
            Shot(folder, "ask-Home", dir, true, true, 1040, "Home"); Shot(folder, "none-Home", dir, true, false, 1040, "Home");
            foreach (string page in new[] { "Home", "Settings" }) Shot(folder, "other-" + page, dir, false, true, 1040, page);
            Shot(folder, "narrow-Sound", dir, true, true, 800, "Sound"); Shot(folder, "narrow-Home", dir, true, true, 800, "Home"); Shot(folder, "demo-Surround", dir, true, true, 1040, "Surround"); Shot(folder, "demo-Apps", dir, true, true, 1040, "Apps");
        }

        static void Shot(string folder, string name, string dir, bool dark, bool plugged, double width, string page)
        {
            var settings = new Settings(Path.Combine(dir, name)); settings.Games.Add(new Game { Exe = "example-game", Sound = "Footsteps" }); settings.OwnSurround = name == "demo-Room"; if (name == "demo-Settings" || name.EndsWith("Mute")) { settings.SyncMute = true; settings.Light = 1; } if (name == "demo-Room" || name == "demo-Mic") { settings.Mic.Noise = 2; settings.Mic.Rumble = true; }
            if (!name.StartsWith("real")) settings.Presets.RemoveAll(delegate(Preset p) { return !p.BuiltIn; }); // your own sounds stay out of public pictures
            if (plugged && !name.StartsWith("real")) { settings.Active = "Cloud III S Full"; settings.Current = settings.Find(settings.Active).Gains; }
            if (name.StartsWith("ask")) { settings.Current = null; settings.Active = null; settings.EqAllowed = false; }
            var f = new FakeHeadset();
            bool real = name.StartsWith("real"); // your actual headset and Windows audio, read only
            var other = new FakeModel(Headroom.Model.From("vid_03f0&pid_098d"), 4, "21 BB 03 00", "21 BB 03 02", "21 BB 0B 00", "21 BB 0B 62", "21 BB 0C 00", "21 BB 0C 00", "21 BB 0A 00", "21 BB 0A 00", "21 BB 05 00", "21 BB 05 01", "21 BB 09 00", "21 BB 09 01", "21 BB 07 00", "21 BB 07 1E");
            var h = new Headset(real ? (Func<ITransport>)HidTransport.Find : delegate { return !plugged ? null : name.StartsWith("other") ? other : (ITransport)f; });
            var main = new MainWindow(h, settings, real, dark); var w = main.Window; main.Show(page);
            w.Width = width; w.Height = page == "Surround" ? 1000 : page == "Settings" ? 1900 : 740; w.Left = -4000; w.WindowStartupLocation = WindowStartupLocation.Manual; w.ShowActivated = false; w.ShowInTaskbar = false;
            w.Show();
            if (!real && plugged && !name.StartsWith("other"))
            {
                // The test headset has no Windows audio device, so the pictures get a volume and the usual surround formats.
                ((System.Windows.Controls.StackPanel)w.FindName("VolumePanel")).Visibility = Visibility.Visible; ((System.Windows.Controls.Slider)w.FindName("Volume")).Value = 54; ((System.Windows.Controls.TextBlock)w.FindName("VolumeText")).Text = "54%";
                main.ShowFormats(new List<SpatialFormat>(Spatial.All), settings.OwnSurround ? "" : Spatial.Dts, settings.OwnSurround);
            }
            if (page == "Sound") { w.UpdateLayout(); var line = ((System.Windows.Shapes.Path)w.FindName("CurveLine")).Data; Is(true, line != null && line.Bounds.Width > 300, "the curve spans the equaliser"); }
            if (name == "narrow-Home")
            {
                var mute = (System.Windows.Controls.Button)w.FindName("Mute"); Is(true, Until(delegate { w.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); return mute.IsEnabled; }), "mute is ready"); mute.Content = "Mic muted. Unmute"; w.UpdateLayout();
                var text = new FormattedText((string)mute.Content, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.Black);
                Is(true, text.Width + 24 <= mute.ActualWidth, "the mute button fits its text in the smallest window");
            }
            if (name == "demo-Sound")
            {
                var device = (System.Windows.Controls.RadioButton)w.FindName("NavDevice"); var tabs = (UIElement)w.FindName("Tabs");
                main.Show("Settings"); Is(true, device.IsChecked == false && tabs.Visibility != Visibility.Visible, "settings has no headset tabs");
                device.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Is(true, device.IsChecked == true && ((UIElement)w.FindName("Sound")).Visibility == Visibility.Visible && tabs.Visibility == Visibility.Visible, "Headset goes back to the tab you were on");
            }
            if (name.StartsWith("ask"))
            {
                for (int i = 0; i < 40; i++) { w.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); Thread.Sleep(15); }
                ((System.Windows.Controls.WrapPanel)w.FindName("QuickChips")).Children[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Thread.Sleep(200); lock (f.Written) Is(false, f.Written.Exists(delegate(byte[] p) { return p[3] == 0; }), "nothing changes on the headset before you agree");
            }
            if (name == "demo-Settings")
            {
                Action settle = delegate { for (int i = 0; i < 20; i++) { w.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); Thread.Sleep(15); } };
                w.WindowState = WindowState.Minimized; settle(); Is(false, main.Tucked, "minimising stays normal while the setting is off"); w.WindowState = WindowState.Normal; settle();
                settings.ToTray = true; w.WindowState = WindowState.Minimized; settle(); Is(true, main.Tucked && !w.IsVisible, "minimising moves the window to the tray");
                Is("78", main.TuckLabel, "the icon by the clock shows the battery"); f.Battery = 41; h.RefreshBattery(); settle(); Is("41", main.TuckLabel, "and keeps it up to date");
                f.Event(12, 0); settle(); Is("–", main.TuckLabel, "a headset that's off has no level"); f.Event(12, 1); settle(); settle(); f.Battery = 78; h.RefreshBattery(); settle(); Is("78", main.TuckLabel, "and it's back when the headset is");
                using (var one = BatteryIcon.Picture("78", false, false)) one.Save(Path.Combine(folder, "tray.png"));
                using (Summon.Listen(delegate { w.Dispatcher.BeginInvoke(new Action(main.Untuck)); })) { Is(true, Summon.Call(), "a second start finds the window"); settle(); }
                Is(true, !main.Tucked && w.IsVisible && w.WindowState == WindowState.Normal, "and brings it back");
                settings.Save(); Is(true, new Settings(settings.Folder).ToTray, "the tray setting is kept"); w.Left = -4000;
            }
            DateTime end = DateTime.Now.AddMilliseconds(900);
            while (DateTime.Now < end) { w.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); Thread.Sleep(15); }
            if (name.EndsWith("Mute")) { ((System.Windows.Controls.ScrollViewer)w.FindName("Scroll")).ScrollToEnd(); w.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); }
            var root = (FrameworkElement)w.Content;
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var v = new DrawingVisual();
            using (var c = v.RenderOpen())
            {
                c.DrawRectangle(w.Background, null, new Rect(0, 0, bmp.Width, bmp.Height));
                c.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, root.ActualWidth, root.ActualHeight) }, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            }
            bmp.Render(v);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
            using (var o = File.Create(Path.Combine(folder, name + ".png"))) png.Save(o);
            w.Close(); h.Dispose();
        }
    }
}
