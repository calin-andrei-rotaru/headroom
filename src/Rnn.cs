using System;
using System.IO;

namespace Headroom
{
    // AI noise removal: a C# port of RNNoise v0.1.1 (BSD licence, see THIRD-PARTY.txt).
    // A small neural network looks at 10 ms of sound at a time and decides how much of each of 22 bands is speech.
    public sealed class Rnn
    {
        const int Frame = 480, Window = 960, Freq = 481, Bands = 22, MaxPeriod = 768, MinPeriod = 60, PitchBuf = MaxPeriod + 960, Features = 42;
        public const int Delay = 960; // 20 ms: one frame to fill, one to overlap
        static readonly int[] edge = { 0, 4, 8, 12, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 136, 160, 192, 240, 312, 400 };
        static readonly int[] second = { 0, 0, 3, 2, 3, 2, 5, 2, 3, 2, 3, 2, 5, 2, 3, 2 };
        static readonly float[] half = new float[Frame], dct = new float[Bands * Bands], tanh = new float[201];

        sealed class Layer
        {
            public int In, N; public bool Sigmoid; public float[] Bias, W, R;
            public float[] State, Z, Q, H;
        }
        readonly Layer input, vadGru, noiseGru, denoiseGru, gains, vadOut;
        readonly Fft960 fft = new Fft960();

        readonly float[] analysis = new float[Frame], synthesis = new float[Frame], pitchBuf = new float[PitchBuf], lastG = new float[Bands];
        readonly float[][] ceps = new float[8][]; int mem, lastPeriod; float lastGain, hp0, hp1;
        readonly float[] xr = new float[Window], xi = new float[Window], pr = new float[Window], pi = new float[Window], work = new float[Window];
        readonly float[] ex = new float[Bands], ep = new float[Bands], exp = new float[Bands], ly = new float[Bands], tmp = new float[Bands], g = new float[Bands], band = new float[Bands];
        readonly float[] f = new float[Features], curve = new float[Freq], down = new float[PitchBuf / 2], dense = new float[24], one = new float[1];
        readonly float[] noiseIn = new float[90], denoiseIn = new float[114], x4 = new float[240], y4 = new float[387], corr = new float[294], yy = new float[MaxPeriod / 2 + 1];
        readonly float[] frame = new float[Frame], ready = new float[Frame]; int fill;

        public float Floor; // the least any band is turned down to; 0 removes everything it can
        public float Speech; // how sure it is that someone is talking, 0 to 1

        static Rnn()
        {
            for (int i = 0; i < Frame; i++) { double s = Math.Sin(.5 * Math.PI * (i + .5) / Frame); half[i] = (float)Math.Sin(.5 * Math.PI * s * s); }
            for (int i = 0; i < Bands; i++) for (int j = 0; j < Bands; j++) dct[i * Bands + j] = (float)(Math.Cos((i + .5) * j * Math.PI / Bands) * (j == 0 ? Math.Sqrt(.5) : 1));
            for (int i = 0; i <= 200; i++) tanh[i] = (float)Math.Tanh(i * 0.04);
        }

        public Rnn()
        {
            for (int i = 0; i < 8; i++) ceps[i] = new float[Bands];
            using (var s = typeof(Rnn).Assembly.GetManifestResourceStream("rnnoise.bin"))
            using (var r = new BinaryReader(s))
            {
                input = Dense(r, 42, 24, false);
                vadGru = Gru(r, 24, 24); noiseGru = Gru(r, 90, 48); denoiseGru = Gru(r, 114, 96);
                gains = Dense(r, 96, 22, true); vadOut = Dense(r, 24, 1, true);
            }
        }

        // The model stores weights by input; rows by neuron let each sum run straight through memory.
        static float[] Rows(BinaryReader r, int inputs, int neurons)
        {
            var w = new float[inputs * neurons];
            for (int j = 0; j < inputs; j++) for (int i = 0; i < neurons; i++) w[i * inputs + j] = r.ReadSByte() / 256f;
            return w;
        }
        static Layer Dense(BinaryReader r, int inputs, int n, bool sigmoid) { var l = new Layer { In = inputs, N = n, Sigmoid = sigmoid }; l.W = Rows(r, inputs, n); l.Bias = Rows(r, 1, n); return l; }
        static Layer Gru(BinaryReader r, int inputs, int n)
        {
            var l = new Layer { In = inputs, N = n, State = new float[n], Z = new float[n], Q = new float[n], H = new float[n] };
            l.W = Rows(r, inputs, 3 * n); l.R = Rows(r, n, 3 * n); l.Bias = Rows(r, 1, 3 * n); return l;
        }

