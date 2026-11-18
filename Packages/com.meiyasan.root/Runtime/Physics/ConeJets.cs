using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>A jet: a spray of particles found together, with what they add up to.</summary>
    public struct Jet
    {
        /// <summary>Summed momentum (GeV/c, detector frame) and energy (GeV).</summary>
        public Vec3 Momentum;
        public double Energy;
        /// <summary>Where its particles came from: the vertex of the most energetic (cm).</summary>
        public Vec3 Vertex;
        /// <summary>When the first of them was made, ns.</summary>
        public double Time;
        public int Particles;
        /// <summary>
        /// How wide the jet really is: the angle from its axis (radians, in space) within which
        /// <see cref="ConeJets.Containment"/> of its energy lies, measured from its own particles.
        /// 0 for a jet of one particle. A cone of ΔR spans about ΔR / cosh η in space, so the same
        /// ΔR is wide across the beam and a few degrees forward.
        /// </summary>
        public double Opening;
        /// <summary>The ΔR it gathered within (fixed, or ρ / pT for a variable size).</summary>
        public double Radius;
        /// <summary>Its particles: indices in the event's particle table, most energetic first.</summary>
        public int[] Members;
        public double Eta => Momentum.Eta;
        public double Phi => Math.Atan2(Momentum.Y, Momentum.X);
    }

    /// <summary>
    /// A seeded, iterative cone finder: the most energetic particle not yet taken is a seed; the
    /// particles within ΔR = √(Δη² + Δφ²) of an axis are summed, the axis moved to their sum, until
    /// it stays; they are a jet if they add up to enough. What event displays draw as cones.
    ///
    /// It is the simple algorithm of the 1990s, not anti-kT: good for a picture, and labelled as
    /// such, not for physics. Generator-level final-state particles only; neutrinos are never seen,
    /// and leptons (by default) are drawn as themselves rather than folded into a jet.
    /// </summary>
    public static class ConeJets
    {
        /// <summary>The share of a jet's energy its <see cref="Jet.Opening"/> holds.</summary>
        public const double Containment = 0.9;

        /// <summary>
        /// The jets among the final-state particles. With no <paramref name="filter"/>, or one that
        /// shows the generator or the simulation, the generator's primaries: the final state that
        /// was (or would be) simulated — a simulation file's own particles are all secondaries. With
        /// a filter that shows reconstruction alone, the reconstructed particles it lets through, so
        /// that a reconstructed view's cones are reconstruction's (none, if the file has no
        /// reconstructed particles). A filter showing no stage gives none.
        /// </summary>
        /// <summary>The smallest size a variable size gives.</summary>
        public const double SmallestRadius = 0.1;

        /// <summary>
        /// The size within which a cone of transverse momentum <paramref name="pT"/> gathers: <paramref name="radius"/>
        /// when <paramref name="rho"/> is 0; else ρ / pT, between <see cref="SmallestRadius"/> and <paramref name="radius"/>
        /// (variable-R jets: a hard jet is narrow, a soft one wide).
        /// </summary>
        public static double RadiusFor(double pT, double radius, double rho) =>
            rho > 0 ? Math.Max(SmallestRadius, Math.Min(radius, rho / Math.Max(pT, 1e-9))) : radius;

        public static List<Jet> Find(Event source, double radius = 0.7, double minimumGeV = 2, bool withLeptons = false, EventFilter filter = null, int leastParticles = 1, double rho = 0)
        {
            var jets = new List<Jet>();
            if (source == null) return jets;
            if (filter != null && !filter.Generator && !filter.Simulation && !filter.Reconstruction) return jets;
            bool reconstructed = filter != null && filter.Reconstruction && !filter.Generator && !filter.Simulation;
            ParticleTable particles = source.Particles;
            var candidates = new List<int>();
            for (int i = 0; i < particles.Count; i++)
            {
                if (reconstructed)
                {
                    if (particles.Stage[i] != Stage.Reconstruction || !filter.PassesParticle(source, i)) continue;
                }
                else if (particles.Status[i] != ParticleStatus.Primary || particles.Stage[i] != Stage.Generator) continue;
                int pdg = Math.Abs(particles.Pdg[i]);
                if (pdg == 12 || pdg == 14 || pdg == 16) continue;
                if (!withLeptons && (pdg == 11 || pdg == 13)) continue;
                if (particles.Momentum[i].SqrMagnitude <= 0) continue;
                candidates.Add(i);
            }
            double Energy(int i) => Math.Sqrt(particles.Momentum[i].SqrMagnitude + particles.Mass[i] * particles.Mass[i]);
            candidates.Sort((a, b) => Energy(b).CompareTo(Energy(a)));
            var taken = new bool[particles.Count];

            foreach (int seed in candidates)
            {
                if (taken[seed]) continue;
                Vec3 axis = particles.Momentum[seed];
                var members = new List<int>();
                for (int round = 0; round < 20; round++)
                {
                    members.Clear();
                    Vec3 sum = default;
                    // the size this cone gathers within, from the transverse momentum it has now
                    double size = RadiusFor(Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y), radius, rho);
                    foreach (int i in candidates)
                    {
                        if (taken[i] || Distance(axis, particles.Momentum[i]) > size) continue;
                        members.Add(i);
                        sum += particles.Momentum[i];
                    }
                    if (members.Count == 0) break;
                    bool still = Distance(axis, sum) < 1e-6;
                    axis = sum;
                    if (still) break;
                }
                if (members.Count == 0) members.Add(seed);
                var jet = new Jet { Time = double.MaxValue };
                double most = -1;
                foreach (int i in members)
                {
                    taken[i] = true;
                    jet.Momentum += particles.Momentum[i];
                    double e = Energy(i);
                    jet.Energy += e;
                    jet.Particles++;
                    jet.Time = Math.Min(jet.Time, particles.Time[i]);
                    if (e > most)
                    {
                        most = e;
                        jet.Vertex = particles.Vertex[i];
                    }
                }
                jet.Opening = Opening(particles, members, jet.Momentum, jet.Energy);
                members.Sort((a, b) => Energy(b).CompareTo(Energy(a)));
                jet.Members = members.ToArray();
                jet.Radius = RadiusFor(Math.Sqrt(jet.Momentum.X * jet.Momentum.X + jet.Momentum.Y * jet.Momentum.Y), radius, rho);
                // one track is not a jet: too few particles and the cone is not drawn (its particles stay taken)
                if (jet.Energy >= minimumGeV && jet.Particles >= leastParticles) jets.Add(jet);
            }
            jets.Sort((a, b) => b.Energy.CompareTo(a.Energy));
            return jets;
        }

        // The angle from the axis within which Containment of the energy lies: the particles taken
        // nearest first, until enough energy is in.
        private static double Opening(ParticleTable particles, List<int> members, Vec3 axis, double energy)
        {
            if (members.Count < 2 || energy <= 0 || axis.SqrMagnitude <= 0) return 0;
            var byAngle = new List<(double Angle, double Energy)>();
            foreach (int i in members)
            {
                Vec3 p = particles.Momentum[i];
                double cos = Vec3.Dot(p, axis) / Math.Sqrt(p.SqrMagnitude * axis.SqrMagnitude);
                byAngle.Add((Math.Acos(Math.Max(-1, Math.Min(1, cos))), Math.Sqrt(p.SqrMagnitude + particles.Mass[i] * particles.Mass[i])));
            }
            byAngle.Sort((a, b) => a.Angle.CompareTo(b.Angle));
            double inside = 0;
            foreach ((double angle, double e) in byAngle)
            {
                inside += e;
                if (inside >= Containment * energy) return angle;
            }
            return byAngle[byAngle.Count - 1].Angle;
        }

        /// <summary>ΔR between two directions, in pseudorapidity and azimuth.</summary>
        public static double Distance(Vec3 a, Vec3 b)
        {
            double dEta = a.Eta - b.Eta;
            double dPhi = Math.Abs(Math.Atan2(a.Y, a.X) - Math.Atan2(b.Y, b.X));
            if (dPhi > Math.PI) dPhi = 2 * Math.PI - dPhi;
            return Math.Sqrt(dEta * dEta + dPhi * dPhi);
        }
    }
}
