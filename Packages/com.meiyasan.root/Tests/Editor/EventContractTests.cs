using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RootView.Physics;
using UnityEngine;
using UnityEngine.TestTools;
using Event = RootView.Physics.Event;

namespace RootView.Tests
{
    /// <summary>
    /// The physics contract: what an event holds, what a quantity means, and how events reach
    /// sinks. Numbers are checked against values worked out by hand, in the detector's units.
    /// </summary>
    public sealed class EventContractTests
    {
        private sealed class Recorder : IEventSink
        {
            public readonly List<string> Calls = new List<string>();
            public Event Last = Event.Empty;
            public double LastClock;
            public Action OnEventHook;

            public void OnEvent(Event current) { Last = current; Calls.Add("event:" + current.ItemCount); OnEventHook?.Invoke(); }
            public void OnClock(double timeNs) { LastClock = timeNs; Calls.Add("clock:" + timeNs); }
            public void OnStyleChanged() => Calls.Add("style");
        }

        private sealed class Thrower : IEventSink
        {
            public void OnEvent(Event current) => throw new InvalidOperationException("broken sink");
            public void OnClock(double timeNs) { }
            public void OnStyleChanged() { }
        }

        private sealed class Gun : IEventSource
        {
            public string Name => "test gun";
            public event Action<Event> EventReady;
            public void Fire(Event e) => EventReady?.Invoke(e);
            public bool HasListeners => EventReady != null;
        }

        private readonly List<IEventSink> registered = new List<IEventSink>();

        private T Sink<T>(T sink) where T : IEventSink
        {
            registered.Add(sink);
            EventQueue.Register(sink);
            return sink;
        }

        private KeptSession kept;

        // What the user was looking at is put back when these are done.
        [OneTimeSetUp]
        public void KeepTheSession() => kept = new KeptSession();

        [OneTimeTearDown]
        public void GiveTheSessionBack() => kept?.Dispose();

        [SetUp]
        public void StartEmpty() => EventQueue.Clear();

        [TearDown]
        public void LeaveNothingBehind()
        {
            foreach (IEventSink sink in registered) EventQueue.Unregister(sink);
            registered.Clear();
            EventQueue.Clear();
        }

        private static Event TwoParticlesAndHits()
        {
            var b = new EventBuilder();
            b.Header.Run = 7;
            b.Header.Number = 42;
            b.Header.Source = "test";
            // A 5 GeV pion: p = (3, 4, 0) GeV, so pT = 5, eta = 0, phi = atan2(4, 3).
            int pion = b.Add(new Particle
            {
                Stage = Stage.Generator, Collection = "MCParticles", Id = 1, Pdg = 211, Charge = 1, Mass = 0.13957,
                Status = ParticleStatus.Primary, Momentum = new Vec3(3, 4, 0), Vertex = new Vec3(0, 0, 0), Time = 0, Parent = -1,
            });
            // A forward electron: p = (0, 1, 1) GeV, so theta = 45 degrees and eta = asinh(1).
            b.Add(new Particle
            {
                Stage = Stage.Simulation, Collection = "MCParticles", Id = 2, Pdg = 11, Charge = -1, Mass = 0.000511,
                Status = ParticleStatus.Secondary, Momentum = new Vec3(0, 1, 1), Vertex = new Vec3(1, 2, 3), Time = 2.5,
                Endpoint = new Vec3(10, 20, 30), HasEndpoint = true, Parent = pion,
            });
            b.Add(new Hit { Stage = Stage.Simulation, Collection = "VertexBarrelHits", Id = 10, Position = new Vec3(3, 4, 12), Energy = 1e-4, Time = 0.5, CellId = 0xABCDEF, Particle = pion });
            b.Add(new Hit { Stage = Stage.Simulation, Collection = "EcalBarrelHits", Id = 11, Position = new Vec3(-60, 80, 0), Energy = 0.25, Time = 4.0, Particle = pion });
            b.Add(new Hit { Stage = Stage.Reconstruction, Collection = "EcalBarrelRecHits", Id = 12, Position = new Vec3(-60, 80, 0), Energy = 0.24, Time = 4.1, Particle = -1 });
            return b.Build();
        }

