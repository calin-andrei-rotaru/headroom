using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Headroom
{
    public sealed class Preset
    {
        public string Name; public double[] Gains; public bool BuiltIn;
        public Preset(string name, bool builtIn, params double[] gains) { Name = name; BuiltIn = builtIn; Gains = gains; }
    }

    // A null sound or surround means "leave it as it is".
    public sealed class Game { public string Exe, Sound, Surround; }

    public sealed class Settings
    {
        public readonly List<Game> Games = new List<Game>();
        public bool AutoSwitch, OwnSurround;
        public string Output, Microphone; // chosen devices; null = find a HyperX headset
        public bool EqOnPc;               // shape the sound on the PC even if the headset could do it
        public bool ToTray;               // minimising puts the window by the clock
        public bool EqAllowed;            // the user knows that the headset's old curve gets replaced
        public bool EqOff;                // playing flat for a moment, to compare
        public double Width = 0.5, Distance = 0.3; // Headroom surround, 0 to 1
        public MicOptions Mic = new MicOptions();
        public readonly int[] Keys = new int[Shortcut.Names.Length]; // see Shortcut; 0 = none
        public bool CheckUpdates;         // ask GitHub for a newer version when the window opens
        public bool AutoMic, SyncMute, PressTwice; // microphone follows the headset; mute matches Windows; two presses change microphone
        public int Light, Corner = 3;     // on-screen mic light: 0 off, 1 while muted, 2 always; see MicLight.Set
        public int LowBattery = 15;       // percent, 0 = no warning
        public readonly List<Preset> Presets = new List<Preset>();
        public string Picture;       // colour of the headset photo, or a file of your own; see Pictures.Pick
        public string Active;        // last preset applied from this app
        public double[] Current;     // last curve sent from this app; null = never sent
        public readonly string Folder;
        readonly string file;
        DateTime stamp;

        // True when the window or the helper has saved since this copy was read.
        public bool Outdated { get { return File.Exists(file) && File.GetLastWriteTimeUtc(file) != stamp; } }

        public Game FindGame(string exe)
        {
            return Games.Find(delegate(Game g) { return string.Equals(g.Exe, exe, StringComparison.OrdinalIgnoreCase); });
        }

        public Settings(string folder)
        {
            file = Path.Combine(folder, "settings.txt");
            Presets.Add(new Preset("Flat", true, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
            // Guided by published reviews: fuller lows without the boom around 250 Hz, voices forward, less edge at 8 kHz.
            Presets.Add(new Preset("Cloud III S Full", true, 4, 4, 2, 0, 0, 0, 1.5, 2, -1, 0));
            Presets.Add(new Preset("Cloud III S Deep bass", true, 6, 6, 3, -1, 0, 0, 1.5, 2, -1, 0));
            Presets.Add(new Preset("Cloud III S Clear", true, 2.5, 2.5, 1, -1, 0, 1, 2, 2.5, -1, 0));
            Presets.Add(new Preset("Warm bass", true, 4, 3.5, 2, 1, 0, 0, 0, 0, 0, 0));
            Presets.Add(new Preset("Footsteps", true, -3, -2, -1, 0, 0, 1, 3, 3.5, 2, 0));
            Presets.Add(new Preset("Clear voices", true, -3, -2, 0, 0, 1, 2, 2.5, 1.5, 0, 0));
            Folder = folder;
            if (File.Exists(file)) Load();
            else foreach (var p in Ngenuity.Import()) Add(p);
            if (Current != null) EqAllowed = true; // saved by a version that had already replaced it
        }

        public void UseDevices() { Endpoint.PickedOutput = Output; Endpoint.PickedMic = Microphone; }

        // Headsets without their own equaliser get one on the PC.
        public bool ShapeOnPc(Model m) { return EqOnPc || m == null || !m.HasEq; }

        // What the PC should apply, or null for nothing.
        public double[] PcCurve(Model m)
        {
            return EqOff || Current == null || !ShapeOnPc(m) || Array.TrueForAll(Current, delegate(double g) { return g == 0; }) ? null : Current;
        }

        public static string OtherFolder; // tests use their own
        public static string DefaultFolder
        {
            get { return OtherFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Headroom"); }
        }

        public Preset Find(string name)
        {
            return Presets.Find(delegate(Preset p) { return string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase); });
        }

        // Returns null if the name can't be used.
        public Preset Add(Preset p)
        {
            string name = (p.Name ?? "").Replace("|", " ").Replace("\r", " ").Replace("\n", " ").Trim();
            if (name.Length > 24) name = name.Substring(0, 24).Trim();
            if (name.Length == 0) return null;
            var old = Find(name);
            if (old != null && old.BuiltIn) return null;
            if (old != null) { old.Gains = p.Gains; return old; }
            var made = new Preset(name, false, p.Gains);
            Presets.Add(made);
            return made;
        }

        public void Save()
        {
            var s = new StringBuilder();
            if (Active != null) s.AppendLine("active|" + Active);
            if (Current != null) s.AppendLine("current|" + Join(Current));
            foreach (var p in Presets) if (!p.BuiltIn) s.AppendLine("preset|" + p.Name + "|" + Join(p.Gains));
            if (AutoSwitch) s.AppendLine("autoswitch");
            if (AutoMic) s.AppendLine("automic");
            if (SyncMute) s.AppendLine("syncmute");
            if (PressTwice) s.AppendLine("presstwice");
            s.AppendLine("light|" + Light + "|" + Corner);
            s.AppendLine("lowbattery|" + LowBattery);
            if (EqOnPc) s.AppendLine("eqonpc");
            if (ToTray) s.AppendLine("totray");
            if (EqAllowed) s.AppendLine("eqallowed");
            if (EqOff) s.AppendLine("eqoff");
            if (Picture != null) s.AppendLine("picture|" + Picture);
            if (Output != null) s.AppendLine("output|" + Output);
            if (Microphone != null) s.AppendLine("microphone|" + Microphone);
            s.AppendLine("mic|" + Mic.Save());
            s.AppendLine(string.Format(CultureInfo.InvariantCulture, "surround|{0}|{1:0.##}|{2:0.##}", OwnSurround ? 1 : 0, Width, Distance));
            s.AppendLine("keys|" + string.Join("|", Keys));
            if (CheckUpdates) s.AppendLine("checkupdates");
            foreach (var g in Games) s.AppendLine("game|" + g.Exe + "|" + g.Sound + "|" + g.Surround);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file + ".new", s.ToString(), Encoding.UTF8);
            if (File.Exists(file)) File.Replace(file + ".new", file, null); else File.Move(file + ".new", file);
            stamp = File.GetLastWriteTimeUtc(file);
        }

        void Load()
        {
            stamp = File.GetLastWriteTimeUtc(file);
            foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
            {
                string[] f = line.Split('|'); double[] g;
                if (f[0] == "active" && f.Length == 2) Active = f[1];
                else if (f[0] == "current" && f.Length == 2 && Parse(f[1], out g)) Current = g;
                else if (f[0] == "preset" && f.Length == 3 && Parse(f[2], out g)) Add(new Preset(f[1], false, g));
                else if (f[0] == "mic" && f.Length == 2) Mic = MicOptions.Load(f[1]);
                else if (f[0] == "surround" && f.Length == 4) { OwnSurround = f[1] == "1"; Width = Unit(f[2], 0.5); Distance = Unit(f[3], 0.3); }
                else if (f[0] == "autoswitch") AutoSwitch = true;
                else if (f[0] == "automic") AutoMic = true;
                else if (f[0] == "syncmute") SyncMute = true;
                else if (f[0] == "presstwice") PressTwice = true;
                else if (f[0] == "light" && f.Length == 3) { Light = Whole(f[1], 2, 0); Corner = Whole(f[2], 3, 3); }
                else if (f[0] == "lowbattery" && f.Length == 2) LowBattery = Whole(f[1], 50, 15);
                else if (f[0] == "eqonpc") EqOnPc = true;
                else if (f[0] == "totray") ToTray = true;
                else if (f[0] == "eqallowed") EqAllowed = true;
                else if (f[0] == "eqoff") EqOff = true;
                else if (f[0] == "picture" && f.Length == 2) Picture = f[1];
                else if (f[0] == "output" && f.Length == 2) Output = f[1];
                else if (f[0] == "microphone" && f.Length == 2) Microphone = f[1];
                else if (f[0] == "keys") { for (int i = 0; i < Keys.Length && i + 1 < f.Length; i++) int.TryParse(f[i + 1], out Keys[i]); }
                else if (f[0] == "checkupdates") CheckUpdates = true;
                else if (f[0] == "game" && f.Length == 4 && f[1] != "") Games.Add(new Game { Exe = f[1], Sound = f[2] == "" ? null : f[2], Surround = f[3] == "" ? null : f[3] });
            }
        }

        static int Whole(string s, int most, int fallback) { int v; return int.TryParse(s, out v) && v >= 0 && v <= most ? v : fallback; }

        static double Unit(string s, double fallback)
        {
            double v; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0 && v <= 1 ? v : fallback;
        }

        public static string Join(double[] g)
        {
            return string.Join(",", Array.ConvertAll(g, delegate(double d) { return d.ToString("0.##", CultureInfo.InvariantCulture); }));
        }

        public static bool Parse(string s, out double[] g)
        {
            string[] f = s.Split(','); g = new double[10];
            if (f.Length != 10) return false;
            for (int i = 0; i < 10; i++)
            {
                if (!double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out g[i]) || double.IsNaN(g[i])) return false;
                g[i] = Math.Max(-Protocol.MaxGain, Math.Min(Protocol.MaxGain, g[i]));
            }
            return true;
        }
    }

    // First run only: copies your own 10-band presets out of NGENUITY's settings file.
    public static class Ngenuity
    {
        static readonly string[] Stock = { "Bass Boost", "Bass Cut", "Treble Boost", "Treble Cut", "Balanced", "Gaming", "VoiceChat", "High Boost", "Mid Boost", "Low Boost" };

        // The sound last selected in NGENUITY, which is most likely what the headset plays now. Null if unknown.
        public static Preset Selected()
        {
            try { string f = File_(); return File.Exists(f) ? Selected(Parse(File.ReadAllText(f))) : null; }
            catch (Exception) { return null; }
        }

        public static Preset Selected(object root)
        {
            var guids = new List<string>(); Find(root, "SelectedOutputEqualizerPresetGuid", guids);
            foreach (string g in guids) { var p = ByGuid(root, g); if (p != null) return p; }
            return null;
        }

        static void Find(object o, string key, List<string> found)
        {
            var list = o as object[]; if (list != null) { foreach (object x in list) Find(x, key, found); return; }
            var d = o as Dictionary<string, object>; if (d == null) return;
            foreach (var p in d) if (p.Key == key && p.Value is string) found.Add((string)p.Value); else Find(p.Value, key, found);
        }

        static Preset ByGuid(object o, string guid)
        {
            var list = o as object[]; if (list != null) { foreach (object x in list) { var p = ByGuid(x, guid); if (p != null) return p; } return null; }
            var d = o as Dictionary<string, object>; if (d == null) return null;
            object id, name, sets;
            if (d.TryGetValue("Guid", out id) && id as string == guid && d.TryGetValue("Name", out name) && d.TryGetValue("BandsCollection", out sets))
            {
                var found = new List<Preset>(); Take(name as string, sets as object[], found, true); return found.Count == 0 ? null : found[0];
            }
            foreach (object x in d.Values) { var p = ByGuid(x, guid); if (p != null) return p; }
            return null;
        }

        static string File_() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"NGENUITY\preferences.json"); }

        public static List<Preset> Import()
        {
            var found = new List<Preset>();
            try
            {
                string f = File_();
                if (File.Exists(f)) Walk(Parse(File.ReadAllText(f)), found);
            }
            catch (Exception) { found.Clear(); } // a changed file format just means nothing to import
            return found;
        }

        static object Parse(string base64)
        {
            var js = new System.Web.Script.Serialization.JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            return js.DeserializeObject(Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim())));
        }

        static void Walk(object o, List<Preset> found)
        {
            var list = o as object[];
            if (list != null) { foreach (object x in list) Walk(x, found); return; }
            var d = o as Dictionary<string, object>;
            if (d == null) return;
            object name, sets;
            if (d.TryGetValue("Name", out name) && d.TryGetValue("BandsCollection", out sets)) { Take(name as string, sets as object[], found); return; }
            foreach (object x in d.Values) Walk(x, found);
        }

        static void Take(string name, object[] sets, List<Preset> found, bool stock = false)
        {
            if (name == null || !stock && Array.IndexOf(Stock, name) >= 0 || sets == null || sets.Length == 0) return;
            if (found.Exists(delegate(Preset p) { return p.Name == name; })) return;
            var bands = sets[0] as object[];
            if (bands == null || bands.Length != 10) return;
            var g = new double[10];
            double last = 0;
            for (int i = 0; i < 10; i++)
            {
                var b = (Dictionary<string, object>)bands[i];
                double hz = Convert.ToDouble(b["Frequency"], CultureInfo.InvariantCulture);
                if (hz <= last) return; // parametric curve, doesn't map onto fixed bands
                last = hz;
                g[i] = Math.Round(Convert.ToDouble(b["Gain"], CultureInfo.InvariantCulture), 2);
            }
            found.Add(new Preset(name, false, g));
        }
    }
}
