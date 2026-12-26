using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Headroom
{
    // The last messages to and from the headset. Kept in memory only, for the technical report.
    public static class Trace
    {
        const int Most = 150;
        static readonly Queue<string> lines = new Queue<string>(); static readonly Stopwatch clock = Stopwatch.StartNew();

        public static void Add(bool sent, byte[] p)
        {
            int n = p.Length; while (n > 1 && p[n - 1] == 0) n--;
            string line = (clock.ElapsedMilliseconds / 1000.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + (sent ? " > " : " < ") + BitConverter.ToString(p, 0, n).Replace('-', ' ');
            lock (lines) { lines.Enqueue(line); if (lines.Count > Most) lines.Dequeue(); }
        }
        public static string[] Lines { get { lock (lines) return lines.ToArray(); } }
    }

    public static class Report
    {
        public static string Text(HeadsetState s, List<string> devices, string[] messages)
        {
            var t = new StringBuilder(); var v = typeof(Report).Assembly.GetName().Version;
            t.AppendLine("Headroom " + v.ToString(3) + ", Windows build " + Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild", "?"));
            t.AppendLine("Headset: " + (s.Model == null ? "none recognised" : s.Model.Name) + (s.Linked ? ", on" : s.Dongle ? ", off or out of range" : ""));
            t.AppendLine("Battery " + Say(s.Battery) + ", charging " + Say(s.Charging) + ", muted " + Say(s.MicMuted) + ", own voice " + Say(s.Sidetone) + " at " + Say(s.SideLevel) + ", prompts " + Say(s.Prompts) + ", timer " + Say(s.AutoOff));
            t.AppendLine().AppendLine("Controls Windows lists for HyperX, HP and Kingston devices:");
            foreach (string d in devices) t.AppendLine("  " + d); if (devices.Count == 0) t.AppendLine("  none");
            t.AppendLine().AppendLine("Last messages (seconds, > sent, < received):");
            foreach (string m in messages) t.AppendLine("  " + m); if (messages.Length == 0) t.AppendLine("  none");
            return t.ToString();
        }
        static string Say(object o) { return o == null ? "?" : o.ToString(); }
    }

    // Asks GitHub for the newest version number. Only runs when you ask, or if you switched it on.
    public static class Updates
    {
        const string Repo = "calin-andrei-rotaru/headroom";
        public const string Page = "https://github.com/" + Repo + "/releases/latest";

        // Returns the newest version. Throws WebException or IOException when GitHub can't be reached.
        public static Version Latest()
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            var r = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + Repo + "/releases/latest");
            r.UserAgent = "Headroom"; r.Accept = "application/vnd.github+json"; r.Timeout = r.ReadWriteTimeout = 8000;
            using (var a = r.GetResponse()) using (var s = new StreamReader(a.GetResponseStream()))
            {
                var found = Read(s.ReadToEnd()); if (found == null) throw new IOException("GitHub's answer wasn't understood."); return found;
            }
        }

        public static Version Read(string json)
        {
            var m = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v(\\d{1,4}\\.\\d{1,4}\\.\\d{1,4})\""); return m.Success ? new Version(m.Groups[1].Value) : null;
        }

        public static bool Newer(Version found, Version mine) { return found > new Version(mine.Major, mine.Minor, mine.Build); }
    }
}