        // One sample in, one out, Delay samples later.
        public float Run(float x)
        {
            float y = ready[fill]; frame[fill] = x * 32768;
            if (++fill == Frame) { fill = 0; Process(); }
            return y / 32768;
        }

        void Process()
        {
            for (int i = 0; i < Frame; i++)
            {
                float a = frame[i], b = a + hp0; hp0 = (float)(hp1 + (-2 * (double)a + 1.99599 * b)); hp1 = (float)(a - 0.99600 * (double)b); frame[i] = b;
            }
            // Values this small are silence, and processors handle them very slowly
            if (Math.Abs(hp0) < 1e-9f && Math.Abs(hp1) < 1e-9f) hp0 = hp1 = 0;
            if (Analyse())
            {
                Net();
                PitchFilter();
                for (int i = 0; i < Bands; i++) { g[i] = Math.Max(g[i], 0.6f * lastG[i]); lastG[i] = g[i] < 1e-6f ? 0 : g[i]; band[i] = Math.Max(g[i], Floor); }
                Curve(band); Scale(curve);
            }
            fft.Run(xr, xi, true);
            for (int i = 0; i < Frame; i++) { ready[i] = xr[i] * half[i] + synthesis[i]; synthesis[i] = xr[Frame + i] * half[Frame - 1 - i]; }
        }

        void Spectrum(float[] from, int at, float[] re, float[] im)
        {
            for (int i = 0; i < Frame; i++) { re[i] = from[at + i] * half[i]; re[Frame + i] = from[at + Frame + i] * half[Frame - 1 - i]; }
            Array.Clear(im, 0, Window); fft.Run(re, im, false);
        }

        static void Energy(float[] e, float[] ar, float[] ai, float[] br, float[] bi)
        {
            Array.Clear(e, 0, Bands);
            for (int b = 0; b < Bands - 1; b++)
            {
                int n = edge[b + 1] - edge[b];
                for (int j = 0; j < n; j++) { int k = edge[b] + j; float t = ar[k] * br[k] + ai[k] * bi[k], c = (float)j / n; e[b] += (1 - c) * t; e[b + 1] += c * t; }
            }
            e[0] *= 2; e[Bands - 1] *= 2;
        }

        void Curve(float[] v)
        {
            Array.Clear(curve, 0, Freq);
            for (int b = 0; b < Bands - 1; b++) { int n = edge[b + 1] - edge[b]; for (int j = 0; j < n; j++) { float c = (float)j / n; curve[edge[b] + j] = (1 - c) * v[b] + c * v[b + 1]; } }
        }
        void Scale(float[] by) { for (int k = 0; k < Freq; k++) { xr[k] *= by[k]; xi[k] *= by[k]; } }

        static void Dct(float[] to, float[] from)
        {
            for (int i = 0; i < Bands; i++) { float s = 0; for (int j = 0; j < Bands; j++) s += from[j] * dct[j * Bands + i]; to[i] = s * 0.30151134f; }
        }

        bool Analyse()
        {
            Array.Copy(analysis, work, Frame); Array.Copy(frame, 0, work, Frame, Frame); Array.Copy(frame, analysis, Frame);
            Spectrum(work, 0, xr, xi); Energy(ex, xr, xi, xr, xi);
            Array.Copy(pitchBuf, Frame, pitchBuf, 0, PitchBuf - Frame); Array.Copy(frame, 0, pitchBuf, PitchBuf - Frame, Frame);
            float total = 0; for (int i = 0; i < Bands; i++) total += ex[i];
            if (total < 0.04f) return false; // silence: leave the network's memory alone
            Downsample();
            int period = MaxPeriod - Search();
            lastGain = Undouble(ref period); lastPeriod = period;
            Spectrum(pitchBuf, PitchBuf - Window - period, pr, pi); Energy(ep, pr, pi, pr, pi); Energy(exp, xr, xi, pr, pi);
            for (int i = 0; i < Bands; i++) exp[i] = (float)(exp[i] / Math.Sqrt(.001 + ex[i] * ep[i]));
            Dct(tmp, exp);
            for (int i = 0; i < 6; i++) f[34 + i] = tmp[i];
            f[34] -= 1.3f; f[35] -= 0.9f; f[40] = .01f * (period - 300);
            float top = -2, follow = -2;
            for (int i = 0; i < Bands; i++)
            {
                ly[i] = Math.Max(top - 7, Math.Max(follow - 1.5f, (float)Math.Log10(1e-2 + ex[i])));
                top = Math.Max(top, ly[i]); follow = Math.Max(follow - 1.5f, ly[i]);
            }
            float[] c0 = ceps[mem], c1 = ceps[(mem + 7) & 7], c2 = ceps[(mem + 6) & 7];
            Dct(c0, ly); c0[0] -= 12; c0[1] -= 4; mem = (mem + 1) & 7;
            Array.Copy(c0, f, Bands);
            for (int i = 0; i < 6; i++) { f[i] = c0[i] + c1[i] + c2[i]; f[22 + i] = c0[i] - c2[i]; f[28 + i] = c0[i] - 2 * c1[i] + c2[i]; }
            float change = 0;
            for (int i = 0; i < 8; i++)
            {
                float least = 1e15f;
                for (int j = 0; j < 8; j++) { if (i == j) continue; float d = 0; for (int k = 0; k < Bands; k++) { float t = ceps[i][k] - ceps[j][k]; d += t * t; } least = Math.Min(least, d); }
                change += least;
            }
            f[41] = change / 8 - 2.1f;
            return true;
        }

