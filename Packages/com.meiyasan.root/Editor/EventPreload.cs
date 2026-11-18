using RootView.Physics;
using RootView.Rendering;
using UnityEditor;

namespace RootView.EditorTools
{
    /// <summary>
    /// The events before and after the one shown are made ready while the editor has nothing else to
    /// do — what of the detector each hit and track point lies in, the costly part of showing an
    /// event — a few milliseconds at a time, so that going to the next or the previous does not wait.
    /// </summary>
    [InitializeOnLoad]
    public static class EventPreload
    {
        /// <summary>Milliseconds of each editor tick given to it.</summary>
        public const double SliceMs = 6;

        /// <summary>How many events were made ready ahead of time (for checking).</summary>
        public static int Prepared { get; private set; }

        static EventPreload()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        private static void Tick()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            var events = EventPlayer.Events;
            int at = EventPlayer.Index;
            if (at < 0 || events.Count < 2) return;
            DetectorRenderer detector = null;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null && renderer.Bundle != null) { detector = renderer; break; }
            if (detector == null) return;
            // with the outreach look's towers shown, which collections are a calorimeter's as well
            OutreachDisplay display = OutreachTools.Current;
            OutreachLayer towers = display != null && display.On && display.Look.Towers ? display.GetComponent<OutreachLayer>() : null;
            // the next first (where playing in turn goes), then the one before; one slice a tick
            foreach (int k in new[] { (at + 1) % events.Count, (at - 1 + events.Count) % events.Count })
            {
                Event e = events[k];
                if (k == at) continue;
                if (!ExplodedPlaces.IsPlaced(e, detector))
                {
                    if (ExplodedPlaces.PlaceAhead(e, detector, SliceMs)) Prepared++;
                    return;
                }
                if (towers != null && !towers.IsPrepared(e))
                {
                    towers.Prepare(e);
                    return;
                }
            }
        }
    }
}