        // ---- the record ----

        [Test]
        public void EmptyEventIsSafeToRead()
        {
            Assert.That(Event.Empty.IsEmpty);
            Assert.That(Event.Empty.Particles.Count, Is.EqualTo(0));
            Assert.That(Event.Empty.TimeMin, Is.EqualTo(0));
            Assert.That(Event.Empty.TimeMax, Is.EqualTo(0));
            Assert.That(Event.Empty.Collections, Is.Empty);
        }

        [Test]
        public void BuilderKeepsWhatItWasGiven()
        {
            Event e = TwoParticlesAndHits();
            Assert.That(e.Header.Run, Is.EqualTo(7));
            Assert.That(e.Header.Number, Is.EqualTo(42));
            Assert.That(e.Particles.Count, Is.EqualTo(2));
            Assert.That(e.Hits.Count, Is.EqualTo(3));
            Assert.That(e.ItemCount, Is.EqualTo(5));
            Assert.That(e.Particles.Pdg[1], Is.EqualTo(11));
            Assert.That(e.Particles.Parent[1], Is.EqualTo(0));
            Assert.That(e.Particles.HasEndpoint[0], Is.False);
            Assert.That(e.Particles.Endpoint[1], Is.EqualTo(new Vec3(10, 20, 30)));
            Assert.That(e.Hits.CellId[0], Is.EqualTo(0xABCDEFul));
        }

        [Test]
        public void CollectionsAreStoredOnceAndFoundByItem()
        {
            Event e = TwoParticlesAndHits();
            Assert.That(e.Collections, Is.EquivalentTo(new[] { "MCParticles", "VertexBarrelHits", "EcalBarrelHits", "EcalBarrelRecHits" }));
            Assert.That(e.Particles.Collection[0], Is.EqualTo(e.Particles.Collection[1]));
            Assert.That(e.CollectionName(ItemKind.Hit, 1), Is.EqualTo("EcalBarrelHits"));
        }

        [Test]
        public void StagesAreCountedPerKind()
        {
            Event e = TwoParticlesAndHits();
            Assert.That(e.Count(ItemKind.Particle, Stage.Generator), Is.EqualTo(1));
            Assert.That(e.Count(ItemKind.Particle, Stage.Simulation), Is.EqualTo(1));
            Assert.That(e.Count(ItemKind.Hit, Stage.Simulation), Is.EqualTo(2));
            Assert.That(e.Count(ItemKind.Hit, Stage.Reconstruction), Is.EqualTo(1));
            Assert.That(e.Count(ItemKind.Track), Is.EqualTo(0));
        }

        [Test]
        public void TimeRangeCoversWhatIsDrawn()
        {
            // The clock runs over the track points, hits and clusters: a frame's generator particles
            // that are never drawn (at t = 0, say) do not start it early.
            var b = new EventBuilder();
            b.Add(new Particle { Pdg = 22, Time = 0 });
            b.Add(new Particle { Pdg = 11, Time = 4.1 });
            b.Add(new Hit { Collection = "A", Energy = 1, Time = 0.5 });
            b.Add(new TrackPoint { Owner = new ItemRef(ItemKind.Particle, 1), Time = 2.0 });
            Event e = b.Build();
            Assert.That(e.TimeMin, Is.EqualTo(0.5));
            Assert.That(e.TimeMax, Is.EqualTo(2.0));

            // Particles alone: their times, there being nothing else.
            var only = new EventBuilder();
            only.Add(new Particle { Pdg = 22, Time = 0 });
            only.Add(new Particle { Pdg = 11, Time = 4.1 });
            Event particles = only.Build();
            Assert.That(particles.TimeMin, Is.EqualTo(0));
            Assert.That(particles.TimeMax, Is.EqualTo(4.1));
        }

