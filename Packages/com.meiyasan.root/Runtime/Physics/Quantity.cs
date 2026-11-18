using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>
    /// A named number that can be read off an item: transverse momentum of a particle, energy of a
    /// hit, the radius at which a cluster sits.
    ///
    /// Quantities are the only way a value leaves the event record. A histogram axis, a
    /// colour-by-momentum style rule, a "pT above 200 MeV" filter and the inspector's read-out all
    /// name a quantity, so "pT" means one thing everywhere and is computed in one place.
    ///
    /// A quantity may also carry <see cref="RootExpression"/>: the same value written as an
    /// expression over a ROOT file's columns. That is what lets a live histogram be booked again in
    /// ROOT itself, through RDataFrame, and compared bin for bin. The expression depends on the
    /// event data model, so it is supplied by the schema that maps a file, not here.
    /// </summary>
    public sealed class Quantity
    {
        public delegate double Evaluator(Event source, int index);

        private readonly Evaluator evaluate;

        public Quantity(ItemKind kind, string name, string unit, string title, Evaluator evaluate)
        {
            Kind = kind;
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Unit = unit ?? string.Empty;
            Title = title ?? name;
            this.evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
        }

        /// <summary>The kind of item this is read from.</summary>
        public ItemKind Kind { get; }

        /// <summary>What it is called in expressions and panels: "pT", "eta", "edep".</summary>
        public string Name { get; }

        /// <summary>"GeV", "cm", "ns", "rad", or empty for a pure number.</summary>
        public string Unit { get; }

        /// <summary>Axis title, ROOT style: "p_{T}".</summary>
        public string Title { get; }

        /// <summary>
        /// The same value over a ROOT file's columns, with <c>{c}</c> standing for the collection
        /// name, or null if no schema has provided one.
        /// </summary>
        public string RootExpression { get; set; }

        public double Evaluate(Event source, int index) => evaluate(source, index);

        /// <summary>Axis label with its unit, as ROOT would write it: "p_{T} [GeV]".</summary>
        public string AxisLabel => Unit.Length == 0 ? Title : $"{Title} [{Unit}]";

        public override string ToString() => $"{Kind}.{Name}";
    }

    /// <summary>
    /// The quantities known by name. The built-in ones follow from the record itself; more can be
    /// registered by anything that has a new number to offer.
    /// </summary>
    public static class Quantities
    {
        private static readonly Dictionary<(ItemKind, string), Quantity> byName =
            new Dictionary<(ItemKind, string), Quantity>();
        private static readonly List<Quantity> all = new List<Quantity>();

        static Quantities() => RegisterBuiltIns();

        public static IReadOnlyList<Quantity> All => all;

        /// <summary>Adds a quantity, replacing any of the same kind and name.</summary>
        public static Quantity Register(Quantity quantity)
        {
            var key = (quantity.Kind, quantity.Name);
            if (byName.TryGetValue(key, out Quantity old)) all.Remove(old);
            byName[key] = quantity;
            all.Add(quantity);
            return quantity;
        }

        public static bool TryGet(ItemKind kind, string name, out Quantity quantity) =>
            byName.TryGetValue((kind, name), out quantity);

        public static Quantity Get(ItemKind kind, string name)
        {
            if (TryGet(kind, name, out Quantity quantity)) return quantity;
            throw new KeyNotFoundException($"No quantity '{name}' is defined for {kind} items.");
        }

        public static IEnumerable<Quantity> For(ItemKind kind)
        {
            foreach (Quantity q in all)
                if (q.Kind == kind) yield return q;
        }

        private static void Add(ItemKind kind, string name, string unit, string title, Quantity.Evaluator evaluate) =>
            Register(new Quantity(kind, name, unit, title, evaluate));

        private static void RegisterBuiltIns()
        {
            const ItemKind P = ItemKind.Particle;
            Add(P, "pdg", "", "PDG code", (e, i) => e.Particles.Pdg[i]);
            Add(P, "charge", "e", "q", (e, i) => e.Particles.Charge[i]);
            Add(P, "mass", "GeV", "m", (e, i) => e.Particles.Mass[i]);
            Add(P, "px", "GeV", "p_{x}", (e, i) => e.Particles.Momentum[i].X);
            Add(P, "py", "GeV", "p_{y}", (e, i) => e.Particles.Momentum[i].Y);
            Add(P, "pz", "GeV", "p_{z}", (e, i) => e.Particles.Momentum[i].Z);
            Add(P, "p", "GeV", "p", (e, i) => e.Particles.Momentum[i].Magnitude);
            Add(P, "pT", "GeV", "p_{T}", (e, i) => e.Particles.Momentum[i].Perp);
            Add(P, "eta", "", "#eta", (e, i) => e.Particles.Momentum[i].Eta);
            Add(P, "phi", "rad", "#phi", (e, i) => e.Particles.Momentum[i].Phi);
            Add(P, "theta", "rad", "#theta", (e, i) => e.Particles.Momentum[i].Theta);
            Add(P, "E", "GeV", "E", (e, i) =>
            {
                double m = e.Particles.Mass[i];
                return Math.Sqrt(e.Particles.Momentum[i].SqrMagnitude + m * m);
            });
            Add(P, "y", "", "y", (e, i) =>
            {
                double m = e.Particles.Mass[i];
                Vec3 p = e.Particles.Momentum[i];
                double energy = Math.Sqrt(p.SqrMagnitude + m * m);
                return 0.5 * Math.Log((energy + p.Z) / (energy - p.Z));
            });
            Add(P, "t", "ns", "t", (e, i) => e.Particles.Time[i]);
            Add(P, "vx", "cm", "v_{x}", (e, i) => e.Particles.Vertex[i].X);
            Add(P, "vy", "cm", "v_{y}", (e, i) => e.Particles.Vertex[i].Y);
            Add(P, "vz", "cm", "v_{z}", (e, i) => e.Particles.Vertex[i].Z);
            Add(P, "vr", "cm", "v_{r}", (e, i) => e.Particles.Vertex[i].Perp);

            const ItemKind H = ItemKind.Hit;
            Add(H, "x", "cm", "x", (e, i) => e.Hits.Position[i].X);
            Add(H, "y", "cm", "y", (e, i) => e.Hits.Position[i].Y);
            Add(H, "z", "cm", "z", (e, i) => e.Hits.Position[i].Z);
            Add(H, "r", "cm", "r", (e, i) => e.Hits.Position[i].Perp);
            Add(H, "phi", "rad", "#phi", (e, i) => e.Hits.Position[i].Phi);
            Add(H, "eta", "", "#eta", (e, i) => e.Hits.Position[i].Eta);
            Add(H, "edep", "GeV", "E_{dep}", (e, i) => e.Hits.Energy[i]);
            Add(H, "t", "ns", "t", (e, i) => e.Hits.Time[i]);

            const ItemKind C = ItemKind.Cluster;
            Add(C, "x", "cm", "x", (e, i) => e.Clusters.Position[i].X);
            Add(C, "y", "cm", "y", (e, i) => e.Clusters.Position[i].Y);
            Add(C, "z", "cm", "z", (e, i) => e.Clusters.Position[i].Z);
            Add(C, "r", "cm", "r", (e, i) => e.Clusters.Position[i].Perp);
            Add(C, "phi", "rad", "#phi", (e, i) => e.Clusters.Position[i].Phi);
            Add(C, "eta", "", "#eta", (e, i) => e.Clusters.Position[i].Eta);
            Add(C, "E", "GeV", "E", (e, i) => e.Clusters.Energy[i]);
            Add(C, "t", "ns", "t", (e, i) => e.Clusters.Time[i]);
            Add(C, "nHits", "", "N_{hits}", (e, i) => e.Clusters.Size[i]);

            const ItemKind TP = ItemKind.TrackPoint;
            Add(TP, "x", "cm", "x", (e, i) => e.TrackPoints.Position[i].X);
            Add(TP, "y", "cm", "y", (e, i) => e.TrackPoints.Position[i].Y);
            Add(TP, "z", "cm", "z", (e, i) => e.TrackPoints.Position[i].Z);
            Add(TP, "r", "cm", "r", (e, i) => e.TrackPoints.Position[i].Perp);
            Add(TP, "t", "ns", "t", (e, i) => e.TrackPoints.Time[i]);
            Add(TP, "pathLength", "cm", "s", (e, i) => e.TrackPoints.PathLength[i]);

            const ItemKind T = ItemKind.Track;
            Add(T, "qOverP", "1/GeV", "q/p", (e, i) => e.Tracks.QOverP[i]);
            Add(T, "p", "GeV", "p", (e, i) => 1.0 / Math.Abs(e.Tracks.QOverP[i]));
            Add(T, "pT", "GeV", "p_{T}", (e, i) => Math.Sin(e.Tracks.Theta[i]) / Math.Abs(e.Tracks.QOverP[i]));
            Add(T, "theta", "rad", "#theta", (e, i) => e.Tracks.Theta[i]);
            Add(T, "phi", "rad", "#phi", (e, i) => e.Tracks.Phi[i]);
            Add(T, "eta", "", "#eta", (e, i) => -Math.Log(Math.Tan(e.Tracks.Theta[i] / 2)));
            Add(T, "d0", "cm", "d_{0}", (e, i) => e.Tracks.D0[i]);
            Add(T, "z0", "cm", "z_{0}", (e, i) => e.Tracks.Z0[i]);
            Add(T, "chi2", "", "#chi^{2}", (e, i) => e.Tracks.Chi2[i]);
            Add(T, "ndf", "", "ndf", (e, i) => e.Tracks.Ndf[i]);
            Add(T, "nPoints", "", "N_{points}", (e, i) => e.Tracks.PointCount[i]);

            Add(ItemKind.Link, "weight", "", "weight", (e, i) => e.Links.Weight[i]);
        }
    }
}
