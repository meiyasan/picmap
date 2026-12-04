using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    // THE PHYSICS CONTRACT
    //
    // This file is the one place that says what an event is. Everything that produces events (the
    // particle gun, a ROOT file read through the bridge, an injected event) builds an Event; and
    // everything that shows one (track and hit layers, live histograms, the legend, the inspector)
    // is an IEventSink that reads an Event. Sources and sinks never know about each other, and
    // sinks never read a file or another sink.
    //
    // Units, everywhere in this assembly: centimetres, GeV, tesla, nanoseconds, charge in units of
    // the proton charge. Frame: the detector's own, right-handed, as in the geometry file.
    //
    // The record is columns, not objects: one array per field, per kind of item. A calorimeter
    // shower is 10^5 hits; a histogram wants one field of all of them, a mesh builder wants
    // positions and times. Neither wants 10^5 heap objects.
    //
    // The columns are managed arrays rather than NativeArrays. A native array must be disposed by
    // exactly one owner, and an event is shared by every sink and outlives domain reloads in the
    // editor only by accident; leaked native memory there is reported on every reload. Burst jobs
    // that want native memory copy the columns they need, which at these sizes costs microseconds.

    /// <summary>Which step of the chain an item comes from. Sinks filter and style on this.</summary>
    public enum Stage : byte
    {
        /// <summary>The theory: particles as generated, before any detector.</summary>
        Generator = 0,

        /// <summary>After Geant4: every particle it produced and what the detector scored.</summary>
        Simulation = 1,

        /// <summary>What the reconstruction concluded from the scored hits.</summary>
        Reconstruction = 2,
    }

    public enum ItemKind : byte
    {
        Particle = 0,
        TrackPoint = 1,
        Hit = 2,
        Cluster = 3,
        Track = 4,
        Link = 5,
    }

    public enum ParticleStatus : byte
    {
        Unknown = 0,

        /// <summary>A final-state particle from the generator: what enters the detector.</summary>
        Primary = 1,

        /// <summary>Created during simulation (a shower particle, a decay product, a delta ray).</summary>
        Secondary = 2,

        /// <summary>A generator-level particle that is not final state (documentation, decayed).</summary>
        Intermediate = 3,
    }

    /// <summary>A reference to one item of one kind in an event.</summary>
    public readonly struct ItemRef : IEquatable<ItemRef>
    {
        public readonly ItemKind Kind;
        public readonly int Index;

        public ItemRef(ItemKind kind, int index)
        {
            Kind = kind;
            Index = index;
        }

        public static readonly ItemRef None = new ItemRef(ItemKind.Particle, -1);
        public bool IsValid => Index >= 0;

        public bool Equals(ItemRef other) => Kind == other.Kind && Index == other.Index;
        public override bool Equals(object obj) => obj is ItemRef other && Equals(other);
        public override int GetHashCode() => ((int)Kind << 28) ^ Index;
        public override string ToString() => IsValid ? $"{Kind}[{Index}]" : "none";
    }

    // ---- rows: how items are handed to the builder, and read back one at a time ---------------

    public struct Particle
    {
        public Stage Stage;
        public string Collection;
        public long Id;
        public int Pdg;
        /// <summary>In units of the proton charge.</summary>
        public double Charge;
        /// <summary>GeV.</summary>
        public double Mass;
        public ParticleStatus Status;
        /// <summary>Production point, cm.</summary>
        public Vec3 Vertex;
        /// <summary>Momentum at the vertex, GeV.</summary>
        public Vec3 Momentum;
        /// <summary>Production time, ns.</summary>
        public double Time;
        /// <summary>Where it stopped, decayed or left the world. Only meaningful if <see cref="HasEndpoint"/>.</summary>
        public Vec3 Endpoint;
        public bool HasEndpoint;
        /// <summary>Index of the parent particle in the same event, or -1.</summary>
        public int Parent;
    }

    public struct TrackPoint
    {
        public Stage Stage;
        public string Collection;
        public long Id;
        public Vec3 Position;
        /// <summary>Only meaningful if <see cref="HasMomentum"/>.</summary>
        public Vec3 Momentum;
        public bool HasMomentum;
        public double Time;
        /// <summary>Distance along the trajectory from its first point, cm.</summary>
        public double PathLength;
        /// <summary>The particle (simulation) or track (reconstruction) this point belongs to.</summary>
        public ItemRef Owner;
    }

    public struct Hit
    {
        public Stage Stage;
        public string Collection;
        public long Id;
        public Vec3 Position;
        /// <summary>Energy deposit, GeV.</summary>
        public double Energy;
        public double Time;
        /// <summary>The detector's own cell identifier, as stored in the file.</summary>
        public ulong CellId;
        /// <summary>The particle that made the hit, or -1 if unknown.</summary>
        public int Particle;
    }

    public struct Cluster
    {
        public Stage Stage;
        public string Collection;
        public long Id;
        public Vec3 Position;
        public double Energy;
        public double Time;
        /// <summary>Number of hits in the cluster.</summary>
        public int Size;
    }

    public struct Track
    {
        public Stage Stage;
        public string Collection;
        public long Id;
        /// <summary>Charge over momentum at the reference point, 1/GeV.</summary>
        public double QOverP;
        public double Theta;
        public double Phi;
        /// <summary>Transverse impact parameter, cm.</summary>
        public double D0;
        /// <summary>Longitudinal impact parameter, cm.</summary>
        public double Z0;
        public double Chi2;
        public int Ndf;
        /// <summary>First of this track's points in <see cref="Event.TrackPoints"/>, or -1.</summary>
        public int FirstPoint;
        public int PointCount;
    }

    /// <summary>An association between two items, typically truth to reconstruction.</summary>
    public struct Link
    {
        public Stage Stage;
        public string Collection;
        public long Id;
        public ItemRef From;
        public ItemRef To;
        public double Weight;
    }

    public struct EventHeader
    {
        public long Run;
        public long Number;
        /// <summary>Where the event came from: a file path, "gun", "injected", ...</summary>
        public string Source;
        /// <summary>Entry in the source file, or -1.</summary>
        public long Entry;
        /// <summary>Time taken as zero for the animation, ns.</summary>
        public double TimeOrigin;
        /// <summary>The physics process, as the generator or the file names it ("DIS, Q² > 10 GeV²", "J/ψ photoproduction"); empty if not known.</summary>
        public string Process;
        /// <summary>When the event was recorded or made, Unix seconds (UTC); 0 if not known.</summary>
        public long Timestamp;
    }

    // ---- tables: the immutable, columnar form ------------------------------------------------

    /// <summary>The columns every kind of item has.</summary>
    public abstract class ItemTable
    {
        private protected Stage[] stage = Array.Empty<Stage>();
        private protected int[] collection = Array.Empty<int>();
        private protected long[] id = Array.Empty<long>();

        public int Count => stage.Length;
        public abstract ItemKind Kind { get; }
        public ReadOnlySpan<Stage> Stage => stage;
        /// <summary>Index into <see cref="Event.Collections"/>.</summary>
        public ReadOnlySpan<int> Collection => collection;
        public ReadOnlySpan<long> Id => id;

        private protected void Allocate(int count)
        {
            stage = new Stage[count];
            collection = new int[count];
            id = new long[count];
        }
    }

    public sealed class ParticleTable : ItemTable
    {
        private int[] pdg = Array.Empty<int>();
        private double[] charge = Array.Empty<double>();
        private double[] mass = Array.Empty<double>();
        private ParticleStatus[] status = Array.Empty<ParticleStatus>();
        private Vec3[] vertex = Array.Empty<Vec3>();
        private Vec3[] momentum = Array.Empty<Vec3>();
        private double[] time = Array.Empty<double>();
        private Vec3[] endpoint = Array.Empty<Vec3>();
        private bool[] hasEndpoint = Array.Empty<bool>();
        private int[] parent = Array.Empty<int>();

        public override ItemKind Kind => ItemKind.Particle;
        public ReadOnlySpan<int> Pdg => pdg;
        public ReadOnlySpan<double> Charge => charge;
        public ReadOnlySpan<double> Mass => mass;
        public ReadOnlySpan<ParticleStatus> Status => status;
        public ReadOnlySpan<Vec3> Vertex => vertex;
        public ReadOnlySpan<Vec3> Momentum => momentum;
        public ReadOnlySpan<double> Time => time;
        public ReadOnlySpan<Vec3> Endpoint => endpoint;
        public ReadOnlySpan<bool> HasEndpoint => hasEndpoint;
        public ReadOnlySpan<int> Parent => parent;

        internal static ParticleTable From(List<Particle> rows, CollectionNames names)
        {
            var t = new ParticleTable();
            int n = rows.Count;
            t.Allocate(n);
            t.pdg = new int[n];
            t.charge = new double[n];
            t.mass = new double[n];
            t.status = new ParticleStatus[n];
            t.vertex = new Vec3[n];
            t.momentum = new Vec3[n];
            t.time = new double[n];
            t.endpoint = new Vec3[n];
            t.hasEndpoint = new bool[n];
            t.parent = new int[n];
            for (int i = 0; i < n; i++)
            {
                Particle r = rows[i];
                t.stage[i] = r.Stage;
                t.collection[i] = names.Intern(r.Collection);
                t.id[i] = r.Id;
                t.pdg[i] = r.Pdg;
                t.charge[i] = r.Charge;
                t.mass[i] = r.Mass;
                t.status[i] = r.Status;
                t.vertex[i] = r.Vertex;
                t.momentum[i] = r.Momentum;
                t.time[i] = r.Time;
                t.endpoint[i] = r.Endpoint;
                t.hasEndpoint[i] = r.HasEndpoint;
                t.parent[i] = r.Parent;
            }
            return t;
        }
    }

    public sealed class TrackPointTable : ItemTable
    {
        private Vec3[] position = Array.Empty<Vec3>();
        private Vec3[] momentum = Array.Empty<Vec3>();
        private bool[] hasMomentum = Array.Empty<bool>();
        private double[] time = Array.Empty<double>();
        private double[] pathLength = Array.Empty<double>();
        private ItemRef[] owner = Array.Empty<ItemRef>();

        public override ItemKind Kind => ItemKind.TrackPoint;
        public ReadOnlySpan<Vec3> Position => position;
        public ReadOnlySpan<Vec3> Momentum => momentum;
        public ReadOnlySpan<bool> HasMomentum => hasMomentum;
        public ReadOnlySpan<double> Time => time;
        public ReadOnlySpan<double> PathLength => pathLength;
        public ReadOnlySpan<ItemRef> Owner => owner;

        internal static TrackPointTable From(List<TrackPoint> rows, CollectionNames names)
        {
            var t = new TrackPointTable();
            int n = rows.Count;
            t.Allocate(n);
            t.position = new Vec3[n];
            t.momentum = new Vec3[n];
            t.hasMomentum = new bool[n];
            t.time = new double[n];
            t.pathLength = new double[n];
            t.owner = new ItemRef[n];
            for (int i = 0; i < n; i++)
            {
                TrackPoint r = rows[i];
                t.stage[i] = r.Stage;
                t.collection[i] = names.Intern(r.Collection);
                t.id[i] = r.Id;
                t.position[i] = r.Position;
                t.momentum[i] = r.Momentum;
                t.hasMomentum[i] = r.HasMomentum;
                t.time[i] = r.Time;
                t.pathLength[i] = r.PathLength;
                t.owner[i] = r.Owner;
            }
            return t;
        }
    }

    public sealed class HitTable : ItemTable
    {
        private Vec3[] position = Array.Empty<Vec3>();
        private double[] energy = Array.Empty<double>();
        private double[] time = Array.Empty<double>();
        private ulong[] cellId = Array.Empty<ulong>();
        private int[] particle = Array.Empty<int>();

        public override ItemKind Kind => ItemKind.Hit;
        public ReadOnlySpan<Vec3> Position => position;
        public ReadOnlySpan<double> Energy => energy;
        public ReadOnlySpan<double> Time => time;
        public ReadOnlySpan<ulong> CellId => cellId;
        public ReadOnlySpan<int> Particle => particle;

        internal static HitTable From(List<Hit> rows, CollectionNames names)
        {
            var t = new HitTable();
            int n = rows.Count;
            t.Allocate(n);
            t.position = new Vec3[n];
            t.energy = new double[n];
            t.time = new double[n];
            t.cellId = new ulong[n];
            t.particle = new int[n];
            for (int i = 0; i < n; i++)
            {
                Hit r = rows[i];
                t.stage[i] = r.Stage;
                t.collection[i] = names.Intern(r.Collection);
                t.id[i] = r.Id;
                t.position[i] = r.Position;
                t.energy[i] = r.Energy;
                t.time[i] = r.Time;
                t.cellId[i] = r.CellId;
                t.particle[i] = r.Particle;
            }
            return t;
        }
    }

    public sealed class ClusterTable : ItemTable
    {
        private Vec3[] position = Array.Empty<Vec3>();
        private double[] energy = Array.Empty<double>();
        private double[] time = Array.Empty<double>();
        private int[] size = Array.Empty<int>();

        public override ItemKind Kind => ItemKind.Cluster;
        public ReadOnlySpan<Vec3> Position => position;
        public ReadOnlySpan<double> Energy => energy;
        public ReadOnlySpan<double> Time => time;
        public ReadOnlySpan<int> Size => size;

        internal static ClusterTable From(List<Cluster> rows, CollectionNames names)
        {
            var t = new ClusterTable();
            int n = rows.Count;
            t.Allocate(n);
            t.position = new Vec3[n];
            t.energy = new double[n];
            t.time = new double[n];
            t.size = new int[n];
            for (int i = 0; i < n; i++)
            {
                Cluster r = rows[i];
                t.stage[i] = r.Stage;
                t.collection[i] = names.Intern(r.Collection);
                t.id[i] = r.Id;
                t.position[i] = r.Position;
                t.energy[i] = r.Energy;
                t.time[i] = r.Time;
                t.size[i] = r.Size;
            }
            return t;
        }
    }

    public sealed class TrackTable : ItemTable
    {
        private double[] qOverP = Array.Empty<double>();
        private double[] theta = Array.Empty<double>();
        private double[] phi = Array.Empty<double>();
        private double[] d0 = Array.Empty<double>();
        private double[] z0 = Array.Empty<double>();
        private double[] chi2 = Array.Empty<double>();
        private int[] ndf = Array.Empty<int>();
        private int[] firstPoint = Array.Empty<int>();
        private int[] pointCount = Array.Empty<int>();

        public override ItemKind Kind => ItemKind.Track;
        public ReadOnlySpan<double> QOverP => qOverP;
        public ReadOnlySpan<double> Theta => theta;
        public ReadOnlySpan<double> Phi => phi;
        public ReadOnlySpan<double> D0 => d0;
        public ReadOnlySpan<double> Z0 => z0;
        public ReadOnlySpan<double> Chi2 => chi2;
        public ReadOnlySpan<int> Ndf => ndf;
        public ReadOnlySpan<int> FirstPoint => firstPoint;
        public ReadOnlySpan<int> PointCount => pointCount;

        internal static TrackTable From(List<Track> rows, CollectionNames names)
        {
            var t = new TrackTable();
            int n = rows.Count;
            t.Allocate(n);
            t.qOverP = new double[n];
            t.theta = new double[n];
            t.phi = new double[n];
            t.d0 = new double[n];
            t.z0 = new double[n];
            t.chi2 = new double[n];
            t.ndf = new int[n];
            t.firstPoint = new int[n];
            t.pointCount = new int[n];
            for (int i = 0; i < n; i++)
            {
                Track r = rows[i];
                t.stage[i] = r.Stage;
                t.collection[i] = names.Intern(r.Collection);
                t.id[i] = r.Id;
                t.qOverP[i] = r.QOverP;
                t.theta[i] = r.Theta;
                t.phi[i] = r.Phi;
                t.d0[i] = r.D0;
                t.z0[i] = r.Z0;
                t.chi2[i] = r.Chi2;
                t.ndf[i] = r.Ndf;
                t.firstPoint[i] = r.FirstPoint;
                t.pointCount[i] = r.PointCount;
            }
            return t;
        }
    }

    public sealed class LinkTable : ItemTable
    {
        private ItemRef[] from = Array.Empty<ItemRef>();
        private ItemRef[] to = Array.Empty<ItemRef>();
        private double[] weight = Array.Empty<double>();

        public override ItemKind Kind => ItemKind.Link;
        public ReadOnlySpan<ItemRef> From => from;
        public ReadOnlySpan<ItemRef> To => to;
        public ReadOnlySpan<double> Weight => weight;

        internal static LinkTable FromRows(List<Link> rows, CollectionNames names)
        {
            var t = new LinkTable();
            int n = rows.Count;
            t.Allocate(n);
            t.from = new ItemRef[n];
            t.to = new ItemRef[n];
            t.weight = new double[n];
            for (int i = 0; i < n; i++)
            {
                Link r = rows[i];
                t.stage[i] = r.Stage;
                t.collection[i] = names.Intern(r.Collection);
                t.id[i] = r.Id;
                t.from[i] = r.From;
                t.to[i] = r.To;
                t.weight[i] = r.Weight;
            }
            return t;
        }
    }

    /// <summary>Collection names as they appear in the source, stored once and referred to by index.</summary>
    internal sealed class CollectionNames
    {
        private readonly List<string> names = new List<string>();
        private readonly Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.Ordinal);

        public int Intern(string name)
        {
            name ??= string.Empty;
            if (!index.TryGetValue(name, out int i))
            {
                i = names.Count;
                names.Add(name);
                index.Add(name, i);
            }
            return i;
        }

        public string[] ToArray() => names.ToArray();
    }

    // ---- the event ---------------------------------------------------------------------------

    /// <summary>
    /// One event, immutable once built. Shared by every sink; nothing may change it.
    /// Build one with <see cref="EventBuilder"/>.
    /// </summary>
    public sealed class Event
    {
        /// <summary>The event with nothing in it. Sinks are handed this instead of null.</summary>
        public static readonly Event Empty = new EventBuilder().Build();

        public EventHeader Header { get; }
        public ParticleTable Particles { get; }
        public TrackPointTable TrackPoints { get; }
        public HitTable Hits { get; }
        public ClusterTable Clusters { get; }
        public TrackTable Tracks { get; }
        public LinkTable Links { get; }

        /// <summary>Names of the collections items came from; items refer to them by index.</summary>
        public IReadOnlyList<string> Collections { get; }

        /// <summary>
        /// Earliest and latest time of anything drawn in the event, ns: its track points, hits and
        /// clusters — the clock runs over these. Particles count only when there is nothing else (a
        /// frame's tens of thousands of generator particles that are never drawn, at t = 0, would
        /// otherwise start the clock 719 ns before the first track and show nothing for a third of
        /// the play). Both zero if the event is empty.
        ///
        /// The latest is where the event's activity ends, not its very last item: when a few
        /// stragglers (fewer than one item in two hundred) come so late that waiting for them would
        /// more than double the clock's run — a handful of reconstructed hits microseconds after
        /// everything else — the clock ends before them, and they are shown with the event whole, at
        /// its end. <see cref="TimeLast"/> is the very last item's time.
        /// </summary>
        public double TimeMin => windowed ? windowMin : activityMin;
        public double TimeMax => windowed ? windowMax : activityMax;
        /// <summary>The time of the very last item, ns: <see cref="TimeMax"/>, or later when stragglers or a time window left some out of the clock's run.</summary>
        public double TimeLast { get; }
        /// <summary>The time of the very first item, ns: <see cref="TimeMin"/>, or earlier when a time window holds the clock.</summary>
        public double TimeFirst => activityMin;

        private readonly double activityMin, activityMax;
        private bool windowed;
        private double windowMin, windowMax;

        /// <summary>
        /// Holds the clock's run to a window of time (the filter's, about the impact): what is shown
        /// is the filter's business; this is only how long the play takes. Nothing of the event's
        /// data changes. A window that holds none of the event is not taken.
        /// </summary>
        public void HoldClock(double from, double to)
        {
            double low = Math.Max(from, activityMin), high = Math.Min(to, TimeLast);
            windowed = high > low;
            windowMin = low;
            windowMax = high;
        }

        /// <summary>The clock runs over the whole event again.</summary>
        public void FreeClock() => windowed = false;

        public bool IsEmpty => ItemCount == 0;
        public int ItemCount => Particles.Count + TrackPoints.Count + Hits.Count + Clusters.Count + Tracks.Count + Links.Count;

        internal Event(EventHeader header, ParticleTable particles, TrackPointTable trackPoints, HitTable hits,
            ClusterTable clusters, TrackTable tracks, LinkTable links, string[] collections)
        {
            Header = header;
            Particles = particles;
            TrackPoints = trackPoints;
            Hits = hits;
            Clusters = clusters;
            Tracks = tracks;
            Links = links;
            Collections = collections;

            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            Extend(trackPoints.Time, ref min, ref max);
            Extend(hits.Time, ref min, ref max);
            Extend(clusters.Time, ref min, ref max);
            if (!(min <= max)) Extend(particles.Time, ref min, ref max);
            activityMin = min <= max ? min : 0;
            TimeLast = min <= max ? max : 0;
            activityMax = ActivityEnd(activityMin, TimeLast, trackPoints.Time, hits.Time, clusters.Time);
        }

        // Where the clock ends: at the last item, unless the last half percent of the items alone
        // would more than double its run; then where the other 99.5 % have all appeared.
        private static double ActivityEnd(double min, double last, ReadOnlySpan<double> points, ReadOnlySpan<double> hits, ReadOnlySpan<double> clusters)
        {
            int n = points.Length + hits.Length + clusters.Length;
            if (n < 400 || !(last > min)) return last;
            var times = new double[n];
            int k = 0;
            foreach (double t in points) if (!double.IsNaN(t)) times[k++] = t;
            foreach (double t in hits) if (!double.IsNaN(t)) times[k++] = t;
            foreach (double t in clusters) if (!double.IsNaN(t)) times[k++] = t;
            if (k < 400) return last;
            Array.Sort(times, 0, k);
            double most = times[(int)(0.995 * (k - 1))];
            return most > min && last - min > 2 * (most - min) ? most : last;
        }

        public ItemTable Table(ItemKind kind)
        {
            switch (kind)
            {
                case ItemKind.Particle: return Particles;
                case ItemKind.TrackPoint: return TrackPoints;
                case ItemKind.Hit: return Hits;
                case ItemKind.Cluster: return Clusters;
                case ItemKind.Track: return Tracks;
                case ItemKind.Link: return Links;
                default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }
        }

        public int Count(ItemKind kind) => Table(kind).Count;

        /// <summary>Number of items of a kind at a stage.</summary>
        public int Count(ItemKind kind, Stage stage)
        {
            int n = 0;
            foreach (Stage s in Table(kind).Stage)
                if (s == stage) n++;
            return n;
        }

        public string CollectionName(ItemKind kind, int index) => Collections[Table(kind).Collection[index]];

        private static void Extend(ReadOnlySpan<double> times, ref double min, ref double max)
        {
            foreach (double t in times)
            {
                if (double.IsNaN(t)) continue;
                if (t < min) min = t;
                if (t > max) max = t;
            }
        }
    }

    /// <summary>
    /// Collects items and turns them into an immutable <see cref="Event"/>. Each Add returns the
    /// item's index, which is what parents, owners and links refer to.
    /// </summary>
    public sealed class EventBuilder
    {
        private readonly List<Particle> particles = new List<Particle>();
        private readonly List<TrackPoint> trackPoints = new List<TrackPoint>();
        private readonly List<Hit> hits = new List<Hit>();
        private readonly List<Cluster> clusters = new List<Cluster>();
        private readonly List<Track> tracks = new List<Track>();
        private readonly List<Link> links = new List<Link>();

        public EventHeader Header = new EventHeader { Entry = -1, Source = string.Empty };

        public int Add(in Particle particle) { particles.Add(particle); return particles.Count - 1; }
        public int Add(in TrackPoint point) { trackPoints.Add(point); return trackPoints.Count - 1; }
        public int Add(in Hit hit) { hits.Add(hit); return hits.Count - 1; }
        public int Add(in Cluster cluster) { clusters.Add(cluster); return clusters.Count - 1; }
        public int Add(in Track track) { tracks.Add(track); return tracks.Count - 1; }
        public int Add(in Link link) { links.Add(link); return links.Count - 1; }

        public Event Build()
        {
            var names = new CollectionNames();
            var p = ParticleTable.From(particles, names);
            var tp = TrackPointTable.From(trackPoints, names);
            var h = HitTable.From(hits, names);
            var c = ClusterTable.From(clusters, names);
            var t = TrackTable.From(tracks, names);
            var l = LinkTable.FromRows(links, names);
            return new Event(Header, p, tp, h, c, t, l, names.ToArray());
        }
    }

    // ---- the interfaces ----------------------------------------------------------------------

    /// <summary>Something that produces events. It hands them to the <see cref="EventQueue"/>.</summary>
    public interface IEventSource
    {
        string Name { get; }

        /// <summary>Raised on the main thread when an event is ready to be shown.</summary>
        event Action<Event> EventReady;
    }

    /// <summary>
    /// Something that shows an event: a track layer, a histogram, a legend. All calls arrive on
    /// the main thread, from the <see cref="EventQueue"/> only.
    /// </summary>
    public interface IEventSink
    {
        /// <summary>A new event replaces the current one. Never null; may be <see cref="Event.Empty"/>.</summary>
        void OnEvent(Event current);

        /// <summary>
        /// Animation time moved, in ns. It may go backwards: the user can scrub. A sink must give
        /// the same result for a time however it was reached.
        /// </summary>
        void OnClock(double timeNs);

        /// <summary>How things are drawn changed (style table, stage switches); the data did not.</summary>
        void OnStyleChanged();
    }

    /// <summary>A sink that can keep adding up over many events, as a histogram does.</summary>
    public interface IEventAccumulator : IEventSink
    {
        /// <summary>If false, each new event starts from nothing.</summary>
        bool Accumulate { get; set; }

        /// <summary>Forget everything accumulated so far.</summary>
        void Reset();
    }
}
