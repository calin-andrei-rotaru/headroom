using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace Headroom
{
    // Draws the battery level as an icon by the clock.
    sealed class BatteryIcon : IDisposable
    {
        IntPtr drawn; string shown;
        public string Label { get; private set; }

        public void Show(NotifyIcon icon, int? battery, bool muted)
        {
            Label = battery == null ? "–" : battery >= 100 ? "F" : battery.ToString();
            string key = Label + (battery <= 15) + muted; if (key == shown) return;
            shown = key; IntPtr old = drawn;
            using (var bmp = Picture(Label, battery <= 15, muted)) drawn = bmp.GetHicon();
            icon.Icon = Icon.FromHandle(drawn);
            if (old != IntPtr.Zero) DestroyIcon(old);
        }

        public static Bitmap Picture(string text, bool low, bool muted)
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font("Segoe UI", 20, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fill = new SolidBrush(low ? Color.FromArgb(185, 28, 28) : Color.FromArgb(22, 22, 23)))
            using (var bar = new SolidBrush(low ? Color.White : Color.FromArgb(220, 38, 38)))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.FillRectangle(fill, 0, 0, 32, 32);
                if (muted) g.FillRectangle(bar, 0, 27, 32, 5); // bar: mic muted
                var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, font, Brushes.White, new RectangleF(0, muted ? -3 : 0, 32, 32), f);
            }
            return bmp;
        }

        // The icon must be off the screen by now.
        public void Dispose() { if (drawn != IntPtr.Zero) DestroyIcon(drawn); drawn = IntPtr.Zero; shown = null; }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    }

    // The icon by the clock while the window is tucked away and the helper, which has its own icon, isn't running.
    sealed class TuckIcon : IDisposable
    {
        readonly NotifyIcon icon = new NotifyIcon();
        readonly MenuItem mute; readonly Icon plain; readonly BatteryIcon number = new BatteryIcon(); bool counts;
        public string Label { get { return counts ? number.Label : null; } } // what the icon says, or null for the plain one

        public TuckIcon(Action open, Action toggleMute, Action exit)
        {
            using (var own = Icon.ExtractAssociatedIcon(Assembly.GetEntryAssembly().Location)) plain = new Icon(own, SystemInformation.SmallIconSize);
            var first = new MenuItem("Open Headroom", delegate { open(); }) { DefaultItem = true };
            mute = new MenuItem("Mute microphone", delegate { toggleMute(); });
            icon.ContextMenu = new ContextMenu(new[] { first, mute, new MenuItem("-"), new MenuItem("Close Headroom", delegate { exit(); }) });
            icon.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) open(); };
        }

        // A headset without a battery, or another brand's, gets the plain icon.
        public void Show(string tip, bool battery, int? level, bool? muted)
        {
            counts = battery;
            if (battery) number.Show(icon, level, muted == true); else { icon.Icon = plain; number.Dispose(); }
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip; // Windows allows no more
            mute.Enabled = muted != null; mute.Checked = muted == true; icon.Visible = true;
        }

        public void Dispose() { icon.Visible = false; icon.Dispose(); number.Dispose(); plain.Dispose(); }
    }

    // Lets a second start of Headroom bring back the window that is already open, even when it's tucked away.
    public static class Summon
    {
        public static string Name = "Local\\Headroom.Show"; // tests use their own
        public static EventWaitHandle Listen(Action show)
        {
            var e = new EventWaitHandle(false, EventResetMode.AutoReset, Name);
            ThreadPool.RegisterWaitForSingleObject(e, delegate { show(); }, null, -1, false); return e;
        }
        public static bool Call()
        {
            EventWaitHandle e; if (!EventWaitHandle.TryOpenExisting(Name, out e)) return false;
            using (e) e.Set(); return true;
        }
    }
}
