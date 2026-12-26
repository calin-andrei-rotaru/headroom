using System;
using System.Collections.Generic;

namespace Headroom
{
    // Something a headset can be asked about or told to change.
    public enum Topic { None, Link, Battery, Charging, Mute, Sidetone, SideLevel, Prompts, AutoOff }

    // How to talk to one family of headsets. Ask and Set return null for anything it can't do.
    // Apart from the Cloud III S, these follow the notes published by the HyperHeadset (MIT) and HeadsetControl
    // projects and haven't been tried on real hardware, so every change is read back and checked.
    public abstract class Model
    {
        public string Name;
        public int[] Ids;              // USB vendor << 16 | product
        public int Page, Usage;        // where its controls live; 0 = not known, so look for one that answers
        public double Hours;           // HyperX's battery rating; 0 = not known
        public bool Tested, HasEq;
        public int[] Timers = { 0, 600, 1200, 1800 }; // choices for switching off when silent, in seconds
        public int SideMin, SideMax;   // how loud your own voice can be, in the headset's own steps; equal = can't be changed
        public bool Wired;             // on a cable: always on, no battery, and answers only when asked
        public byte Prime;             // input report to fetch before each command, if the headset wants that

        public abstract byte[] Ask(Topic t);
        public virtual byte[] Set(Topic t, int value) { return null; }
        // Reads a packet from the headset into the state. Returns what it was about.
        public abstract Topic Parse(byte[] p, HeadsetState s);

        public bool Can(Topic t) { return Ask(t) != null && Set(t, 0) != null; }

        public static readonly Model[] All =
        {
            new CloudThreeS(),
            new CloudThreeWired(),
            new SixtySix("Cloud III Wireless", 120, 0x03F005B7, 0x03F00C9D) { SideMax = 5 },
            new SixtySix("Cloud II Core Wireless", 0, 0x03F0069F, 0x03F00995),
            new SixBb("Cloud II Wireless", 30, 0x03F00696, 0x03F0018B, 0x03F01718) { Page = 0xFF90, Usage = 0x0303 },
            new SixBb("Cloud Stinger 2 Wireless", 20, 0x03F00D93),
            new Kingston("Cloud II Wireless", 30, 0x09511718) { Status = true },
            new Kingston("Cloud II Wireless", 30, 0x09510B92),
            new Kingston("Cloud Flight S", 0, 0x095116EA, 0x095116EB),
            new AlphaWireless(),
            new AlphaTwo(),
            new Flight()
        };

        // Finds the model in a device path such as "...vid_03f0&pid_02cc..."
        public static Model From(string path)
        {
            path = path.ToLowerInvariant();
            foreach (var m in All)
                foreach (int id in m.Ids)
                    if (path.Contains("vid_" + (id >> 16).ToString("x4") + "&pid_" + (id & 0xFFFF).ToString("x4"))) return m;
            return null;
        }

        protected static byte[] Packet(int size, params byte[] start) { var p = new byte[size]; Array.Copy(start, p, start.Length); return p; }

        // Reads a value that means the same in most families.
        protected static Topic Store(HeadsetState s, Topic t, int v)
        {
            if (t == Topic.Battery) { if (v <= 100) s.Battery = v; }
            else if (t == Topic.Charging) s.Charging = v;
            else if (t == Topic.Mute) s.MicMuted = v == 1;
            else if (t == Topic.Sidetone) s.Sidetone = v == 1;
            else if (t == Topic.Prompts) s.Prompts = v == 1;
            else if (t == Topic.AutoOff) s.AutoOff = v * 60; // minutes
            else if (t == Topic.Link) s.Linked = v == 1;
            return t;
        }
    }

