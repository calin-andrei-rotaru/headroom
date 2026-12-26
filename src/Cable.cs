using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Headroom
{
    // Installs VB-CABLE, the virtual microphone that other apps can listen to. Its package is VB-Audio's own,
    // unchanged, and included as their terms allow: https://vb-audio.com/Services/licensing.htm
    public static class Cable
    {
        public const string Hash = "BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90";
        public enum Result { Ready, Restart, Declined, Failed }

        // Exists while a cable that Headroom installed is on this PC. Holds the devices to put back, one per line.
        static string Note(string folder) { return Path.Combine(folder, "cable.txt"); }
        public static bool Ours(string folder) { return File.Exists(Note(folder)); }
        // True until the restart that finishes the installation. No cable after a restart means it failed, so setup is offered again.
        public static bool Waiting(string folder)
        {
            var started = DateTime.UtcNow.AddSeconds(-(double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
            return Ours(folder) && File.GetLastWriteTimeUtc(Note(folder)) > started && !Virtual.HasCable;
        }

        public static Result Install(string folder)
        {
            Directory.CreateDirectory(folder); File.WriteAllLines(Note(folder), Defaults());
            try
            {
                if (!Setup("-i -h")) { File.Delete(Note(folder)); return Result.Failed; }
            }
            catch (Win32Exception e) { File.Delete(Note(folder)); if (e.NativeErrorCode == 1223) return Result.Declined; throw; }
            for (int i = 0; i < 20 && !Virtual.HasCable; i++) Thread.Sleep(500);
            if (!Virtual.HasCable) return Result.Restart;
            Thread.Sleep(1000); PutBack(folder); return Result.Ready;
        }

        // Windows likes to switch to a new sound device. Undoes that once, right away or after the restart.
        public static void PutBack(string folder)
        {
            if (!Ours(folder) || !Virtual.HasCable) return;
            string[] saved = File.ReadAllLines(Note(folder)); if (saved.Length != 6) return;
            for (int i = 0; i < 6; i++)
            {
                bool microphone = i > 2; string now = Endpoint.DefaultId(i % 3, microphone); var d = now == null ? null : Endpoint.Open(now);
                if (saved[i] != "" && d != null && Endpoint.NameOf(d).StartsWith("CABLE", StringComparison.OrdinalIgnoreCase) && Endpoint.Open(saved[i]) != null) Endpoint.MakeDefault(saved[i], i % 3);
            }
            File.WriteAllText(Note(folder), "");
        }

        static string[] Defaults()
        {
            var all = new string[6]; for (int i = 0; i < 6; i++) all[i] = Endpoint.DefaultId(i % 3, i > 2) ?? ""; return all;
        }

        // Returns false when the person says no to Windows' question.
        public static bool Uninstall(string folder)
        {
            try { if (!Setup("-u -h")) return false; }
            catch (Win32Exception e) { if (e.NativeErrorCode == 1223) return false; throw; }
            File.Delete(Note(folder)); return true;
        }

        static bool Setup(string options)
        {
            string dir = Path.Combine(Path.GetTempPath(), "Headroom-" + Guid.NewGuid().ToString("N")); var held = new List<FileStream>();
            try
            {
                Unpack(dir, held);
                string exe = Path.Combine(dir, Environment.Is64BitOperatingSystem ? "VBCABLE_Setup_x64.exe" : "VBCABLE_Setup.exe");
                if (!Signed(exe)) return false;
                using (var p = Process.Start(new ProcessStartInfo(exe, options) { Verb = "runas", UseShellExecute = true, WorkingDirectory = dir }))
                    return p != null && p.WaitForExit(180000);
            }
            finally
            {
                foreach (var f in held) f.Dispose();
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } // the installer may still be closing
            }
        }

        // Keeps every file open for reading, so nothing else can swap one before the installer runs as administrator.
        public static void Unpack(string dir, List<FileStream> held)
        {
            byte[] zip;
            using (var s = typeof(Cable).Assembly.GetManifestResourceStream("vbcable.zip")) { var m = new MemoryStream(); s.CopyTo(m); zip = m.ToArray(); }
            using (var sha = SHA256.Create()) if (BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", "") != Hash) throw new IOException("The VB-CABLE package is damaged.");
            Directory.CreateDirectory(dir);
            using (var a = new ZipArchive(new MemoryStream(zip)))
                foreach (var e in a.Entries)
                {
                    if (e.Name == "" || e.Name != e.FullName) continue; // the package has no folders
                    string file = Path.Combine(dir, e.Name); byte[] want;
                    using (var i = e.Open()) { var m = new MemoryStream(); i.CopyTo(m); want = m.ToArray(); }
                    File.WriteAllBytes(file, want);
                    var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); held.Add(f);
                    var got = new byte[want.Length]; int n = 0, r; while (n < got.Length && (r = f.Read(got, n, got.Length - n)) > 0) n += r;
                    bool same = f.Length == want.Length; for (int k = 0; k < n && same; k++) same = got[k] == want[k];
                    if (!same || n != want.Length) throw new IOException("Another program changed the VB-CABLE files.");
                }
        }

        public static bool Signed(string file)
        {
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var info = new FileInfoW { Size = Marshal.SizeOf(typeof(FileInfoW)), Path = file }; IntPtr p = Marshal.AllocHGlobal(info.Size);
            try
            {
                Marshal.StructureToPtr(info, p, false);
                var d = new TrustData { UI = 2, Choice = 1, File = p, Flags = 0x1000 }; d.Size = Marshal.SizeOf(typeof(TrustData)); // no windows, no web lookups
                return WinVerifyTrust(new IntPtr(-1), ref action, ref d) == 0;
            }
            finally { Marshal.DestroyStructure(p, typeof(FileInfoW)); Marshal.FreeHGlobal(p); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfoW { public int Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr File, Subject; }
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData { public int Size; public IntPtr Policy, Sip; public int UI, Revocation, Choice; public IntPtr File; public int Action; public IntPtr State, Url; public int Flags, Context; public IntPtr Signature; }
        [DllImport("wintrust.dll")] static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
    }
}