        [Test]
        public void ATimeWindowKeepsWhatHappensAboutTheImpactAndHoldsTheClock()
        {
            // A time frame: background hits over two microseconds, and a collision's burst at 450 ns.
            var b = new EventBuilder();
            for (int i = 0; i < 40; i++) b.Add(new Hit { Collection = "A", Energy = 1, Time = 50.0 * i });
            for (int i = 0; i < 30; i++) b.Add(new Hit { Collection = "A", Energy = 1, Time = 450 + i });
            Event e = b.Build();
            Assert.That(EventFilter.ImpactTime(e), Is.EqualTo(400).Within(51), "the impact is where the hits are densest");

            var filter = new EventFilter();
            int Passing() { int n = 0; for (int i = 0; i < e.Hits.Count; i++) if (filter.PassesHit(e, i)) n++; return n; }
            Assert.That(Passing(), Is.EqualTo(70), "no window: every hit");
            Assert.That(filter.IsOpen);

            filter.TimeWindow = true;
            filter.TimeAtImpact = false;
            filter.TimeCentre = 465;
            filter.TimeHalfWidth = 20;
            Assert.That(Passing(), Is.EqualTo(31), "the burst, and the one background hit that falls in the window");
            Assert.That(filter.IsOpen, Is.False);

            double whole = e.TimeMax - e.TimeMin;
            filter.HoldClockOf(e);
            Assert.That(e.TimeMin, Is.EqualTo(445));
            Assert.That(e.TimeMax, Is.EqualTo(485));
            Assert.That(e.TimeFirst, Is.EqualTo(0));
            Assert.That(e.TimeLast, Is.EqualTo(1950));
            filter.TimeWindow = false;
            filter.HoldClockOf(e);
            Assert.That(e.TimeMax - e.TimeMin, Is.EqualTo(whole), "without the window the clock runs over the whole event again");
        }

        [Test]
        public void AnEventDoesNotChangeWhenItsBuilderIsReused()
        {
            var b = new EventBuilder();
            b.Add(new Hit { Collection = "A", Energy = 1 });
            Event first = b.Build();
            b.Add(new Hit { Collection = "B", Energy = 2 });
            Event second = b.Build();
            Assert.That(first.Hits.Count, Is.EqualTo(1));
            Assert.That(first.Collections.Count, Is.EqualTo(1));
            Assert.That(second.Hits.Count, Is.EqualTo(2));
        }

        // ---- vectors and quantities ----

        [Test]
        public void CrossProductIsRightHanded()
        {
            Assert.That(Vec3.Cross(new Vec3(1, 0, 0), new Vec3(0, 1, 0)), Is.EqualTo(new Vec3(0, 0, 1)));
        }

        [Test]
        public void LorentzForceOnAPositiveChargeInAFieldAlongZPointsToMinusY()
        {
            // F = q v x B. Moving along +x in a field along +z, a positive charge is pushed to -y:
            // seen from +z it turns clockwise. The stepper and the display must both agree with this.
            Vec3 force = Vec3.Cross(new Vec3(1, 0, 0), new Vec3(0, 0, 1));
            Assert.That(force, Is.EqualTo(new Vec3(0, -1, 0)));
        }

