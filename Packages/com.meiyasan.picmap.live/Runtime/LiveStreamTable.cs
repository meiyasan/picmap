using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The streams of each detector, a row each: its state (the producer's `state` events), when its
    /// strain, bands and wavelet tiles last came (green under 3 s, amber under 10 s, red older, grey never), how
    /// far behind and how fast the producer works; then when triggers last came. In the Summary and the Live tab.</summary>
    public static class LiveStreamTable
    {
        static readonly Color Ink = new Color(0.86f, 0.88f, 0.92f);
        static readonly Color Dim = new Color(0.58f, 0.62f, 0.68f);
        static readonly Color Good = new Color(0.42f, 0.86f, 0.52f);
        static readonly Color Late = new Color(0.98f, 0.78f, 0.3f);
        static readonly Color Bad = new Color(0.98f, 0.5f, 0.38f);
        static readonly Color Off = new Color(0.4f, 0.42f, 0.46f);
        const float Row = 16f;

        /// <summary>How tall the table is for this many detectors.</summary>
        public static float Height(int detectors) { return detectors == 0 ? 0f : Row * (detectors + 2); }

        // a stream's last arrival as a dot and an age: green under 3 s, amber under 10 s, red older, grey never
        static void Stream(PicmapDraw d, Rect r, float age, bool expected)
        {
            Color c = age < 0f ? Off : age < 3f ? Good : age < 10f ? Late : Bad;
            d.Rect(new Rect(r.x, r.y + 5f, 7f, 7f), c);
            string text = age < 0f ? (expected ? "none" : "-") : age < 1f ? "now" : age < 60f ? age.ToString("0") + " s ago" : (age / 60f).ToString("0") + " min ago";
            d.Text(new Rect(r.x + 10f, r.y, r.width - 10f, Row), text, PicmapFont.Small, age < 0f ? Off : Ink);
        }

        // the newest second of a group that carries flags (looked for over the last few seconds)
        static LiveSecond Newest(PicmapLive live, string ifo)
        {
            double t = live.store.Newest;
            for (int k = 0; k < 4 && !double.IsNaN(t); k++)
            {
                LiveSecond s = live.store.At(ifo, t - 0.5 - k);
                if (s != null && s.flags != null && s.FlagCount > 0) return s;
            }
            return null;
        }

        /// <summary>The table drawn from (x, y), w wide; where it ends.</summary>
        public static float Draw(PicmapLive live, PicmapDraw d, float x, float y, float w)
        {
            if (live.Detectors.Count == 0) return y;
            float[] col = { 0f, 0.07f, 0.27f, 0.38f, 0.49f, 0.60f, 0.73f, 0.86f };
            string[] head = { "", "state", "strain", "bands", "wavelet", "reference", "behind", "work / s" };
            for (int k = 1; k < head.Length; k++) d.Text(new Rect(x + w * col[k], y, w * 0.15f, Row), head[k], PicmapFont.Small, Dim);
            y += Row;
            foreach (string ifo in live.Detectors)
            {
                d.Text(new Rect(x, y, w * 0.09f, Row), live.DetectorName(ifo), PicmapFont.Bold, Ink);
                // the detector's state, as the producer says it (its `state` events): observing or not
                // the state: the flags' (the state vector's) newest sample when the source sends flags, else its
                // `state` events, else nothing said
                string flags = live.Manifest.StreamOf("flags", ifo);
                string stateText;
                Color stateColour;
                LiveSecond last = flags != null ? Newest(live, ifo) : null;
                if (last != null)
                {
                    uint word = last.Flag(last.FlagCount - 1);
                    LiveState state = live.StateOf(ifo, word);
                    string why = LiveManifest.Bad(word, live.StateBits(ifo));
                    if (state == LiveState.Unknown) { stateText = why.Length == 0 ? "good" : why; stateColour = why.Length == 0 ? Good : Bad; }
                    else { stateText = live.StateWords(ifo, state).ToLowerInvariant(); stateColour = PicmapLive.StateColour(state); }
                }
                else if (live.StateKnown(ifo)) { stateText = live.Observing(ifo) ? "observing" : "not observing"; stateColour = live.Observing(ifo) ? Good : Bad; }
                else { stateText = "not said"; stateColour = Off; }
                d.Rect(new Rect(x + w * col[1], y + 5f, 7f, 7f), stateColour);
                d.Text(new Rect(x + w * col[1] + 10f, y, w * 0.19f, Row), stateText, PicmapFont.Small, stateColour == Off ? Off : Ink);
                Stream(d, new Rect(x + w * col[2], y, w * 0.11f, Row), live.Age("strain:" + ifo), true);
                Stream(d, new Rect(x + w * col[3], y, w * 0.11f, Row), live.Age("bands:" + ifo), false);
                Stream(d, new Rect(x + w * col[4], y, w * 0.11f, Row), live.Age("cwt:" + ifo), true);
                string reference = live.Manifest.StreamOf("reference", ifo);
                Stream(d, new Rect(x + w * col[5], y, w * 0.13f, Row), reference != null ? live.Age(reference) : -1f, false);
                double lg = live.Lag(ifo), wk = live.Work(ifo);
                d.Text(new Rect(x + w * col[6], y, w * 0.13f, Row), double.IsNaN(lg) ? "-" : lg.ToString("0.0") + " s", PicmapFont.Small, Ink);
                d.Text(new Rect(x + w * col[7], y, w * 0.14f, Row), double.IsNaN(wk) ? "-" : wk.ToString("0.00") + " s", PicmapFont.Small, !double.IsNaN(wk) && wk >= 1 ? Bad : Ink);
                y += Row;
            }
            float ta = live.Age("triggers");
            d.Text(new Rect(x, y, w, Row), "triggers " + (ta < 0f ? "none yet" : ta < 1f ? "now" : ta.ToString("0") + " s ago") + "  ·  work: the producer's seconds per second of data, reading it aside", PicmapFont.Small, Dim);
            return y + Row;
        }

    }
}
