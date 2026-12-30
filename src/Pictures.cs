using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Headroom
{
    // Photos of HyperX headsets. They belong to HP, so Headroom has none of its own: it shows the ones
    // that came with NGENUITY 2 if that's installed on this PC. Otherwise there's the drawing, or your own picture.
    public static class Pictures
    {
        public const string Drawing = "drawing";
        public static string Folder; // tests use their own

        // Model, file name, and the colours it comes in
        static readonly string[][] files =
        {
            new[] { "Cloud III S", @"Cloud3SWireless\Cloud3SWireless", "Black", "Red", "White" },
            new[] { "Cloud III Wireless", @"CloudIII\Cloud3Wireless", "Black", "Red" },
            new[] { "Cloud III", @"CloudIII\Cloud3Wired", "Gray", "Pink", "White" },
            new[] { "Cloud II Wireless", "HeadsetCloudIIWireless", "" },
            new[] { "Cloud II Core Wireless", "HeadsetCloudIICoreWireless", "" },
            new[] { "Cloud Stinger 2 Wireless", "HeadsetCloudStinger2Wireless", "" },
            new[] { "Cloud Flight S", "HeadsetCloudFlightS", "" },
            new[] { "Cloud Flight", "HeadsetCloudFlight", "" },
            new[] { "Cloud Alpha Wireless", "HeadsetCloudAlphaWireless", "" }
        };

        // The colours there are photos of, with their files. A single unnamed one if it only comes in one.
        public static List<KeyValuePair<string, string>> Of(string model)
        {
            var found = new List<KeyValuePair<string, string>>();
            string[] row = Array.Find(files, delegate(string[] f) { return f[0] == model; }); string folder = null;
            if (row == null || (folder = Folder ?? Ngenuity2()) == null) return found;
            for (int i = 2; i < row.Length; i++)
            {
                string file = Path.Combine(folder, @"Assets\Devices", row[1] + row[i] + ".png");
                if (File.Exists(file)) found.Add(new KeyValuePair<string, string>(row[i], file));
            }
            return found;
        }

        // Which file to show, or null for the drawing. The choice is a colour, a file of your own, Drawing, or null.
        public static string Pick(string model, string choice)
        {
            if (choice == Drawing) return null;
            if (choice != null && choice.IndexOf('\\') >= 0 && File.Exists(choice)) return choice;
            var all = Of(model); if (all.Count == 0) return null;
            int i = all.FindIndex(delegate(KeyValuePair<string, string> p) { return p.Key == choice; });
            return all[Math.Max(0, i)].Value;
        }

        // Null if it isn't a picture. Reads it small, because the originals are about 2000 pixels wide.
        public static ImageSource Load(string file)
        {
            if (file == null) return null;
            try
            {
                var b = new BitmapImage(); b.BeginInit();
                b.StreamSource = new MemoryStream(File.ReadAllBytes(file)); // from memory, so the file is never left open
                b.DecodePixelWidth = 540; b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                b.EndInit(); b.Freeze(); return b;
            }
            catch (Exception) { return null; } // damaged, not a picture, or removed meanwhile
        }

        // Where Windows keeps the NGENUITY 2 app. Listing that folder needs an administrator, but its address is in the registry.
        static string Ngenuity2()
        {
            try
            {
                using (var all = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                    if (all != null) foreach (string name in all.GetSubKeyNames())
                    {
                        if (!name.StartsWith("33C30B79.NGENUITY_", StringComparison.OrdinalIgnoreCase)) continue;
                        using (var app = all.OpenSubKey(name))
                        {
                            string folder = app == null ? null : app.GetValue("PackageRootFolder") as string;
                            if (folder != null && Directory.Exists(Path.Combine(folder, @"Assets\Devices"))) return folder;
                        }
                    }
            }
            catch (Exception) { } // no access just means no photo
            return null;
        }
    }
}
