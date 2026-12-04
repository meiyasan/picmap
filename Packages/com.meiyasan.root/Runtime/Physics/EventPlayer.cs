using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>
    /// Plays events: keeps the ones that have been published, shows any of them again, and moves
    /// animation time through the one that is shown.
    ///
    /// The <see cref="EventQueue"/> shows one event to every sink; this is what decides which, and
    /// when its clock moves. It has no clock of its own: whoever has a frame to draw — the editor's
    /// update in edit mode, the game's in play mode — says how much real time has passed
    /// (<see cref="Advance"/>), so that an event plays the same in both.
    ///
    /// Main thread only, like the queue.
    /// </summary>
    public static class EventPlayer
    {
        private static readonly List<Event> events = new List<Event>();
        private static bool listening, showing;

        /// <summary>The events kept, oldest first.</summary>
        public static IReadOnlyList<Event> Events => events;

        /// <summary>How many events are kept; the oldest go first.</summary>
        public static int Capacity = 200;

        /// <summary>Which of <see cref="Events"/> is shown; -1 if none of them is.</summary>
        public static int Index { get; private set; } = -1;

        /// <summary>Changes whenever the list does. A cheap way for a panel or a save to notice.</summary>
        public static long Version { get; private set; }

        public static bool Playing { get; private set; }

        /// <summary>
        /// At the end of the event shown, play it again from its beginning. Wins over
        /// <see cref="Continuous"/>: with both on, the event shown repeats. (Going to another event by
        /// hand, before the first or after the last, also wraps round while it is on.)
        /// </summary>
        public static bool Loop = true;

        /// <summary>
        /// At the end of an event go on to the next one — after the last, the first again — unless
        /// <see cref="Loop"/> holds the event shown.
        /// </summary>
        public static bool Continuous;

        /// <summary>What happens when an event has played to its end.</summary>
        public enum EndAction { Stop, Loop, Next }

        /// <summary>
        /// At an event's end: stop there, play it again, or go on to the next (after the last, the
        /// first) — <see cref="Loop"/> and <see cref="Continuous"/> as one choice.
        /// </summary>
        public static EndAction AtTheEnd
        {
            get => Loop ? EndAction.Loop : Continuous ? EndAction.Next : EndAction.Stop;
            set
            {
                TakenOver?.Invoke();
                Loop = value == EndAction.Loop;
                Continuous = value == EndAction.Next;
            }
        }

        /// <summary>
        /// Long stretches where nothing new appears are not waited through: when the next point or
        /// hit is more than <see cref="QuietSeconds"/> of play away, the clock goes to just before it
        /// (<see cref="LeadSeconds"/>); and once <see cref="Tail"/> of the event's points and hits
        /// have appeared, to the end, where the rest is shown at once. While things happen the
        /// slow-down sets the pace as before. (A 15 µs frame of a file has 99 % of its activity in its
        /// first 2 µs, then late neutrons, one every few hundred nanoseconds.)
        /// </summary>
        public static bool SkipQuiet = true;
        /// <summary>Seconds of play with nothing new that are not waited through.</summary>
        public const double QuietSeconds = 0.5;
        /// <summary>Seconds of play before the next thing that a skip arrives at.</summary>
        public const double LeadSeconds = 0.15;
        /// <summary>The share of an event's points and hits after which the rest is shown at once.</summary>
        public const double Tail = 0.99;

        /// <summary>How long an event plays at speed 1, seconds, with quiet stretches skipped (<see cref="DurationOf"/> without).</summary>
        public static double PlayedSecondsOf(Event e)
        {
            double whole = DurationOf(e);
            if (!SkipQuiet || e == null || !(e.TimeMax > e.TimeMin)) return whole;
            double[] a = Activity(e);
            double perNs = whole / (e.TimeMax - e.TimeMin);
            double tail = a[(int)(Tail * (a.Length - 1))], played = 0;
            for (int i = 1; i < a.Length && a[i - 1] < tail; i++)
            {
                double gap = (Math.Min(a[i], tail) - a[i - 1]) * perNs;
                played += gap > QuietSeconds ? LeadSeconds : gap;
            }
            return Math.Max(0.05, played);
        }

        // Where the clock goes instead, playing forwards at progress p: past the tail, to the end; with
        // nothing for a while, to just before the next thing. p itself when neither.
        private static double SkipFrom(Event e, double p)
        {
            if (!SkipQuiet || Pace > 0 || !(e.TimeMax > e.TimeMin) || p >= 1) return p;
            double[] a = Activity(e);
            double now = ClockAt(e, p);
            if (now >= a[(int)(Tail * (a.Length - 1))]) return 1;
            int j = Array.BinarySearch(a, now);
            j = j < 0 ? ~j : j + 1;
            while (j < a.Length && a[j] <= now) j++;
            if (j >= a.Length) return 1;
            double perNs = DurationOf(e) / (e.TimeMax - e.TimeMin) / Math.Max(Math.Abs(Speed), 1e-9);
            if ((a[j] - now) * perNs <= QuietSeconds) return p;
            return Math.Max(p, ProgressAt(e, a[j] - LeadSeconds / perNs));
        }

        /// <summary>The choices of <see cref="AtTheEnd"/> in words.</summary>
        public static readonly string[] EndActionNames = { "Stop", "Loop", "Next event" };

        /// <summary>Seconds a whole event takes to play at speed 1.</summary>
        public static double Duration = 4;

        /// <summary>The ends of the speed slider: −MaxSpeed (backwards, fast) to +MaxSpeed; 1 is real pace at the slow-down set.</summary>
        public const double MaxSpeed = 4;
        /// <summary>The slowest the slider plays, either way: a speed of 0 would stand still.</summary>
        public const double MinSpeed = 0.05;

        /// <summary>A slider's value as a speed: clamped to ±MaxSpeed and kept away from 0 (the sign chooses the direction).</summary>
        public static double SpeedFromSlider(double value)
        {
            double v = Math.Max(-MaxSpeed, Math.Min(MaxSpeed, value));
            if (Math.Abs(v) < MinSpeed) v = v < 0 ? -MinSpeed : MinSpeed;
            return v;
        }

        /// <summary>A speed in words, short enough for a label: "1×", "0.25×", "◀ 2×" (backwards).</summary>
        public static string SpeedText(double speed) => (speed < 0 ? "◀ " : "") + Math.Abs(speed).ToString("0.##") + "×";

        /// <summary>
        /// Seconds of play for each microsecond of an event's clock, at speed 1 — so that events
        /// play in proportion to their length (a 29 ns event briefly, a 14 µs frame long). 0: every
        /// event plays in <see cref="Duration"/> seconds whatever its length.
        /// </summary>
        public static double SecondsPerMicrosecond = DefaultSecondsPerMicrosecond;
        /// <summary>
        /// The slow-down to start with: one nanosecond of the event in a tenth of a second (Marco,
        /// watching: at 1 ns = 0.02 s a speed of 0.12× was right, i.e. 1 ns ≈ 0.17 s; a 30 ns gun event
        /// takes 3 s, a 2 µs Geant4 event 200 s — the speed slider or a coarser step for those).
        /// </summary>
        public const double DefaultSecondsPerMicrosecond = 100;

        /// <summary>
        /// The slow-downs offered, as seconds of play for one nanosecond of the event, in steps of ten:
        /// the coarse factor; the speed slider is the fine one.
        /// </summary>
        public static readonly double[] SlowDownsPerNs = { 1e-4, 1e-3, 1e-2, 1e-1, 1, 10, 100 };

        /// <summary>Seconds of play for one nanosecond of the event (the slow-down), at speed 1.</summary>
        public static double SecondsPerNanosecond
        {
            get => SecondsPerMicrosecond / 1000.0;
            set => SecondsPerMicrosecond = Math.Max(1e-9, value) * 1000.0;
        }

        /// <summary>Which of <see cref="SlowDownsPerNs"/> is nearest the slow-down in use.</summary>
        public static int SlowDownIndex
        {
            get
            {
                int best = 0;
                double target = Math.Log10(Math.Max(1e-12, SecondsPerNanosecond));
                for (int i = 1; i < SlowDownsPerNs.Length; i++)
                    if (Math.Abs(Math.Log10(SlowDownsPerNs[i]) - target) < Math.Abs(Math.Log10(SlowDownsPerNs[best]) - target)) best = i;
                return best;
            }
        }

        /// <summary>A slow-down in words: "1 ns = 0.01 s".</summary>
        public static string SlowDownText(double secondsPerNs) => "1 ns = " + (secondsPerNs >= 1 ? secondsPerNs.ToString("0.#") + " s" : secondsPerNs >= 1e-3 ? (secondsPerNs * 1000).ToString("0.#") + " ms" : (secondsPerNs * 1e6).ToString("0.#") + " µs");

        /// <summary>How long an event plays at speed 1, seconds: <see cref="Duration"/>, or in proportion to its clock's span.</summary>
        public static double DurationOf(Event e)
        {
            double span = e != null ? e.TimeMax - e.TimeMin : 0;
            if (SecondsPerMicrosecond > 0 && span > 0) return Math.Max(0.05, span / 1000.0 * SecondsPerMicrosecond);
            return Math.Max(0.05, Duration);
        }

        /// <summary>Multiplies the rate; below zero the event runs backwards.</summary>
        public static double Speed = 1;

        /// <summary>
        /// How the clock paces an event, 0 to 1. At 0 it runs evenly in time: an event whose late
        /// neutrons reach the calorimeters microseconds after its tracks have flown out (a time frame
        /// from a file: 15 µs long, every track out within 200 ns) flashes and then shows stragglers.
        /// At 1 it runs by activity — advancing so that the event's points and hits appear at an even
        /// rate, slowly where much happens and quickly where nothing does — and the event is seen.
        /// Between, a blend. Scrubbing and the clock reading are in time whatever the pace.
        /// </summary>
        public static double Pace = 0; // by time: one nanosecond of the event is the same length of play wherever it falls (the slow-down is the one control)

        // The activity of the event shown: the times of its points and hits, sorted, with the event's
        // ends added, so that the f-th part of them has happened by Quantile(f).
        private static Event pacedFor;
        private static double[] activity;

        // The times of what is drawn of an event, told by each layer that draws it: what is not drawn
        // (a stage switched off, a filtered collection, the generator's thousands of synchrotron
        // photons) must not keep the clock busy while nothing is seen.
        private static readonly Dictionary<object, (Event For, double[] Times)> drawn = new Dictionary<object, (Event For, double[] Times)>();

        /// <summary>A layer tells the player the times of what it draws of an event (any order).</summary>
        public static void Drawn(object layer, Event e, IReadOnlyList<double> times)
        {
            if (layer == null) return;
            var copy = new double[times?.Count ?? 0];
            for (int i = 0; i < copy.Length; i++) copy[i] = times[i];
            drawn[layer] = (e, copy);
            pacedFor = null; // worked out again
        }

        /// <summary>A layer that no longer draws.</summary>
        public static void Forget(object layer)
        {
            if (layer != null && drawn.Remove(layer)) pacedFor = null;
        }

        private static double[] Activity(Event e)
        {
            if (ReferenceEquals(e, pacedFor) && activity != null) return activity;
            var times = new List<double>(e.TrackPoints.Count + e.Hits.Count + 2) { e.TimeMin, e.TimeMax };
            bool told = false;
            foreach (KeyValuePair<object, (Event For, double[] Times)> layer in drawn)
            {
                if (!ReferenceEquals(layer.Value.For, e)) continue;
                told = true;
                times.AddRange(layer.Value.Times);
            }
            if (!told)
            {
                // no layer has said what it draws (none on a detector): every point and hit
                for (int i = 0; i < e.TrackPoints.Count; i++) times.Add(e.TrackPoints.Time[i]);
                for (int i = 0; i < e.Hits.Count; i++) times.Add(e.Hits.Time[i]);
            }
            times.Sort();
            pacedFor = e;
            return activity = times.ToArray();
        }

        /// <summary>The clock's time, ns, when the event shown is a fraction <paramref name="progress"/> (0 to 1) of the way through, at the pace set.</summary>
        public static double ClockAt(Event e, double progress)
        {
            progress = Math.Min(1, Math.Max(0, progress));
            double linear = e.TimeMin + progress * (e.TimeMax - e.TimeMin);
            double w = Math.Min(1, Math.Max(0, Pace));
            if (w <= 0) return linear;
            double[] a = Activity(e);
            double place = progress * (a.Length - 1);
            int k = Math.Min(a.Length - 2, (int)place);
            double byActivity = a[k] + (a[k + 1] - a[k]) * (place - k);
            return (1 - w) * linear + w * byActivity;
        }

        /// <summary>How far through the event shown a time is, 0 to 1, at the pace set: the inverse of <see cref="ClockAt"/>.</summary>
        public static double ProgressAt(Event e, double timeNs)
        {
            if (!(e.TimeMax > e.TimeMin)) return 0;
            if (timeNs <= e.TimeMin) return 0;
            if (timeNs >= e.TimeMax) return 1;
            // ClockAt does not decrease with progress: bisection.
            double low = 0, high = 1;
            for (int i = 0; i < 40; i++)
            {
                double mid = 0.5 * (low + high);
                if (ClockAt(e, mid) < timeNs) low = mid;
                else high = mid;
            }
            return 0.5 * (low + high);
        }

        /// <summary>
        /// Going to another event by hand (before, after, picked from the list) keeps the time the
        /// clock was at, counted from the event's beginning, so that two events are compared at the
        /// same moment. Off: each starts at its beginning. Playing one after another always starts
        /// each at its beginning.
        /// </summary>
        public static bool KeepTime = true;

        /// <summary>
        /// Starts keeping what the queue publishes. Called by whoever sets events up (the editor's
        /// tools, the play director); calling it again does nothing.
        /// </summary>
        public static void Listen()
        {
            if (listening) return;
            listening = true;
            EventQueue.Published += OnPublished;
        }

        private static void OnPublished(Event published)
        {
            if (showing) return; // one of ours, shown again
            if (published == null || published.IsEmpty)
            {
                Index = -1;
                Playing = false;
                return;
            }
            Keep(published);
            Index = events.Count - 1;
        }

        private static void Keep(Event one)
        {
            events.Add(one);
            if (Capacity > 0 && events.Count > Capacity)
            {
                int excess = events.Count - Capacity;
                events.RemoveRange(0, excess);
                Index = Math.Max(-1, Index - excess);
            }
            Version++;
        }

        /// <summary>Adds an event to the list without showing it.</summary>
        public static void Add(Event one)
        {
            if (one == null || one.IsEmpty) return;
            Keep(one);
        }

        /// <summary>
        /// Puts another event in the place of a kept one (the same event simulated, say): the list
        /// keeps its length and order, and if it was the one shown, the new one is shown in its place.
        /// False if the old one is no longer kept.
        /// </summary>
        public static bool Replace(Event old, Event with)
        {
            if (old == null || with == null || with.IsEmpty) return false;
            int at = events.IndexOf(old);
            if (at < 0) return false;
            events[at] = with;
            Version++;
            if (at == Index) Show(at, true);
            return true;
        }

        /// <summary>
        /// Puts an event right after a kept one (the same event simulated again, beside the
        /// simulation it already had, to compare the two). At the end if the other is no longer kept.
        /// </summary>
        public static void InsertAfter(Event after, Event one)
        {
            if (one == null || one.IsEmpty) return;
            int at = after != null ? events.IndexOf(after) : -1;
            if (at < 0) { Keep(one); return; }
            events.Insert(at + 1, one);
            if (Index > at) Index++;
            Version++;
        }

        /// <summary>Shows one of the kept events: at the same time into it as the one shown was, with <see cref="KeepTime"/>; else from its beginning.</summary>
        public static bool Show(int index) => Show(index, KeepTime);

        /// <summary>Shows one of the kept events, at the time the one shown was at (<paramref name="keepTime"/>) or from its beginning.</summary>
        public static bool Show(int index, bool keepTime)
        {
            if (index < 0 || index >= events.Count) return false;
            Event was = EventQueue.Current;
            double into = keepTime && !was.IsEmpty ? EventQueue.Clock - was.TimeMin : double.NaN;
            ShowFromStart(index);
            if (AtEnd)
            {
                // after End, every event gone to is shown whole, until the clock is moved again
                Playing = false;
                EventQueue.SetClock(EventQueue.Current.TimeMax);
            }
            else if (!double.IsNaN(into))
            {
                Event now = EventQueue.Current;
                EventQueue.SetClock(Math.Min(Math.Max(now.TimeMin + into, now.TimeMin), now.TimeMax));
            }
            return true;
        }

        private static bool ShowFromStart(int index)
        {
            if (index < 0 || index >= events.Count) return false;
            Index = index;
            showing = true;
            try
            {
                EventQueue.Push(events[index]);
            }
            finally
            {
                showing = false;
            }
            return true;
        }

        /// <summary>The next event; from the last, round to the first. False only with no other event to go to.</summary>
        public static bool Next() => Next(KeepTime);

        private static bool Next(bool keepTime)
        {
            if (events.Count == 0) return false;
            int next = Index + 1;
            if (next >= events.Count)
            {
                if (events.Count == 1) return false;
                next = 0;
            }
            return Show(next, keepTime);
        }

        /// <summary>In turn, but in a random order: each next event drawn at random (never the one just shown) among those <see cref="ShuffleAmong"/> lets through.</summary>
        public static bool Shuffle;
        /// <summary>Which events a shuffle draws from; null: all.</summary>
        public static Func<Event, bool> ShuffleAmong;
        /// <summary>In turn: how long an event stays, whole, at its end before the next one begins (seconds of real time).</summary>
        public static double HoldSeconds;
        private static double holdLeft = -1;
        private static readonly Random shuffleRandom = new Random();

        // In turn: the next event from its beginning, after the last the first — or, shuffling, any other at random.
        private static bool NextRound()
        {
            if (events.Count == 0) return false;
            int next = Index + 1 >= events.Count ? 0 : Index + 1;
            if (Shuffle)
            {
                var among = new List<int>();
                for (int i = 0; i < events.Count; i++)
                    if (i != Index && (ShuffleAmong == null || ShuffleAmong(events[i]))) among.Add(i);
                if (among.Count == 0) for (int i = 0; i < events.Count; i++) if (i != Index) among.Add(i);
                if (among.Count == 0) return false;
                next = among[shuffleRandom.Next(among.Count)];
            }
            return Show(next, false);
        }

        /// <summary>The event before; from the first, round to the last. False only with no other event to go to.</summary>
        public static bool Previous()
        {
            if (events.Count == 0) return false;
            int previous = Index < 0 ? events.Count - 1 : Index - 1;
            if (previous < 0)
            {
                if (events.Count == 1) return false;
                previous = events.Count - 1;
            }
            return Show(previous);
        }

        /// <summary>Forgets one event. If it was the one shown, its neighbour is shown instead.</summary>
        public static void Remove(int index)
        {
            if (index < 0 || index >= events.Count) return;
            events.RemoveAt(index);
            Version++;
            if (index < Index) Index--;
            else if (index == Index)
            {
                if (events.Count == 0)
                {
                    Index = -1;
                    Playing = false;
                    EventQueue.Clear();
                }
                else Show(Math.Min(index, events.Count - 1));
            }
        }

        /// <summary>
        /// Forgets several events at once. The one shown stays shown if it is not among them; else the
        /// one that takes its place in the list is.
        /// </summary>
        public static void Remove(ICollection<Event> those)
        {
            if (those == null || those.Count == 0) return;
            Event shown = Index >= 0 && Index < events.Count ? events[Index] : null;
            int before = 0;
            for (int i = 0; i < Index && i < events.Count; i++)
                if (those.Contains(events[i])) before++;
            int at = Index - before;
            if (events.RemoveAll(those.Contains) == 0) return;
            Version++;
            if (events.Count == 0)
            {
                Index = -1;
                Playing = false;
                EventQueue.Clear();
            }
            else if (shown != null && !those.Contains(shown)) Index = events.IndexOf(shown);
            else Show(Math.Min(Math.Max(at, 0), events.Count - 1));
        }

        /// <summary>Forgets every event and shows nothing.</summary>
        public static void Clear()
        {
            events.Clear();
            Version++;
            Index = -1;
            Playing = false;
            EventQueue.Clear();
        }

        /// <summary>Replaces the list (what a saved session hands back), showing one of them.</summary>
        public static void Restore(IReadOnlyList<Event> kept, int index)
        {
            events.Clear();
            foreach (Event one in kept)
                if (one != null && !one.IsEmpty) events.Add(one);
            Version++;
            Index = -1;
            if (events.Count > 0) Show(Math.Min(Math.Max(index, 0), events.Count - 1), false);
        }

        public static void Play()
        {
            AtEnd = false;
            Event current = EventQueue.Current;
            if (current.TimeMax <= current.TimeMin) return;
            // At the end already: from the beginning (or, running backwards, from the end).
            if (Speed >= 0 && EventQueue.Clock >= current.TimeMax) EventQueue.SetClock(current.TimeMin);
            if (Speed < 0 && EventQueue.Clock <= current.TimeMin) EventQueue.SetClock(current.TimeMax);
            Playing = true;
        }

        public static void Pause()
        {
            TakenOver?.Invoke();
            Playing = false;
        }

        /// <summary>
        /// Someone took the player in hand — paused it, sent it to the end, chose what happens at the
        /// end — before it happens. A mode that drives the player by itself (the editor's attract mode)
        /// stands down here, so that what was asked is what is done.
        /// </summary>
        public static event Action TakenOver;

        /// <summary>Puts the clock at a time of the event shown, ns.</summary>
        public static void Seek(double timeNs)
        {
            AtEnd = false;
            Event current = EventQueue.Current;
            EventQueue.SetClock(Math.Min(Math.Max(timeNs, current.TimeMin), current.TimeMax));
        }

        /// <summary>Puts the clock a fraction (0 to 1) of the way through the event shown, at the pace set.</summary>
        public static void SeekProgress(double progress)
        {
            AtEnd = false;
            SetProgress(EventQueue.Current, progress);
        }

        /// <summary>Moves the clock by a fraction of the event shown (at the pace set), forwards or back, and pauses: a step, as a film is stepped a frame.</summary>
        public static void Step(double fraction)
        {
            Playing = false;
            SeekProgress(Progress + fraction);
        }

        /// <summary>Back to the beginning of the event shown; playing or paused as it was.</summary>
        public static void Restart()
        {
            AtEnd = false;
            EventQueue.SetClock(EventQueue.Current.TimeMin);
        }

        /// <summary>
        /// To the end of the event shown, paused: every track drawn whole and every hit shown, and
        /// the player still the player (play goes on from there, or from the beginning with loop).
        /// </summary>
        public static void End()
        {
            TakenOver?.Invoke();
            Playing = false;
            AtEnd = true;
            EventQueue.SetClock(EventQueue.Current.TimeMax);
        }

        /// <summary>
        /// True from <see cref="End"/> until the clock is moved again (play, a step, a scrub, back
        /// to the beginning): meanwhile every event gone to — before, after, picked from the list —
        /// is shown at its end, whole, as the one End was pressed on.
        /// </summary>
        public static bool AtEnd { get; private set; }

        /// <summary>The speeds a player offers, as multiples of the normal one; the negative ones run the event backwards.</summary>
        public static readonly double[] Speeds = { -1, -0.25, 0.05, 0.1, 0.25, 0.5, 1, 2, 4 };

        // How far through the event the player itself last put the clock: kept, because where many
        // items share one time the clock stands still over a stretch of progress, and working the
        // progress out again from the clock would put it back at the stretch's start every frame (an
        // event of 4 points all at 718.9 ns never got past them). Worked out afresh only when
        // something else moved the clock (a scrub, another event).
        private static double keptProgress = double.NaN, keptClock = double.NaN;
        private static Event keptFor;

        private static void SetProgress(Event e, double progress)
        {
            keptProgress = Math.Min(1, Math.Max(0, progress));
            keptFor = e;
            EventQueue.SetClock(ClockAt(e, keptProgress));
            keptClock = EventQueue.Clock;
        }

        /// <summary>How far through the event shown the clock is, 0 to 1, at the pace set (even along the clock's slider).</summary>
        public static double Progress
        {
            get
            {
                Event e = EventQueue.Current;
                if (ReferenceEquals(e, keptFor) && EventQueue.Clock == keptClock && !double.IsNaN(keptProgress)) return keptProgress;
                return ProgressAt(e, EventQueue.Clock);
            }
        }

        /// <summary>
        /// Moves animation time on by some real time, in seconds, if playing. True if anything
        /// changed, so that the caller knows to draw.
        /// </summary>
        public static bool Advance(double seconds)
        {
            if (!Playing || seconds <= 0) return false;
            Event current = EventQueue.Current;
            double span = current.TimeMax - current.TimeMin;
            if (span <= 0)
            {
                // Nothing to play in this one: on to the next if events follow one another.
                if (!Loop && Continuous && NextRound()) return true;
                Playing = false;
                return true;
            }
            // Evenly through the event at the pace set: a whole event in DurationOf seconds at speed 1.
            double progress = Progress + seconds / DurationOf(current) * Speed;
            if (Speed > 0) progress = SkipFrom(current, progress); // forwards, nothing waited through
            if (progress >= 1 || progress <= 0)
            {
                bool forwards = Speed >= 0;
                if ((forwards && progress >= 1) || (!forwards && progress <= 0))
                {
                    // In turn with a hold: the event stays whole for a while before the next.
                    if (!Loop && Continuous && events.Count > 1 && HoldSeconds > 0)
                    {
                        if (holdLeft < 0) holdLeft = HoldSeconds;
                        holdLeft -= seconds;
                        if (holdLeft > 0) { SetProgress(current, forwards ? 1 : 0); return true; }
                        holdLeft = -1;
                    }
                    if (!Loop && Continuous && events.Count > 1 && NextRound()) return true; // in turn, each from its beginning
                    if (Loop) progress = forwards ? 0 : 1; // the same event again
                    else
                    {
                        progress = forwards ? 1 : 0;
                        Playing = false;
                    }
                }
            }
            SetProgress(current, progress);
            return true;
        }

        /// <summary>One line about an event: where it came from and what is in it.</summary>
        public static string Describe(Event one)
        {
            if (one == null || one.IsEmpty) return "nothing";
            EventHeader header = one.Header;
            string source = string.IsNullOrEmpty(header.Source) ? "event" : header.Source;
            string what = one.Particles.Count + (one.Particles.Count == 1 ? " particle" : " particles");
            if (one.Hits.Count > 0) what += ", " + one.Hits.Count + " hits";
            if (one.Tracks.Count > 0) what += ", " + one.Tracks.Count + " tracks";
            return $"{source} #{header.Entry}: {what}";
        }
    }
}
