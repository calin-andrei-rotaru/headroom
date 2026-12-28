using System;

namespace Headroom
{
    public sealed class MicOptions
    {
        public int Noise;                             // 0 off, 1 light, 2 strong
        public bool Rumble, Level, Sharp, Clarity;    // low cut, compressor, de-esser, presence
        public bool Any { get { return Noise > 0 || Rumble || Level || Sharp || Clarity; } }
        public string Save() { return Noise + "," + (Rumble ? 1 : 0) + (Level ? 1 : 0) + (Sharp ? 1 : 0) + (Clarity ? 1 : 0); }
        public static MicOptions Load(string s)
        {
            var o = new MicOptions(); string[] f = s.Split(',');
            if (f.Length != 2 || f[1].Length != 4 || !int.TryParse(f[0], out o.Noise) || o.Noise < 0 || o.Noise > 2) return new MicOptions();
            o.Rumble = f[1][0] == '1'; o.Level = f[1][1] == '1'; o.Sharp = f[1][2] == '1'; o.Clarity = f[1][3] == '1';
            return o;
        }
    }

    // Standard second-order filter (Audio EQ Cookbook formulas).
    public sealed class Biquad
    {
        float b0 = 1, b1, b2, a1, a2, z1, z2;
        public float Run(float x)
        {
            float y = b0 * x + z1; z1 = b1 * x - a1 * y + z2 + 1e-20f; z2 = b2 * x - a2 * y; // the tiny offset avoids slow denormal numbers
            return y;
        }
        Biquad Set(double B0, double B1, double B2, double A0, double A1, double A2)
        { b0 = (float)(B0 / A0); b1 = (float)(B1 / A0); b2 = (float)(B2 / A0); a1 = (float)(A1 / A0); a2 = (float)(A2 / A0); return this; }

        public Biquad HighPass(double hz, double q)
        { double w = W(hz), c = Math.Cos(w), a = Math.Sin(w) / (2 * q); return Set((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + a, -2 * c, 1 - a); }
        public Biquad Peak(double hz, double q, double db)
        { double w = W(hz), c = Math.Cos(w), a = Math.Sin(w) / (2 * q), g = Math.Pow(10, db / 40); return Set(1 + a * g, -2 * c, 1 - a * g, 1 + a / g, -2 * c, 1 - a / g); }
        public Biquad HighShelf(double hz, double db)
        {
            double w = W(hz), c = Math.Cos(w), g = Math.Pow(10, db / 40), a = Math.Sin(w) / 2 * Math.Sqrt(2), s = 2 * Math.Sqrt(g) * a;
            return Set(g * (g + 1 + (g - 1) * c + s), -2 * g * (g - 1 + (g + 1) * c), g * (g + 1 + (g - 1) * c - s), g + 1 - (g - 1) * c + s, 2 * (g - 1 - (g + 1) * c), g + 1 - (g - 1) * c - s);
        }
        // How much louder this filter makes a steady tone, as a factor.
        public double Gain(double hz)
        {
            double w = W(hz), c = Math.Cos(w), s = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
            double x = b0 + b1 * c + b2 * c2, y = b1 * s + b2 * s2, u = 1 + a1 * c + a2 * c2, v = a1 * s + a2 * s2;
            return Math.Sqrt((x * x + y * y) / (u * u + v * v));
        }
        static double W(double hz) { return 2 * Math.PI * hz / 48000; }
    }

    public sealed class Fft
    {
        readonly int n; readonly float[] cos, sin; readonly int[] rev;
        public Fft(int size)
        {
            n = size; cos = new float[n / 2]; sin = new float[n / 2]; rev = new int[n];
            for (int i = 0; i < n / 2; i++) { cos[i] = (float)Math.Cos(2 * Math.PI * i / n); sin[i] = (float)Math.Sin(2 * Math.PI * i / n); }
            for (int i = 1, j = 0; i < n; i++) { int bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit; rev[i] = j; }
        }
        public void Run(float[] re, float[] im, bool inverse)
        {
            for (int i = 0; i < n; i++) { int j = rev[i]; if (i < j) { float t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; } }
            for (int len = 2; len <= n; len <<= 1)
            {
                int half = len / 2, step = n / len;
                for (int i = 0; i < n; i += len)
                    for (int k = 0; k < half; k++)
                    {
                        float c = cos[k * step], s = inverse ? sin[k * step] : -sin[k * step]; int p = i + k, q = p + half;
                        float x = re[q] * c - im[q] * s, y = re[q] * s + im[q] * c;
                        re[q] = re[p] - x; im[q] = im[p] - y; re[p] += x; im[p] += y;
                    }
            }
            if (inverse) for (int i = 0; i < n; i++) { re[i] /= n; im[i] /= n; }
        }
    }

