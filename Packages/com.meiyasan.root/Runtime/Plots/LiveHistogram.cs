using System;
using System.Collections.Generic;
using RootView.Physics;

namespace RootView.Plots
{
    /// <summary>
    /// What a plot is of: which items of an event, which of their quantities along each axis, how
    /// it is binned, which items are selected and how each is weighted, and how it is drawn. Plain
    /// data: it can be kept, edited, and handed to ROOT to book the same histogram there.
    /// </summary>
    [Serializable]
    public sealed class HistogramDef
    {
        public string Name = "plot";
        /// <summary>Which plot this is, whatever its name: what a window of its own finds it again by.</summary>
        public string Id = string.Empty;
        public ItemKind Kind = ItemKind.Particle;
        /// <summary>The <see cref="Quantity"/> along x, by name.</summary>
        public string X = "p";
        /// <summary>The quantity along y; empty for a histogram of one quantity.</summary>
        public string Y = string.Empty;
        /// <summary>The quantity along z; empty unless the histogram is of three.</summary>
        public string Z = string.Empty;
        public Binning XBins = new Binning(40, 0, 5);
        public Binning YBins = new Binning(40, 0, 5);
        public Binning ZBins = new Binning(40, 0, 5);
        /// <summary>A written selection over the item's quantities; empty: every item.</summary>
        public string Selection = string.Empty;
        /// <summary>A quantity to weight each item by; empty: 1.</summary>
        public string Weight = string.Empty;
        /// <summary>Only items of this collection; empty: any.</summary>
        public string Collection = string.Empty;
        /// <summary>
        /// Only the items of one stage — "Generator", "Simulation" or "Reconstruction" — whatever
        /// stages are shown; empty: those of the stages shown (the stage buttons), all together.
        /// </summary>
        public string Stage = string.Empty;

        /// <summary>"Each" for <see cref="Stage"/>: a histogram of each stage, drawn over one another to be compared.</summary>
        public const string EachStage = "Each";
        public bool ComparesStages => Stages().Count >= 2;

        /// <summary>
        /// The stages <see cref="Stage"/> names, in their order: none (the stages shown, all together),
        /// one ("Simulation"), or several joined by + ("Generator+Simulation"; "Each" is all three) —
        /// several are kept apart, a histogram each, overlaid.
        /// </summary>
        public List<Physics.Stage> Stages()
        {
            var found = new List<Physics.Stage>();
            if (string.IsNullOrEmpty(Stage)) return found;
            if (Stage == EachStage)
            {
                found.Add(Physics.Stage.Generator); found.Add(Physics.Stage.Simulation); found.Add(Physics.Stage.Reconstruction);
                return found;
            }
            foreach (string name in Stage.Split('+'))
                if (Enum.TryParse(name.Trim(), out Physics.Stage one) && !found.Contains(one)) found.Add(one);
            found.Sort();
            return found;
        }

        /// <summary>What <see cref="Stage"/> is for a set of stages.</summary>
        public static string StageText(IEnumerable<Physics.Stage> stages)
        {
            var sorted = new List<Physics.Stage>(stages);
            sorted.Sort();
            return string.Join("+", sorted);
        }

        /// <summary>The same definition, apart: changing one does not change the other.</summary>
        public HistogramDef Copy() => (HistogramDef)MemberwiseClone();

        /// <summary>The stage this plot is of alone, if it names one.</summary>
        public bool OneStage(out Physics.Stage stage)
        {
            List<Physics.Stage> named = Stages();
            stage = named.Count == 1 ? named[0] : default;
            return named.Count == 1;
        }
        /// <summary>Also leave out what the event filter leaves out (particles, and hits of particles).</summary>
        public bool FollowFilter = true;
        /// <summary>Keep adding up over events, rather than start again with each.</summary>
        public bool Accumulate;
        /// <summary>Fill as the clock reaches each item's time, rather than the whole event at once.</summary>
        public bool FillWithClock = true;
        /// <summary>How it is drawn, as ROOT's Draw names it (<see cref="DrawOptions"/>): COLZ, LEGO2, BOX2 …; empty: the first that fits.</summary>
        public string DrawOption = string.Empty;
        /// <summary>
        /// Drawn in the detector's own frame: the axes are x, y, z in cm where the detector is, so a
        /// histogram of hit positions lights up where the hits are. Otherwise a thing of its own,
        /// beside the detector, with its own axes.
        /// </summary>
        public bool InDetectorFrame;
        /// <summary>Drawn in the scene at all, for options that are things in the scene; off, it is drawn only in the plot windows.</summary>
        public bool ShowInScene = true;
        /// <summary>The contents on a logarithmic scale: the y axis of a one-dimensional plot, the colours of a two-dimensional one.</summary>
        public bool Log;

