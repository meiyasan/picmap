using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>
    /// The one place events pass through on their way from a source to the sinks.
    ///
    /// Sinks register themselves here (from OnEnable) instead of being searched for: scene searches
    /// miss objects flagged DontSave, which is what most generated objects are. A sink that
    /// registers late — after a domain reload, or when a panel is opened — is immediately given the
    /// current event and time, so every sink always shows the same thing.
    ///
    /// Main thread only. A source that reads on another thread hands its event over on the main
    /// thread before raising <see cref="IEventSource.EventReady"/>.
    /// </summary>
    public static class EventQueue
    {
        private static readonly List<IEventSink> sinks = new List<IEventSink>();
        private static readonly List<IEventSource> sources = new List<IEventSource>();
        private static IEventSink[] dispatchBuffer = Array.Empty<IEventSink>();

        /// <summary>Every registered sink, in registration order.</summary>
        public static IReadOnlyList<IEventSink> All => sinks;

        public static IReadOnlyList<IEventSource> Sources => sources;

        /// <summary>The event being shown. Never null.</summary>
        public static Event Current { get; private set; } = Event.Empty;

        /// <summary>Animation time, ns.</summary>
        public static double Clock { get; private set; }

        /// <summary>Counts published events. A cheap way to notice that the event changed.</summary>
        public static long Version { get; private set; }

        /// <summary>
        /// Raised when a sink throws. One broken sink must not stop the others from updating; the
        /// editor subscribes and logs. (This assembly has no engine reference and cannot log.)
        /// </summary>
        public static event Action<IEventSink, Exception> SinkFailed;

        /// <summary>
        /// Raised for every event published, before the sinks are told: for whoever keeps events
        /// (the <see cref="EventPlayer"/>) rather than shows them.
        /// </summary>
        public static event Action<Event> Published;

        public static void Register(IEventSink sink)
        {
            if (sink == null || sinks.Contains(sink)) return;
            sinks.Add(sink);
            Guard(sink, s => s.OnEvent(Current));
            Guard(sink, s => s.OnClock(Shown(Clock)));
        }

        public static void Unregister(IEventSink sink) => sinks.Remove(sink);

        /// <summary>Events from this source will be published as they become ready.</summary>
        public static void Attach(IEventSource source)
        {
            if (source == null || sources.Contains(source)) return;
            sources.Add(source);
            source.EventReady += Push;
        }

        public static void Detach(IEventSource source)
        {
            if (source == null || !sources.Remove(source)) return;
            source.EventReady -= Push;
        }

        /// <summary>
        /// Publishes an event: it becomes <see cref="Current"/> and every sink is told. The clock
        /// is set to the event's earliest time, so an animation starts at its beginning.
        /// </summary>
        public static void Push(Event next)
        {
            Current = next ?? Event.Empty;
            EventFilter.Current.HoldClockOf(Current);
            Clock = Current.TimeMin;
            Version++;
            Published?.Invoke(Current);
            Dispatch(s => s.OnEvent(Current));
            Dispatch(s => s.OnClock(Clock));
        }

        /// <summary>Moves animation time, forwards or backwards.</summary>
        public static void SetClock(double timeNs)
        {
            if (timeNs == Clock) return;
            Clock = timeNs;
            double shown = Shown(Clock);
            Dispatch(s => s.OnClock(shown));
        }

        /// <summary>The filter's time window changed: the clock of the event shown is held to it (or freed), and stays within it.</summary>
        public static void Reframe()
        {
            if (Current.IsEmpty) return;
            EventFilter.Current.HoldClockOf(Current);
            double within = Math.Min(Math.Max(Clock, Current.TimeMin), Current.TimeMax);
            Clock = within;
            double shown = Shown(Clock);
            Dispatch(s => s.OnClock(shown));
        }

        // What is drawn at a clock's time: at the event's end, the event whole — stragglers that come
        // after the clock's run (Event.TimeLast) with it.
        private static double Shown(double clock) => !Current.IsEmpty && clock >= Current.TimeMax ? Current.TimeLast : clock;

        public static void NotifyStyleChanged() => Dispatch(s => s.OnStyleChanged());

        /// <summary>Shows nothing. Accumulators keep what they have; call their Reset to drop it.</summary>
        public static void Clear() => Push(Event.Empty);

        private static void Dispatch(Action<IEventSink> call)
        {
            // A sink may register or unregister another from inside its callback (a panel opening a
            // plot), so the list is copied before it is walked.
            int count = sinks.Count;
            if (dispatchBuffer.Length < count) dispatchBuffer = new IEventSink[count * 2];
            sinks.CopyTo(dispatchBuffer);
            for (int i = 0; i < count; i++)
            {
                IEventSink sink = dispatchBuffer[i];
                dispatchBuffer[i] = null;
                if (sinks.Contains(sink)) Guard(sink, call);
            }
        }

        private static void Guard(IEventSink sink, Action<IEventSink> call)
        {
            try
            {
                call(sink);
            }
            catch (Exception failure)
            {
                SinkFailed?.Invoke(sink, failure);
            }
        }
    }
}