        // Fills gaps between a voice's harmonics using the sound one pitch period earlier.
        void PitchFilter()
        {
            for (int i = 0; i < Bands; i++)
            {
                double e = exp[i] * (double)exp[i], q = g[i] * (double)g[i], r = exp[i] > g[i] ? 1 : e * (1 - q) / (.001 + q * (1 - e));
                band[i] = (float)(Math.Sqrt(Math.Min(1, Math.Max(0, r))) * Math.Sqrt(ex[i] / (1e-8 + ep[i])));
            }
            Curve(band);
            for (int k = 0; k < Freq; k++) { xr[k] += curve[k] * pr[k]; xi[k] += curve[k] * pi[k]; }
            Energy(tmp, xr, xi, xr, xi);
            for (int i = 0; i < Bands; i++) band[i] = (float)Math.Sqrt(ex[i] / (1e-8 + tmp[i]));
            Curve(band); Scale(curve);
        }

        // ---- Network ----------------------------------------------------------

        static float Tanh(float x)
        {
            if (!(x < 8)) return 1; if (!(x > -8)) return -1;
            float s = 1; if (x < 0) { x = -x; s = -1; }
            int i = (int)(.5f + 25 * x); x -= .04f * i; float y = tanh[i], d = 1 - y * y;
            return s * (y + x * d * (1 - y * x));
        }
        static float Sigmoid(float x) { return .5f + .5f * Tanh(.5f * x); }

        static float Dot(float[] w, int at, float[] v, int n)
        {
            float a = 0, b = 0, c = 0, d = 0; int j = 0;
            for (; j <= n - 4; j += 4) { a += w[at + j] * v[j]; b += w[at + j + 1] * v[j + 1]; c += w[at + j + 2] * v[j + 2]; d += w[at + j + 3] * v[j + 3]; }
            for (; j < n; j++) a += w[at + j] * v[j];
            return a + b + c + d;
        }

        static void Run(Layer l, float[] x, float[] y)
        {
            for (int i = 0; i < l.N; i++) { float s = l.Bias[i] + Dot(l.W, i * l.In, x, l.In); y[i] = l.Sigmoid ? Sigmoid(s) : Tanh(s); }
        }

        static void Step(Layer l, float[] x)
        {
            int n = l.N; float[] h = l.State;
            for (int i = 0; i < n; i++) l.Z[i] = Sigmoid(l.Bias[i] + Dot(l.W, i * l.In, x, l.In) + Dot(l.R, i * n, h, n));
            for (int i = 0; i < n; i++) l.Q[i] = h[i] * Sigmoid(l.Bias[n + i] + Dot(l.W, (n + i) * l.In, x, l.In) + Dot(l.R, (n + i) * n, h, n));
            for (int i = 0; i < n; i++) { float s = Math.Max(0, l.Bias[2 * n + i] + Dot(l.W, (2 * n + i) * l.In, x, l.In) + Dot(l.R, (2 * n + i) * n, l.Q, n)); l.H[i] = l.Z[i] * h[i] + (1 - l.Z[i]) * s; }
            Array.Copy(l.H, h, n);
            for (int i = 0; i < n; i++) if (h[i] < 1e-15f) h[i] = 0; // avoids slow denormal numbers
        }

