using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Headroom
{
    // Null means the headset hasn't told us.
    public sealed class HeadsetState
    {
        public bool Dongle, Linked;
        public int? Battery, Charging, AutoOff;
        public bool? MicMuted, Sidetone, Prompts;
        public HeadsetState Copy() { return (HeadsetState)MemberwiseClone(); }
    }

    // Runs every command on one background thread. Never writes unless a Set method is called.
    public sealed class Headset : IDisposable
    {
        readonly Func<ITransport> open;
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        readonly object gate = new object();
        readonly AutoResetEvent answered = new AutoResetEvent(false);
        HeadsetState state = new HeadsetState();
        volatile ITransport link;
        int waiting = -1;
        byte[] reply;

        public event Action Changed;          // raised on a background thread
        public event Action<string> Failed;   // raised on a background thread

        public Headset(Func<ITransport> opener)
        {
            open = opener;
            var t = new Thread(Work); t.IsBackground = true; t.Name = "headset"; t.Start();
        }

        public HeadsetState State { get { lock (gate) return state.Copy(); } }

        public void Refresh() { Post(ReadAll); }

        public void RefreshBattery()
        {
            Post(delegate
            {
                if (link == null || !State.Linked) { ReadAll(); return; }
                ReadBattery(); Raise();
            });
        }

        public void SetMicMute(bool on) { Toggle(Protocol.SetMicMute, on, delegate { ReadMic(); return State.MicMuted == on; }); }
        public void SetSidetone(bool on) { Toggle(Protocol.SetSidetone, on, delegate { ReadSidetone(); return State.Sidetone == on; }); }
        public void SetPrompts(bool on) { Toggle(Protocol.SetPrompts, on, delegate { ReadPrompts(); return State.Prompts == on; }); }
        public void SetAutoOff(int seconds) { Send(Protocol.AutoOff(seconds), delegate { ReadAutoOff(); return State.AutoOff == seconds; }); }

        // Pass null as 'before' to send all ten bands.
        public void SetEq(double[] gains, double[] before)
        {
            var g = (double[])gains.Clone();
            var old = before == null ? null : (double[])before.Clone();
            Post(delegate
            {
                if (!Ready()) return;
                for (int i = 0; i < 10; i++)
                    if (old == null || Math.Abs(old[i] - g[i]) > 0.004)
                        Write(Protocol.EqBand(i, g[i], old == null && i == 9));
            });
        }

        void Toggle(byte op, bool on, Func<bool> check) { Send(Protocol.Set(op, (byte)(on ? 1 : 0)), check); }

        void Send(byte[] packet, Func<bool> check)
        {
            Post(delegate
            {
                if (!Ready()) return;
                Write(packet);
                Thread.Sleep(60);
                bool ok = check();
                Raise();
                if (!ok) Fail("The headset didn't accept that change. Try again.");
            });
        }

        bool Ready()
        {
            if (link != null && State.Linked) return true;
            Raise();
            Fail("The headset isn't connected, so nothing was changed.");
            return false;
        }

        void ReadAll()
        {
            if (link == null)
            {
                ITransport t = open();
                if (t == null) { Clear(false); Raise(); return; }
                link = t;
                lock (gate) state.Dongle = true;
                var r = new Thread(Listen); r.IsBackground = true; r.Name = "events"; r.Start(t);
            }
            byte[] a = Ask(Protocol.GetLink);
            bool linked = a != null && a[6] == 2;
            if (!linked) { Clear(true); Raise(); return; }
            lock (gate) state.Linked = true;
            ReadBattery(); ReadMic(); ReadSidetone(); ReadPrompts(); ReadAutoOff();
            Raise();
        }

        void ReadBattery()
        {
            int? b = Value(Protocol.GetBattery); if (b > 100) b = null;
            int? c = Value(Protocol.GetCharging);
            lock (gate) { state.Battery = b; state.Charging = c; }
        }
        void ReadMic() { bool? v = Flag(Protocol.GetMicMute); lock (gate) state.MicMuted = v; }
        void ReadSidetone() { bool? v = Flag(Protocol.GetSidetone); lock (gate) state.Sidetone = v; }
        void ReadPrompts() { bool? v = Flag(Protocol.GetPrompts); lock (gate) state.Prompts = v; }
        void ReadAutoOff()
        {
            byte[] a = Ask(Protocol.GetAutoOff);
            int? v = null;
            if (a != null && !(a[6] == 0xFF && a[7] == 0xFF)) v = (a[6] << 8) | a[7];
            lock (gate) state.AutoOff = v;
        }

        int? Value(byte op) { byte[] a = Ask(op); return a == null || a[6] == 0xFF ? (int?)null : a[6]; }
        bool? Flag(byte op) { int? v = Value(op); return v == null ? (bool?)null : v == 1; }

        byte[] Ask(byte op)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                lock (gate) { waiting = op; reply = null; }
                answered.Reset();
                Write(Protocol.Get(op));
                bool got = answered.WaitOne(500);
                lock (gate) { waiting = -1; if (got && reply != null) return reply; }
                if (link == null) return null;
            }
            return null;
        }

        void Write(byte[] p)
        {
            var t = link;
            if (t == null) return;
            t.Write(p);
            Thread.Sleep(12); // HyperX's app also spaces its commands out
        }

        void Listen(object o)
        {
            var t = (ITransport)o;
            try
            {
                while (true)
                {
                    byte[] p = t.Read();
                    if (p.Length < 8) continue;
                    if (p[0] == Protocol.Command && p[3] == 1)
                    {
                        lock (gate) { if (p[5] != waiting) continue; reply = p; }
                        answered.Set();
                    }
                    else if (p[0] == Protocol.Event) OnEvent(p[4], p[5]);
                }
            }
            catch (Exception) { Drop(t); }
        }

        void OnEvent(byte type, byte v)
        {
            if (type == Protocol.EvLink)
            {
                if (v == 1) Refresh();
                else { Clear(true); Raise(); }
                return;
            }
            lock (gate)
            {
                if (type == Protocol.EvBattery && v <= 100) state.Battery = v;
                else if (type == Protocol.EvMicMute) state.MicMuted = v == 1;
                else if (type == Protocol.EvSidetone) state.Sidetone = v == 1;
                else if (type == Protocol.EvCharging) state.Charging = v;
                else return;
            }
            Raise();
        }

        void Drop(ITransport t)
        {
            if (link != t) return;
            link = null;
            t.Dispose();
            answered.Set();
            Clear(false);
            Raise();
        }

        void Clear(bool dongle) { lock (gate) { state = new HeadsetState(); state.Dongle = dongle; } }
        void Raise() { var h = Changed; if (h != null) h(); }
        void Fail(string m) { var h = Failed; if (h != null) h(m); }
        void Post(Action a) { try { jobs.Add(a); } catch (InvalidOperationException) { } }

        void Work()
        {
            foreach (Action a in jobs.GetConsumingEnumerable())
            {
                try { a(); }
                catch (Exception e)
                {
                    var t = link;
                    if (t != null) Drop(t); else { Clear(false); Raise(); }
                    Fail("Lost contact with the dongle: " + e.Message);
                }
            }
        }

        public void Dispose()
        {
            jobs.CompleteAdding();
            var t = link; link = null;
            if (t != null) t.Dispose();
        }
    }
}
