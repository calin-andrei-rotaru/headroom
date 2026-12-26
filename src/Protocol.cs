using System;

namespace Headroom
{
    // Cloud III S Wireless control protocol (2.4 GHz dongle, usage page 0x01C0).
    // Request:  0C 02 03 [01 read | 00 write] 00 [opcode] [arguments...]
    // Reply:    same header, value from byte 6. 0xFF means "no value".
    // Event:    0D 02 03 00 [type] [value]
    public static class Protocol
    {
        public const int Vid = 0x03F0;
        public static readonly int[] Pids = { 0x02CC, 0x06BE };
        public const int UsagePage = 0x01C0, Usage = 0x0001;
        public const byte Command = 0x0C, Event = 0x0D;

        public const byte SetMicMute = 0x01, GetLink = 0x02, GetMicMute = 0x04, GetBattery = 0x06,
            SetPrompts = 0x0B, SetSidetone = 0x0D, GetPrompts = 0x14, GetSidetone = 0x16,
            GetCharging = 0x48, SetAutoOff = 0x4A, GetAutoOff = 0x4B, SetEqBand = 0x5F;

        public const byte EvBattery = 1, EvMicMute = 3, EvSidetone = 5, EvCharging = 10, EvLink = 12;

        public static readonly string[] BandNames = { "32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
        public const double MaxGain = 8.0; // the range HyperX allows for this headset

        public static byte[] Get(byte op) { return Build(1, op); }
        public static byte[] Set(byte op, params byte[] args) { return Build(0, op, args); }

        public static byte[] AutoOff(int seconds)
        {
            // Only the values HyperX's own app offers.
            if (seconds != 0 && seconds != 600 && seconds != 1200 && seconds != 1800)
                throw new ArgumentOutOfRangeException("seconds");
            return Set(SetAutoOff, (byte)(seconds >> 8), (byte)seconds);
        }

        // Gain is a signed big-endian number of hundredths of a dB.
        public static byte[] EqBand(int band, double gain, bool last)
        {
            if (band < 0 || band > 9) throw new ArgumentOutOfRangeException("band");
            if (double.IsNaN(gain)) gain = 0;
            int v = (int)Math.Round(Math.Max(-MaxGain, Math.Min(MaxGain, gain)) * 100);
            return Set(SetEqBand, (byte)band, (byte)(v >> 8), (byte)v, (byte)(last ? 1 : 0));
        }

        static byte[] Build(byte read, byte op, params byte[] args)
        {
            var p = new byte[64];
            p[0] = Command; p[1] = 2; p[2] = 3; p[3] = read; p[5] = op;
            Array.Copy(args, 0, p, 6, args.Length);
            return p;
        }
    }
}
