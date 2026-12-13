using System;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The player: the previous trigger, play / pause, the next trigger, back to live, the speed, the
    /// detector shown; the time kept as a track (the triggers marked on it, the traces' span, the cursor) to
    /// press or drag; and where the cursor is, in a few words. One row when it is wide and low, else two or three.</summary>
    [Serializable]
    public class LivePlayerView : LiveView
    {
        public static readonly float[] Speeds = { 0.25f, 0.5f, 1f, 2f, 5f, 10f, 30f };

        static readonly Color Ground = new Color(0.07f, 0.08f, 0.1f, 1f);
        static readonly Color Ink = new Color(0.86f, 0.88f, 0.92f);
        static readonly Color Dim = new Color(0.58f, 0.62f, 0.68f);

        [NonSerialized] Rect prev, play, next, back, speed, track;
        [NonSerialized] Rect[] ifoButtons = new Rect[0];
        [NonSerialized] string[] ifos = new string[0];
        [NonSerialized] bool sliding;
        [NonSerialized] double trackFrom, trackTo;

        /// <summary>Where the cursor is, in a few words: "H1 · paused · GPS 1437300103.25 · −4.8 s".</summary>
        public static string StateText(PicmapLive live)
        {
            string what = live.Following ? (live.Silent ? PicmapLive.SilenceText(live.Silence) : "live") : live.Playing ? "playing ×" + live.Speed : "paused";
            return live.DetectorName(live.detector) + "  ·  " + what + "  ·  GPS " + (double.IsNaN(live.Cursor) ? "-" : live.Cursor.ToString("0.00")) +
                   (live.Following || double.IsNaN(live.Cursor) ? "" : "  ·  " + (live.Cursor - live.store.Newest).ToString("0.0") + " s");
        }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            d.Rect(area, Ground);
            const float B = 26f, H = 22f, Gap = 6f;
            float x = area.x + 8f, y = area.y + 6f;
            bool oneRow = area.width >= 640f && area.height < 56f;
            Vector2 at = pointer ?? new Vector2(-1e4f, -1e4f);

            // the buttons
            prev = new Rect(x, y, B, H); play = new Rect(x + B, y, B, H); next = new Rect(x + 2 * B, y, B, H);
            Button(d, prev, false, prev.Contains(at), true); Prev(d, prev);
            Button(d, play, !live.Paused, play.Contains(at), true); if (live.Paused) Play(d, play); else Pause(d, play);
            Button(d, next, false, next.Contains(at), true); Next(d, next);
            x += 3 * B + Gap;
            back = new Rect(x, y, 40f, H);
            bool lit = live.Following && !live.Silent;               // a stopped source is not live, even followed
            Button(d, back, lit, back.Contains(at), !live.Following);
            d.Text(back, "live", PicmapFont.BoldCentre, lit ? Dim : Ink);
            x += 40f + 2f;
            speed = new Rect(x, y, 40f, H);
            Button(d, speed, false, speed.Contains(at), true);
            d.Text(speed, "×" + live.Speed, PicmapFont.BoldCentre, Ink);
            x += 40f + Gap;
            // the detector shown: one at a time
            int n = live.Detectors.Count;
            if (ifos.Length != n) { ifos = new string[n]; ifoButtons = new Rect[n]; }
            for (int i = 0; i < n; i++)
            {
                ifos[i] = live.Detectors[i];
                // (under its name in the Detectors table: as wide as it needs)
                string name = live.DetectorName(ifos[i]);
                float bw = Mathf.Max(34f, d.Size(name, PicmapFont.BoldCentre).x + 10f);
                ifoButtons[i] = new Rect(x, y, bw, H);
                bool on = live.detector == ifos[i];
                Button(d, ifoButtons[i], on, ifoButtons[i].Contains(at), true);
                d.Text(ifoButtons[i], name, PicmapFont.BoldCentre, on ? Color.white : Ink);
                x += bw + 2f;
            }
            x += Gap;

            // the track: beside the buttons when the panel is one row, else under them
            const float Readout = 270f;
            track = oneRow ? new Rect(x + 4f, y + 4f, Mathf.Max(40f, area.xMax - 12f - Readout - x - 4f), H - 8f)
                           : new Rect(area.x + 12f, y + H + 8f, area.width - 24f, 14f);
            Track(live, d, track);
            Rect readout = oneRow ? new Rect(area.xMax - Readout - 6f, y + 3f, Readout, 16f) : new Rect(area.x + 8f, track.yMax + 4f, area.width - 16f, 16f);
            if (readout.yMax <= area.yMax + 2f) d.Text(readout, StateText(live), oneRow ? PicmapFont.SmallTopRight : PicmapFont.Small, Dim);
        }

        void Track(PicmapLive live, PicmapDraw d, Rect r)
        {
            d.Rect(r, new Color(1f, 1f, 1f, 0.08f));
            double a = live.store.Oldest, b = live.store.Newest;
            trackFrom = a; trackTo = b;
            if (double.IsNaN(a) || !(b > a)) return;
            Func<double, float> X = t => r.x + (float)((t - a) / (b - a)) * r.width;
            // the triggers of the detector shown, in their classes' colours
            foreach (LiveTrigger t in live.store.Between(a, b, live.detector))
            {
                Color c = live.ColourOf(t);
                c.a = t.id == live.Selected ? 1f : 0.7f;
                d.Rect(new Rect(X(t.gps) - 0.5f, r.y + 1f, 1f, r.height - 2f), c);
            }
            if (double.IsNaN(live.Cursor)) return;
            float cx = X(live.Cursor), sx = X(live.Cursor - live.window);
            d.Rect(new Rect(Mathf.Max(r.x, sx), r.y, Mathf.Max(1f, cx - Mathf.Max(r.x, sx)), r.height), new Color(1f, 1f, 1f, 0.12f));      // the traces' span
            d.Rect(new Rect(cx - 2f, r.y - 3f, 4f, r.height + 6f), LiveAxes.Cursor);
        }

        internal static void Button(PicmapDraw d, Rect r, bool on, bool over, bool enabled)
        {
            d.Rect(r, new Color(0.03f, 0.03f, 0.04f, 1f));
            Color fill = on ? new Color(0.27f, 0.42f, 0.62f) : over && enabled ? new Color(0.4f, 0.41f, 0.44f) : new Color(0.27f, 0.28f, 0.3f);
            d.Rect(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height - 2f), fill);
        }

        static readonly Color Icon = new Color(0.92f, 0.93f, 0.96f);
        static void Play(PicmapDraw d, Rect r) { Vector2 c = r.center; d.Triangle(c + new Vector2(-4f, -6f), c + new Vector2(6f, 0f), c + new Vector2(-4f, 6f), Icon); }
        static void Pause(PicmapDraw d, Rect r) { Vector2 c = r.center; d.Rect(new Rect(c.x - 5f, c.y - 6f, 3.5f, 12f), Icon); d.Rect(new Rect(c.x + 1.5f, c.y - 6f, 3.5f, 12f), Icon); }
        static void Prev(PicmapDraw d, Rect r) { Vector2 c = r.center; d.Rect(new Rect(c.x - 6f, c.y - 6f, 2f, 12f), Icon); d.Triangle(c + new Vector2(5f, -6f), c + new Vector2(-3f, 0f), c + new Vector2(5f, 6f), Icon); }
        static void Next(PicmapDraw d, Rect r) { Vector2 c = r.center; d.Triangle(c + new Vector2(-5f, -6f), c + new Vector2(3f, 0f), c + new Vector2(-5f, 6f), Icon); d.Rect(new Rect(c.x + 4f, c.y - 6f, 2f, 12f), Icon); }

        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (kind == LivePointer.Up) { bool was = sliding; sliding = false; return was; }
            if (kind == LivePointer.Drag)
            {
                if (!sliding) return false;
                MoveTo(live, p);
                return true;
            }
            if (button != 0) return false;
            if (prev.Contains(p)) { live.StepTrigger(-1); return true; }
            if (play.Contains(p)) { live.TogglePause(); return true; }
            if (next.Contains(p)) { live.StepTrigger(1); return true; }
            if (back.Contains(p)) { if (!live.Following) live.Follow(); return true; }
            if (speed.Contains(p))
            {
                int i = Array.IndexOf(Speeds, live.Speed);
                live.Speed = Speeds[(i + 1) % Speeds.Length];
                live.Touched();
                return true;
            }
            for (int i = 0; i < ifoButtons.Length; i++)
                if (ifoButtons[i].Contains(p)) { live.detector = ifos[i]; live.Touched(); return true; }
            Rect grab = new Rect(track.x - 4f, track.y - 6f, track.width + 8f, track.height + 12f);
            if (grab.Contains(p)) { sliding = true; MoveTo(live, p); return true; }
            return false;
        }

        void MoveTo(PicmapLive live, Vector2 p)
        {
            if (double.IsNaN(trackFrom) || !(trackTo > trackFrom)) return;
            live.MoveTo(trackFrom + Mathf.Clamp01((p.x - track.x) / track.width) * (trackTo - trackFrom));
        }
    }
}
