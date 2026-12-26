using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

[assembly: System.Reflection.AssemblyTitle("Headroom")]
[assembly: System.Reflection.AssemblyProduct("Headroom")]
[assembly: System.Reflection.AssemblyVersion("0.10.0.0")]

namespace Headroom
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--guard") { Guardian.Run(args[1]); return 0; }
            if (Array.IndexOf(args, "--tray") >= 0) { TrayIcon.Run(); return 0; }
            bool first;
            using (var one = new Mutex(true, "Local\\Headroom.Window", out first))
            {
                if (!first)
                {
                    IntPtr w = FindWindow(null, "Headroom");
                    if (w != IntPtr.Zero) { ShowWindow(w, 9); SetForegroundWindow(w); }
                    return 0;
                }
                Settings settings;
                try { settings = new Settings(Settings.DefaultFolder); }
                catch (IOException e) { MessageBox.Show("Couldn't read your saved sounds.\n" + e.Message, "Headroom"); return 1; }
                using (var headset = new Headset(HidTransport.Find))
                {
                    var app = new Application();
                    app.Run(new MainWindow(headset, settings, true, null).Window);
                }
                GC.KeepAlive(one);
            }
            return 0;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr w, int c);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr w);
    }
}