        public bool IsTwoDimensional => !string.IsNullOrEmpty(Y) && string.IsNullOrEmpty(Z);
        public bool IsThreeDimensional => !string.IsNullOrEmpty(Y) && !string.IsNullOrEmpty(Z);
        public int Dimensions => IsThreeDimensional ? 3 : IsTwoDimensional ? 2 : 1;
        /// <summary>The drawing option, fitted to the dimensions.</summary>
        public string Option => DrawOptions.Fit(DrawOption, Dimensions);
    }

    /// <summary>
    /// A histogram that fills as events play. A sink of the <see cref="EventQueue"/> like the layers
    /// that draw: when an event arrives, the items it is of are selected and their values worked
    /// out once, in the order of their times; as the clock moves on, the items it passes are filled
    /// in; if it moves back, the event's part is emptied and filled again up to the clock. What
    /// earlier events added is kept apart and never touched by that, so a histogram is the same at
    /// a given time however the clock got there.
    /// </summary>
    public sealed class LiveHistogram : IEventAccumulator
    {
        public HistogramDef Definition { get; }
        /// <summary>What is wrong with the definition, or null.</summary>
        public string Problem { get; private set; }

        private readonly Hist1D shown1, event1, earlier1;
        private readonly Hist2D shown2, event2, earlier2;
        private readonly Hist3D shown3, event3, earlier3;
        private readonly Quantity x, y, z, weight;
        private readonly Expression selection;
        private readonly int dimensions;

        // The current event's selected items, by time.
        private double[] times = Array.Empty<double>(), xs = Array.Empty<double>(), ys = Array.Empty<double>(), zs = Array.Empty<double>(), ws = Array.Empty<double>();
        private int count, filled;
        private Event current = Event.Empty;
        private double clock;
        private bool registered;

        // A plot that compares the stages is three plots of one stage each, made from the same
        // definition and told everything this one is told: each fills with the clock, adds up over
        // events and follows the filter exactly as a plot of that one stage does. (One dimension
        // only: three two-dimensional histograms over one another are not a comparison.)
        private readonly List<LiveHistogram> parts = new List<LiveHistogram>();
        private readonly List<Stage> partStages = new List<Stage>();
        /// <summary>The plots of each stage alone, when this one compares the stages (<see cref="HistogramDef.ComparesStages"/>); else none.</summary>
        public IReadOnlyList<LiveHistogram> Parts => parts;
        /// <summary>Which stage each of <see cref="Parts"/> is of.</summary>
        public IReadOnlyList<Stage> PartStages => partStages;

        /// <summary>The histogram as it stands: earlier events (if accumulating) and the current one up to the clock.</summary>
        public IHistogram Histogram => dimensions == 3 ? (IHistogram)shown3 : dimensions == 2 ? (IHistogram)shown2 : shown1;
        public Hist1D OneDimensional => shown1;
        public Hist2D TwoDimensional => shown2;
        public Hist3D ThreeDimensional => shown3;
        public int Dimensions => dimensions;
        /// <summary>How many items of the current event are selected, and how many of them the clock has reached.</summary>
        public int Selected => count;
        public int Filled => filled;
        /// <summary>How many events the histogram holds: those added up, and the one shown if it is not among them.</summary>
        public long Events { get; private set; }

        public bool Accumulate
        {
            get => Definition.Accumulate;
            set => Definition.Accumulate = value;
        }

        public LiveHistogram(HistogramDef definition)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            dimensions = definition.Dimensions;
            if (!Quantities.TryGet(definition.Kind, definition.X, out x)) Problem = $"A {definition.Kind} has no quantity '{definition.X}'";
            if (dimensions >= 2 && !Quantities.TryGet(definition.Kind, definition.Y, out y)) Problem = $"A {definition.Kind} has no quantity '{definition.Y}'";
            if (dimensions >= 3 && !Quantities.TryGet(definition.Kind, definition.Z, out z)) Problem = $"A {definition.Kind} has no quantity '{definition.Z}'";
            if (!string.IsNullOrEmpty(definition.Weight) && !Quantities.TryGet(definition.Kind, definition.Weight, out weight)) Problem = $"A {definition.Kind} has no quantity '{definition.Weight}' to weight by";
            if (!string.IsNullOrWhiteSpace(definition.Selection) && !Expression.TryCompile(definition.Selection, definition.Kind, out selection, out string error)) Problem = "Selection: " + error;
            if (!(definition.XBins.High > definition.XBins.Low)) Problem = "The x axis has no length";
            if (dimensions >= 2 && !(definition.YBins.High > definition.YBins.Low)) Problem = "The y axis has no length";
            if (dimensions >= 3 && !(definition.ZBins.High > definition.ZBins.Low)) Problem = "The z axis has no length";

