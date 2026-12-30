using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

[assembly: System.Reflection.AssemblyTitle("Headroom")]
[assembly: System.Reflection.AssemblyProduct("Headroom")]
[assembly: System.Reflection.AssemblyVersion("0.16.0.0")]

namespace Headroom
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--guard") { Guardian.Run(args[1]); return 0; }
            Startup.Repair();
            if (Array.IndexOf(args, "--tray") >= 0) { TrayIcon.Run(); return 0; }
            bool first;
            using (var one = new Mutex(true, "Local\\Headroom.Window", out first))
            {
                if (!first)
                {
                    AllowSetForegroundWindow(-1); if (Summon.Call()) return 0;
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
                    var main = new MainWindow(headset, settings, true, null);
                    using (Summon.Listen(delegate { main.Window.Dispatcher.BeginInvoke(new Action(main.Untuck)); })) app.Run(main.Window);
                }
                GC.KeepAlive(one);
            }
            return 0;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr w, int c);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr w);
    }
}