    sealed class CloudThreeS : Model
    {
        public CloudThreeS()
        {
            Name = "Cloud III S"; Hours = 120; Tested = HasEq = true; Ids = new[] { 0x03F002CC, 0x03F006BE }; Page = Protocol.UsagePage; Usage = Protocol.Usage; SideMin = -6; SideMax = 6;
        }
        static readonly Dictionary<Topic, byte> get = new Dictionary<Topic, byte> { { Topic.Link, Protocol.GetLink }, { Topic.Battery, Protocol.GetBattery }, { Topic.Charging, Protocol.GetCharging },
            { Topic.Mute, Protocol.GetMicMute }, { Topic.Sidetone, Protocol.GetSidetone }, { Topic.SideLevel, Protocol.GetSideLevel }, { Topic.Prompts, Protocol.GetPrompts }, { Topic.AutoOff, Protocol.GetAutoOff } };
        public override byte[] Ask(Topic t) { return Protocol.Get(get[t]); }
        public override byte[] Set(Topic t, int v)
        {
            byte on = (byte)(v != 0 ? 1 : 0);
            return t == Topic.Mute ? Protocol.Set(Protocol.SetMicMute, on) : t == Topic.Sidetone ? Protocol.Set(Protocol.SetSidetone, on) : t == Topic.SideLevel ? Protocol.Set(Protocol.SetSideLevel, (byte)Math.Max(SideMin, Math.Min(SideMax, v)))
                : t == Topic.Prompts ? Protocol.Set(Protocol.SetPrompts, on) : t == Topic.AutoOff ? Protocol.AutoOff(v) : null;
        }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (p.Length < 8) return Topic.None;
            if (p[0] == Protocol.Event)
            {
                byte e = p[4];
                return Store(s, e == Protocol.EvLink ? Topic.Link : e == Protocol.EvBattery ? Topic.Battery : e == Protocol.EvMicMute ? Topic.Mute
                    : e == Protocol.EvSidetone ? Topic.Sidetone : e == Protocol.EvCharging ? Topic.Charging : Topic.None, p[5]);
            }
            if (p[0] != Protocol.Command || p[3] != 1) return Topic.None;
            foreach (var g in get)
            {
                if (g.Value != p[5]) continue;
                if (g.Key == Topic.Link) s.Linked = p[6] == 2;
                else if (g.Key == Topic.AutoOff) { if (p[6] != 0xFF || p[7] != 0xFF) s.AutoOff = p[6] << 8 | p[7]; }
                else if (g.Key == Topic.SideLevel) { int db = (sbyte)p[6]; if (db >= SideMin && db <= SideMax) s.SideLevel = db; } // 0xFF is -1 dB here, not "no value"
                else if (p[6] != 0xFF) Store(s, g.Key, p[6]);
                return g.Key;
            }
            return Topic.None;
        }
    }

    // Families that number their commands and answer with the same number.
    abstract class Numbered : Model
    {
        protected Dictionary<Topic, byte> Get, Change; // command numbers
        protected abstract byte[] Build(byte command, byte value);
        public override byte[] Ask(Topic t) { byte c; return Get.TryGetValue(t, out c) ? Build(c, 0) : null; }
        public override byte[] Set(Topic t, int v) { byte c; return Change.TryGetValue(t, out c) ? Build(c, (byte)(t == Topic.AutoOff ? v / 60 : t == Topic.SideLevel ? Math.Max(SideMin, Math.Min(SideMax, v)) : v != 0 ? 1 : 0)) : null; }
        protected Topic About(byte command)
        {
            foreach (var g in Get) if (g.Value == command) return g.Key;
            foreach (var c in Change) if (c.Value == command) return c.Key;
            return Topic.None;
        }
    }

    // 66 [command] [value]
    sealed class SixtySix : Numbered
    {
        public SixtySix(string name, double hours, params int[] ids)
        {
            Name = name; Hours = hours; Ids = ids;
            Get = new Dictionary<Topic, byte> { { Topic.Link, 130 }, { Topic.Battery, 137 }, { Topic.Charging, 138 }, { Topic.Mute, 134 }, { Topic.Sidetone, 132 }, { Topic.AutoOff, 133 } };
            Change = new Dictionary<Topic, byte> { { Topic.Mute, 3 }, { Topic.Sidetone, 1 }, { Topic.AutoOff, 2 } };
        }
        // Only the Cloud III is known to take a loudness.
        public override byte[] Ask(Topic t) { return t != Topic.SideLevel ? base.Ask(t) : SideMax == 0 ? null : Build(136, 0); }
        public override byte[] Set(Topic t, int v) { return t != Topic.SideLevel ? base.Set(t, v) : SideMax == 0 ? null : Build(5, (byte)Math.Max(0, Math.Min(SideMax, v))); }
        protected override byte[] Build(byte c, byte v) { return Packet(62, 0x66, c, v); }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (p.Length < 5 || p[0] != 0x66) return Topic.None;
            if (p[1] == 136 && SideMax > 0) { if (p[2] <= SideMax) s.SideLevel = p[2]; return Topic.SideLevel; }
            Topic t = p[1] == 9 ? Topic.Sidetone : p[1] == 10 ? Topic.Mute : p[1] == 11 ? Topic.Link : p[1] == 12 ? Topic.Charging : p[1] == 13 ? Topic.Battery : About(p[1]);
            if (t == Topic.Battery) return p[2] == 0 && p[3] == 0 ? t : Store(s, t, p[4]);
            return Store(s, t, p[2]);
        }
    }

    // 06 FF BB [command] [value]
    sealed class SixBb : Numbered
    {
        public SixBb(string name, double hours, params int[] ids)
        {
            Name = name; Hours = hours; Ids = ids;
            Get = new Dictionary<Topic, byte> { { Topic.Link, 1 }, { Topic.Battery, 2 }, { Topic.Charging, 3 }, { Topic.Mute, 5 }, { Topic.Sidetone, 6 }, { Topic.AutoOff, 7 } };
            Change = new Dictionary<Topic, byte> { { Topic.Mute, 32 }, { Topic.Sidetone, 33 }, { Topic.AutoOff, 34 } };
        }
        protected override byte[] Build(byte c, byte v) { return Packet(52, 0x06, 0xFF, 0xBB, c, v); }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (p.Length < 8 || p[0] != 6 || p[1] != 0xFF || p[2] != 0xBB) return Topic.None;
            Topic t = About(p[3]);
            return Store(s, t, t == Topic.Battery ? p[7] : t == Topic.Link ? (p[4] == 1 || p[4] == 4 ? 1 : 0) : p[4]);
        }
    }

    // The older headsets HyperX sold under Kingston. They report mute but can't be told to mute.
    sealed class Kingston : Numbered
    {
        public bool Status; // can be told to play your own voice, and asked whether it does (seen on 0951:1718 only)
        public Kingston(string name, double hours, params int[] ids)
        {
            Name = name; Hours = hours; Ids = ids; Prime = 6;
            Get = new Dictionary<Topic, byte> { { Topic.Battery, 2 }, { Topic.Charging, 3 }, { Topic.AutoOff, 26 } };
            Change = new Dictionary<Topic, byte> { { Topic.AutoOff, 24 } };
        }
        protected override byte[] Build(byte c, byte v) { return Packet(62, 6, 0, 2, 0, 0x9A, 0, 0, 0x68, 0x4A, 0x8E, 0x0A, 0, 0, 0, 0xBB, c, v); }
        public override byte[] Ask(Topic t) { return t == Topic.Sidetone && Status ? Packet(62, 6, 0, 0, 0, 0xFF, 0, 0, 0x68, 0x4A, 0x8E) : base.Ask(t); }
        public override byte[] Set(Topic t, int v) { return t == Topic.Sidetone && Status ? Build(25, (byte)(v != 0 ? 1 : 0)) : base.Set(t, v); }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (Status && p.Length >= 5 && p[0] == 10 && p[3] == 3) { s.MicMuted = (p[4] & 2) != 0; s.Sidetone = (p[4] & 16) != 0; return Topic.Sidetone; }
            if (p.Length < 8 || p[0] != 11 || p[2] != 0xBB) return Topic.None;
            if (p[3] == 1) return Store(s, Topic.Link, p[4] == 1 || p[4] == 4 ? 1 : 0);
            if (p[3] == 8) return Store(s, Topic.Mute, p[4]);
            Topic t = About(p[3]);
            if (t == Topic.Battery) s.Linked = true; // there's no command to ask about the link; an answer proves it
            return Store(s, t, t == Topic.Battery ? p[7] : p[4]);
        }
    }

    // 21 BB [command] [value]
    sealed class AlphaWireless : Numbered
    {
        public AlphaWireless()
        {
            Name = "Cloud Alpha Wireless"; Hours = 300; Ids = new[] { 0x03F0098D, 0x03F01743, 0x03F01765 };
            Get = new Dictionary<Topic, byte> { { Topic.Link, 3 }, { Topic.Battery, 11 }, { Topic.Charging, 12 }, { Topic.Mute, 10 }, { Topic.Sidetone, 5 }, { Topic.Prompts, 9 }, { Topic.AutoOff, 7 } };
            Change = new Dictionary<Topic, byte> { { Topic.Mute, 21 }, { Topic.Sidetone, 16 }, { Topic.Prompts, 19 }, { Topic.AutoOff, 18 } };
        }
        protected override byte[] Build(byte c, byte v) { return Packet(31, 0x21, 0xBB, c, v); }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (p.Length < 4 || p[0] != 0x21 || p[1] != 0xBB) return Topic.None;
            Topic t = p[2] == 34 ? Topic.Sidetone : p[2] == 35 ? Topic.Mute : p[2] == 36 ? Topic.Link : p[2] == 37 ? Topic.Battery : p[2] == 38 ? Topic.Charging : About(p[2]);
            return Store(s, t, t == Topic.Link ? (p[3] == 2 ? 1 : 0) : p[3]);
        }
    }

    // 20 [command] [value], sent as a feature report. The cable's own mute and volume are analogue, so a PC can't see them.
    sealed class CloudThreeWired : Model
    {
        public CloudThreeWired() { Name = "Cloud III"; Wired = true; Ids = new[] { 0x03F0089D }; Page = 0x01C0; Usage = 1; SideMin = -60; SideMax = -6; }
        public override byte[] Ask(Topic t) { return t == Topic.Sidetone ? Packet(62, 0x20, 0x06) : t == Topic.SideLevel ? Packet(62, 0x20, 0x05) : null; }
        public override byte[] Set(Topic t, int v)
        {
            return t == Topic.Sidetone ? Packet(62, 0x20, 0x86, (byte)(v != 0 ? 1 : 0)) : t == Topic.SideLevel ? Packet(62, 0x20, 0x85, (byte)Math.Max(SideMin, Math.Min(SideMax, v))) : null;
        }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (p.Length < 3 || p[0] != 0x20) return Topic.None;
            if (p[1] == 0x06) { s.Sidetone = p[2] != 0; return Topic.Sidetone; }
            if (p[1] != 0x05) return Topic.None;
            int db = (sbyte)p[2]; s.SideLevel = db >= SideMin && db <= SideMax ? db : (int?)null; return Topic.SideLevel; // a new one holds no level yet
        }
    }

    // Battery and link only: its other settings are written as one block, which isn't worth the risk untested.
    sealed class AlphaTwo : Model
    {
        public AlphaTwo() { Name = "Cloud Alpha 2 Wireless"; Hours = 250; Ids = new[] { 0x03F008BE }; Page = 0xFF13; Usage = 0xFF00; }
        public override byte[] Ask(Topic t) { return t == Topic.Link ? Packet(64, 0x52, 1) : t == Topic.Battery ? Packet(64, 0x50, 2) : null; }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (p.Length < 4) return Topic.None;
            if (p[0] == 0x53 && p[1] == 1 || p[0] == 0xFB && p[1] == 0x0A) return Store(s, Topic.Link, p[2]);
            if (p[0] != 0x51 || p[1] != 2) return Topic.None;
            s.Charging = p[3] == 1 ? 1 : 0; return Store(s, Topic.Battery, p[2]);
        }
    }

    // Reports its battery voltage instead of a percentage.
    sealed class Flight : Model
    {
        static readonly int[] steps = { 3328, 3584, 3674, 3704, 3732, 3744, 3754, 3764, 3774, 3784, 3794, 3804, 3824, 3840, 3860, 3890, 3910, 3940, 3960, 3970 }; // millivolts for 5%, 10%, ...
        public Flight() { Name = "Cloud Flight"; Hours = 30; Ids = new[] { 0x095116C4, 0x09511723, 0x03F00E90, 0x03F01749 }; }
        public override byte[] Ask(Topic t) { return t == Topic.Battery ? Packet(20, 0x21, 0xFF, 5) : null; }
        public override Topic Parse(byte[] p, HeadsetState s)
        {
            if (p.Length < 2) return Topic.None;
            if (p[0] == 0x65) return Store(s, Topic.Mute, p[1] == 4 ? 1 : 0);
            if (p.Length < 5 || p[0] != 0x21 || p[1] != 0xFF || p[2] != 5) return Topic.None;
            int mv = p[3] << 8 | p[4]; if (mv < 1000) return Topic.Battery;
            s.Linked = true; s.Charging = mv >= 0x1014 ? 1 : 0;
            int n = 0; while (n < steps.Length && mv >= steps[n]) n++;
            if (s.Charging == 0) s.Battery = Math.Max(1, n) * 5;
            return Topic.Battery;
        }
    }
}