            if (definition.ComparesStages && dimensions == 1 && Problem == null)
                foreach (Stage stage in definition.Stages())
                {
                    HistogramDef one = definition.Copy();
                    one.Stage = stage.ToString();
                    parts.Add(new LiveHistogram(one));
                    partStages.Add(stage);
                }

            switch (dimensions)
            {
                case 3:
                    shown3 = Make3();
                    event3 = Make3();
                    earlier3 = Make3();
                    break;
                case 2:
                    shown2 = Make2();
                    event2 = Make2();
                    earlier2 = Make2();
                    break;
                default:
                    shown1 = Make1();
                    event1 = Make1();
                    earlier1 = Make1();
                    break;
            }
        }

        private Hist1D Make1() => new Hist1D(Definition.Name, Definition.XBins)
        {
            Title = Definition.Name, XLabel = x != null ? x.AxisLabel : Definition.X, YLabel = weight != null ? "sum of " + weight.Title : KindWord(Definition.Kind),
        };

        private Hist2D Make2() => new Hist2D(Definition.Name, Definition.XBins, Definition.YBins)
        {
            Title = Definition.Name, XLabel = x != null ? x.AxisLabel : Definition.X, YLabel = y != null ? y.AxisLabel : Definition.Y,
        };

        private Hist3D Make3() => new Hist3D(Definition.Name, Definition.XBins, Definition.YBins, Definition.ZBins)
        {
            Title = Definition.Name, XLabel = x != null ? x.AxisLabel : Definition.X, YLabel = y != null ? y.AxisLabel : Definition.Y, ZLabel = z != null ? z.AxisLabel : Definition.Z,
        };

        private static string KindWord(ItemKind kind)
        {
            switch (kind)
            {
                case ItemKind.Particle: return "particles";
                case ItemKind.Hit: return "hits";
                case ItemKind.TrackPoint: return "track points";
                case ItemKind.Cluster: return "clusters";
                case ItemKind.Track: return "tracks";
                default: return "links";
            }
        }

        /// <summary>
        /// Another name — the plot's title — with nothing else touched: what the plot has added up
        /// over events stays (a changed definition would start it from nothing).
        /// </summary>
        public void Rename(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            Definition.Name = name.Trim();
            foreach (Hist1D h in new[] { shown1, event1, earlier1 }) if (h != null) { h.Name = Definition.Name; h.Title = Definition.Name; }
            foreach (Hist2D h in new[] { shown2, event2, earlier2 }) if (h != null) { h.Name = Definition.Name; h.Title = Definition.Name; }
            foreach (Hist3D h in new[] { shown3, event3, earlier3 }) if (h != null) { h.Name = Definition.Name; h.Title = Definition.Name; }
            foreach (LiveHistogram part in parts) part.Rename(name);
        }

        /// <summary>Starts following the queue; it is handed the current event and clock at once.</summary>
        public void Listen()
        {
            if (registered) return;
            registered = true;
            EventQueue.Register(this);
        }

        public void StopListening()
        {
            if (!registered) return;
            registered = false;
            EventQueue.Unregister(this);
        }

        // The events added up into "earlier", so that none is counted twice. By the object: two events
        // alike (the same gun fired twice) are two events. (A scene of another experiment empties the
        // plots, and a script reload makes them anew, so events read back are not counted again.)
        private readonly HashSet<Event> counted = new HashSet<Event>();

        public void OnEvent(Event next)
        {
            foreach (LiveHistogram part in parts) part.OnEvent(next);
            // What the event that is leaving added stays, if this plot adds up — all of it, played
            // to its end or not.
            if (Definition.Accumulate && count > 0 && !current.IsEmpty && counted.Add(current))
            {
                FillTo(count);
                AddEventToEarlier();
            }
            current = next ?? Event.Empty;
            Select();
            Rewind();
            // An event already added up and shown again is taken back out of the sum, so that it fills
            // with the clock like any other (and is added again when it is left): otherwise, once every
            // kept event had been played, nothing would move while one plays.
            if (Definition.Accumulate && !current.IsEmpty && counted.Remove(current))
            {
                FillTo(count);
                TakeEventFromEarlier();
                Rewind();
            }
            Events = counted.Count + (current.IsEmpty ? 0 : 1);
            OnClock(clock);
        }

