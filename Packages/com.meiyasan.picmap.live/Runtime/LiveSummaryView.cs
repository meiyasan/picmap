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
        [Tooltip("The essentials alone: a title, one line of counts, and the list (no stream table, no clusters, no refit bar).")]
        public bool compact;
        /// <summary>Detectors left out of the counts and the list (shared with the screen's own switches).</summary>
        [NonSerialized] public List<string> hide;

        // (and the detectors Picmap Live's Detectors table leaves out: the one last drawn for, else the one shown;
        // one found by several at once only when each of them is left out)
        bool Hidden(LiveTrigger t)
        {
            PicmapLive live = drawnFor != null ? drawnFor : PicmapLive.Current;
            return live != null ? live.Hides(t.ifo, hide) : LiveEntries.LeftOut(t.ifo, hide);
        }

        [NonSerialized] PicmapLive drawnFor;

        // What the list is restricted to: the classes pressed in "By class" (several; none: all), and one of the
        // large numbers pressed (a kind of thing, "common", "novel"; null: all). Pressed again: off.
        [NonSerialized] HashSet<string> onlyClasses;
        [NonSerialized] string onlyKind;
        [NonSerialized] List<KeyValuePair<Rect, string>> classRows, tileRects, groupRows;
        const float GroupRow = 20f;
        [NonSerialized] float groupScroll;
        [NonSerialized] Rect groupRect;
        [NonSerialized] int groupRowsAll, groupRowsShown;
        /// <summary>Told when a press on a group's line showed it or left it out (the shared list has changed).</summary>
        [NonSerialized] public Action GroupsChanged;

        static string ClassOf(LiveTrigger t) { return t.Unrecognized ? LiveTrigger.UnrecognizedName : t.Label; }

        /// <summary>"1.5x" for 0.67 s of work a second of data: how many times faster than real time.</summary>
        public static string Speed(double work) { return (1.0 / work).ToString("0.0") + "x"; }

        /// <summary>Whether a detection is among those the list holds now (its detector shown, its class and kind chosen).</summary>
        public bool Passes(LiveTrigger t)
        {
            if (Hidden(t)) return false;
            if (onlyClasses != null && onlyClasses.Count > 0 && !onlyClasses.Contains(ClassOf(t))) return false;
            if (onlyKind == null) return true;
            if (onlyKind == "\ncommon") return t.coinc.Count > 0;
            if (onlyKind == "\nnovel") return t.Unrecognized;      // as the label says: far from every known one, in no class
            if (onlyKind == "\nfamily") return t.NewFamily;
            if (onlyKind == "\nmisplaced") return t.placedRight == false;      // landed among glitches of another class
            return (t.kind ?? "") == onlyKind;
        }

        /// <summary>The classes the list is restricted to (none: all), for whoever shows the same things elsewhere
        /// (the map); told when it changes.</summary>
        public ICollection<string> OnlyClasses { get { return onlyClasses; } }
        [NonSerialized] public Action FilterChanged;
        [NonSerialized] float classScroll;                 // rows of the classes scrolled past
        [NonSerialized] Rect classRect;
        [NonSerialized] int classCount, classShown;

        /// <summary>True while the list is restricted.</summary>
        public bool Filtered { get { return onlyKind != null || (onlyClasses != null && onlyClasses.Count > 0); } }

        /// <summary>Whether what passes depends on the placement scores (the misplaced tile pressed): sorted again when they change.</summary>
        public bool ByPlacement { get { return onlyKind == "\nmisplaced"; } }
        /// <summary>True while the list holds the detections that landed among another class alone: the map keeps
        /// its reference glitches, which show what each landed among.</summary>
        public bool KeepsReference { get { return onlyKind == "\nmisplaced" && (onlyClasses == null || onlyClasses.Count == 0); } }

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
            // (no ground of its own: the panel's, the block's colour)
            float x = area.x + 12f, w = area.width - 24f, y = area.y + 8f;
            LiveStore s = live.store;
            drawnFor = live;
            if (compact) { Compact(live, d, area, pointer); return; }
            bool roomy = area.height >= 330f;

            // the source and the time, in two lines
            string ifos = live.Detectors.Count > 0 ? live.DetectorNames(string.Join(" ", live.Detectors)) : "no detector yet";
            bool open = live.source == PicmapLive.Source.Archive || live.State == LiveRedis.State.Open;
            d.Text(new Rect(x, y, w, 18f), "Live  ·  " + ifos, PicmapFont.Title, Ink);
            string link = live.source == PicmapLive.Source.Archive ? "archive" : open ? live.Mode + "  ·  " + (live.Received / 1048576.0).ToString("0.0") + " MB received" : "connecting to " + live.host + ":" + live.port;
            d.Text(new Rect(x, y + 2f, w, 16f), link, PicmapFont.SmallTopRight, open ? Dim : Bad);
            y += 19f;
            double oldest = s.Oldest, newest = s.Newest;
            // (the data's last minutes: the seconds kept round a time gone back to, however old, are not of them)
            double kept = double.IsNaN(oldest) ? 0 : newest - Math.Max(oldest, newest - live.keptMinutes * 60.0);
            string where = double.IsNaN(live.Cursor) ? "" : "  ·  " + (live.Following ? "live" : live.Playing ? "playing ×" + live.Speed : "paused") + (live.Following ? "" : " " + (live.Cursor - newest).ToString("0.0") + " s");
            d.Text(new Rect(x, y, w, Row), (double.IsNaN(newest) ? "waiting for data" : "GPS " + newest.ToString("0") + "  ·  " + Duration(kept) + " kept") + where, PicmapFont.Small, Dim);
            y += Row + 4f;

            // the headline numbers (of the detectors shown, as the list)
            var byClass = new Dictionary<string, int>();
            Headline(s.Triggers, Hidden, byClass, out int found, out int novel, out int coinc, out int confident);
            // the source's truth (a replay of labelled data): how often the label says it, and how often it landed
            // among its own class on the map; the rate over the time the detections span, not the data kept
            int withTruth = 0, labelledRight = 0, placed = 0, placedRight = 0;
            double first = double.NaN;
            foreach (LiveTrigger t in s.Triggers)
            {
                if (Hidden(t)) continue;
                if (!(t.gps >= first)) first = t.gps;
                if (!string.IsNullOrEmpty(t.truth) && string.IsNullOrEmpty(t.kind)) { withTruth++; if (LiveTrigger.SameClass(t.Label, t.truth)) labelledRight++; }
                if (t.placedRight.HasValue) { placed++; if (t.placedRight.Value) placedRight++; }
            }
            double spanned = double.IsNaN(first) ? 0 : newest - first;
            double worst = double.NaN;
            foreach (string ifo in live.Detectors) { double wk = live.Work(ifo); if (!double.IsNaN(wk) && (double.IsNaN(worst) || wk > worst)) worst = wk; }
            bool keeps = !double.IsNaN(worst) && worst > 0 && worst < 1;
            float tile = w / 4f, th = roomy ? 42f : 32f;
            PicmapFont big = roomy ? PicmapFont.Big : PicmapFont.Title;
            Tile(d, new Rect(x, y, tile, th), big, found.ToString(), live.Manifest.Nouns + (spanned > 60 ? ", " + (found / (spanned / 60.0)).ToString("0.0") + " / min" : ""), Ink);
            Tile(d, new Rect(x + tile, y, tile, th), big, novel.ToString(), "novel", novel > 0 ? Bad : Ink);
            Tile(d, new Rect(x + 2 * tile, y, tile, th), big, coinc.ToString(), "in several " + live.Manifest.GroupNouns, Ink);
            Tile(d, new Rect(x + 3 * tile, y, tile, th), big, double.IsNaN(worst) || worst <= 0 ? "-" : (1.0 / worst).ToString("0.0") + "×",
                 double.IsNaN(worst) ? "real time: no stats yet" : keeps ? "faster than real time" : "falling behind", double.IsNaN(worst) ? Dim : keeps ? Good : Bad);
            y += th + 4f;
            if (found > 0)
            {
                string sure = Mathf.RoundToInt(100f * confident / found) + " % with a class at 50 % or more"
                              + (withTruth > 0 ? "  ·  " + Mathf.RoundToInt(100f * labelledRight / withTruth) + " % labelled right" : "")
                              + (placed > 0 ? "  ·  " + Percent(placedRight, placed) + " placed with their own class (" + placedRight + " of " + placed + ")" : "");
                d.Text(new Rect(x, y, w, Row), Cut(d, sure, w), PicmapFont.Small, Dim);
                y += Row + 2f;
            }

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

        /// <summary>The full view's headline numbers, of the detections `leftOut` does not leave out (null: all): how
        /// many were found, how many are novel, found in several groups at once, of a class at 50 % or more; and
        /// `byClass`, how many of each class (a train of blips once, as one Repeating Blips).</summary>
        public static void Headline(IEnumerable<LiveTrigger> triggers, Predicate<LiveTrigger> leftOut, Dictionary<string, int> byClass,
            out int found, out int novel, out int coinc, out int confident)
        {
            found = novel = coinc = confident = 0;
            foreach (LiveTrigger t in triggers)
            {
                if (leftOut != null && leftOut(t)) continue;
                found++;
                if (t.novel) novel++;
                if (t.coinc.Count > 0) coinc++;
                if (t.p >= 0.5) confident++;
                string c = ClassOf(t);
                if (t.train != null && t.train.Last != t) continue;      // a train of blips: one Repeating Blips
                if (byClass != null) byClass[c] = byClass.TryGetValue(c, out int n) ? n + 1 : 1;
            }
        }

        // The essentials: what is found, counted by what it is, the list, and the classes beside it. Only the
        // detectors shown count. What a thing is comes from the source (a trigger's `kind`; none: its usual noun).
        void Compact(PicmapLive live, PicmapDraw d, Rect area, Vector2? pointer)
        {
            float x = area.x + 12f, w = area.width - 24f, y = area.y + 8f;
            LiveStore s = live.store;
            int novel = 0, common = 0, pending = 0, unphysical = 0, preliminary = 0, inFamilies = 0;
            int placed = 0, placedRight = 0;
            double first = double.NaN;                  // the first of the usual kind counted: the rate's start
            var families = new HashSet<int>();
            var kinds = new List<string>();
            var perKind = new Dictionary<string, int>();
            var byClass = new Dictionary<string, int>();
            foreach (LiveTrigger t in s.Triggers)
            {
                if (Hidden(t)) continue;
                string kind = t.kind ?? "";
                if (!perKind.ContainsKey(kind)) { perKind[kind] = 0; if (kind.Length > 0) kinds.Add(kind); }
                perKind[kind]++;
                if (kind.Length == 0 && !(t.gps >= first)) first = t.gps;
                if (t.Unrecognized) novel++;               // what reads "Unrecognized" (far, and in no class)
                // the source says what each really is (a replay of labelled data): how often it landed among its own
                // class on the map (see PicmapLive.PlacedAmong)
                if (t.placedRight.HasValue) { placed++; if (t.placedRight.Value) placedRight++; }
                if (t.coinc.Count > 0)
                {
                    common++;
                    if (live.Pending(s.CoincOf(t))) pending++;
                    if (!live.Physical(t)) unphysical++;
                }
                if (t.Preliminary) preliminary++;
                if (t.NewFamily) { inFamilies++; families.Add(t.cluster); }
                string c = ClassOf(t);
                if (t.train != null && t.train.Last != t) continue;      // a train of blips: one Repeating Blips
                byClass[c] = byClass.TryGetValue(c, out int n) ? n + 1 : 1;
            }
            // (the rate over the time the detections counted span: kept for the whole session, they go back further
            // than the data)
            double spanned = double.IsNaN(first) ? 0 : s.Newest - first;
            d.Text(new Rect(x, y, w, 18f), "Detections", PicmapFont.Title, Ink);
            string where = double.IsNaN(live.Cursor) ? "waiting for data" : live.Following ? "live" : (live.Playing ? "playing " : "paused ") + (live.Cursor - s.Newest).ToString("0") + " s behind";
            // how fast the source works through the data: seconds of data a second of work, the slowest detector's
            // (1.5x: half again faster than real time; under 1x it falls behind)
            double slowest = double.NaN;
            foreach (string g in live.Detectors) { double wk = live.Work(g); if (!double.IsNaN(wk) && wk > 0 && (double.IsNaN(slowest) || wk > slowest)) slowest = wk; }
            bool silent = live.Following && live.Silent;        // the source stopped: said, in red, in place of "live"
            if (silent) where = PicmapLive.SilenceText(live.Silence);
            else if (!double.IsNaN(slowest) && !double.IsNaN(live.Cursor)) where = "processing " + Speed(slowest) + "  ·  " + where;
            d.Text(new Rect(x, y + 2f, w, 16f), where, PicmapFont.SmallTopRight, silent ? Bad : live.Following ? (double.IsNaN(slowest) || slowest < 1.0 ? Good : Bad) : Dim);
            y += 24f;
            // the numbers that matter, large: one per kind of thing found, then what several detectors share and
            // what is like nothing known
            var tiles = new List<(string big, string what, Color c, string key)>();
            perKind.TryGetValue("", out int usual);
            tiles.Add((usual.ToString(), live.Manifest.Nouns + (spanned > 60 ? ", " + (usual / (spanned / 60.0)).ToString("0") + " a minute" : "") + (preliminary > 0 ? ", " + preliminary + " preliminary" : ""), Ink, ""));
            // where they landed on the map, once any is scored: among their own class or not (pressed: the others)
            // (its words fitted to its width: the tiles share the width, the usual one, this, a tile a kind, three more)
            if (placed > 0) tiles.Add((Percent(placedRight, placed), PlacedWords(d, placedRight, placed, w / (5 + kinds.Count) - 6f), Ink, "\nmisplaced"));
            foreach (string kind in kinds) tiles.Add((perKind[kind].ToString(), kind + (perKind[kind] == 1 ? "" : "s"), Wave, kind));
            // (still growing: some detector's triggers not final up to their time; with a time-shifted detector: not physical)
            tiles.Add((common.ToString() + (pending > 0 ? " (" + pending + " pending)" : ""),
                       "common to several " + live.Manifest.GroupNouns + (unphysical > 0 ? ", " + unphysical + " not physical" : ""), Ink, "\ncommon"));
            tiles.Add((novel.ToString(), "unrecognized", novel > 0 ? Bad : Ink, "\nnovel"));
            // suggested new classes: families the source found among the live glitches, waiting for a name
            tiles.Add((families.Count.ToString(), families.Count == 1 ? "new family to name, " + inFamilies + " found" : "new families to name" + (inFamilies > 0 ? ", " + inFamilies + " found" : ""),
                       families.Count > 0 ? Fresh : Ink, "\nfamily"));
            float tile = w / tiles.Count, th = area.height >= 300f ? 56f : area.height >= 220f ? 42f : 32f;
            PicmapFont big = area.height >= 300f ? PicmapFont.Huge : area.height >= 220f ? PicmapFont.Big : PicmapFont.Title;
            if (tileRects == null) tileRects = new List<KeyValuePair<Rect, string>>();
            tileRects.Clear();
            for (int k = 0; k < tiles.Count; k++)
            {
                // each number is a switch: pressed, the list holds those alone
                Rect tr = new Rect(x + k * tile, y, tile, th);
                Rect back = new Rect(tr.x - 6f, tr.y - 3f, tr.width - 2f, tr.height + 6f);
                bool chosen = onlyKind == tiles[k].key, over = pointer.HasValue && back.Contains(pointer.Value);
                if (chosen || over) d.Rect(back, chosen ? new Color(0.24f, 0.36f, 0.55f, 0.85f) : new Color(1f, 1f, 1f, 0.06f));
                Tile(d, tr, big, tiles[k].big, tiles[k].what, tiles[k].c);
                tileRects.Add(new KeyValuePair<Rect, string>(back, tiles[k].key));
            }
            y += th + 8f;
            // each group (a detector, any instrument the source names) on a line of its own: its state, what it
            // found, how far behind its data are. A press on the line shows it or leaves it out, everywhere.
            if (groupRows == null) groupRows = new List<KeyValuePair<Rect, string>>();
            groupRows.Clear();
            var perGroup = new Dictionary<string, int>();
            // a detection made from several groups ("left,right") counts in each of them
            foreach (LiveTrigger t in s.Triggers)
                foreach (string one in (t.ifo ?? "").Split(','))
                {
                    string g = one.Trim();
                    if (g.Length > 0) perGroup[g] = perGroup.TryGetValue(g, out int had) ? had + 1 : 1;
                }
            // each line's words first, so the columns are chosen by what they hold: two when every line fits in
            // half the width, else one; when one is still too narrow, the shorter "84 · 2.6 s · 1.5x"
            int count = live.Detectors.Count;
            var words = new string[count]; var tails = new string[count]; var shorts = new string[count]; var colours = new Color[count];
            float wordW = 0f, tailW = 0f, shortW = 0f;
            for (int k = 0; k < count; k++)
            {
                string ifo = live.Detectors[k];
                float age = live.SilenceOf(ifo);
                bool data = !float.IsNaN(age) && age < PicmapLive.SilentAfter, stopped = !float.IsNaN(age) && !data, off = hide != null && hide.Contains(ifo);
                // its state as the time series show it: the state vector at the cursor (none sent: "receiving")
                LiveState st = live.StateAt(ifo, double.IsNaN(live.Cursor) ? s.Newest : live.Cursor);
                string said = st == LiveState.Unknown ? "receiving" : StateWord(live, ifo, st);
                words[k] = off ? "left out" : stopped ? "no data " + Mathf.FloorToInt(age) + " s" : !data ? "no data" : said;
                colours[k] = off ? Off : stopped ? Bad : !data ? Off : st == LiveState.Unknown ? Dim : PicmapLive.StateColour(st);
                perGroup.TryGetValue(ifo, out int n);
                double lag = live.Lag(ifo); double work = live.Work(ifo);
                bool lagged = !off && !double.IsNaN(lag), worked = !off && work > 0;
                string shifted = live.Shifted(ifo) ? "time-shifted  ·  " : "";
                tails[k] = shifted + n + " found" + (lagged ? "  ·  " + lag.ToString("0.0") + " s behind" : "") + (worked ? "  ·  " + Speed(work) : "");
                shorts[k] = (shifted.Length > 0 ? "shifted · " : "") + n + (lagged ? " · " + lag.ToString("0.0") + " s" : "") + (worked ? " · " + Speed(work) : "");
                wordW = Mathf.Max(wordW, d.Size(words[k], PicmapFont.Small).x);
                tailW = Mathf.Max(tailW, d.Size(tails[k], PicmapFont.Small).x);
                shortW = Mathf.Max(shortW, d.Size(shorts[k], PicmapFont.Small).x);
            }
            const float Head = 60f, Space = 12f;                    // the square and the name; between the parts
            float need = Head + wordW + Space + tailW;
            int cols = count > 1 && (w - 16f) / 2f >= need ? 2 : 1;
            float colW = (w - (cols - 1) * 16f) / cols;
            bool brief = colW < need;
            int rowsAll = (count + cols - 1) / cols;
            int rowsShown = Mathf.Clamp(rowsAll, 1, 4);
            groupScroll = Mathf.Clamp(groupScroll, 0f, Mathf.Max(0, rowsAll - rowsShown));
            int firstRow = Mathf.FloorToInt(groupScroll);
            groupRect = new Rect(x - 4f, y, w + 8f, rowsShown * GroupRow);
            groupRowsAll = rowsAll; groupRowsShown = rowsShown;
            for (int k = 0; k < count; k++)
            {
                int row = k / cols, col = k % cols;
                if (row < firstRow || row >= firstRow + rowsShown) continue;
                string ifo = live.Detectors[k];
                bool off = hide != null && hide.Contains(ifo);
                float gx = x + col * (colW + 16f), gy = y + (row - firstRow) * GroupRow;
                Rect line = new Rect(gx - 4f, gy, colW + 8f, GroupRow);
                if (pointer.HasValue && line.Contains(pointer.Value)) d.Rect(line, new Color(1f, 1f, 1f, 0.06f));
                d.Rect(new Rect(gx, gy + 5f, 10f, 10f), colours[k]);
                d.Text(new Rect(gx + 16f, gy, 44f, GroupRow), live.DetectorName(ifo), PicmapFont.Title, off ? Off : Ink);
                d.Text(new Rect(gx + Head, gy + 2f, wordW + 4f, GroupRow), words[k], PicmapFont.Small, colours[k]);
                float tx = gx + Head + wordW + Space;
                d.Text(new Rect(tx, gy + 2f, Mathf.Max(0f, gx + colW - tx), GroupRow), brief ? shorts[k] : tails[k], PicmapFont.SmallTopRight, off ? Off : Dim);
                groupRows.Add(new KeyValuePair<Rect, string>(line, ifo));
            }
            if (rowsAll > rowsShown)
            {
                Rect track = new Rect(x + w + 1f, y, 3f, rowsShown * GroupRow);
                d.Rect(track, new Color(1f, 1f, 1f, 0.07f));
                float hh = Mathf.Max(8f, track.height * rowsShown / rowsAll);
                d.Rect(new Rect(track.x, track.y + (track.height - hh) * groupScroll / Mathf.Max(1, rowsAll - rowsShown), track.width, hh), new Color(1f, 1f, 1f, 0.35f));
            }
            y += rowsShown * GroupRow;
            y += 8f;
            // the list, and beside it the classes when there is room for both
            bool both = w >= 420f;
            float listW = both ? w * 0.6f - 8f : w;
            List(live, d, new Rect(x, y, listW, area.yMax - 8f - y), pointer, false);
            if (both) Clusters(live, d, byClass, new Rect(x + w * 0.6f + 8f, y, w * 0.4f - 8f, area.yMax - 8f - y));
        }

        // the placement tile's words, the longest that fits `width`: "placed with its own class (9 of 10)", shorter
        // on a narrow tile
        static string PlacedWords(PicmapDraw d, int right, int of, float width)
        {
            foreach (string w in new[] { "placed with its own class (" + right + " of " + of + ")", "with its own class (" + right + " of " + of + ")", "own class, " + right + " of " + of })
                if (d.Size(w, PicmapFont.Small).x <= width) return w;
            return Cut(d, "own class, " + right + " of " + of, width);
        }

        // a state in one or two words, from the bits' names: "observing", "locked", "not locked"
        static string StateWord(PicmapLive live, string ifo, LiveState st)
        {
            if (st == LiveState.Observing) return live.StateWords(ifo, st).ToLowerInvariant();
            string w = live.StateWords(ifo, st).ToLowerInvariant();
            int comma = w.IndexOf(',');
            return comma > 0 ? w.Substring(0, comma) : w;
        }

        static readonly Color Wave = new Color(1f, 0.85f, 0.4f);
        static readonly Color Fresh = new Color(0.45f, 0.85f, 1f);       // new families, waiting for a name

        // every glitch kept, newest first, a row each: when, where, what, how sure; it scrolls
        void List(PicmapLive live, PicmapDraw d, Rect r, Vector2? pointer, bool titled = true)
        {
            if (rows == null) rows = new List<KeyValuePair<Rect, string>>();
            rows.Clear();
            listRect = r;
            // (the detectors left out are not listed)
            var all = new List<LiveTrigger>();
            // (a train of blips: one row, at its newest blip)
            foreach (LiveTrigger each in live.store.Triggers)
                if ((compact ? Passes(each) : !Hidden(each)) && (each.train == null || each.train.Last == each)) all.Add(each);
            listCount = all.Count;
            if (titled) d.Text(new Rect(r.x, r.y, r.width, Row), Upper(live.Manifest.Nouns) + ", newest first  (" + all.Count + ")", PicmapFont.Bold, Ink);
            Rect body = titled ? new Rect(r.x, r.y + Row + 2f, r.width - 8f, r.height - Row - 2f) : new Rect(r.x, r.y, r.width - 8f, r.height);
            listShown = Mathf.Max(0, (int)(body.height / Row));
            scroll = Mathf.Clamp(scroll, 0f, Mathf.Max(0, listCount - listShown));
            int first = Mathf.FloorToInt(scroll);
            double newest = live.store.Newest;
            for (int k = 0; k < listShown && first + k < all.Count; k++)
            {
                LiveTrigger t = all[all.Count - 1 - (first + k)];
                Rect row = new Rect(body.x, body.y + k * Row, body.width, Row);
                bool chosen = t.id == live.Selected || (t.train != null && t.train.blips.Exists(b => b.id == live.Selected)), over = pointer.HasValue && row.Contains(pointer.Value);
                if (chosen || over) d.Rect(row, chosen ? new Color(0.24f, 0.36f, 0.55f, 0.85f) : new Color(1f, 1f, 1f, 0.06f));
                else if (k % 2 == 1) d.Rect(row, new Color(1f, 1f, 1f, 0.025f));
                d.Rect(new Rect(row.x + 2f, row.y + 4f, 8f, 8f), live.ColourOf(t));
                string when = double.IsNaN(newest) ? t.gps.ToString("0.0") : (t.gps - newest).ToString("0.0") + " s";
                d.Text(new Rect(row.x + 14f, row.y, 58f, Row), when, PicmapFont.Small, Dim);
                // where: the detector that found it, then (dim) the others that saw it at the same time
                // (a coincidence still waiting: the detectors it waits for, with "?"; with a time-shifted one: not physical)
                string also = live.DetectorNames(live.store.Also(t));
                List<string> awaited = live.AwaitedBy(live.store.CoincOf(t));
                bool physical = live.Physical(t);
                d.Text(new Rect(row.x + 72f, row.y, 26f, Row), live.DetectorNames(t.ifo), PicmapFont.Small, Ink);
                string with = (also.Length > 0 ? "+ " + also : "") + (awaited.Count > 0 ? " " + live.DetectorNames(string.Join(" ", awaited)) + "?" : "") + (!physical ? " (shifted)" : "");
                if (with.Length > 0) d.Text(new Rect(row.x + 98f, row.y, 74f, Row), Cut(d, with.Trim(), 74f), PicmapFont.Small, physical ? Dim : Off);
                // what it is, and its band at the right, before how sure
                float nameX = row.x + 176f, bandW = 82f, nameW = row.xMax - 52f - bandW - 6f - nameX;
                // a preliminary one: its class may still change, said so and drawn dim
                string label = t.train != null && string.IsNullOrEmpty(t.userLabel) ? t.Label + " (" + t.train.Words + ")" : t.Label;
                if (t.Preliminary) label += "  (preliminary)";
                d.Text(new Rect(nameX, row.y, nameW, Row), Cut(d, label, nameW), PicmapFont.Small, t.Preliminary ? Dim : t.NewFamily ? Fresh : t.Unrecognized ? Bad : Ink);
                if (t.fHi > 0) d.Text(new Rect(row.xMax - 52f - bandW, row.y, bandW, Row), t.fLo.ToString("0") + "-" + t.fHi.ToString("0") + " Hz", PicmapFont.SmallRight, Dim);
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
            if (all.Count == 0) d.Text(new Rect(body.x, body.y, body.width, Row), Filtered ? "none of those: press the choice again to see all" : "none yet", PicmapFont.Small, Off);
        }

        void Clusters(PicmapLive live, PicmapDraw d, Dictionary<string, int> byClass, Rect r)
        {
            var order = new List<KeyValuePair<string, int>>(byClass);
            order.Sort((a, b) => b.Value.CompareTo(a.Value));
            d.Text(new Rect(r.x, r.y, r.width, Row), compact ? "By class" : "By cluster", PicmapFont.Bold, Ink);
            if (classRows == null) classRows = new List<KeyValuePair<Rect, string>>();
            classRows.Clear();
            bool some = onlyClasses != null && onlyClasses.Count > 0;
            if (compact && some) d.Text(new Rect(r.x, r.y, r.width, Row), "all", PicmapFont.SmallTopRight, Good);
            if (compact) classRows.Add(new KeyValuePair<Rect, string>(new Rect(r.xMax - 40f, r.y, 40f, Row), null));     // "all": none chosen
            float y = r.y + Row + 2f;
            int fit = Mathf.Min(order.Count, clusters, Mathf.Max(0, (int)((r.yMax - y) / ClusterRow) - (order.Count > clusters ? 1 : 0)));
            int from = 0;
            if (compact)
            {
                // every class, as many as fit: the wheel brings the rest
                fit = Mathf.Min(order.Count, Mathf.Max(0, (int)((r.yMax - y) / ClusterRow)));
                classRect = r; classCount = order.Count; classShown = fit;
                classScroll = Mathf.Clamp(classScroll, 0f, Mathf.Max(0, classCount - classShown));
                from = Mathf.FloorToInt(classScroll);
                if (classCount > classShown && classShown > 0)
                {
                    Rect track = new Rect(r.xMax - 4f, y, 4f, classShown * ClusterRow);
                    d.Rect(track, new Color(1f, 1f, 1f, 0.07f));
                    float h = Mathf.Max(10f, track.height * classShown / classCount);
                    d.Rect(new Rect(track.x, track.y + (track.height - h) * classScroll / Mathf.Max(1, classCount - classShown), track.width, h), new Color(1f, 1f, 1f, 0.35f));
                    r.width -= 10f;
                }
            }
            if (fit == 0) return;
            // the names' column as wide as the longest of them, up to three fifths of the room; a longer one is cut
            float longest = 0f;
            for (int i = 0; i < order.Count; i++) longest = Mathf.Max(longest, d.Size(order[i].Key.Replace('_', ' '), PicmapFont.Small).x);
            float names = Mathf.Min(longest + 10f, r.width * 0.6f), bars = Mathf.Max(10f, r.width - names - 34f);
            int most = order[0].Value;
            for (int i = from; i < from + fit && i < order.Count; i++)
            {
                var kv = order[i];
                Color c = live.ClassColour(kv.Key);
                if (compact)
                {
                    Rect line = new Rect(r.x - 4f, y - 1f, r.width + 4f, ClusterRow);
                    bool chosen = some && onlyClasses.Contains(kv.Key);
                    if (chosen) d.Rect(line, new Color(0.24f, 0.36f, 0.55f, 0.85f));
                    else if (some) c.a = 0.35f;                 // the ones left out, paler
                    classRows.Add(new KeyValuePair<Rect, string>(line, kv.Key));
                }
                float len = Mathf.Max(2f, bars * kv.Value / most);
                d.Text(new Rect(r.x, y - 1f, names - 4f, ClusterRow), Cut(d, kv.Key.Replace('_', ' '), names - 8f), PicmapFont.Small, Ink);
                d.Rect(new Rect(r.x + names, y + 3f, len, 7f), new Color(c.r, c.g, c.b, 0.9f * c.a));
                d.Text(new Rect(r.x + names + len + 3f, y - 1f, 30f, ClusterRow), kv.Value.ToString(), PicmapFont.Small, Dim);
                y += ClusterRow;
            }
            if (!compact && order.Count > fit) d.Text(new Rect(r.x, y - 1f, r.width, ClusterRow), "and " + (order.Count - fit) + " more", PicmapFont.Small, Dim);
        }

        public override bool Scroll(PicmapLive live, Vector2 p, float by)
        {
            if (compact && groupRect.Contains(p) && groupRowsAll > groupRowsShown) { groupScroll = Mathf.Clamp(groupScroll + by, 0f, groupRowsAll - groupRowsShown); return true; }
            if (compact && classRect.Contains(p) && classCount > classShown) { classScroll = Mathf.Clamp(classScroll + by, 0f, classCount - classShown); return true; }
            if (!listRect.Contains(p) || listCount <= listShown) return false;
            scroll = Mathf.Clamp(scroll + by, 0f, listCount - listShown);
            return true;
        }

        // a row pressed: that glitch selected everywhere, the traces brought to it
        public override bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button)
        {
            if (kind != LivePointer.Down || button != 0 || rows == null) return false;
            if (compact)
            {
                if (groupRows != null && hide != null) foreach (var g in groupRows)
                    if (g.Key.Contains(p))
                    {
                        // shown or left out (the last one shown stays)
                        if (!hide.Remove(g.Value) && hide.Count < live.Detectors.Count - 1) hide.Add(g.Value);
                        if (GroupsChanged != null) GroupsChanged();
                        return true;
                    }
                if (tileRects != null) foreach (var t in tileRects) if (t.Key.Contains(p)) { onlyKind = onlyKind == t.Value ? null : t.Value; scroll = 0f; if (FilterChanged != null) FilterChanged(); return true; }
                if (classRows != null) foreach (var c in classRows)
                    if (c.Key.Contains(p))
                    {
                        if (onlyClasses == null) onlyClasses = new HashSet<string>();
                        if (c.Value == null) onlyClasses.Clear();
                        else if (!onlyClasses.Remove(c.Value)) onlyClasses.Add(c.Value);
                        scroll = 0f;
                        if (FilterChanged != null) FilterChanged();
                        return true;
                    }
            }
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

        // a text no wider than `width`: its end cut and marked ".." when it is
        static string Cut(PicmapDraw d, string text, float width)
        {
            if (d.Size(text, PicmapFont.Small).x <= width) return text;
            while (text.Length > 1 && d.Size(text + "..", PicmapFont.Small).x > width) text = text.Substring(0, text.Length - 1);
            return text.TrimEnd() + "..";
        }

        // "90 %": a share, rounded down (100 % only when all are)
        static string Percent(int part, int of) { return (of > 0 ? 100 * part / of : 0) + " %"; }

        static string Upper(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        static void Tile(PicmapDraw d, Rect r, PicmapFont font, string big, string what, Color c)
        {
            float bh = font == PicmapFont.Huge ? 40f : font == PicmapFont.Big ? 26f : 18f;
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
