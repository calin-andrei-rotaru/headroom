using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Headroom
{
    // Null means the headset hasn't told us.
    public sealed class HeadsetState
    {
        public Model Model; // null until a supported headset is plugged in
        public bool Dongle, Linked;
        public int? Battery, Charging, AutoOff, SideLevel;
        public bool? MicMuted, Sidetone, Prompts;
        // The dongle says the headset is on, but the headset itself hasn't answered yet. Happens just after it's switched on.
        public bool Quiet { get { return Linked && Battery == null && Model != null && !Model.Wired; } }
        public int PollSeconds { get { return Quiet ? 10 : 300; } } // most headsets only tell their battery when asked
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
        Topic waiting; bool replied;

        public event Action Changed;          // raised on a background thread
        public event Action<string> Failed;   // raised on a background thread

        public Headset(Func<ITransport> opener)
        {
            open = opener;
            var t = new Thread(Work); t.IsBackground = true; t.Name = "headset"; t.Start();
        }

        public HeadsetState State { get { lock (gate) return state.Copy(); } }

        public void Refresh() { Post(ReadAll); }

        // Windows says that something was plugged in or out.
        public void DevicesChanged() { var s = State; if (!s.Dongle || s.Model != null && s.Model.Wired) Refresh(); }

        public void RefreshBattery()
        {
            Post(delegate
            {
                if (link == null || !State.Linked) { ReadAll(); return; }
                bool quiet = State.Quiet; ReadBattery();
                if (quiet && State.Battery != null) ReadAll(); else Raise(); // it answers now, so ask the rest too
            });
        }

        public void SetMicMute(bool on) { Change(Topic.Mute, on ? 1 : 0, delegate(HeadsetState s) { return s.MicMuted == on; }); }
        public void SetSideLevel(int level) { Change(Topic.SideLevel, level, delegate(HeadsetState s) { return s.SideLevel == level; }); }
        public void SetSidetone(bool on)
        {
            Post(delegate
            {
                var t = link; if (!on || t == null || !t.Model.Wired || State.SideLevel != null) return;
                Write(t.Model.Set(Topic.SideLevel, -16)); Ask(Topic.SideLevel); // a new wired one would stay silent without a level
            });
            Change(Topic.Sidetone, on ? 1 : 0, delegate(HeadsetState s) { return s.Sidetone == on; });
        }
        public void SetPrompts(bool on) { Change(Topic.Prompts, on ? 1 : 0, delegate(HeadsetState s) { return s.Prompts == on; }); }
        public void SetAutoOff(int seconds) { Change(Topic.AutoOff, seconds, delegate(HeadsetState s) { return s.AutoOff == seconds; }); }

        // Pass null as 'before' to send all ten bands.
        public void SetEq(double[] gains, double[] before)
        {
            var g = (double[])gains.Clone();
            var old = before == null ? null : (double[])before.Clone();
            Post(delegate
            {
                if (!Ready() || !link.Model.HasEq) return;
                for (int i = 0; i < 10; i++)
                    if (old == null || Math.Abs(old[i] - g[i]) > 0.004)
                        Write(Protocol.EqBand(i, g[i], old == null && i == 9));
            });
        }

        void Change(Topic t, int value, Func<HeadsetState, bool> done)
        {
            Post(delegate
            {
                if (!Ready()) return;
                byte[] p = link.Model.Set(t, value);
                if (p == null) return;
                Write(p);
                Thread.Sleep(60);
                bool ok = Ask(t) && done(State) || Ask(t) && done(State); // some dongles give their old answer once more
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
                lock (gate) { state.Dongle = true; state.Model = t.Model; state.Linked = t.Model.Wired; }
                var r = new Thread(Listen); r.IsBackground = true; r.Name = "events"; r.Start(t);
            }
            bool asks = link.Model.Ask(Topic.Link) != null; // some headsets only show they're on by answering
            if (asks && !(Ask(Topic.Link) && State.Linked)) { Clear(link != null); Raise(); return; }
            bool got = ReadBattery();
            if (!State.Linked) { Clear(link != null); Raise(); return; }
            if (!got) { Raise(); return; } // it wouldn't answer the rest either; RefreshBattery comes back for it
            try { foreach (Topic t in new[] { Topic.Mute, Topic.Sidetone, Topic.SideLevel, Topic.Prompts, Topic.AutoOff }) Ask(t); }
            catch (System.IO.IOException) { if (link == null || !link.Model.Wired) throw; Drop(link); return; } // that's how we notice a cable being unplugged
            Raise();
        }

        // Returns false if the headset stayed silent.
        bool ReadBattery()
        {
            if (link != null && link.Model.Wired) return true;
            bool got = Ask(Topic.Battery); if (got) Ask(Topic.Charging);
            var t = link;
            if (!got && t != null && t.Model.Ask(Topic.Link) == null) lock (gate) state.Linked = false;
            return got;
        }

        // Returns true once the headset has answered. The answer itself lands in the state.
        bool Ask(Topic topic)
        {
            var t = link; byte[] p = t == null ? null : t.Model.Ask(topic);
            for (int attempt = 0; p != null && attempt < 2; attempt++)
            {
                lock (gate) { waiting = topic; replied = false; }
                answered.Reset();
                Write(p);
                answered.WaitOne(500);
                lock (gate) { waiting = Topic.None; if (replied) return true; }
                if (link == null) return false;
            }
            return false;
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
                    byte[] p = t.Read(); Topic about; bool was, now, answer;
                    lock (gate)
                    {
                        was = state.Linked; about = t.Model.Parse(p, state); now = state.Linked;
                        answer = about != Topic.None && about == waiting; if (answer) replied = true;
                    }
                    if (about == Topic.None) continue;
                    if (answer) { answered.Set(); continue; }
                    if (was && !now) Clear(true);
                    if (now && !was) Refresh(); else Raise();
                }
            }
            catch (Exception) { Drop(t); }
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

        void Clear(bool dongle) { lock (gate) { var m = dongle ? state.Model : null; state = new HeadsetState { Dongle = dongle, Model = m }; } }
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