        [Test]
        public void PseudorapidityMatchesItsDefinition()
        {
            Assert.That(new Vec3(1, 0, 0).Eta, Is.EqualTo(0).Within(1e-15));
            Assert.That(new Vec3(0, 1, 1).Eta, Is.EqualTo(Math.Log(1 + Math.Sqrt(2))).Within(1e-14));
            Assert.That(new Vec3(0, 1, -1).Eta, Is.EqualTo(-Math.Log(1 + Math.Sqrt(2))).Within(1e-14));
            // -ln tan(theta / 2) at 10 degrees from the beam.
            double theta = 10 * Math.PI / 180;
            var forward = new Vec3(Math.Sin(theta), 0, Math.Cos(theta));
            Assert.That(forward.Eta, Is.EqualTo(-Math.Log(Math.Tan(theta / 2))).Within(1e-12));
            Assert.That(new Vec3(0, 0, 5).Eta, Is.EqualTo(double.PositiveInfinity));
            Assert.That(new Vec3(0, 0, -5).Eta, Is.EqualTo(double.NegativeInfinity));
            Assert.That(Vec3.Zero.Eta, Is.EqualTo(0));
        }

        [Test]
        public void ParticleQuantitiesAreWhatPhysicsSays()
        {
            Event e = TwoParticlesAndHits();
            double Q(string name, int i) => Quantities.Get(ItemKind.Particle, name).Evaluate(e, i);

            Assert.That(Q("p", 0), Is.EqualTo(5).Within(1e-14));
            Assert.That(Q("pT", 0), Is.EqualTo(5).Within(1e-14));
            Assert.That(Q("eta", 0), Is.EqualTo(0).Within(1e-14));
            Assert.That(Q("phi", 0), Is.EqualTo(Math.Atan2(4, 3)).Within(1e-14));
            Assert.That(Q("E", 0), Is.EqualTo(Math.Sqrt(25 + 0.13957 * 0.13957)).Within(1e-14));
            Assert.That(Q("y", 0), Is.EqualTo(0).Within(1e-14));
            Assert.That(Q("pdg", 0), Is.EqualTo(211));
            Assert.That(Q("charge", 1), Is.EqualTo(-1));

            Assert.That(Q("pT", 1), Is.EqualTo(1).Within(1e-14));
            Assert.That(Q("theta", 1), Is.EqualTo(Math.PI / 4).Within(1e-14));
            Assert.That(Q("eta", 1), Is.EqualTo(Math.Log(1 + Math.Sqrt(2))).Within(1e-14));
            Assert.That(Q("vr", 1), Is.EqualTo(Math.Sqrt(5)).Within(1e-14));
            Assert.That(Q("t", 1), Is.EqualTo(2.5));
        }

        [Test]
        public void HitQuantitiesAreWhatGeometrySays()
        {
            Event e = TwoParticlesAndHits();
            double Q(string name, int i) => Quantities.Get(ItemKind.Hit, name).Evaluate(e, i);
            Assert.That(Q("r", 0), Is.EqualTo(5).Within(1e-14));
            Assert.That(Q("z", 0), Is.EqualTo(12));
            Assert.That(Q("r", 1), Is.EqualTo(100).Within(1e-12));
            Assert.That(Q("phi", 1), Is.EqualTo(Math.Atan2(80, -60)).Within(1e-14));
            Assert.That(Q("edep", 1), Is.EqualTo(0.25));
            Assert.That(Q("t", 2), Is.EqualTo(4.1));
        }

        [Test]
        public void TrackQuantitiesFollowFromTheParameters()
        {
            var b = new EventBuilder();
            // 2 GeV at 30 degrees: pT = 1 GeV.
            b.Add(new Track { Stage = Stage.Reconstruction, Collection = "Tracks", QOverP = -0.5, Theta = Math.PI / 6, Phi = 1.0, Chi2 = 12, Ndf = 10 });
            Event e = b.Build();
            Assert.That(Quantities.Get(ItemKind.Track, "p").Evaluate(e, 0), Is.EqualTo(2).Within(1e-14));
            Assert.That(Quantities.Get(ItemKind.Track, "pT").Evaluate(e, 0), Is.EqualTo(1).Within(1e-14));
            Assert.That(Quantities.Get(ItemKind.Track, "eta").Evaluate(e, 0), Is.EqualTo(-Math.Log(Math.Tan(Math.PI / 12))).Within(1e-14));
        }

