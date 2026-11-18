using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Attract mode: the outreach look, playing the simulated events kept, one after another in a random
    /// order, each from its beginning to its end and held there a moment — tracks, hits, calorimeter
    /// towers and jet cones all shown, the parts' labels left out. The view is left as it is. For a
    /// screen left running where people pass. Switching it off puts back everything it changed, as it was.
    /// </summary>
    [InitializeOnLoad]
    public static class AttractMode
    {
        /// <summary>Seconds an event stays whole at its end before the next.</summary>
        public const double HoldSeconds = 1;
        /// <summary>
        /// Seconds each event takes to play, whatever its length (the user's, kept in EditorPrefs;
        /// 3 unless set): the user's slow-down made a 200 ns Geant4 event 20 s and a 14 µs frame of
        /// a file 24 minutes. Paced by activity, so a frame whose late neutrons come microseconds
        /// after its tracks still shows the tracks growing. Takes effect at once while on.
        /// </summary>
        public static double SecondsPerEvent
        {
            get => EditorPrefs.GetFloat("RootView.Attract.SecondsPerEvent", 3f);
            set
            {
                EditorPrefs.SetFloat("RootView.Attract.SecondsPerEvent", Mathf.Clamp((float)value, 0.5f, 60f));
                if (On) EventPlayer.Duration = SecondsPerEvent;
            }
        }

        public static bool On { get; private set; }
        /// <summary>How many events have been started since it was switched on (for checking).</summary>
        public static int Played { get; private set; }

        // what it changed, to put back
        private static bool loop, continuous, shuffle, playing, tracks, hits, labels, outreachWas, towers, jets, fieldShown;
        private static double hold, progress, perMicrosecond, duration, pace, speed;
        private static int shownIndex = -1;
        private static int lastIndex = -1;

        static AttractMode()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            // a script reload ends it: what it changed is put back first
            AssemblyReloadEvents.beforeAssemblyReload += () => { if (On) Switch(false); };
            // the user's pause, End or end choice ends it (what it changed put back), then is done
            EventPlayer.TakenOver -= StandDown;
            EventPlayer.TakenOver += StandDown;
        }

        /// <summary>True for an event the attract mode plays: one with a simulation, or any if none has one.</summary>
        public static bool Simulated(Physics.Event e) => e != null && (e.Count(ItemKind.Particle, Stage.Simulation) > 0 || e.Count(ItemKind.Hit, Stage.Simulation) > 0);

        public static void Switch(bool on)
        {
            if (on == On) return;
            OutreachDisplay display = OutreachTools.Current;
            if (on)
            {
                shownIndex = EventPlayer.Index; progress = EventPlayer.Progress;
                loop = EventPlayer.Loop; continuous = EventPlayer.Continuous; shuffle = EventPlayer.Shuffle; hold = EventPlayer.HoldSeconds; playing = EventPlayer.Playing;
                perMicrosecond = EventPlayer.SecondsPerMicrosecond; duration = EventPlayer.Duration; pace = EventPlayer.Pace; speed = EventPlayer.Speed;
                tracks = EventDrawing.ShowTracks; hits = EventDrawing.ShowHits; labels = DetectorLabels.Enabled;
                fieldShown = FieldTools.Settings.Show;
                outreachWas = display != null && display.On;
                towers = display != null && display.Look.Towers; jets = display != null && display.Look.Jets;

                OutreachTools.Switch(true);
                display = OutreachTools.Current;
                if (display != null)
                {
                    display.Look.Towers = true;
                    display.Look.Jets = true;
                    OutreachTools.Changed(display);
                }
                EventDrawing.ShowTracks = true;
                EventDrawing.ShowHits = true;
                DetectorLabels.Enabled = false;
                // the event alone: no isolines and values over it
                if (FieldTools.Settings.Show) { FieldTools.Settings.Show = false; FieldTools.ApplyLook(); }
                bool anySimulated = false;
                foreach (Physics.Event e in EventPlayer.Events) anySimulated |= Simulated(e);
                EventPlayer.ShuffleAmong = anySimulated ? (System.Func<Physics.Event, bool>)Simulated : null;
                EventPlayer.Loop = false;
                EventPlayer.Continuous = true;
                EventPlayer.Shuffle = true;
                EventPlayer.HoldSeconds = HoldSeconds;
                // every event in the same few seconds, by activity
                EventPlayer.SecondsPerMicrosecond = 0;
                EventPlayer.Duration = SecondsPerEvent;
                EventPlayer.Pace = 1;
                EventPlayer.Speed = 1;
                On = true;
                Played = 0;
                // begin with one of them, from its beginning
                int first = PickFirst(anySimulated);
                if (first >= 0) EventPlayer.Show(first, false);
                EventPlayer.Restart();
                EventPlayer.Play();
                lastIndex = EventPlayer.Index;
                Played = 1;
            }
            else
            {
                On = false;
                EventPlayer.Loop = loop; EventPlayer.Continuous = continuous; EventPlayer.Shuffle = shuffle; EventPlayer.HoldSeconds = hold;
                EventPlayer.SecondsPerMicrosecond = perMicrosecond; EventPlayer.Duration = duration; EventPlayer.Pace = pace; EventPlayer.Speed = speed;
                EventPlayer.ShuffleAmong = null;
                if (!playing) EventPlayer.Pause();
                // the event that was shown, where it was
                if (shownIndex >= 0 && shownIndex < EventPlayer.Events.Count) { EventPlayer.Show(shownIndex, false); EventPlayer.SeekProgress(progress); }
                EventDrawing.ShowTracks = tracks; EventDrawing.ShowHits = hits; DetectorLabels.Enabled = labels;
                if (FieldTools.Settings.Show != fieldShown) { FieldTools.Settings.Show = fieldShown; FieldTools.ApplyLook(); }
                if (display != null)
                {
                    display.Look.Towers = towers;
                    display.Look.Jets = jets;
                    OutreachTools.Changed(display);
                }
                if (!outreachWas) OutreachTools.Switch(false);
            }
            SceneView.RepaintAll();
        }

        private static int PickFirst(bool simulatedOnly)
        {
            var among = new System.Collections.Generic.List<int>();
            for (int i = 0; i < EventPlayer.Events.Count; i++) if (!simulatedOnly || Simulated(EventPlayer.Events[i])) among.Add(i);
            return among.Count == 0 ? -1 : among[new System.Random().Next(among.Count)];
        }

        private static void StandDown()
        {
            if (On) Switch(false);
        }

        // The player is kept playing, and what it plays counted.
        private static void Tick()
        {
            if (!On || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!EventPlayer.Playing && EventPlayer.Events.Count > 0) EventPlayer.Play(); // a pause of the user's has switched it off (StandDown)
            if (EventPlayer.Index != lastIndex) { lastIndex = EventPlayer.Index; Played++; }
        }
    }
}