        void Net()
        {
            Run(input, f, dense); Step(vadGru, dense); Run(vadOut, vadGru.State, one); Speech = one[0];
            Array.Copy(dense, 0, noiseIn, 0, 24); Array.Copy(vadGru.State, 0, noiseIn, 24, 24); Array.Copy(f, 0, noiseIn, 48, 42); Step(noiseGru, noiseIn);
            Array.Copy(vadGru.State, 0, denoiseIn, 0, 24); Array.Copy(noiseGru.State, 0, denoiseIn, 24, 48); Array.Copy(f, 0, denoiseIn, 72, 42); Step(denoiseGru, denoiseIn);
            Run(gains, denoiseGru.State, g);
        }

        // ---- Pitch ------------------------------------------------------------

        void Downsample()
        {
            int n = PitchBuf / 2; float[] x = pitchBuf, y = down;
            for (int i = 1; i < n; i++) y[i] = .5f * (.5f * (x[2 * i - 1] + x[2 * i + 1]) + x[2 * i]);
            y[0] = .5f * (.5f * x[1] + x[0]);
            var ac = new double[5]; // small and short-lived; no pressure on the collector
            for (int k = 0; k < 5; k++) { double s = 0; for (int i = k; i < n; i++) s += y[i] * y[i - k]; ac[k] = s; }
            ac[0] *= 1.0001; for (int i = 1; i < 5; i++) ac[i] -= ac[i] * (.008 * i) * (.008 * i);
            double l0 = 0, l1 = 0, l2 = 0, l3 = 0;
            if (ac[0] > 0)
            {
                var l = new double[4]; double err = ac[0];
                for (int i = 0; i < 4; i++)
                {
                    double rr = ac[i + 1]; for (int j = 0; j < i; j++) rr += l[j] * ac[i - j];
                    double r = -rr / err; l[i] = r;
                    for (int j = 0; j < (i + 1) / 2; j++) { double a = l[j], b = l[i - 1 - j]; l[j] = a + r * b; l[i - 1 - j] = b + r * a; }
                    err -= r * r * err; if (err < .001 * ac[0]) break;
                }
                l0 = l[0] * .9; l1 = l[1] * .81; l2 = l[2] * .729; l3 = l[3] * .6561;
            }
            float n0 = (float)(l0 + .8), n1 = (float)(l1 + .8 * l0), n2 = (float)(l2 + .8 * l1), n3 = (float)(l3 + .8 * l2), n4 = (float)(.8 * l3), m0 = 0, m1 = 0, m2 = 0, m3 = 0, m4 = 0;
            for (int i = 0; i < n; i++) { float v = y[i], s = v + n0 * m0 + n1 * m1 + n2 * m2 + n3 * m3 + n4 * m4; m4 = m3; m3 = m2; m2 = m1; m1 = m0; m0 = v; y[i] = s; }
        }

        static float Inner(float[] a, int i, float[] b, int j, int n)
        {
            float p = 0, q = 0, r = 0, s = 0; int k = 0;
            for (; k <= n - 4; k += 4) { p += a[i + k] * b[j + k]; q += a[i + k + 1] * b[j + k + 1]; r += a[i + k + 2] * b[j + k + 2]; s += a[i + k + 3] * b[j + k + 3]; }
            for (; k < n; k++) p += a[i + k] * b[j + k];
            return p + q + r + s;
        }

        static void Best(float[] c, float[] y, int len, int max, out int p0, out int p1)
        {
            float syy = 1, n0 = -1, n1 = -1, d0 = 0, d1 = 0; p0 = 0; p1 = 1;
            for (int j = 0; j < len; j++) syy += y[j] * y[j];
            for (int i = 0; i < max; i++)
            {
                if (c[i] > 0)
                {
                    float v = c[i] * 1e-12f, num = v * v;
                    if (num * d1 > n1 * syy)
                    {
                        if (num * d0 > n0 * syy) { n1 = n0; d1 = d0; p1 = p0; n0 = num; d0 = syy; p0 = i; }
                        else { n1 = num; d1 = syy; p1 = i; }
                    }
                }
                syy = Math.Max(1, syy + y[i + len] * y[i + len] - y[i] * y[i]);
            }
        }

        int Search()
        {
            const int len = 960, max = MaxPeriod - 3 * MinPeriod, at = MaxPeriod / 2; int a, b;
            for (int j = 0; j < len / 4; j++) x4[j] = down[at + 2 * j];
            for (int j = 0; j < (len + max) / 4; j++) y4[j] = down[2 * j];
            for (int i = 0; i < max / 4; i++) corr[i] = Inner(x4, 0, y4, i, len / 4);
            Best(corr, y4, len / 4, max / 4, out a, out b);
            for (int i = 0; i < max / 2; i++) corr[i] = Math.Abs(i - 2 * a) > 2 && Math.Abs(i - 2 * b) > 2 ? 0 : Math.Max(-1, Inner(down, at, down, i, len / 2));
            Best(corr, down, len / 2, max / 2, out a, out b);
            int off = 0;
            if (a > 0 && a < max / 2 - 1) { float p = corr[a - 1], q = corr[a], r = corr[a + 1]; off = r - p > .7f * (q - p) ? 1 : p - r > .7f * (q - r) ? -1 : 0; }
            return 2 * a - off;
        }

