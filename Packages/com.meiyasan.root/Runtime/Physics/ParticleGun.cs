using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>One particle to fire: what it is, from where, with what momentum.</summary>
    public struct Shot
    {
        public int Pdg;
        /// <summary>In units of the proton charge.</summary>
        public double Charge;
        /// <summary>GeV.</summary>
        public double Mass;
        /// <summary>cm.</summary>
        public Vec3 Vertex;
        /// <summary>GeV/c.</summary>
        public Vec3 Momentum;
        /// <summary>ns.</summary>
        public double Time;

        /// <summary>A momentum from its size (GeV/c), polar angle from +z and azimuth about it (radians).</summary>
        public static Vec3 Direction(double p, double theta, double phi) =>
            new Vec3(p * Math.Sin(theta) * Math.Cos(phi), p * Math.Sin(theta) * Math.Sin(phi), p * Math.Cos(theta));
    }

    /// <summary>
    /// The two beams that meet where the gun's particles start: shown coming in, so that an event is
    /// seen to begin with a collision and not from nothing.
    ///
    /// They are drawn, not simulated: each a straight line along its own direction to the vertex,
    /// arriving there as the event's particles leave — the gun's particles are whatever the gun was
    /// asked for, not what such a collision would make. Lepton against hadron, the lepton going
    /// toward -z and the hadron toward +z at a small crossing angle, is how a lepton-hadron
    /// collider is laid out; every number here is the user's to set.
    /// </summary>
    [Serializable]
    public sealed class BeamSetup
    {
        public bool On;
        /// <summary>The beam going toward -z: its particle and its energy, GeV.</summary>
        public int LeptonPdg = 11;
        public double LeptonCharge = -1, LeptonMass = 0.000510999, LeptonGeV = 18;
        /// <summary>The beam going toward +z.</summary>
        public int HadronPdg = 2212;
        public double HadronCharge = 1, HadronMass = 0.938272, HadronGeV = 275;
        /// <summary>The crossing angle between the two beams, milliradians (the sign chooses the side).</summary>
        public double CrossingMrad = -25;
        /// <summary>The plane the beams cross in: horizontal (x, z) or vertical (y, z) — an interaction region's own choice.</summary>
        public bool CrossingVertical;
        /// <summary>
        /// Both beams tilted, each by half the angle and opposite ways (a symmetric crossing, as at
        /// the LHC); off, the beam toward +z is tilted by the whole angle and the other runs along
        /// the axis (as at a lepton-hadron collider whose detector is laid out along the lepton beam).
        /// </summary>
        public bool CrossingShared;
        /// <summary>How far before the vertex the beams are first shown, cm.</summary>
        public double LeadCm = 450;

        /// <summary>The direction of the beam going toward −z (<paramref name="towardPlusZ"/> false) or +z.</summary>
        public Vec3 Direction(bool towardPlusZ)
        {
            double angle = CrossingMrad * 1e-3;
            Vec3 across = CrossingVertical ? new Vec3(0, 1, 0) : new Vec3(1, 0, 0);
            if (CrossingShared)
            {
                double half = 0.5 * angle;
                return across * Math.Sin(half) + new Vec3(0, 0, towardPlusZ ? Math.Cos(half) : -Math.Cos(half));
            }
            return towardPlusZ ? across * Math.Sin(angle) + new Vec3(0, 0, Math.Cos(angle)) : new Vec3(0, 0, -1);
        }
    }

    /// <summary>
    /// The simplest source of events: particles named by hand, followed through a field.
    ///
    /// It makes the generator stage of the contract — the theory: what a particle of that momentum
    /// does in that field, with no material in its way. Each particle becomes a
    /// <see cref="Particle"/> and its path a run of <see cref="TrackPoint"/>s owned by it, so that
    /// whatever draws or plots an event from a file draws and plots this one the same way.
    /// </summary>
    public sealed class ParticleGun : IEventSource
    {
        public const string Collection = "ParticleGun";

        public string Name => "Particle gun";
        public event Action<Event> EventReady;

        private long fired;

        /// <summary>
        /// Surfaces that record where the particles cross them; each crossing becomes a hit of the
        /// event. None by default: tracks only.
        /// </summary>
        public List<ScoringSurface> Surfaces = new List<ScoringSurface>();

        /// <summary>The incoming beams shown before the event's particles appear; off by default.</summary>
        public BeamSetup Beams = new BeamSetup();

        /// <summary>The collection the beams' particles are in: what tells them from what was fired.</summary>
        public const string BeamCollection = "Beams";

        /// <summary>What the events are called as physics, written into each one's header: empty says nothing.</summary>
        public string Process = string.Empty;

        /// <summary>Builds the event for some shots without publishing it.</summary>
        public Event Build(IReadOnlyList<Shot> shots, IField field, in StepperOptions options)
        {
            var builder = new EventBuilder();
            builder.Header = new EventHeader { Entry = fired, Source = Name, Process = Process ?? string.Empty, Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            var points = new List<TrackPoint>();
            var hits = new List<Hit>();
            for (int i = 0; i < shots.Count; i++)
            {
                Shot shot = shots[i];
                points.Clear();
                var owner = new ItemRef(ItemKind.Particle, i);
                LorentzStepper.Propagate(shot.Vertex, shot.Momentum, shot.Charge, shot.Mass, shot.Time, field, options, points, owner, Stage.Generator, Collection);
                TrackPoint last = points[points.Count - 1];
                builder.Add(new Particle
                {
                    Stage = Stage.Generator, Collection = Collection, Id = i, Pdg = shot.Pdg, Charge = shot.Charge, Mass = shot.Mass,
                    Status = ParticleStatus.Primary, Vertex = shot.Vertex, Momentum = shot.Momentum, Time = shot.Time,
                    Endpoint = last.Position, HasEndpoint = points.Count > 1, Parent = -1,
                });
                for (int k = 0; k < points.Count; k++)
                {
                    TrackPoint point = points[k];
                    point.Id = ((long)i << 32) | (uint)k;
                    builder.Add(point);
                }
                Scoring.Score(points, i, Surfaces, hits);
            }
            foreach (Hit hit in hits) builder.Add(hit);
            if (Beams != null && Beams.On && shots.Count > 0) AddBeams(builder, shots[0].Vertex, shots[0].Time);
            return builder.Build();
        }

        // The two beams, each a particle that is not final state with a straight path ending at the
        // vertex at the moment the event's particles leave it.
        private void AddBeams(EventBuilder builder, Vec3 vertex, double time)
        {
            Add(builder, Beams.LeptonPdg, Beams.LeptonCharge, Beams.LeptonMass, Beams.LeptonGeV, Beams.Direction(false), vertex, time);
            Add(builder, Beams.HadronPdg, Beams.HadronCharge, Beams.HadronMass, Beams.HadronGeV, Beams.Direction(true), vertex, time);
        }

        private void Add(EventBuilder builder, int pdg, double charge, double mass, double energy, Vec3 direction, Vec3 vertex, double time)
        {
            double momentum = Math.Sqrt(Math.Max(0, energy * energy - mass * mass));
            double speed = energy > 0 ? momentum / energy * LorentzStepper.LightSpeed : LorentzStepper.LightSpeed;
            Vec3 from = vertex - direction * Beams.LeadCm;
            double began = time - Beams.LeadCm / speed;
            int index = builder.Add(new Particle
            {
                Stage = Stage.Generator, Collection = BeamCollection, Id = -1 - pdg, Pdg = pdg, Charge = charge, Mass = mass,
                Status = ParticleStatus.Intermediate, Vertex = from, Momentum = direction * momentum, Time = began,
                Endpoint = vertex, HasEndpoint = true, Parent = -1,
            });
            var owner = new ItemRef(ItemKind.Particle, index);
            // A point every so often, so that the line is revealed smoothly as the clock moves along it.
            const int pieces = 24;
            for (int k = 0; k <= pieces; k++)
            {
                double along = Beams.LeadCm * k / pieces;
                builder.Add(new TrackPoint
                {
                    Stage = Stage.Generator, Collection = BeamCollection, Id = ((long)index << 32) | (uint)k, Position = from + direction * along,
                    Momentum = direction * momentum, HasMomentum = true, Time = began + along / speed, PathLength = along, Owner = owner,
                });
            }
        }

        /// <summary>Fires: builds the event and hands it to whoever is listening (the <see cref="EventQueue"/>, once attached).</summary>
        public Event Fire(IReadOnlyList<Shot> shots, IField field, in StepperOptions options)
        {
            Event made = Build(shots, field, options);
            fired++;
            EventReady?.Invoke(made);
            return made;
        }
    }
}