        [Test]
        public void QuantitiesCarryUnitsAndRootStyleTitles()
        {
            Quantity pt = Quantities.Get(ItemKind.Particle, "pT");
            Assert.That(pt.Unit, Is.EqualTo("GeV"));
            Assert.That(pt.AxisLabel, Is.EqualTo("p_{T} [GeV]"));
            Assert.That(Quantities.Get(ItemKind.Particle, "eta").AxisLabel, Is.EqualTo("#eta"));
            Assert.That(pt.RootExpression, Is.Null, "the column expression comes from a schema, not from the quantity");
        }

        [Test]
        public void TheSameNameMayMeanDifferentThingsForDifferentKinds()
        {
            Assert.That(Quantities.Get(ItemKind.Particle, "eta"), Is.Not.SameAs(Quantities.Get(ItemKind.Hit, "eta")));
            Assert.Throws<KeyNotFoundException>(() => Quantities.Get(ItemKind.Hit, "pT"));
        }

        // ---- the queue ----

        [Test]
        public void ASinkIsBroughtUpToDateWhenItRegisters()
        {
            EventQueue.Push(TwoParticlesAndHits());
            EventQueue.SetClock(3);
            Recorder late = Sink(new Recorder());
            Assert.That(late.Last.ItemCount, Is.EqualTo(5));
            Assert.That(late.LastClock, Is.EqualTo(3));
            Assert.That(late.Calls, Is.EqualTo(new[] { "event:5", "clock:3" }));
        }

        [Test]
        public void PushingAnEventReachesEverySinkAndStartsTheClockAtItsBeginning()
        {
            Recorder a = Sink(new Recorder()), b = Sink(new Recorder());
            var builder = new EventBuilder();
            builder.Add(new Hit { Collection = "H", Time = 12 });
            builder.Add(new Hit { Collection = "H", Time = 30 });
            long before = EventQueue.Version;
            EventQueue.Push(builder.Build());
            Assert.That(EventQueue.Version, Is.EqualTo(before + 1));
            Assert.That(EventQueue.Clock, Is.EqualTo(12));
            Assert.That(a.Last, Is.SameAs(EventQueue.Current));
            Assert.That(b.Last, Is.SameAs(EventQueue.Current));
            Assert.That(a.LastClock, Is.EqualTo(12));
        }

        [Test]
        public void TheClockMayRunBackwards()
        {
            Recorder sink = Sink(new Recorder());
            sink.Calls.Clear();
            EventQueue.SetClock(5);
            EventQueue.SetClock(2);
            EventQueue.SetClock(2);
            Assert.That(sink.Calls, Is.EqualTo(new[] { "clock:5", "clock:2" }), "an unchanged time is not announced again");
        }

        [Test]
        public void NullBecomesTheEmptyEvent()
        {
            Recorder sink = Sink(new Recorder());
            EventQueue.Push(TwoParticlesAndHits());
            EventQueue.Push(null);
            Assert.That(sink.Last, Is.SameAs(Event.Empty));
            Assert.That(EventQueue.Current, Is.SameAs(Event.Empty));
        }

        [Test]
        public void ABrokenSinkDoesNotStopTheOthers()
        {
            var failures = new List<IEventSink>();
            Action<IEventSink, Exception> note = (sink, _) => failures.Add(sink);
            EventQueue.SinkFailed += note;
            try
            {
                // The editor logs each failure as an error, which is right and is expected here:
                // once when the sink is brought up to date on registering, once for the event.
                var logged = new Regex("Thrower failed while handling an event and was skipped");
                LogAssert.Expect(LogType.Error, logged);
                LogAssert.Expect(LogType.Error, logged);

                Thrower broken = Sink(new Thrower());
                Recorder after = Sink(new Recorder());
                failures.Clear();
                EventQueue.Push(TwoParticlesAndHits());
                Assert.That(after.Last.ItemCount, Is.EqualTo(5));
                Assert.That(failures, Is.EqualTo(new IEventSink[] { broken }));
            }
            finally
            {
                EventQueue.SinkFailed -= note;
            }
        }

