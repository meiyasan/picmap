using System;
using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;

namespace RootView.Tests
{
    /// <summary>
    /// The events, the filter and the style the user is looking at are the session's, and the queue
    /// and the player they pass through are shared by everything. A test that publishes events of
    /// its own holds one of these: it starts from nothing — no events, no filter, the default look —
    /// and on disposal everything is as it was found.
    /// </summary>
    internal sealed class KeptSession : IDisposable
    {
        private readonly List<Event> events = new List<Event>(EventPlayer.Events);
        private readonly Event shown = EventQueue.Current;
        private readonly int index = EventPlayer.Index;
        private readonly double clock = EventQueue.Clock;
        private readonly bool loop = EventPlayer.Loop, continuous = EventPlayer.Continuous, playing = EventPlayer.Playing, keepTime = EventPlayer.KeepTime;
        private readonly double duration = EventPlayer.Duration, speed = EventPlayer.Speed, slowDown = EventPlayer.SecondsPerMicrosecond;
        private readonly int capacity = EventPlayer.Capacity;
        private readonly bool skipQuiet = EventPlayer.SkipQuiet;
        private readonly EventFilter filter = EventFilter.Current;
        private readonly ParticleStyleTable style = ParticleStyleTable.Current;
        // The outreach display, when on, stands its own style in for the user's (it hides neutrals):
        // a test's layers must see the default look, not the user's outreach.
        private readonly ParticleStyleTable styleOverride = TrackLayer.StyleOverride;
        private readonly UnityEngine.Color hitOverride = HitLayer.ColourOverride;
        // The user may have tracks or hits switched off: a test's layers draw both.
        private readonly bool showTracks = EventDrawing.ShowTracks, showHits = EventDrawing.ShowHits;
        // The user's plots hear every event the queue publishes: a test's would be added into their
        // sums (32 "events" in a plot of 6 kept, after a run). They stand aside meanwhile.
        private readonly List<Plots.LiveHistogram> plots = new List<Plots.LiveHistogram>(Plots.PlotBook.Histograms);
        private readonly List<Plots.SpiderPlot> spiders = new List<Plots.SpiderPlot>(Plots.PlotBook.Spiders);

        public KeptSession()
        {
            foreach (Plots.LiveHistogram plot in plots) plot.StopListening();
            foreach (Plots.SpiderPlot spider in spiders) spider.StopListening();
            EventPlayer.Pause();
            EventPlayer.Clear();
            EventPlayer.KeepTime = false; // each event from its beginning unless a test asks otherwise
            EventPlayer.SkipQuiet = false; // the clock evenly through time unless a test asks otherwise
            EventFilter.Current = new EventFilter();
            ParticleStyleTable.Current = ParticleStyleTable.ByCharge();
            TrackLayer.StyleOverride = null;
            HitLayer.ColourOverride = UnityEngine.Color.clear;
            EventDrawing.ShowTracks = EventDrawing.ShowHits = true;
        }

        public void Dispose()
        {
            EventPlayer.Pause();
            EventPlayer.Clear();
            EventPlayer.Capacity = capacity;
            EventPlayer.Loop = loop;
            EventPlayer.Continuous = continuous;
            EventPlayer.KeepTime = keepTime;
            EventPlayer.SkipQuiet = skipQuiet;
            EventPlayer.Duration = duration;
            EventPlayer.SecondsPerMicrosecond = slowDown;
            EventPlayer.Speed = speed;
            EventFilter.Current = filter;
            ParticleStyleTable.Current = style;
            TrackLayer.StyleOverride = styleOverride;
            EventDrawing.ShowTracks = showTracks;
            EventDrawing.ShowHits = showHits;
            HitLayer.ColourOverride = hitOverride;
            // back before the user's events are, so that they see the event shown come back
            foreach (Plots.LiveHistogram plot in plots) plot.Listen();
            foreach (Plots.SpiderPlot spider in spiders) spider.Listen();
            EventPlayer.Restore(events, index);
            if (index >= 0) EventPlayer.Seek(clock);
            else if (!shown.IsEmpty)
            {
                // Something was shown that the player did not keep: shown again, and so kept now.
                EventQueue.Push(shown);
                EventPlayer.Seek(clock);
            }
            else EventQueue.Clear();
            if (playing) EventPlayer.Play();
        }
    }
}
