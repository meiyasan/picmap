using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>What is running, at a glance: the data coming in (each stream of each detector, and the
    /// detector's state), the glitches found (how many, novel ones, seen in several detectors; every one in a
    /// list, newest first, that scrolls; by cluster), how well it goes (faster than real time or not, how far
    /// behind, how confident) and the new glitches towards the map's next refit. Its parts take the room there
    /// is: the list grows with the panel, the clusters go when it is narrow. Wheel: the list scrolls; press a
    /// row: that glitch, everywhere.</summary>
    [Serializable]
    public class LiveSummaryView : LiveView
    {
        [Tooltip("Clusters listed at most, the most found first.")]
        [Range(3, 30)] public int clusters = 12;

        static readonly Color Ground = new Color(0.07f, 0.08f, 0.1f, 1f);
        static readonly Color Ink = new Color(0.86f, 0.88f, 0.92f);
        static readonly Color Dim = new Color(0.58f, 0.62f, 0.68f);
        static readonly Color Good = new Color(0.42f, 0.86f, 0.52f);
        static readonly Color Bad = new Color(0.98f, 0.5f, 0.38f);
        static readonly Color Off = new Color(0.4f, 0.42f, 0.46f);
        const float Row = 16f, ClusterRow = 13f;

        [NonSerialized] float scroll;                      // rows of the list scrolled past
        [NonSerialized] Rect listRect;
        [NonSerialized] List<KeyValuePair<Rect, string>> rows;
        [NonSerialized] int listCount, listShown;

        public override void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            d.Rect(area, Ground);
            float x = area.x + 12f, w = area.width - 24f, y = area.y + 8f;
            LiveStore s = live.store;
            bool roomy = area.height >= 330f;

            // the source and the time, in two lines
            string ifos = live.Detectors.Count > 0 ? string.Join(" ", live.Detectors) : "no detector yet";
            bool open = live.source == PicmapLive.Source.Archive || live.State == LiveRedis.State.Open;
            d.Text(new Rect(x, y, w, 18f), "Live  ·  " + ifos, PicmapFont.Title, Ink);
            string link = live.source == PicmapLive.Source.Archive ? "archive" : open ? live.Mode + "  ·  " + (live.Received / 1048576.0).ToString("0.0") + " MB received" : "connecting to " + live.host + ":" + live.port;
            d.Text(new Rect(x, y + 2f, w, 16f), link, PicmapFont.SmallTopRight, open ? Dim : Bad);
            y += 19f;
            double oldest = s.Oldest, newest = s.Newest;
            double kept = double.IsNaN(oldest) ? 0 : newest - oldest;
            string where = double.IsNaN(live.Cursor) ? "" : "  ·  " + (live.Following ? "live" : live.Playing ? "playing ×" + live.Speed : "paused") + (live.Following ? "" : " " + (live.Cursor - newest).ToString("0.0") + " s");
            d.Text(new Rect(x, y, w, Row), (double.IsNaN(newest) ? "waiting for data" : "GPS " + newest.ToString("0") + "  ·  " + Duration(kept) + " kept") + where, PicmapFont.Small, Dim);
            y += Row + 4f;

            // the headline numbers
            int found = 0, novel = 0, coinc = 0, confident = 0;
            var byClass = new Dictionary<string, int>();
            foreach (LiveTrigger t in s.Triggers)
            {
                found++;
                if (t.novel) novel++;
                if (t.coinc.Count > 0) coinc++;
                if (t.p >= 0.5) confident++;
                string c = string.IsNullOrEmpty(t.cls) ? "(none)" : t.cls;
                byClass[c] = byClass.TryGetValue(c, out int n) ? n + 1 : 1;
            }
            double worst = double.NaN;
            foreach (string ifo in live.Detectors) { double wk = live.Work(ifo); if (!double.IsNaN(wk) && (double.IsNaN(worst) || wk > worst)) worst = wk; }
            bool keeps = !double.IsNaN(worst) && worst > 0 && worst < 1;
            float tile = w / 4f, th = roomy ? 42f : 32f;
            PicmapFont big = roomy ? PicmapFont.Big : PicmapFont.Title;
            Tile(d, new Rect(x, y, tile, th), big, found.ToString(), live.Manifest.Nouns + (kept > 60 ? ", " + (found / (kept / 60.0)).ToString("0.0") + " / min" : ""), Ink);
            Tile(d, new Rect(x + tile, y, tile, th), big, novel.ToString(), "novel", novel > 0 ? Bad : Ink);
            Tile(d, new Rect(x + 2 * tile, y, tile, th), big, coinc.ToString(), "in several " + live.Manifest.GroupNouns, Ink);
            Tile(d, new Rect(x + 3 * tile, y, tile, th), big, double.IsNaN(worst) || worst <= 0 ? "-" : (1.0 / worst).ToString("0.0") + "×",
                 double.IsNaN(worst) ? "real time: no stats yet" : keeps ? "faster than real time" : "falling behind", double.IsNaN(worst) ? Dim : keeps ? Good : Bad);
            y += th + 4f;
            if (found > 0) { d.Text(new Rect(x, y, w, Row), Mathf.RoundToInt(100f * confident / found) + " % with a class at 50 % or more", PicmapFont.Small, Dim); y += Row + 2f; }

            // the streams: one row per detector, what arrives and how long ago, and its state
            y = LiveStreamTable.Draw(live, d, x, y, w) + 6f;

            // the next refit, a thin bar along the bottom (the refit itself is shown on the map)
            float barY = area.yMax - 18f;
            float f = Mathf.Clamp01((float)live.AddedSinceFit / Mathf.Max(1, live.RefitAfter));
            string refit = live.RefitStage.Length > 0 || live.RefitAsked ? "  ·  refit under way" : "";
            d.Progress(new Rect(x, barY, w, 12f), "map v" + live.MapVersion + "  ·  " + live.AddedSinceFit + " / " + live.RefitAfter + " new before the next refit" + refit, f, 0f);

            // the glitches, and beside them the clusters when there is room for both
            float bottom = barY - 8f;
            bool both = w >= 560f;
            float listW = both ? w * 0.6f - 8f : w;
            List(live, d, new Rect(x, y, listW, bottom - y), pointer);
            if (both) Clusters(live, d, byClass, new Rect(x + w * 0.6f + 8f, y, w * 0.4f - 8f, bottom - y));
        }

        // every glitch kept, newest first, a row each: when, where, what, how sure; it scrolls
        void List(PicmapLive live, PicmapDraw d, Rect r, Vector2? pointer)
        {
            if (rows == null) rows = new List<KeyValuePair<Rect, string>>();
            rows.Clear();
            listRect = r;
            IReadOnlyList<LiveTrigger> all = live.store.Triggers;
            listCount = all.Count;
            d.Text(new Rect(r.x, r.y, r.width, Row), Upper(live.Manifest.Nouns) + ", newest first  (" + all.Count + ")", PicmapFont.Bold, Ink);
            Rect body = new Rect(r.x, r.y + Row + 2f, r.width - 8f, r.height - Row - 2f);
            listShown = Mathf.Max(0, (int)(body.height / Row));
            scroll = Mathf.Clamp(scroll, 0f, Mathf.Max(0, listCount - listShown));
            int first = Mathf.FloorToInt(scroll);
            double newest = live.store.Newest;
            for (int k = 0; k < listShown && first + k < all.Count; k++)
            {
                LiveTrigger t = all[all.Count - 1 - (first + k)];
                Rect row = new Rect(body.x, body.y + k * Row, body.width, Row);
                bool chosen = t.id == live.Selected, over = pointer.HasValue && row.Contains(pointer.Value);
                if (chosen || over) d.Rect(row, chosen ? new Color(0.24f, 0.36f, 0.55f, 0.85f) : new Color(1f, 1f, 1f, 0.06f));
                else if (k % 2 == 1) d.Rect(row, new Color(1f, 1f, 1f, 0.025f));
                d.Rect(new Rect(row.x + 2f, row.y + 4f, 8f, 8f), live.ClassColour(t.cls));
                string when = double.IsNaN(newest) ? t.gps.ToString("0.0") : (t.gps - newest).ToString("0.0") + " s";
                d.Text(new Rect(row.x + 14f, row.y, 58f, Row), when, PicmapFont.Small, Dim);
                d.Text(new Rect(row.x + 72f, row.y, 26f, Row), t.ifo, PicmapFont.Small, Dim);
                string flags = (t.novel ? "  novel" : "") + (t.coinc.Count > 0 ? "  ×" + (t.coinc.Count + 1) : "") + (t.untrained ? "  new detector" : "");
                d.Text(new Rect(row.x + 100f, row.y, row.width - 150f, Row), (string.IsNullOrEmpty(t.cls) ? "(none)" : t.cls.Replace('_', ' ')) + flags, PicmapFont.Small, t.novel ? Bad : Ink);
                d.Text(new Rect(row.xMax - 48f, row.y, 46f, Row), Mathf.RoundToInt((float)t.p * 100f) + " %", PicmapFont.SmallRight, Dim);
                rows.Add(new KeyValuePair<Rect, string>(row, t.id));
            }
            // where the rows shown are in the whole list
            if (listCount > listShown && listShown > 0)
            {
                Rect track = new Rect(body.xMax + 3f, body.y, 4f, listShown * Row);
                d.Rect(track, new Color(1f, 1f, 1f, 0.07f));
                float h = Mathf.Max(10f, track.height * listShown / listCount);
                d.Rect(new Rect(track.x, track.y + (track.height - h) * scroll / Mathf.Max(1, listCount - listShown), track.width, h), new Color(1f, 1f, 1f, 0.35f));
            }
            if (all.Count == 0) d.Text(new Rect(body.x, body.y, body.width, Row), "none yet", PicmapFont.Small, Off);
        }

        void Clusters(PicmapLive live, PicmapDraw d, Dictionary<string, int> byClass, Rect r)
        {
            var order = new List<KeyValuePair<string, int>>(byClass);
            order.Sort((a, b) => b.Value.CompareTo(a.Value));
            d.Text(new Rect(r.x, r.y, r.width, Row), "By cluster", PicmapFont.Bold, Ink);
            float y = r.y + Row + 2f;
            int fit = Mathf.Min(order.Count, clusters, Mathf.Max(0, (int)((r.yMax - y) / ClusterRow) - (order.Count > clusters ? 1 : 0)));
            if (fit == 0) return;
            float names = Mathf.Min(130f, r.width * 0.45f), bars = r.width - names - 30f;
            int most = order[0].Value;
            for (int i = 0; i < fit; i++)
            {
                var kv = order[i];
                Color c = live.ClassColour(kv.Key);
                float len = Mathf.Max(2f, bars * kv.Value / most);
                d.Text(new Rect(r.x, y - 1f, names - 4f, ClusterRow), kv.Key.Replace('_', ' '), PicmapFont.Small, Ink);
                d.Rect(new Rect(r.x + names, y + 3f, len, 7f), new Color(c.r, c.g, c.b, 0.9f));
                d.Text(new Rect(r.x + names + len + 3f, y - 1f, 30f, ClusterRow), kv.Value.ToString(), PicmapFont.Small, Dim);
                y += ClusterRow;
            }
            if (order.Count > fit) d.Text(new Rect(r.x, y - 1f, r.width, ClusterRow), "and " + (order.Count - fit) + " more", PicmapFont.Small, Dim);
        }

        public override bool Scroll(PicmapLive live, Vector2 p, float by)
        {
            if (!listRect.Contains(p) || listCount <= listShown) return false;
            scroll = Mathf.Clamp(scroll + by, 0f, listCount - listShown);
            return true;
        }

        // a row pressed: that glitch selected everywhere, the traces brought to it
        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (kind != LivePointer.Down || button != 0 || rows == null) return false;
            foreach (var r in rows)
            {
                if (!r.Key.Contains(p)) continue;
                LiveTrigger t = live.store.Trigger(r.Value);
                live.Select(r.Value);
                if (t != null) live.GlideTo(t.gps);
                return true;
            }
            return false;
        }

        static string Upper(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        static void Tile(PicmapDraw d, Rect r, PicmapFont font, string big, string what, Color c)
        {
            float bh = font == PicmapFont.Big ? 26f : 18f;
            d.Text(new Rect(r.x, r.y, r.width - 6f, bh), big, font, c);
            d.Text(new Rect(r.x, r.y + bh + 1f, r.width - 6f, Row), what, PicmapFont.Small, Dim);
        }

        static string Duration(double s)
        {
            if (s < 120) return s.ToString("0") + " s";
            if (s < 7200) return (s / 60).ToString("0") + " min";
            return (s / 3600).ToString("0.0") + " h";
        }
    }
}
