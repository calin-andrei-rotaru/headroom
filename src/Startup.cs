using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace Headroom
{
    // The entry that starts the helper when you sign in to Windows.
    public static class Startup
    {
        public static string Root = @"Software\Microsoft\Windows\CurrentVersion\"; // tests use their own
        const string Name = "Headroom";
        static string Run { get { return Root + "Run"; } }
        static string Approved { get { return Root + @"Explorer\StartupApproved\Run"; } } // where Task Manager keeps its own on and off

        static object Read(string key) { using (var k = Registry.CurrentUser.OpenSubKey(key)) return k == null ? null : k.GetValue(Name); }

        public static bool On
        {
            get
            {
                if (!(Read(Run) is string)) return false;
                var b = Read(Approved) as byte[]; return b == null || b.Length == 0 || (b[0] & 1) == 0; // odd: switched off in Task Manager
            }
        }

        public static void Set(bool on) { Set(on, Assembly.GetEntryAssembly().Location); }
        public static void Set(bool on, string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Run))
                if (on) k.SetValue(Name, "\"" + exe + "\" --tray"); else k.DeleteValue(Name, false);
            using (var k = Registry.CurrentUser.OpenSubKey(Approved, true)) if (k != null) k.DeleteValue(Name, false);
        }

        // Headroom.exe was moved: Windows would look for it in the old place and start nothing.
        public static void Repair() { try { Repair(Assembly.GetEntryAssembly().Location); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        public static void Repair(string exe)
        {
            var now = Read(Run) as string; if (now == null) return;
            string[] parts = now.Split('"'); string old = parts.Length > 1 ? parts[1] : now;
            if (File.Exists(old) || !File.Exists(exe)) return;
            using (var k = Registry.CurrentUser.CreateSubKey(Run)) k.SetValue(Name, "\"" + exe + "\" --tray"); // leaves Task Manager's choice alone
        }
    }
}