        [Test]
        public void ASinkMayUnregisterAnotherWhileEventsAreBeingDelivered()
        {
            Recorder first = Sink(new Recorder());
            Recorder second = Sink(new Recorder());
            first.OnEventHook = () => EventQueue.Unregister(second);
            second.Calls.Clear();
            EventQueue.Push(TwoParticlesAndHits());
            Assert.That(second.Calls, Is.Empty, "a sink removed during delivery is not called afterwards");
        }

        [Test]
        public void RegisteringTwiceDeliversOnce()
        {
            Recorder sink = Sink(new Recorder());
            EventQueue.Register(sink);
            sink.Calls.Clear();
            EventQueue.NotifyStyleChanged();
            Assert.That(sink.Calls, Is.EqualTo(new[] { "style" }));
        }

        [Test]
        public void AnAttachedSourcePublishesThroughTheQueueUntilDetached()
        {
            Recorder sink = Sink(new Recorder());
            var gun = new Gun();
            EventQueue.Attach(gun);
            try
            {
                gun.Fire(TwoParticlesAndHits());
                Assert.That(sink.Last.ItemCount, Is.EqualTo(5));
            }
            finally
            {
                EventQueue.Detach(gun);
            }
            Assert.That(gun.HasListeners, Is.False);
            Assert.That(EventQueue.Sources, Has.No.Member(gun));
        }
    

        [Test]
        public void OneStageOfAnEventKeepsItsOwnReferences()
        {
            // A generator particle, a simulated secondary of it, a simulated hit of the secondary, and
            // a generator point of the first: keeping the generator stage drops the simulation and
            // leaves what refers within it right.
            var b = new EventBuilder();
            int sim = b.Add(new Particle { Stage = Stage.Simulation, Pdg = 11, Charge = -1, Status = ParticleStatus.Secondary, Parent = -1 });
            int gen = b.Add(new Particle { Stage = Stage.Generator, Pdg = 211, Charge = 1, Status = ParticleStatus.Primary, Parent = -1 });
            int child = b.Add(new Particle { Stage = Stage.Generator, Pdg = 22, Status = ParticleStatus.Secondary, Parent = gen });
            b.Add(new TrackPoint { Stage = Stage.Generator, Position = new Vec3(1, 2, 3), Owner = new ItemRef(ItemKind.Particle, gen) });
            b.Add(new Hit { Stage = Stage.Simulation, Energy = 0.5, Particle = sim });
            Event e = b.Build();

            Event only = EventMerge.StageOnly(e, Stage.Generator);
            Assert.That(only.Particles.Count, Is.EqualTo(2), "the two generator particles");
            Assert.That(only.Hits.Count, Is.EqualTo(0), "the simulated hit is gone");
            Assert.That(only.Particles.Pdg[0], Is.EqualTo(211));
            Assert.That(only.Particles.Parent[1], Is.EqualTo(0), "the photon's parent is still the pion, now first");
            Assert.That(only.TrackPoints.Count, Is.EqualTo(1));
            Assert.That(only.TrackPoints.Owner[0], Is.EqualTo(new ItemRef(ItemKind.Particle, 0)), "the point still belongs to the pion");

            // Simulating again: the generator stage beside a new simulation holds one simulation, not two.
            var s = new EventBuilder();
            s.Add(new Particle { Stage = Stage.Simulation, Pdg = 11, Charge = -1, Status = ParticleStatus.Secondary, Parent = -1 });
            Event again = EventMerge.Combine(only, s.Build(), e.Header);
            Assert.That(again.Count(ItemKind.Particle, Stage.Simulation), Is.EqualTo(1));
            Assert.That(again.Count(ItemKind.Particle, Stage.Generator), Is.EqualTo(2));
        }
    }
}
