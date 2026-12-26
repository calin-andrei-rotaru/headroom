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
        public double Width = 0.5, Distance = 0.3; // Headroom surround, 0 to 1
        public MicOptions Mic = new MicOptions();
        public int MuteKey, SoundKey; // see Shortcut; 0 = none
        public readonly List<Preset> Presets = new List<Preset>();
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
            Presets.Add(new Preset("Warm bass", true, 4, 3.5, 2, 1, 0, 0, 0, 0, 0, 0));
            Presets.Add(new Preset("Footsteps", true, -3, -2, -1, 0, 0, 1, 3, 3.5, 2, 0));
            Presets.Add(new Preset("Clear voices", true, -3, -2, 0, 0, 1, 2, 2.5, 1.5, 0, 0));
            Folder = folder;
            if (File.Exists(file)) Load();
            else foreach (var p in Ngenuity.Import()) Add(p);
        }

        public static string DefaultFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Headroom"); }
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
            s.AppendLine("mic|" + Mic.Save());
            s.AppendLine(string.Format(CultureInfo.InvariantCulture, "surround|{0}|{1:0.##}|{2:0.##}", OwnSurround ? 1 : 0, Width, Distance));
            s.AppendLine("keys|" + MuteKey + "|" + SoundKey);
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
                else if (f[0] == "keys" && f.Length == 3) { int.TryParse(f[1], out MuteKey); int.TryParse(f[2], out SoundKey); }
                else if (f[0] == "game" && f.Length == 4 && f[1] != "") Games.Add(new Game { Exe = f[1], Sound = f[2] == "" ? null : f[2], Surround = f[3] == "" ? null : f[3] });
            }
        }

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

        public static List<Preset> Import()
        {
            var found = new List<Preset>();
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"NGENUITY\preferences.json");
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

        static void Take(string name, object[] sets, List<Preset> found)
        {
            if (name == null || Array.IndexOf(Stock, name) >= 0 || sets == null || sets.Length == 0) return;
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
