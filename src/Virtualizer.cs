using System;

namespace Headroom
{
    // Turns 7.1 sound into two headphone channels. For each speaker it models the extra time and the muffling on the way
    // round the head to each ear (Brown and Duda's spherical head model), tone cues for front and back, and a small room.
    public sealed class Virtualizer
    {
        const int Mask = 1023, RoomMask = 8191;
        static readonly int[] side = { -1, 1, 0, 0, -1, 1, -1, 1 }; // FL FR C LFE BL BR SL SR
        readonly float[][] delay = new float[8][];
        readonly int[,] lag = new int[8, 2];
        readonly float[,] a0 = new float[8, 2], a1 = new float[8, 2], last = new float[8, 2], y1 = new float[8, 2];
        float pole;
        readonly Biquad[] tone1 = new Biquad[8], tone2 = new Biquad[8];
        readonly float[] roomL = new float[RoomMask + 1], roomR = new float[RoomMask + 1];
        readonly int[] tapL = { 331, 613, 1021, 1447, 2039 }, tapR = { 389, 557, 1109, 1361, 2153 };
        int pos; float direct, wet, dampL, dampR, limit = 1;

        public Virtualizer(double width, double distance)
        {
            for (int i = 0; i < 8; i++) delay[i] = new float[Mask + 1];
            for (int i = 0; i < 8; i++)
            {
                bool back = i == 4 || i == 5, sides = i >= 6;
                tone1[i] = back ? new Biquad().Peak(1000, 1, 3) : sides ? new Biquad() : new Biquad().Peak(3800, 1, 2.5);
                tone2[i] = back ? new Biquad().HighShelf(5000, -7) : sides ? new Biquad().HighShelf(6000, -2) : new Biquad();
            }
            Set(width, distance);
        }

        // Both 0 to 1. Safe to call while running.
        public void Set(double width, double distance)
        {
            const double radius = 0.0875, c = 343; double beta = 2 * c / radius, k = 2 * 48000.0;
            pole = (float)((beta - k) / (beta + k));
            for (int i = 0; i < 8; i++)
            {
                double angle = i < 2 ? 15 + 45 * width : i == 4 || i == 5 ? 165 - 50 * width : i >= 6 ? 90 : 0;
                for (int ear = 0; ear < 2; ear++)
                {
                    // Angle between the sound and the line straight out of this ear
                    double off = Math.Abs(side[i] * angle - (ear == 0 ? -90 : 90)); if (off > 180) off = 360 - off;
                    double rad = off * Math.PI / 180, t = radius / c * (1 + (off < 90 ? -Math.Cos(rad) : rad - Math.PI / 2));
                    double shade = 1.05 + 0.95 * Math.Cos(off / 150 * Math.PI);
                    lag[i, ear] = (int)Math.Round(t * 48000);
                    a0[i, ear] = (float)((beta + shade * k) / (beta + k)); a1[i, ear] = (float)((beta - shade * k) / (beta + k));
                }
            }
            direct = (float)(0.62 - 0.25 * distance); wet = (float)(0.34 * distance);
        }

        // Reads 8 values from 'input' at 'at', writes left and right.
        public void Run(float[] input, int at, out float left, out float right)
        {
            float l = 0, r = 0, sendL = 0, sendR = 0;
            for (int i = 0; i < 8; i++)
            {
                float x = input[at + i];
                if (i == 3) { l += x * 0.6f; r += x * 0.6f; continue; }
                x = tone2[i].Run(tone1[i].Run(x));
                var d = delay[i]; d[pos & Mask] = x;
                float p = d[(pos - lag[i, 0]) & Mask], q = d[(pos - lag[i, 1]) & Mask];
                y1[i, 0] = a0[i, 0] * p + a1[i, 0] * last[i, 0] - pole * y1[i, 0] + 1e-20f; last[i, 0] = p; l += y1[i, 0];
                y1[i, 1] = a0[i, 1] * q + a1[i, 1] * last[i, 1] - pole * y1[i, 1] + 1e-20f; last[i, 1] = q; r += y1[i, 1];
                if (side[i] <= 0) sendL += x; if (side[i] >= 0) sendR += x;
            }
            float echoL = 0, echoR = 0, g = 0.5f;
            for (int i = 0; i < 5; i++)
            {
                // alternate taps cross over, as reflections off the opposite wall do
                echoL += g * ((i & 1) == 0 ? roomL : roomR)[(pos - tapL[i]) & RoomMask];
                echoR += g * ((i & 1) == 0 ? roomR : roomL)[(pos - tapR[i]) & RoomMask];
                g *= 0.8f;
            }
            dampL += 0.35f * (echoL - dampL); dampR += 0.35f * (echoR - dampR);
            roomL[pos & RoomMask] = sendL + dampR * 0.22f + 1e-20f; roomR[pos & RoomMask] = sendR + dampL * 0.22f + 1e-20f;
            pos++;
            l = l * direct + dampL * wet; r = r * direct + dampR * wet;
            float peak = Math.Max(Math.Abs(l), Math.Abs(r)), need = peak > 0.97f ? 0.97f / peak : 1;
            limit = need < limit ? need : limit + (1 - limit) * 0.0003f;
            left = l * limit; right = r * limit;
        }
    }
}
