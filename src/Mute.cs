using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Headroom
{
    // Decides whether the headset and Windows should both be muted. The side that changed last wins.
    public sealed class MuteRule
    {
        bool? agreed; long until;

        // windows: the mute switch of each microphone in use. fresh: a different microphone is in use now.
        public bool Step(bool headset, bool[] windows, bool fresh, long now)
        {
            bool muted = Array.IndexOf(windows, true) >= 0;
            if (agreed == null || fresh)
            {
                agreed = headset || agreed == true || muted; // when they disagree at first, silence is the safe side
                until = now + 1500; return agreed.Value;
            }
            bool was = agreed.Value, waiting = now < until; // the headset needs a moment to follow
            if (Array.IndexOf(windows, !was) >= 0 && (headset == was || waiting)) { agreed = !was; until = now + 1500; }
            else if (headset != was && !waiting) agreed = headset;
            else if (headset == was) until = 0;
            return agreed.Value;
        }
    }

    // True when the headset's mute button was pressed twice quickly, which leaves the mute as it was.
    public sealed class DoublePress
    {
        public const int Limit = 700;
        bool? last; long at = -10000;
        // own: Headroom changed the mute itself, so it wasn't the button
        public bool Step(bool? muted, bool own, long now)
        {
            bool changed = muted != null && last != null && muted != last; last = muted;
            if (!changed) return false;
            if (own) { at = -10000; return false; }
            if (now - at <= Limit) { at = -10000; return true; }
            at = now; return false;
        }
    }

    // Waits a little before believing that the headset is gone, so a radio hiccup doesn't send your sound to the speakers.
    public sealed class Steady
    {
        bool? last; long since = -1;
        // wait: milliseconds until it's worth asking again, or 0
        public bool Step(bool ready, bool dongle, long now, out int wait)
        {
            wait = 0;
            if (ready || last == null) { last = ready; since = -1; return ready; }
            if (last == false) return false;
            if (since < 0) since = now;
            wait = (int)Math.Max(0, (dongle ? 2000 : 5000) - (now - since)); // a dongle that resets takes longer
            if (wait > 0) return true;
            last = false; since = -1; return false;
        }
    }

    // The microphones that apps use now.
    public sealed class MicWatch
    {
        MuteRule rule = new MuteRule();
        List<Endpoint> used = new List<Endpoint>(); Endpoint own; string key = ""; bool fresh;
        public bool OnHeadset; // apps use the headset's microphone, plain or cleaned

        // Call when something changed, and now and then.
        public void Look()
        {
            string a = Endpoint.DefaultId(0, true), b = Endpoint.DefaultId(2, true);
            string now = a + "|" + b; if (now == key && own != null) return;
            fresh |= now != key; key = now; own = Endpoint.Find(true); var clean = Virtual.MicOutput; used = new List<Endpoint>();
            OnHeadset = own != null && (a == own.Id || clean != null && a == clean.Id);
            foreach (string id in a == b ? new[] { a } : new[] { a, b }) if (id != null && (own == null || id != own.Id)) used.Add(new Endpoint { Id = id });
        }
        // The headset went off: start afresh when it's back.
        public void Forget() { rule = new MuteRule(); }

        // Whether people can't hear you now, or null when there's no microphone.
        public bool? Silent(bool? headset)
        {
            if (key == "" || key == "|") return null;
            if (OnHeadset && (headset == true || own.Muted)) return true;
            return used.Exists(delegate(Endpoint e) { return e.Muted; });
        }

        public void Toggle(bool on) { if (own != null && OnHeadset) own.Muted = on; foreach (var e in used) e.Muted = on; }

        // Brings Windows and the headset in line. Returns what the headset should change to, or null.
        // Windows' switch for the headset's own mic is special: turning it on mutes the headset, and turning it off
        // makes a muted headset live. So it's only turned off when the headset is live already.
        public bool? Match(bool headset, long now)
        {
            var w = used.ConvertAll(delegate(Endpoint e) { return e.Muted; }); bool ownMuted = own != null && own.Muted; if (ownMuted) w.Add(true);
            bool mute = rule.Step(headset, w.ToArray(), fresh, now); fresh = false;
            foreach (var e in used) if (e.Muted != mute) e.Muted = mute;
            if (!mute && !headset && ownMuted) own.Muted = false;
            return mute == headset ? (bool?)null : mute;
        }
    }

    // A small light on top of everything: green while people can hear you, red with a line through it while they can't.
    // Clicks go straight through it. Games in exclusive full screen cover it.
    public sealed class MicLight : Form
    {
        const int Frames = 12; int frame = Frames; bool muted; int corner = -1; Rectangle area; readonly float scale;
        readonly System.Windows.Forms.Timer pulse = new System.Windows.Forms.Timer { Interval = 33 };

        public MicLight()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            Text = "Headroom microphone light"; Width = Height = (int)(44 * scale);
            pulse.Tick += delegate { frame++; if (frame >= Frames) pulse.Stop(); Draw(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        // layered, click-through, never focused, not in Alt+Tab, on top
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x20 | 0x8000000 | 0x80 | 8; return p; } }

        // where: 0 top left, 1 top right, 2 bottom left, 3 bottom right
        public void Set(bool isMuted, int where)
        {
            var screen = Screen.PrimaryScreen.WorkingArea; bool changed = isMuted != muted || !Visible, first = !Visible;
            if (where != corner || screen != area)
            {
                corner = where; area = screen; changed = true;
                Location = new Point(where % 2 == 0 ? area.Left : area.Right - Width, where < 2 ? area.Top : area.Bottom - Height);
            }
            if (isMuted != muted && !first && Animated) { frame = 0; pulse.Start(); }
            muted = isMuted; if (first) Show(); if (changed) Draw();
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13); // stay above windows that opened later
        }

        static bool Animated { get { bool on; return SystemParametersInfo(0x1042, 0, out on, 0) && on; } }

        public static Bitmap Picture(int size, bool muted, double pulse)
        {
            var b = new Bitmap(size, size, PixelFormat.Format32bppPArgb); float u = size / 44f, r = 7 * u, c = size / 2f;
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; var color = muted ? Color.FromArgb(220, 38, 38) : Color.FromArgb(34, 197, 94);
                if (pulse < 1) using (var p = new Pen(Color.FromArgb((int)(200 * (1 - pulse)), color), 2 * u)) { float q = r + (float)pulse * 12 * u; g.DrawEllipse(p, c - q, c - q, 2 * q, 2 * q); }
                using (var edge = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillEllipse(edge, c - r - u, c - r - u, 2 * (r + u), 2 * (r + u));
                using (var fill = new SolidBrush(color)) g.FillEllipse(fill, c - r, c - r, 2 * r, 2 * r);
                if (muted) using (var line = new Pen(Color.White, 2.4f * u)) { float d = 3.4f * u; g.DrawLine(line, c - d, c - d, c + d, c + d); }
            }
            return b;
        }

        void Draw()
        {
            IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bits = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                using (var b = Picture(Width, muted, frame / (double)Frames)) bits = b.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(dc, bits); var at = Location; var size = new Size(Width, Height); var zero = Point.Empty; int blend = 0x01E60000; // 90% solid
                UpdateLayeredWindow(Handle, screen, ref at, ref size, dc, ref zero, 0, ref blend, 2);
            }
            finally { if (old != IntPtr.Zero) SelectObject(dc, old); if (bits != IntPtr.Zero) DeleteObject(bits); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen); }
        }

        protected override void Dispose(bool all) { if (all) pulse.Dispose(); base.Dispose(all); }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, int flags);
        [DllImport("user32.dll")] static extern bool SystemParametersInfo(int what, int a, out bool v, int flags);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr w, IntPtr dst, ref Point at, ref Size size, IntPtr src, ref Point from, int key, ref int blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr w);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr w, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    }
}
