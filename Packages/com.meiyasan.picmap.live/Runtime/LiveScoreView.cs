using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// The score, for a room to watch: how many were found since the last Reset, how fast, how many novel or
    /// seen in several groups at once, and by class, the most found first; how the processing keeps up. Each
    /// is counted once, when it arrives after the Reset, and stays counted when the store lets it go; those of a
    /// detector the Detectors table leaves out are not shown while it does. Its words are the scene's (`title`,
    /// `reset`) or the source's (its nouns); none is Picmap's own.
    /// </summary>
    [Serializable]
    public class LiveScoreView : LiveView
    {
        [Tooltip("The heading; empty: the source's word for what it finds, and \"found\" (\"glitches found\").")]
        public string title = "";
        [Tooltip("The button's word.")]
        public string reset = "Reset";
        [Tooltip("Classes listed at most, the most found first.")]
        [Range(3, 20)] public int classes = 8;

        static readonly Color Ground = new Color(0.07f, 0.08f, 0.1f, 1f);
        static readonly Color Ink = new Color(0.86f, 0.88f, 0.92f);
        static readonly Color Dim = new Color(0.58f, 0.62f, 0.68f);
        static readonly Color Good = new Color(0.42f, 0.86f, 0.52f);
        static readonly Color Bad = new Color(0.98f, 0.5f, 0.38f);

        sealed class Counted { public string cls, ifo; public bool novel, coinc; public double gps; public int run; }      // run: the screen's Cleared count it was last seen under

        [NonSerialized] Dictionary<string, Counted> counted;
        [NonSerialized] double since = double.NaN;             // GPS of the Reset (never reset: from the first detection kept)
        [NonSerialized] Rect button;
        [NonSerialized] bool wasReset;

        /// <summary>How many were counted since the last Reset (as last drawn: of the detectors shown).</summary>
        public int Found { get; private set; }

        /// <summary>Counting starts again from now.</summary>
        public void Reset(PicmapLive live)
        {
            counted = new Dictionary<string, Counted>();
            Found = 0;
            since = live != null ? live.store.Newest : double.NaN;
            wasReset = true;
        }

        // what arrived since the Reset, counted once; a class or flag changed by a refit kept up to date
        void Count(PicmapLive live)
        {
            if (counted == null) counted = new Dictionary<string, Counted>();
            // (never reset: every detection kept, from the first - kept for the whole session it is older than the
            // oldest second, and on connecting the session's come in after the data's last minutes)
            double from = wasReset ? since : double.NaN;
            foreach (LiveTrigger t in live.store.Triggers)
            {
                if (!double.IsNaN(from) && t.gps < from) continue;
                if (!counted.TryGetValue(t.id, out Counted c)) counted[t.id] = c = new Counted();
                c.cls = string.IsNullOrEmpty(t.cls) ? "(none)" : t.cls;
                c.ifo = t.ifo;
                c.novel = t.novel;
                c.coinc = t.coinc.Count > 0;
                c.gps = t.gps;
                c.run = live.Cleared;
            }
        }

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            d.Rect(area, Ground);
            Count(live);
            float x = area.x + 14f, w = area.width - 28f, y = area.y + 10f;
            string head = title.Length > 0 ? title : Upper(live.Manifest.Nouns) + " found";
            d.Text(new Rect(x, y, w, 18f), head, PicmapFont.Title, Ink);
            button = new Rect(area.xMax - 14f - 72f, y - 2f, 72f, 22f);
            LivePlayerView.Button(d, button, false, pointer.HasValue && button.Contains(pointer.Value), true);
            d.Text(button, reset, PicmapFont.BoldCentre, Ink);
            y += 26f;

            // (those of a detector the Detectors table leaves out: not shown, as everywhere else; counted still, for
            // when it is shown again)
            int found = 0, novel = 0, coinc = 0, ofRun = 0;
            var byClass = new Dictionary<string, int>();
            bool leaves = live.HidesAny;
            double first = wasReset ? since : double.NaN;        // (of this run's only: one begun again starts its time anew)
            foreach (Counted c in counted.Values)
            {
                if (leaves && live.Hides(c.ifo)) continue;
                found++;
                if (c.run == live.Cleared) { ofRun++; if (!(c.gps >= first)) first = c.gps; }
                if (c.novel) novel++;
                if (c.coinc) coinc++;
                byClass[c.cls] = byClass.TryGetValue(c.cls, out int n) ? n + 1 : 1;
            }
            Found = found;
            // the rate over the data's time the detections counted span (the Reset, or the first of them, to the
            // newest data), not the time this was watched: a session read back on connecting came over hours. Those
            // of the data's present run alone: after the source began again (or the data were deleted), the time of
            // the run before is not in the newest data's, and its detections stay counted but not in the rate
            double minutes = ofRun > 0 && !double.IsNaN(first) && live.store.Newest > first ? (live.store.Newest - first) / 60.0 : 0.0;
            double worst = double.NaN;
            foreach (string ifo in live.Detectors) { double wk = live.Work(ifo); if (!double.IsNaN(wk) && (double.IsNaN(worst) || wk > worst)) worst = wk; }
            bool keeps = !double.IsNaN(worst) && worst > 0 && worst < 1;

            // the number, large; beside it how fast, novel, in several groups, real time
            d.Text(new Rect(x, y, w * 0.34f, 30f), found.ToString(), PicmapFont.Big, Ink);
            d.Text(new Rect(x, y + 30f, w * 0.34f, 14f), minutes >= 0.5 ? (ofRun / minutes).ToString("0.0") + " a minute, for " + Duration(minutes * 60) : (wasReset ? "since " + reset.ToLowerInvariant() : "since the start"), PicmapFont.Small, Dim);
            float tile = w * 0.66f / 3f, tx = x + w * 0.34f;
            Tile(d, new Rect(tx, y, tile, 44f), novel.ToString(), "novel", novel > 0 ? Bad : Ink);
            Tile(d, new Rect(tx + tile, y, tile, 44f), coinc.ToString(), "in several " + live.Manifest.GroupNouns, Ink);
            Tile(d, new Rect(tx + 2 * tile, y, tile, 44f), double.IsNaN(worst) || worst <= 0 ? "-" : (1.0 / worst).ToString("0.0") + "×",
                 double.IsNaN(worst) ? "real time: not known yet" : keeps ? "faster than real time" : "falling behind", double.IsNaN(worst) ? Dim : keeps ? Good : Bad);
            y += 54f;

            // by class: a row each, a bar for its share
            var order = new List<KeyValuePair<string, int>>(byClass);
            order.Sort((a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            float row = Mathf.Clamp((area.yMax - 10f - y) / Mathf.Max(1, Mathf.Min(order.Count, classes) + 1), 14f, 22f);
            int fit = Mathf.Min(order.Count, classes, Mathf.Max(0, (int)((area.yMax - 10f - y) / row) - 1));
            float names = Mathf.Min(180f, w * 0.38f), bars = w - names - 90f;
            for (int i = 0; i < fit; i++)
            {
                var kv = order[i];
                Color c = live.ClassColour(kv.Key);
                float share = (float)kv.Value / Mathf.Max(1, found);
                d.Rect(new Rect(x, y + row / 2f - 4f, 8f, 8f), c);
                d.Text(new Rect(x + 14f, y + row / 2f - 7f, names - 18f, 14f), kv.Key.Replace('_', ' '), PicmapFont.Small, Ink);
                d.Rect(new Rect(x + names, y + row / 2f - 4f, bars, 8f), new Color(1f, 1f, 1f, 0.05f));
                d.Rect(new Rect(x + names, y + row / 2f - 4f, Mathf.Max(2f, bars * share), 8f), new Color(c.r, c.g, c.b, 0.9f));
                d.Text(new Rect(x + names + bars + 6f, y + row / 2f - 7f, 84f, 14f), kv.Value + "  ·  " + Mathf.RoundToInt(share * 100f) + " %", PicmapFont.SmallRight, Dim);
                y += row;
            }
            if (order.Count > fit && fit > 0) d.Text(new Rect(x + 14f, y + row / 2f - 7f, w, 14f), "and " + (order.Count - fit) + " more", PicmapFont.Small, Dim);
            if (found == 0) d.Text(new Rect(x, y, w, 14f), "none yet", PicmapFont.Small, Dim);
        }

        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (kind != LivePointer.Up || button != 0 || !this.button.Contains(p)) return false;
            Reset(live);
            return true;
        }

        static string Upper(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        static void Tile(PicmapDraw d, Rect r, string big, string what, Color c)
        {
            d.Text(new Rect(r.x, r.y, r.width - 6f, 26f), big, PicmapFont.Big, c);
            d.Text(new Rect(r.x, r.y + 30f, r.width - 6f, 14f), what, PicmapFont.Small, Dim);
        }

        static string Duration(double s)
        {
            if (s < 120) return s.ToString("0") + " s";
            if (s < 7200) return (s / 60).ToString("0") + " min";
            return (s / 3600).ToString("0.0") + " h";
        }
    }
}
