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

    // Noise removal without a neural network. It learns the steady background in each of 512 narrow bands and turns
    // those bands down (log-spectral MMSE gain), then uses a voice detector to duck short non-voice sounds such as key clicks.
    public sealed class NoiseRemover
    {
        const int N = 1024, Hop = 256, Bins = N / 2 + 1, Look = 2; // Look: hops of extra delay so word starts aren't clipped
        public const int Delay = N + Look * Hop;
        readonly Fft fft = new Fft(N);
        readonly float[] window = new float[N], input = new float[N], overlap = new float[N], re = new float[N], im = new float[N];
        readonly float[] noise = new float[Bins], presence = new float[Bins], previous = new float[Bins], gain = new float[Bins];
        readonly float[][] heldRe = new float[Look + 1][], heldIm = new float[Look + 1][];
        readonly float[] low = new float[N / 6];
        readonly float[] queue = new float[Hop]; int fill, frames, slot, loudRun, hold; float duck = 1;
        public int Strength = 2;

        public NoiseRemover()
        {
            for (int i = 0; i < N; i++) window[i] = (float)Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N)) * 0.70710678f;
            for (int i = 0; i <= Look; i++) { heldRe[i] = new float[Bins]; heldIm[i] = new float[Bins]; }
        }

        public float Run(float x)
        {
            float y = queue[fill]; input[N - Hop + fill] = x;
            if (++fill == Hop) { Frame(); fill = 0; }
            return y;
        }

        void Frame()
        {
            for (int i = 0; i < N; i++) { re[i] = input[i] * window[i]; im[i] = 0; }
            fft.Run(re, im, false);
            float floor = Strength == 1 ? 0.25f : 0.07f; // -12 or -23 dB
            double voiceBand = 0, lowBand = 0, noiseBand = 0.13; // 0.13 is about -60 dB, so near-silence never counts as loud
            for (int k = 0; k < Bins; k++)
            {
                float p = re[k] * re[k] + im[k] * im[k] + 1e-12f;
                if (frames < 8) noise[k] += (p - noise[k]) / (frames + 1);
                // How likely is speech in this band? (Gerkmann and Hendriks, 2012; assumes speech is about 15 dB over noise)
                double post = Math.Min(p / noise[k], 1000), h1 = 1 / (1 + 32.6 * Math.Exp(-post * 0.9693));
                presence[k] = (float)(0.97 * presence[k] + 0.03 * h1);
                if (presence[k] > 0.99) h1 = Math.Min(h1, 0.99);
                noise[k] = (float)(0.93 * noise[k] + 0.07 * ((1 - h1) * p + h1 * noise[k]));
                // Ephraim-Malah log-spectral gain with decision-directed smoothing
                post = Math.Min(p / noise[k], 1000);
                double prior = Math.Max(0.98 * previous[k] / noise[k] + 0.02 * Math.Max(post - 1, 0), 0.003), v = prior / (1 + prior) * post;
                double e1 = v < 0.1 ? -2.31 * Math.Log10(Math.Max(v, 1e-6)) - 0.6 : v < 1 ? -1.544 * Math.Log10(v) + 0.166 : Math.Pow(10, -0.52 * v - 0.26);
                float g = (float)Math.Min(1, prior / (1 + prior) * Math.Exp(0.5 * e1));
                previous[k] = g * g * p;
                gain[k] = Math.Max(g, floor);
                if (k >= 4 && k < 86) { voiceBand += p; noiseBand += noise[k]; if (k < 22) lowBand += p; }
                heldRe[slot][k] = re[k] * gain[k]; heldIm[slot][k] = im[k] * gain[k];
            }
            if (frames < 8) frames++;

            // Voice detector: pitched, or loud for longer than a click lasts.
            bool loud = voiceBand > noiseBand * 4;
            loudRun = loud ? loudRun + 1 : 0;
            if (loud && lowBand > voiceBand * 0.15 && Pitched()) hold = 38; // about 200 ms
            else if (loudRun >= 9) hold = Math.Max(hold, 10);
            else if (hold > 0) hold--;
            float target = hold > 0 ? 1 : Strength == 1 ? 0.5f : 0.12f;
            duck += (target - duck) * (target > duck ? 0.6f : 0.12f);

            slot = (slot + 1) % (Look + 1); // now the oldest frame
            for (int k = 0; k < Bins; k++) { re[k] = heldRe[slot][k] * duck; im[k] = heldIm[slot][k] * duck; }
            for (int k = 1; k < N / 2; k++) { re[N - k] = re[k]; im[N - k] = -im[k]; }
            fft.Run(re, im, true);
            for (int i = 0; i < N; i++) overlap[i] += re[i] * window[i];
            Array.Copy(overlap, queue, Hop);
            Array.Copy(overlap, Hop, overlap, 0, N - Hop); Array.Clear(overlap, N - Hop, Hop);
            Array.Copy(input, Hop, input, 0, N - Hop);
        }

        // Looks for a repeating pitch between 75 and 400 Hz in the last 43 ms, at 8 kHz.
        bool Pitched()
        {
            int m = N / 6; float f1 = 0, f2 = 0;
            for (int i = 0; i < m; i++)
            {
                float s = 0; for (int j = 0; j < 6; j++) s += input[i * 6 + j + 2]; f1 += 0.42f * (s - f1); f2 += 0.42f * (f1 - f2); low[i] = f2; // keeps roughly the lowest 700 Hz
            }
            float best = 0;
            for (int lag = 20; lag <= 106; lag++)
            {
                float a = 0, b = 0, c = 0;
                for (int i = lag; i < m; i++) { a += low[i] * low[i - lag]; b += low[i] * low[i]; c += low[i - lag] * low[i - lag]; }
                float r = a / (float)Math.Sqrt(b * c + 1e-12f); if (r > best) best = r;
            }
            return best > 0.7f;
        }
    }

    // The whole microphone chain, one sample at a time.
    public sealed class MicChain
    {
        readonly NoiseRemover noise = new NoiseRemover();
        readonly Biquad rumble1 = new Biquad().HighPass(85, 0.54), rumble2 = new Biquad().HighPass(85, 1.31), clarity = new Biquad().Peak(3800, 0.8, 4);
        readonly Biquad hiss = new Biquad().HighPass(5500, 0.707);
        float level, comp = 1, sss, all, soft = 1, limit = 1; int tick; MicOptions o;

        public MicChain(MicOptions options) { Options = options; }
        public MicOptions Options { set { noise.Strength = value.Noise; o = value; } }
        public int DelaySamples { get { return o.Noise > 0 ? NoiseRemover.Delay : 0; } }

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
}
