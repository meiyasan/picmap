using RootView.Physics;

namespace RootView.Rendering
{
    /// <summary>
    /// What of an event is drawn beyond the detector. A simulation follows what escapes — a muon,
    /// neutrinos, photons, neutrons — through the air of its world for tens of metres, and scores the
    /// energy they leave there; none of that is measured by anything. Off (the default): a hit lying
    /// in no part of the detector is not drawn, and a track is drawn as far as the detector's own box.
    /// On: all of it, the hits in no part grey.
    /// </summary>
    public static class EventDrawing
    {
        private static bool outsideDetector;

        /// <summary>Draw what lies outside the detector too.</summary>
        public static bool OutsideDetector
        {
            get => outsideDetector;
            set
            {
                if (outsideDetector == value) return;
                outsideDetector = value;
                EventQueue.NotifyStyleChanged(); // the layers build again
            }
        }

        private static bool showTracks = true, showHits = true;

        /// <summary>Draw the tracks (the beams among them). Off: none, whatever the filter lets through.</summary>
        public static bool ShowTracks
        {
            get => showTracks;
            set
            {
                if (showTracks == value) return;
                showTracks = value;
                EventQueue.NotifyStyleChanged();
            }
        }

        /// <summary>Draw the hits. Off: none (calorimeter towers, which are made of hits, are the outreach display's own switch).</summary>
        public static bool ShowHits
        {
            get => showHits;
            set
            {
                if (showHits == value) return;
                showHits = value;
                EventQueue.NotifyStyleChanged();
            }
        }

        private static bool passiveMaterial = true;

        /// <summary>
        /// Draw the hits in passive material too: parts of the detector that hold no sensitive
        /// detector (magnets, beam pipe, supports). A simulation that scores every volume leaves most
        /// of an event's energy there; no detector measures it. Off: only hits in parts that measure.
        /// </summary>
        public static bool PassiveMaterial
        {
            get => passiveMaterial;
            set
            {
                if (passiveMaterial == value) return;
                passiveMaterial = value;
                EventQueue.NotifyStyleChanged();
            }
        }

        /// <summary>
        /// Whether a part of the detector (by its number) holds a sensitive detector, as the detector's
        /// description says; null while there is no description to ask, and then every part counts as one.
        /// </summary>
        public static System.Func<int, bool> PartMeasures;

        /// <summary>Room left round the detector's box before a track counts as having left it, cm.</summary>
        public const double MarginCm = 5.0;

        /// <summary>True if a point (detector frame, cm) is within a box and the margin round it.</summary>
        public static bool Within(Vec3 p, Vec3 min, Vec3 max) =>
            p.X >= min.X - MarginCm && p.X <= max.X + MarginCm && p.Y >= min.Y - MarginCm && p.Y <= max.Y + MarginCm && p.Z >= min.Z - MarginCm && p.Z <= max.Z + MarginCm;

        /// <summary>
        /// How far along the way from a point inside the box to one outside it the box (with its
        /// margin) is left: 0 at the first, 1 at the second.
        /// </summary>
        public static double ExitFraction(Vec3 inside, Vec3 outside, Vec3 min, Vec3 max)
        {
            double s = 1;
            void Limit(double from, double to, double low, double high)
            {
                double d = to - from;
                if (d > 0 && to > high) s = System.Math.Min(s, (high - from) / d);
                else if (d < 0 && to < low) s = System.Math.Min(s, (low - from) / d);
            }
            Limit(inside.X, outside.X, min.X - MarginCm, max.X + MarginCm);
            Limit(inside.Y, outside.Y, min.Y - MarginCm, max.Y + MarginCm);
            Limit(inside.Z, outside.Z, min.Z - MarginCm, max.Z + MarginCm);
            return System.Math.Max(0, System.Math.Min(1, s));
        }
    }
}
