using System;
using System.IO;
using System.Diagnostics;
using System.Speech.Synthesis;
using System.Speech.AudioFormat;
using Headroom;

// Measures the microphone chain on computer-generated speech plus generated noise. No sound is played or recorded.
static class Bench
{
    const int R = 48000;
    static float[] Speech()
    {
        var ms = new MemoryStream();
        using (var s = new SpeechSynthesizer())
        {
            s.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(R, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            var p = new PromptBuilder(); p.AppendBreak(TimeSpan.FromSeconds(1.5));
            foreach (string t in new[] { "Two enemies on the left, fall back to the stairs.", "She sells sea shells by the shore.", "Okay, push now, I'm right behind you.", "Wait, let me heal first." }) { p.AppendText(t); p.AppendBreak(TimeSpan.FromSeconds(1.2)); }
            s.Speak(p);
        }
        byte[] b = ms.ToArray(); var x = new float[b.Length / 2]; float peak = 0;
        for (int i = 0; i < x.Length; i++) { x[i] = BitConverter.ToInt16(b, i * 2) / 32768f; peak = Math.Max(peak, Math.Abs(x[i])); }
        for (int i = 0; i < x.Length; i++) x[i] *= 0.4f / peak;
        return x;
    }
    static double Db(double p) { return 10 * Math.Log10(p + 1e-14); }
    static bool[] Active(float[] s)
    {
        var a = new bool[s.Length]; int w = 480;
        for (int i = 0; i + w <= s.Length; i += w) { double e = 0; for (int j = 0; j < w; j++) e += s[i + j] * s[i + j]; if (Db(e / w) > -50) for (int j = Math.Max(0, i - 4800); j < Math.Min(s.Length, i + w + 9600); j++) a[j] = true; }
        return a;
    }
    // Scale-free signal-to-distortion over the parts with speech
    static double Sdr(float[] s, float[] y, int d, bool[] act)
    {
        double sy = 0, ss = 0; for (int i = 0; i + d < y.Length; i++) if (act[i]) { sy += s[i] * y[i + d]; ss += s[i] * s[i]; }
        double g = sy / ss, e = 0; for (int i = 0; i + d < y.Length; i++) if (act[i]) { double q = y[i + d] - g * s[i]; e += q * q; }
        return Db(g * g * ss) - Db(e);
    }
    // How clearly the voice comes through in the 15 ms after each key click that lands on speech
    static double AtClicks(float[] s, float[] y, int d, System.Collections.Generic.List<int> clicks)
    {
        double sum = 0; int n = 0;
        foreach (int at in clicks)
        {
            if (at + 720 + d >= y.Length) continue; double ss = 0, e = 0;
            for (int i = at; i < at + 720; i++) { ss += s[i] * s[i]; double q = y[i + d] - s[i]; e += q * q; }
            if (Db(ss / 720) < -35) continue; sum += Math.Max(-20, Math.Min(35, Db(ss) - Db(e))); n++;
        }
        return sum / Math.Max(1, n);
    }
    static double Pause(float[] y, int d, bool[] act) { double e = 0; int n = 0; for (int i = R; i + d < y.Length; i++) if (!act[i]) { e += y[i + d] * y[i + d]; n++; } return Db(e / n); }
    static double Power(float[] y, int d, bool[] act) { double e = 0; int n = 0; for (int i = 0; i + d < y.Length; i++) if (act[i]) { e += y[i + d] * y[i + d]; n++; } return Db(e / n); }

    static void Main()
    {
        float[] s = Speech(); bool[] act = Active(s); var rnd = new Random(3);
        var fan = new float[s.Length]; double b = 0, c = 0;
        for (int i = 0; i < fan.Length; i++) { double w = rnd.NextDouble() * 2 - 1; b += 0.03 * (w - b); c += 0.3 * (w - c); fan[i] = (float)(0.10 * b + 0.012 * c + 0.004 * Math.Sin(i * 2 * Math.PI * 120 / R)); }
        var keys = new float[s.Length]; var clicks = new System.Collections.Generic.List<int>();
        for (int at = 5000; at < keys.Length - 4000; at += 4000 + rnd.Next(7000))
        {
            clicks.Add(at); double f1 = 1500 + rnd.Next(3000), amp = 0.08 + 0.12 * rnd.NextDouble();
            for (int i = 0; i < 2400; i++) { double t = i / (double)R; keys[at + i] += (float)(amp * (0.6 * (rnd.NextDouble() * 2 - 1) * Math.Exp(-t * 500) + 0.4 * Math.Sin(2 * Math.PI * f1 * t) * Math.Exp(-t * 180))); }
        }
        Console.WriteLine("Speech length " + (s.Length / (double)R).ToString("0.0") + " s, speech level " + Power(s, 0, act).ToString("0.0") + " dB");
        // The model starts with a 24 Hz low cut that shifts timing slightly, so compare against speech that went through the same filter
        var clean = new float[s.Length]; double h0 = 0, h1 = 0; for (int i = 0; i < s.Length; i++) { double o = s[i] + h0; h0 = h1 - 2.0 * s[i] + 1.99599 * o; h1 = s[i] - 0.996 * o; clean[i] = (float)o; }
        foreach (string kind in new[] { "clean", "fan", "keys", "both" })
        {
            var x = (float[])s.Clone(); for (int i = 0; i < x.Length; i++) { if (kind == "fan" || kind == "both") x[i] += fan[i]; if (kind == "keys" || kind == "both") x[i] += keys[i]; }
            Console.WriteLine(kind.PadRight(6) + " before: SDR " + Sdr(s, x, 0, act).ToString("0.0") + ", pauses " + Pause(x, 0, act).ToString("0.0") + " dB, at clicks " + AtClicks(s, x, 0, clicks).ToString("0.0"));
            foreach (int strength in new[] { 1, 2 })
            {
                var m = new MicChain(new MicOptions { Noise = strength }); var y = new float[x.Length]; int d = m.DelaySamples;
                for (int i = 0; i < x.Length; i++) y[i] = m.Run(x[i]);
                Console.WriteLine("       strength " + strength + ": SDR " + Sdr(clean, y, d, act).ToString("0.0") + ", pauses " + Pause(y, d, act).ToString("0.0") + " dB, speech level " + Power(y, d, act).ToString("0.0") + ", at clicks " + AtClicks(clean, y, d, clicks).ToString("0.0"));
            }
        }
        var full = new MicChain(new MicOptions { Noise = 2, Rumble = true, Level = true, Sharp = true, Clarity = true }); float max = 0; var sw = Stopwatch.StartNew(); int runs = 5;
        for (int r = 0; r < runs; r++) for (int i = 0; i < s.Length; i++) max = Math.Max(max, Math.Abs(full.Run(s[i] * 2 + fan[i] + keys[i])));
        Console.WriteLine("Everything on: " + (100 * sw.Elapsed.TotalSeconds / (runs * s.Length / (double)R)).ToString("0.00") + "% of one CPU thread, loudest sample " + max.ToString("0.00") + ", delay " + (full.DelaySamples / 48.0).ToString("0") + " ms");
    }
}