    // The whole microphone chain, one sample at a time.
    public sealed class MicChain
    {
        readonly Rnn noise = new Rnn();
        readonly Biquad rumble1 = new Biquad().HighPass(85, 0.54), rumble2 = new Biquad().HighPass(85, 1.31), clarity = new Biquad().Peak(3800, 0.8, 4);
        readonly Biquad hiss = new Biquad().HighPass(5500, 0.707);
        float level, comp = 1, sss, all, soft = 1, limit = 1; int tick; MicOptions o;

        public MicChain(MicOptions options) { Options = options; }
        public MicOptions Options { set { noise.Floor = value.Noise == 1 ? 0.2f : 0.03f; /* -14 or -30 dB */ o = value; } }
        public int DelaySamples { get { return o.Noise > 0 ? Rnn.Delay : 0; } }

        public float Run(float x)
        {
            if (o.Rumble) x = rumble2.Run(rumble1.Run(x));
            if (o.Noise > 0) x = noise.Run(x);
            if (o.Clarity) x = clarity.Run(x);
            float a = Math.Abs(x);
            if (o.Sharp)
            {
                float h = hiss.Run(x);
                sss += (Math.Abs(h) - sss) * 0.01f; all += (a - all) * 0.002f;
                float want = sss > 0.01f && sss > all * 0.6f ? Math.Max(0.35f, all * 0.6f / sss) : 1;
                soft += (want - soft) * 0.01f;
                x -= h * (1 - soft); a = Math.Abs(x);
            }
            if (o.Level)
            {
                level += (a - level) * (a > level ? 0.004f : 0.0002f); // follows within about 5 ms, lets go over 100 ms
                if ((tick++ & 31) == 0)
                {
                    double db = 20 * Math.Log10(level + 1e-6);
                    // 3:1 above -30 dB plus 8 dB of make-up; quiet rooms aren't boosted
                    comp = (float)Math.Pow(10, ((db > -30 ? (-30 - db) * 0.667 : 0) + (db > -50 ? 8 : Math.Max(0, 8 + (db + 50) * 0.5))) / 20);
                }
                x *= comp; a = Math.Abs(x);
            }
            float need = a > 0.89f ? 0.89f / a : 1; // limiter: never above -1 dB
            limit = need < limit ? need : limit + (1 - limit) * 0.0005f;
            return x * limit;
        }
    }

    // The ten-band equaliser for headsets that don't have one, on up to eight channels.
    public sealed class PcEq
    {
        static readonly double[] hz = { 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
        readonly Biquad[,] bands = new Biquad[8, 10]; readonly bool[] used = new bool[10]; readonly int[] silent = new int[8];
        float before = 1, limit = 1;
        public PcEq(double[] gains) { for (int c = 0; c < 8; c++) for (int b = 0; b < 10; b++) bands[c, b] = new Biquad(); Set(gains); }
        // Safe to call while sound is playing.
        public void Set(double[] gains)
        {
            for (int b = 0; b < 10; b++)
            {
                double g = Math.Max(-Protocol.MaxGain, Math.Min(Protocol.MaxGain, gains[b]));
                for (int c = 0; c < 8; c++) bands[c, b].Peak(hz[b], 1.41, g);
                used[b] |= g != 0;
            }
            // Leaves room for the whole boost, or loud bass would push the limiter and dull everything else. Neighbouring bands add up, so measure the curve.
            double most = 1;
            for (double f = 20; f < 20000; f *= 1.06) { double g = 1; for (int b = 0; b < 10; b++) g *= bands[0, b].Gain(f); most = Math.Max(most, g); }
            before = (float)(1 / most);
        }
        public void Run(float[] x, int at, float[] y, int channels)
        {
            float peak = 0;
            for (int c = 0; c < channels; c++)
            {
                float v = x[at + c]; if (v != 0) silent[c] = 0; else if (silent[c] > 9600) { y[c] = 0; continue; } else silent[c]++;
                v *= before;
                for (int b = 0; b < 10; b++) if (used[b]) v = bands[c, b].Run(v);
                y[c] = v; peak = Math.Max(peak, Math.Abs(v));
            }
            float need = peak > 0.97f ? 0.97f / peak : 1;
            limit = need < limit ? need : limit + (1 - limit) * 0.0005f;
            for (int c = 0; c < channels; c++) y[c] *= limit;
        }
    }
}
