using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.Media.Audio;

namespace Headroom
{
    public sealed class SpatialFormat { public string Id, Name, Note, App; }

    // Reads and switches Windows spatial sound for one playback device.
    public static class Spatial
    {
        public const string Off = "off";
        public static readonly string Dts = Clean(SpatialAudioFormatSubtype.DTSHeadphoneX);
        public static readonly SpatialFormat[] All =
        {
            new SpatialFormat { Id = Off, Name = "Off", Note = "Plain stereo. Best for music." },
            new SpatialFormat { Id = Dts, Name = "DTS Headphone:X", Note = "Room, headset model and more are in the DTS app.", App = "DTSInc.DTSSoundUnbound_t5j2fzbtdg37r!App" },
            new SpatialFormat { Id = Clean(SpatialAudioFormatSubtype.DolbyAtmosForHeadphones), Name = "Dolby Atmos", Note = "Needs a licence in the Dolby Access app.", App = "DolbyLaboratories.DolbyAccess_rz1tebttyb220!App" },
            new SpatialFormat { Id = Clean(SpatialAudioFormatSubtype.WindowsSonic), Name = "Windows Sonic", Note = "Free and built into Windows." }
        };

        static SpatialAudioDeviceConfiguration Config(string endpointId)
        {
            return SpatialAudioDeviceConfiguration.GetForDeviceId(
                @"\\?\SWD#MMDEVAPI#" + endpointId + "#{e6327cad-dcec-4949-ae8a-991e976a79d2}");
        }

        public static List<SpatialFormat> Available(string endpointId)
        {
            var c = Config(endpointId);
            var found = new List<SpatialFormat>();
            if (c.IsSpatialAudioSupported)
                foreach (var f in All) if (f.Id == Off || c.IsSpatialAudioFormatSupported(new Guid(f.Id).ToString("B").ToUpperInvariant())) found.Add(f);
            return found;
        }

        public static SpatialFormat Find(string id) { return Array.Find(All, delegate(SpatialFormat f) { return f.Id == id; }); }

        // Off, or the format's id (which may be one this app doesn't list).
        public static string Read(string endpointId) { return Clean(Config(endpointId).DefaultSpatialAudioFormat); }

        // Calls back on a background thread with null on success, otherwise a message.
        public static void Set(string endpointId, string format, Action<string> done)
        {
            Guid g = format == Off ? Guid.Empty : new Guid(format);
            var op = Config(endpointId).SetDefaultSpatialAudioFormatAsync(g.ToString("B").ToUpperInvariant());
            op.Completed = delegate(IAsyncOperation<SetDefaultSpatialAudioFormatResult> o, AsyncStatus finished)
            {
                if (finished != AsyncStatus.Completed) { done("Windows wouldn't change the surround format."); return; }
                var status = o.GetResults().Status;
                if (status == SetDefaultSpatialAudioFormatStatus.Succeeded) done(null);
                else if (status == SetDefaultSpatialAudioFormatStatus.LicenseExpired || status == SetDefaultSpatialAudioFormatStatus.LicenseNotValidForAudioEndpoint)
                    done("That format needs a licence for this headset. Open its app to check.");
                else done("Windows wouldn't change the surround format (" + status + ").");
            };
        }

        static string Clean(string id)
        {
            Guid g;
            return Guid.TryParse(id ?? "", out g) && g != Guid.Empty ? g.ToString() : Off;
        }
    }
}