        private void AddEventToEarlier()
        {
            if (shown1 != null) earlier1.Add(event1);
            else if (shown2 != null) earlier2.Add(event2);
            else earlier3.Add(event3);
        }

        private void TakeEventFromEarlier()
        {
            if (shown1 != null) earlier1.Subtract(event1);
            else if (shown2 != null) earlier2.Subtract(event2);
            else earlier3.Subtract(event3);
        }

        public void OnClock(double timeNs)
        {
            foreach (LiveHistogram part in parts) part.OnClock(timeNs);
            clock = timeNs;
            if (!Definition.FillWithClock)
            {
                if (filled < count) FillTo(count);
                Publish();
                return;
            }
            // How many of the selected items the clock has reached: they are in time order.
            int low = 0, high = count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (times[middle] <= clock) low = middle + 1;
                else high = middle;
            }
            // At the event's end everything selected is in, whatever its own time: the clock runs over
            // what is drawn, and an item may be timed after the last of that (or before the first,
            // and is then in from the start).
            if (clock >= current.TimeMax) low = count;
            if (low < filled) Rewind(); // the clock went back: this event's part again from nothing
            FillTo(low);
            Publish();
        }

        /// <summary>The filter or a style changed: what is selected may have.</summary>
        public void OnStyleChanged()
        {
            foreach (LiveHistogram part in parts) part.OnStyleChanged();
            if (!Definition.FollowFilter) return;
            Select();
            Rewind();
            OnClock(clock);
        }

        public void Reset()
        {
            foreach (LiveHistogram part in parts) part.Reset();
            if (shown1 != null) earlier1.Reset();
            else if (shown2 != null) earlier2.Reset();
            else earlier3.Reset();
            counted.Clear();
            Events = current.IsEmpty ? 0 : 1;
            Rewind();
            OnClock(clock);
        }

        private void Rewind()
        {
            filled = 0;
            if (shown1 != null) event1.Reset();
            else if (shown2 != null) event2.Reset();
            else event3.Reset();
        }

        private void FillTo(int upTo)
        {
            for (; filled < upTo; filled++)
            {
                if (shown1 != null) event1.Fill(xs[filled], ws[filled]);
                else if (shown2 != null) event2.Fill(xs[filled], ys[filled], ws[filled]);
                else event3.Fill(xs[filled], ys[filled], zs[filled], ws[filled]);
            }
        }

        // What is shown: what earlier events added, and this one so far.
        private long published = -1;

        private void Publish()
        {
            long now = shown1 != null ? earlier1.Version + event1.Version : shown2 != null ? earlier2.Version + event2.Version : earlier3.Version + event3.Version;
            if (now == published) return;
            published = now;
            // The event shown is never in "earlier" while it is shown (see OnEvent).
            if (shown1 != null)
            {
                shown1.Reset();
                shown1.Add(earlier1);
                shown1.Add(event1);
            }
            else if (shown2 != null)
            {
                shown2.Reset();
                shown2.Add(earlier2);
                shown2.Add(event2);
            }
            else
            {
                shown3.Reset();
                shown3.Add(earlier3);
                shown3.Add(event3);
            }
        }

        // The current event's items that this plot is of, with their values, in time order.
        private void Select()
        {
            count = 0;
            if (Problem != null || current.IsEmpty) return;
            ItemTable table = current.Table(Definition.Kind);
            int n = table.Count;
            if (times.Length < n)
            {
                times = new double[n];
                xs = new double[n];
                ys = new double[n];
                zs = new double[n];
                ws = new double[n];
            }
            EventFilter filter = Definition.FollowFilter ? EventFilter.Current : null;
            if (filter != null && filter.IsOpen && string.IsNullOrEmpty(Definition.Stage)) filter = null;
            int collection = -1;
            if (!string.IsNullOrEmpty(Definition.Collection))
            {
                for (int c = 0; c < current.Collections.Count; c++)
                    if (current.Collections[c] == Definition.Collection) collection = c;
                if (collection < 0) return; // this event has nothing of that collection
            }
            // A plot of one stage is of that stage whichever stages are shown: the rest of the filter
            // (charge, kinds, ranges, collections) still applies, its stage switches do not — nor
            // does "the simulation takes over", which leaves out the generator's simulated primaries.
            bool oneStage = Definition.OneStage(out Stage only);
            // comparing stages: this plot itself holds all of those compared (its frame and range), the parts one each
            List<Stage> compared = Definition.ComparesStages ? Definition.Stages() : null;
            bool freeOfStages = oneStage || compared != null;
            bool g = false, sim = false, r = false, takesOver = false;
            if (freeOfStages && filter != null)
            {
                g = filter.Generator; sim = filter.Simulation; r = filter.Reconstruction; takesOver = filter.GeneratorOnlyWhereNotSimulated;
                filter.Generator = filter.Simulation = filter.Reconstruction = true;
                filter.GeneratorOnlyWhereNotSimulated = false;
            }
            try
            {
                for (int i = 0; i < n; i++)
                {
                    if (collection >= 0 && table.Collection[i] != collection) continue;
                    if (oneStage && table.Stage[i] != only) continue;
                    if (compared != null && !compared.Contains(table.Stage[i])) continue;
                    if (filter != null && !Passes(filter, i)) continue;
                    if (selection != null && !selection.Passes(current, i)) continue;
                    times[count] = TimeOf(i);
                    xs[count] = x.Evaluate(current, i);
                    ys[count] = y != null ? y.Evaluate(current, i) : 0;
                    zs[count] = z != null ? z.Evaluate(current, i) : 0;
                    ws[count] = weight != null ? weight.Evaluate(current, i) : 1;
                    count++;
                }
            }
            finally
            {
                if (freeOfStages && filter != null)
                {
                    filter.Generator = g; filter.Simulation = sim; filter.Reconstruction = r; filter.GeneratorOnlyWhereNotSimulated = takesOver;
                }
            }
            // By time, keeping the file's order among equals: the same fill order every time.
            var order = new int[count];
            for (int i = 0; i < count; i++) order[i] = i;
            double[] byTime = times;
            Array.Sort(order, 0, count, Comparer<int>.Create((a, b) =>
            {
                int compared = byTime[a].CompareTo(byTime[b]);
                return compared != 0 ? compared : a.CompareTo(b);
            }));
            Reorder(ref times, order);
            Reorder(ref xs, order);
            Reorder(ref ys, order);
            Reorder(ref zs, order);
            Reorder(ref ws, order);
        }

        private void Reorder(ref double[] values, int[] order)
        {
            var sorted = new double[values.Length];
            for (int i = 0; i < count; i++) sorted[i] = values[order[i]];
            values = sorted;
        }

        private bool Passes(EventFilter filter, int index)
        {
            switch (Definition.Kind)
            {
                case ItemKind.Particle: return filter.PassesParticle(current, index);
                case ItemKind.Track: return filter.PassesTrack(current, index);
                case ItemKind.Hit: return filter.PassesHit(current, index);
                case ItemKind.Cluster: return filter.PassesCluster(current, index);
                case ItemKind.TrackPoint:
                    return filter.Passes(current, current.TrackPoints.Owner[index], current.TrackPoints.Stage[index]);
                default: return filter.Passes(current.Table(Definition.Kind).Stage[index]);
            }
        }

        // When an item happens. What has no time of its own is there from the event's beginning.
        private double TimeOf(int index)
        {
            switch (Definition.Kind)
            {
                case ItemKind.Particle: return current.Particles.Time[index];
                case ItemKind.Hit: return current.Hits.Time[index];
                case ItemKind.TrackPoint: return current.TrackPoints.Time[index];
                case ItemKind.Cluster: return current.Clusters.Time[index];
                default: return current.TimeMin;
            }
        }

        /// <summary>The values and weights of every selected item of the current event, in fill order: what ROOT is handed to book the same histogram.</summary>
        public void Selection(out double[] valuesX, out double[] valuesY, out double[] weights) => Selection(out valuesX, out valuesY, out _, out weights);

        public void Selection(out double[] valuesX, out double[] valuesY, out double[] valuesZ, out double[] weights)
        {
            valuesX = new double[count];
            valuesY = new double[count];
            valuesZ = new double[count];
            weights = new double[count];
            Array.Copy(xs, valuesX, count);
            Array.Copy(ys, valuesY, count);
            Array.Copy(zs, valuesZ, count);
            Array.Copy(ws, weights, count);
        }
    }
}
