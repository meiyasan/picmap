using System;
using System.Collections.Generic;
using RootView.Physics;

namespace RootView.Plots
{
    /// <summary>What a spider plot is of: which items, and the quantities that are its axes.</summary>
    [Serializable]
    public sealed class SpiderDef
    {
        public string Name = "spider";
        /// <summary>Which plot this is, whatever its name: what a window of its own finds it again by.</summary>
        public string Id = string.Empty;
        public ItemKind Kind = ItemKind.Particle;
        /// <summary>The <see cref="Quantity"/> names, one for each axis, in order round the plot. Three at least.</summary>
        public List<string> Quantities = new List<string>();
        public string Selection = string.Empty;
        public bool FollowFilter = true;
        public bool FillWithClock = true;
    }

    /// <summary>
    /// Several quantities of the same items at once, as ROOT's spider plot shows them
    /// (TTree::Draw with the "spider" option): one axis for each quantity, spread round a centre,
    /// each running from the smallest to the largest value among the items; every item is a closed
    /// line through its value on each axis, and the average of them all is another. What sets an
    /// item apart — a soft particle at large angle among hard forward ones — is seen in one look.
    ///
    /// It follows the event queue like a histogram: the items of the event shown, in the order of
    /// their times, as far as the clock has reached.
    /// </summary>
    public sealed class SpiderPlot : IEventSink
    {
        public SpiderDef Definition { get; }
        public string Problem { get; private set; }
        public IReadOnlyList<Quantity> Axes => axes;
        /// <summary>The smallest and largest value on each axis among the selected items of the event shown.</summary>
        public double[] Low { get; private set; } = Array.Empty<double>();
        public double[] High { get; private set; } = Array.Empty<double>();
        /// <summary>The average on each axis of the items reached so far.</summary>
        public double[] Mean { get; private set; } = Array.Empty<double>();
        public int Selected { get; private set; }
        public int Filled { get; private set; }
        public long Version { get; private set; }

        private readonly Quantity[] axes;
        private readonly Expression selection;
        private double[][] values = Array.Empty<double[]>();
        private int[] items = Array.Empty<int>();
        private double[] times = Array.Empty<double>();
        private Event current = Event.Empty;
        private double clock;
        private bool registered;

        public SpiderPlot(SpiderDef definition)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            var found = new List<Quantity>();
            foreach (string name in definition.Quantities)
            {
                if (Quantities.TryGet(definition.Kind, name, out Quantity quantity)) found.Add(quantity);
                else Problem = $"A {definition.Kind} has no quantity '{name}'";
            }
            axes = found.ToArray();
            if (Problem == null && axes.Length < 3) Problem = "A spider plot needs three quantities at least";
            if (!string.IsNullOrWhiteSpace(definition.Selection) && !Expression.TryCompile(definition.Selection, definition.Kind, out selection, out string error)) Problem = "Selection: " + error;
        }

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

        /// <summary>The values of one of the selected items (0 to <see cref="Selected"/> - 1, in time order), one for each axis.</summary>
        public double[] Values(int which) => values[which];
        /// <summary>Which item of the event's table that is.</summary>
        public int Item(int which) => items[which];

        /// <summary>Where a value falls along an axis, 0 at its smallest to 1 at its largest.</summary>
        public double Along(int axis, double value)
        {
            double span = High[axis] - Low[axis];
            return span > 0 ? Math.Min(1, Math.Max(0, (value - Low[axis]) / span)) : 0.5;
        }

        public void OnEvent(Event next)
        {
            current = next ?? Event.Empty;
            Select();
            OnClock(clock);
        }

        public void OnClock(double timeNs)
        {
            clock = timeNs;
            int reached = Selected;
            if (Definition.FillWithClock)
            {
                int low = 0, high = Selected;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (times[middle] <= clock) low = middle + 1;
                    else high = middle;
                }
                reached = low;
            }
            if (reached == Filled && Mean.Length == axes.Length) return;
            Filled = reached;
            var mean = new double[axes.Length];
            for (int i = 0; i < Filled; i++)
                for (int a = 0; a < axes.Length; a++) mean[a] += values[i][a];
            if (Filled > 0)
                for (int a = 0; a < axes.Length; a++) mean[a] /= Filled;
            Mean = mean;
            Version++;
        }

        public void OnStyleChanged()
        {
            if (!Definition.FollowFilter) return;
            Select();
            OnClock(clock);
        }

        private void Select()
        {
            Selected = Filled = 0;
            Mean = Array.Empty<double>();
            Version++;
            if (Problem != null || current.IsEmpty) return;
            ItemTable table = current.Table(Definition.Kind);
            EventFilter filter = Definition.FollowFilter ? EventFilter.Current : null;
            if (filter != null && filter.IsOpen) filter = null;
            var chosen = new List<int>();
            for (int i = 0; i < table.Count; i++)
            {
                if (filter != null && !Passes(filter, i)) continue;
                if (selection != null && !selection.Passes(current, i)) continue;
                chosen.Add(i);
            }
            var when = new double[chosen.Count];
            for (int k = 0; k < chosen.Count; k++) when[k] = TimeOf(chosen[k]);
            int[] order = chosen.ToArray();
            Array.Sort(when, order);
            items = order;
            times = when;
            values = new double[order.Length][];
            var low = new double[axes.Length];
            var high = new double[axes.Length];
            for (int a = 0; a < axes.Length; a++)
            {
                low[a] = double.PositiveInfinity;
                high[a] = double.NegativeInfinity;
            }
            for (int k = 0; k < order.Length; k++)
            {
                var row = new double[axes.Length];
                for (int a = 0; a < axes.Length; a++)
                {
                    double value = axes[a].Evaluate(current, order[k]);
                    row[a] = value;
                    if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                    if (value < low[a]) low[a] = value;
                    if (value > high[a]) high[a] = value;
                }
                values[k] = row;
            }
            for (int a = 0; a < axes.Length; a++)
                if (low[a] > high[a]) low[a] = high[a] = 0;
            Low = low;
            High = high;
            Selected = order.Length;
        }

        private bool Passes(EventFilter filter, int index)
        {
            switch (Definition.Kind)
            {
                case ItemKind.Particle: return filter.PassesParticle(current, index);
                case ItemKind.Track: return filter.PassesTrack(current, index);
                case ItemKind.Hit: return filter.PassesHit(current, index);
                case ItemKind.Cluster: return filter.PassesCluster(current, index);
                default: return filter.Passes(current.Table(Definition.Kind).Stage[index]);
            }
        }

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
    }
}