        static float Gain(float xy, float xx, float y) { return (float)(xy / Math.Sqrt(1 + (double)xx * y)); }

        // The strongest match can be a multiple of the real pitch, so also try its fractions.
        float Undouble(ref int period)
        {
            const int max = MaxPeriod / 2, min = MinPeriod / 2, n = 480, at = max; float[] x = down;
            int t0 = Math.Min(period / 2, max - 1), prev = lastPeriod / 2, t = t0;
            float xx = Inner(x, at, x, at, n), xy = Inner(x, at, x, at - t0, n), e = xx; yy[0] = xx;
            for (int i = 1; i <= max; i++) { e += x[at - i] * x[at - i] - x[at + n - i] * x[at + n - i]; yy[i] = Math.Max(0, e); }
            float bestXy = xy, bestYy = yy[t0], g0 = Gain(xy, xx, yy[t0]), best = g0;
            for (int k = 2; k <= 15; k++)
            {
                int t1 = (2 * t0 + k) / (2 * k); if (t1 < min) break;
                int t2 = k == 2 ? (t1 + t0 > max ? t0 : t0 + t1) : (2 * second[k] * t0 + k) / (2 * k);
                float c = .5f * (Inner(x, at, x, at - t1, n) + Inner(x, at, x, at - t2, n)), y = .5f * (yy[t1] + yy[t2]), g1 = Gain(c, xx, y);
                int d = Math.Abs(t1 - prev); float cont = d <= 1 ? lastGain : d <= 2 && 5 * k * k < t0 ? .5f * lastGain : 0;
                float need = t1 < 3 * min ? Math.Max(.4f, .85f * g0 - cont) : Math.Max(.3f, .7f * g0 - cont);
                if (g1 > need) { bestXy = c; bestYy = y; t = t1; best = g1; }
            }
            bestXy = Math.Max(0, bestXy);
            float pg = bestYy <= bestXy ? 1 : bestXy / (bestYy + 1);
            float a = Inner(x, at, x, at - t + 1, n), b = Inner(x, at, x, at - t, n), z = Inner(x, at, x, at - t - 1, n);
            int off = z - a > .7f * (b - a) ? 1 : a - z > .7f * (b - z) ? -1 : 0;
            period = Math.Max(2 * t + off, MinPeriod);
            return Math.Min(pg, best);
        }
    }

    // A 960-point transform built from fifteen 64-point ones. Forward divides by 960, as RNNoise expects.
    sealed class Fft960
    {
        readonly Fft small = new Fft(64); readonly float[] cos = new float[960], sin = new float[960];
        readonly float[][] r = new float[15][], i = new float[15][];
        public Fft960()
        {
            for (int k = 0; k < 960; k++) { cos[k] = (float)Math.Cos(2 * Math.PI * k / 960); sin[k] = (float)Math.Sin(2 * Math.PI * k / 960); }
            for (int k = 0; k < 15; k++) { r[k] = new float[64]; i[k] = new float[64]; }
        }
        // Both directions only read or write bins 0 to 480 and treat the signal as real.
        public void Run(float[] re, float[] im, bool inverse)
        {
            if (inverse) for (int k = 1; k < 480; k++) { re[960 - k] = re[k]; im[960 - k] = -im[k]; }
            for (int b = 0; b < 15; b++)
            {
                float[] p = r[b], q = i[b];
                for (int a = 0; a < 64; a++) { p[a] = re[15 * a + b]; q[a] = inverse ? -im[15 * a + b] : im[15 * a + b]; }
                small.Run(p, q, false);
            }
            int bins = inverse ? 960 : 481; float scale = inverse ? 1 : 1f / 960;
            for (int k = 0; k < bins; k++)
            {
                float x = r[0][k & 63], y = i[0][k & 63];
                for (int b = 1, w = k; b < 15; b++) { float c = cos[w], s = sin[w], u = r[b][k & 63], v = i[b][k & 63]; x += u * c + v * s; y += v * c - u * s; w += k; if (w >= 960) w -= 960; }
                re[k] = x * scale; im[k] = y * scale;
            }
        }
    }
}
