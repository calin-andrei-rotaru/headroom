using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace Headroom
{
    // The icon by the clock while the window is tucked away and the helper, which has its own icon, isn't running.
    sealed class TuckIcon : IDisposable
    {
        readonly NotifyIcon icon = new NotifyIcon();
        readonly MenuItem mute;

        public TuckIcon(Action open, Action toggleMute, Action exit)
        {
            using (var own = Icon.ExtractAssociatedIcon(Assembly.GetEntryAssembly().Location)) icon.Icon = new Icon(own, SystemInformation.SmallIconSize);
            var first = new MenuItem("Open Headroom", delegate { open(); }) { DefaultItem = true };
            mute = new MenuItem("Mute microphone", delegate { toggleMute(); });
            icon.ContextMenu = new ContextMenu(new[] { first, mute, new MenuItem("-"), new MenuItem("Close Headroom", delegate { exit(); }) });
            icon.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) open(); };
        }

        public void Show(string tip, bool? muted)
        {
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip; // Windows allows no more
            mute.Enabled = muted != null; mute.Checked = muted == true; icon.Visible = true;
        }

        public void Dispose() { icon.Visible = false; icon.Icon.Dispose(); icon.Dispose(); }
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
