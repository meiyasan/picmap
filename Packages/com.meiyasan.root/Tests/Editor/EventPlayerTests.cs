using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RootView.Physics;
using RootView.Rendering;

namespace RootView.Tests
{
    /// <summary>
    /// Playing events and choosing what of them is shown: the written selection, the filter, the
    /// player's list and clock, and events written out and read back.
    /// </summary>
    public sealed class EventPlayerTests
    {
        private static StepperOptions Short
        {
            get
            {
                StepperOptions options = StepperOptions.Default;
                options.MaxPathCm = 200;
                return options;
            }
        }

        // pi+ at 1 GeV/c across the beam, pi- at 3 GeV/c forward (theta 30 degrees), a 0.5 GeV photon backward.
        private static Event Three(ParticleGun gun = null)
        {
            var shots = new List<Shot>
            {
                new Shot { Pdg = 211, Charge = +1, Mass = 0.13957, Momentum = Shot.Direction(1.0, Math.PI / 2, 0) },
                new Shot { Pdg = -211, Charge = -1, Mass = 0.13957, Momentum = Shot.Direction(3.0, Math.PI / 6, 1.0) },
                new Shot { Pdg = 22, Momentum = Shot.Direction(0.5, 2.5, -2.0), Time = 1.5 },
            };
            return (gun ?? new ParticleGun()).Build(shots, new UniformField(new Vec3(0, 0, 1.7)), Short);
        }

        // ---- the written selection ---------------------------------------------------------------

        [TestCase("1 + 2 * 3", 7.0)]
        [TestCase("(1 + 2) * 3", 9.0)]
        [TestCase("-2 * -3 - 4 / 8", 5.5)]
        [TestCase("2 < 3 && 3 < 2", 0.0)]
        [TestCase("2 < 3 || 3 < 2", 1.0)]
        [TestCase("!(2 < 3)", 0.0)]
        [TestCase("1 != 2", 1.0)]
        [TestCase("1 + 1 == 2 && 2 >= 2 && 1 <= 1", 1.0)]
        [TestCase("1 || 0 && 0", 1.0)] // && binds tighter than ||, as in C++
        [TestCase("pow(2, 10) + hypot(3, 4)", 1029.0)]
        [TestCase("abs(-1.5e1) + sqrt(16) + min(2, 7) + max(2, 7)", 28.0)]
        [TestCase("1e-3 * 1E3 + .5", 1.5)]
        public void AnExpressionIsWorkedOutAsCppWould(string text, double expected)
        {
            Expression expression = Expression.Compile(text, ItemKind.Particle);
            Assert.That(expression.Evaluate(Event.Empty, 0), Is.EqualTo(expected).Within(1e-12));
        }

        [Test]
        public void AnExpressionReadsTheItemsQuantities()
        {
            Event made = Three();
            Expression pT = Expression.Compile("sqrt(px*px + py*py)", ItemKind.Particle);
            Expression eta = Expression.Compile("-log(tan(theta / 2))", ItemKind.Particle);
            Assert.That(pT.Quantities.Count, Is.EqualTo(2), "each quantity is looked up once");
            for (int i = 0; i < made.Particles.Count; i++)
            {
                Assert.That(pT.Evaluate(made, i), Is.EqualTo(Quantities.Get(ItemKind.Particle, "pT").Evaluate(made, i)).Within(1e-12));
                Assert.That(eta.Evaluate(made, i), Is.EqualTo(Quantities.Get(ItemKind.Particle, "eta").Evaluate(made, i)).Within(1e-9));
            }
            Expression central = Expression.Compile("pT > 0.2 && abs(eta) < 1", ItemKind.Particle);
            Assert.That(central.Passes(made, 0), "the pion across the beam: pT 1, eta 0");
            Assert.That(central.Passes(made, 1), Is.False, "the forward pion: eta 1.32");
            Assert.That(Expression.Compile("pdg == 22 && charge == 0", ItemKind.Particle).Passes(made, 2));
        }

        [TestCase("", "empty")]
        [TestCase("pT >", "missing")]
        [TestCase("(pT > 1", "')'")]
        [TestCase("momentum > 1", "no quantity 'momentum'")]
        [TestCase("sqr(pT)", "no function 'sqr'")]
        [TestCase("pow(2)", "takes 2")]
        [TestCase("pT > 1 1", "Unexpected")]
        [TestCase("pT $ 1", "Unexpected")]
        public void WhatCannotBeReadIsSaidWithItsPlace(string text, string says)
        {
            Assert.That(Expression.TryCompile(text, ItemKind.Particle, out Expression expression, out string error), Is.False);
            Assert.That(expression, Is.Null);
            Assert.That(error, Does.Contain(says));
            Assert.That(error, Does.Contain("at character"));
        }

        [Test]
        public void TheClockPacesByActivityAndRunsBackwards()
        {
            // 200 hits within the first 10 ns, one straggler at 1000 ns: an event 1 µs long whose
            // whole action is over in 1 % of it.
            var b = new EventBuilder();
            for (int i = 0; i < 200; i++) b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(i, 0, 0), Time = 10.0 * i / 199, Particle = -1 });
            b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(0, 0, 1000), Time = 1000, Particle = -1 });
            Event e = b.Build();
            double pace = EventPlayer.Pace;
            using (new KeptSession())
            try
            {
                EventPlayer.Add(e);
                EventPlayer.Show(0, false);
                EventPlayer.Loop = false;
                EventPlayer.Continuous = false;
                EventPlayer.Duration = 4;
                EventPlayer.SecondsPerMicrosecond = 0; // a fixed duration, whatever the event's span
                EventPlayer.Speed = 1;

                EventPlayer.Pace = 0; // by time: half the duration is half the span
                EventPlayer.Restart();
                EventPlayer.Play();
                EventPlayer.Advance(2.0);
                Assert.That(EventQueue.Clock, Is.EqualTo(500).Within(1e-6));

                EventPlayer.Pace = 1; // by activity: half the duration is half the hits — about 5 ns in
                EventPlayer.Restart();
                EventPlayer.Play();
                EventPlayer.Advance(2.0);
                Assert.That(EventQueue.Clock, Is.InRange(4.5, 5.5), "half the hits have appeared half-way through the playing time");
                EventPlayer.Advance(1.0);
                Assert.That(EventQueue.Clock, Is.InRange(7.0, 8.0), "three quarters: still within the action");
                EventPlayer.Advance(1.5);
                Assert.That(EventQueue.Clock, Is.EqualTo(1000).Within(1e-6), "the end is the end whatever the pace");
                Assert.That(EventPlayer.Playing, Is.False);
                Assert.That(EventPlayer.ClockAt(e, EventPlayer.ProgressAt(e, 7.3)), Is.EqualTo(7.3).Within(1e-6), "progress and clock are each other's inverse");
                Assert.That(EventPlayer.Progress, Is.EqualTo(1).Within(1e-9));

                // Backwards: from the end, to the beginning, then stopped.
                EventPlayer.Speed = -1;
                EventPlayer.Play();
                Assert.That(EventQueue.Clock, Is.EqualTo(1000).Within(1e-6), "starts from the end when it was there");
                EventPlayer.Advance(2.0);
                Assert.That(EventQueue.Clock, Is.InRange(4.5, 5.5));
                EventPlayer.Advance(3.0);
                Assert.That(EventQueue.Clock, Is.EqualTo(0).Within(1e-6));
                Assert.That(EventPlayer.Playing, Is.False);
                EventPlayer.Loop = true;
                EventPlayer.Play();
                Assert.That(EventQueue.Clock, Is.EqualTo(1000).Within(1e-6), "at the beginning, running backwards: from the end");
                EventPlayer.Advance(4.5);
                Assert.That(EventPlayer.Playing, "looping backwards goes round to the end again");
                Assert.That(EventQueue.Clock, Is.EqualTo(1000).Within(1e-6));
                EventPlayer.Advance(1.0);
                Assert.That(EventQueue.Clock, Is.InRange(7.0, 8.0));
            }
            finally
            {
                EventPlayer.Pace = pace;
            }
        }

        [Test]
        public void QuietStretchesAreNotWaitedThrough()
        {
            // 200 hits within the first 10 ns, two stragglers at 400 and 1000 ns: 1 ns = 10 ms makes it
            // 10 s, of which 9.9 s show nothing new
            var b = new EventBuilder();
            for (int i = 0; i < 200; i++) b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(i, 0, 0), Time = 10.0 * i / 199, Particle = -1 });
            b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(0, 0, 400), Time = 400, Particle = -1 });
            b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(0, 0, 1000), Time = 1000, Particle = -1 });
            Event e = b.Build();
            using (new KeptSession())
            {
                EventPlayer.Add(e);
                EventPlayer.Show(0, false);
                EventPlayer.AtTheEnd = EventPlayer.EndAction.Stop;
                EventPlayer.SecondsPerNanosecond = 0.01;
                EventPlayer.Speed = 1;
                Assert.That(EventPlayer.DurationOf(e), Is.EqualTo(10).Within(1e-9));

                double PlayThrough()
                {
                    EventPlayer.Restart();
                    EventPlayer.Play();
                    double t = 0;
                    while (EventPlayer.Playing && t < 60) { EventPlayer.Advance(0.02); t += 0.02; }
                    return t;
                }

                EventPlayer.SkipQuiet = false;
                Assert.That(PlayThrough(), Is.EqualTo(10).Within(0.05), "evenly: the whole 10 s");

                EventPlayer.SkipQuiet = true;
                // with 202 points and its two ends, 99 % is reached among the first hits: then the end
                double played = PlayThrough();
                Assert.That(played, Is.LessThan(0.5), "the action, then the end");
                Assert.That(EventQueue.Clock, Is.EqualTo(1000).Within(1e-6), "and the end is the whole event");
                Assert.That(EventPlayer.PlayedSecondsOf(e), Is.EqualTo(played).Within(0.1), "as the window says it will take");

                // while things happen the pace is as set: 1 ns = 10 ms, so 5 ns in 50 ms
                EventPlayer.Restart();
                EventPlayer.Play();
                EventPlayer.Advance(0.05);
                Assert.That(EventQueue.Clock, Is.EqualTo(5).Within(1e-6));
                EventPlayer.Pause();
            }
        }

        [Test]
        public void AnEventWhoseItemsShareOneTimeStillPlaysThrough()
        {
            // Four points at one time, between an early and a late one: paced by activity, the clock
            // stands at 718.9 ns over most of the play — and must still go on past it.
            var b = new EventBuilder();
            b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(0, 0, 0), Time = 0, Particle = -1 });
            for (int i = 0; i < 4; i++) b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(i, 0, 0), Time = 718.9, Particle = -1 });
            b.Add(new Hit { Stage = Stage.Simulation, Position = new Vec3(9, 0, 0), Time = 1999.8, Particle = -1 });
            double pace = EventPlayer.Pace;
            using (new KeptSession())
            try
            {
                EventPlayer.Add(b.Build());
                EventPlayer.Show(0, false);
                EventPlayer.Loop = false;
                EventPlayer.Continuous = false;
                EventPlayer.Duration = 4;
                EventPlayer.SecondsPerMicrosecond = 0; // a fixed duration, whatever the event's span
                EventPlayer.Speed = 1;
                EventPlayer.Pace = 1;
                EventPlayer.Restart();
                EventPlayer.Play();
                var seen = new List<double>();
                for (int frame = 0; frame < 60; frame++)
                {
                    EventPlayer.Advance(0.1);
                    seen.Add(EventQueue.Clock);
                }
                Assert.That(seen[seen.Count - 1], Is.EqualTo(1999.8).Within(1e-6), "the end is reached in the 4 s it takes");
                Assert.That(EventPlayer.Playing, Is.False);
                Assert.That(seen.FindAll(t => System.Math.Abs(t - 718.9) < 1e-9).Count, Is.InRange(10, 30), "it dwells where everything happens, and leaves");
            }
            finally
            {
                EventPlayer.Pace = pace;
            }
        }

        // ---- the filter --------------------------------------------------------------------------

        [Test]
        public void AHiddenCollectionHidesItsItemsAndNothingElse()
        {
            var b = new EventBuilder();
            b.Add(new Particle { Stage = Stage.Generator, Collection = "MCParticles", Pdg = 211, Charge = 1, Status = ParticleStatus.Primary, Momentum = new Vec3(1, 0, 0), Parent = -1 });
            b.Add(new Hit { Stage = Stage.Simulation, Collection = "VertexBarrelHits", Position = new Vec3(4, 0, 0), Particle = 0 });
            b.Add(new Hit { Stage = Stage.Simulation, Collection = "SiBarrelHits", Position = new Vec3(30, 0, 0), Particle = 0 });
            b.Add(new Hit { Stage = Stage.Reconstruction, Collection = "SiBarrelTrackerRecHits", Position = new Vec3(30, 0, 0), Particle = -1 });
            b.Add(new Cluster { Stage = Stage.Reconstruction, Collection = "EcalClusters", Position = new Vec3(90, 0, 0), Energy = 1 });
            b.Add(new TrackPoint { Stage = Stage.Reconstruction, Collection = "CentralTracks", Position = new Vec3(0, 0, 0), Owner = new ItemRef(ItemKind.Track, 0) });
            b.Add(new Track { Stage = Stage.Reconstruction, Collection = "CentralTracks", QOverP = 1, FirstPoint = 0, PointCount = 1 });
            Event e = b.Build();
            var filter = new EventFilter();
            Assert.That(filter.IsOpen);
            filter.HiddenCollections.Add("SiBarrelHits");
            filter.HiddenCollections.Add("CentralTracks");
            Assert.That(filter.IsOpen, Is.False);
            Assert.That(filter.PassesHit(e, 0), "another collection's hit");
            Assert.That(filter.PassesHit(e, 1), Is.False, "the hidden collection's hit");
            Assert.That(filter.PassesHit(e, 2), "the reconstructed hits are a collection of their own, whatever their name shares");
            Assert.That(filter.PassesCluster(e, 0));
            Assert.That(filter.PassesTrack(e, 0), Is.False);
            Assert.That(filter.Passes(e, new ItemRef(ItemKind.Track, 0), Stage.Reconstruction), Is.False, "and so its points");
            Assert.That(filter.PassesParticle(e, 0), "the particle is not of a hidden collection");
            filter.HiddenCollections.Add("MCParticles");
            Assert.That(filter.PassesParticle(e, 0), Is.False);
            Assert.That(filter.PassesHit(e, 0), Is.False, "a hit of a hidden particle goes with it");
            Assert.That(filter.PassesHit(e, 2), "a hit of no particle does not");
        }

        [Test]
        public void TheFilterKeepsWhatEverySwitchAllows()
        {
            Event made = Three();
            var filter = new EventFilter();
            Assert.That(filter.IsOpen);
            Assert.That(filter.CountPassing(made), Is.EqualTo(3));

            filter.Neutral = false;
            Assert.That(filter.IsOpen, Is.False);
            Assert.That(filter.PassesParticle(made, 2), Is.False, "the photon");
            Assert.That(filter.CountPassing(made), Is.EqualTo(2));
            filter.Neutral = true;

            filter.HiddenPdg.Add(-211);
            Assert.That(filter.PassesParticle(made, 1), Is.False);
            Assert.That(filter.PassesParticle(made, 0), "the sign is part of the code: pi+ stays");
            filter.HiddenPdg.Clear();

            // A range on p: 0.8 to 2 GeV/c keeps only the 1 GeV/c pion.
            filter.Ranges.Clear();
            filter.Ranges.Add(new QuantityRange("p", 0.8, 2, true));
            Assert.That(filter.CountPassing(made), Is.EqualTo(1));
            Assert.That(filter.PassesParticle(made, 0));
            filter.Ranges[0].On = false;
            Assert.That(filter.CountPassing(made), Is.EqualTo(3), "a range that is off keeps everything");

            filter.Generator = false;
            Assert.That(filter.CountPassing(made), Is.EqualTo(0), "the gun's particles are the generator stage");
            filter.Generator = true;

            filter.Selection = "p > 2 || charge == 0";
            Assert.That(filter.SelectionError, Is.Null);
            Assert.That(filter.PassesParticle(made, 0), Is.False);
            Assert.That(filter.PassesParticle(made, 1) && filter.PassesParticle(made, 2));
            // Both must hold.
            filter.Positive = filter.Negative = false;
            Assert.That(filter.CountPassing(made), Is.EqualTo(1));

            // A selection that does not read says so and selects everything, rather than nothing.
            filter.Positive = filter.Negative = true;
            filter.Selection = "p >";
            Assert.That(filter.SelectionError, Is.Not.Null);
            Assert.That(filter.CountPassing(made), Is.EqualTo(3));
        }

        [Test]
        public void TheLayerDrawsOnlyWhatTheFilterLetsThrough()
        {
            var host = new UnityEngine.GameObject("RootView test tracks") { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            var kept = new KeptSession();
            try
            {
                var layer = host.AddComponent<TrackLayer>();
                EventQueue.Push(Three());
                Assert.That(layer.Tracks, Is.EqualTo(3));
                Assert.That(layer.Filtered, Is.EqualTo(0));

                EventFilter.Current.Selection = "abs(eta) < 1";
                EventFilter.NotifyChanged();
                Assert.That(layer.Tracks, Is.EqualTo(1), "only the pion across the beam");
                Assert.That(layer.Filtered, Is.EqualTo(2));

                EventFilter.Current = new EventFilter { Positive = false };
                Assert.That(layer.Tracks, Is.EqualTo(2));
                Assert.That(layer.Filtered, Is.EqualTo(1));

                // Filtered and hidden by the style are told apart.
                ParticleStyleTable.Current.Rules[1].Visible = false; // negative
                ParticleStyleTable.NotifyChanged();
                Assert.That(layer.Tracks, Is.EqualTo(1));
                Assert.That(layer.Filtered, Is.EqualTo(1));
                Assert.That(layer.Hidden, Is.EqualTo(1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                kept.Dispose();
            }
        }

        // ---- the player --------------------------------------------------------------------------

        [Test]
        public void ThePlayerKeepsWhatIsPublishedAndShowsAnyOfItAgain()
        {
            using (new KeptSession())
            {
                EventPlayer.Listen();
                EventPlayer.Clear();
                var gun = new ParticleGun();
                EventQueue.Attach(gun);
                try
                {
                    var made = new List<Event>();
                    for (int i = 0; i < 3; i++)
                        made.Add(gun.Fire(new List<Shot> { new Shot { Pdg = 211, Charge = 1, Mass = 0.13957, Momentum = Shot.Direction(1 + i, 1.2, i) } }, new UniformField(new Vec3(0, 0, 1.7)), Short));
                    Assert.That(EventPlayer.Events.Count, Is.EqualTo(3), "each event fired is kept");
                    Assert.That(EventPlayer.Index, Is.EqualTo(2), "and the last is the one shown");
                    Assert.That(EventQueue.Current, Is.SameAs(made[2]));

                    EventPlayer.Loop = false;
                    Assert.That(EventPlayer.Next(), "after the last comes the first, whether or not the player loops");
                    Assert.That(EventPlayer.Index, Is.EqualTo(0));
                    Assert.That(EventPlayer.Previous(), "and before the first, the last");
                    Assert.That(EventPlayer.Index, Is.EqualTo(2));
                    Assert.That(EventPlayer.Previous());
                    Assert.That(EventQueue.Current, Is.SameAs(made[1]));
                    Assert.That(EventPlayer.Events.Count, Is.EqualTo(3), "showing one again does not keep it twice");
                    Assert.That(EventQueue.Clock, Is.EqualTo(made[1].TimeMin), "an event is shown from its beginning");
                    EventPlayer.Loop = true;
                    EventPlayer.Show(2);
                    Assert.That(EventPlayer.Next());
                    Assert.That(EventPlayer.Index, Is.EqualTo(0), "looping too, the first follows the last");

                    EventPlayer.Remove(0);
                    Assert.That(EventPlayer.Events.Count, Is.EqualTo(2));
                    Assert.That(EventQueue.Current, Is.SameAs(made[1]), "the one shown was forgotten: its neighbour is shown");

                    // several forgotten at once: the one shown stays if it is not among them
                    var more = new List<Event>();
                    for (int i = 0; i < 3; i++)
                        more.Add(gun.Fire(new List<Shot> { new Shot { Pdg = 22, Momentum = new Vec3(0, 1 + i, 1) } }, new NoField(), Short));
                    EventPlayer.Show(3);
                    EventPlayer.Remove(new HashSet<Event> { more[0] });
                    Assert.That(EventPlayer.Events.Count, Is.EqualTo(4));
                    Assert.That(EventPlayer.Index, Is.EqualTo(2), "the one shown is still shown, at its new place");
                    Assert.That(EventQueue.Current, Is.SameAs(more[1]));
                    EventPlayer.Remove(new HashSet<Event> { more[1], more[2] });
                    Assert.That(EventPlayer.Events.Count, Is.EqualTo(2));
                    Assert.That(EventQueue.Current, Is.SameAs(made[2]), "the one shown was among them: what is left in its place is shown");

                    EventPlayer.Capacity = 2;
                    gun.Fire(new List<Shot> { new Shot { Pdg = 22, Momentum = new Vec3(0, 0, 1) } }, new NoField(), Short);
                    Assert.That(EventPlayer.Events.Count, Is.EqualTo(2), "no more are kept than the capacity; the oldest goes");
                    Assert.That(EventPlayer.Events[0], Is.SameAs(made[2]));
                    Assert.That(EventPlayer.Index, Is.EqualTo(1));

                    EventPlayer.Clear();
                    Assert.That(EventPlayer.Events.Count, Is.EqualTo(0));
                    Assert.That(EventQueue.Current.IsEmpty);
                }
                finally
                {
                    EventPlayer.Capacity = 200;
                    EventQueue.Detach(gun);
                }
            }
        }

        [Test]
        public void AtTheEndItStopsLoopsOrGoesOnAsChosen()
        {
            using (new KeptSession())
            {
                EventPlayer.Listen();
                var gun = new ParticleGun();
                EventQueue.Attach(gun);
                try
                {
                    Event first = gun.Fire(new List<Shot> { new Shot { Pdg = 211, Charge = 1, Mass = 0.13957, Momentum = Shot.Direction(1, 1.2, 0) } }, new UniformField(new Vec3(0, 0, 1.7)), Short);
                    gun.Fire(new List<Shot> { new Shot { Pdg = 2212, Charge = 1, Mass = 0.938272, Momentum = Shot.Direction(0.4, 1.2, 0) } }, new UniformField(new Vec3(0, 0, 1.7)), Short);
                    EventPlayer.KeepTime = false;

                    void PlayPastTheEnd()
                    {
                        EventPlayer.Show(0, false);
                        EventPlayer.Seek(first.TimeMax - 1e-6);
                        EventPlayer.Play();
                        EventPlayer.Advance(1.0);
                    }

                    EventPlayer.AtTheEnd = EventPlayer.EndAction.Stop;
                    Assert.That(EventPlayer.Loop || EventPlayer.Continuous, Is.False, "Stop: neither loop nor in turn");
                    PlayPastTheEnd();
                    Assert.That(EventPlayer.Playing, Is.False, "stopped");
                    Assert.That(EventPlayer.Index, Is.EqualTo(0));
                    Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMax).Within(1e-9), "at its end, the event whole");

                    EventPlayer.AtTheEnd = EventPlayer.EndAction.Loop;
                    PlayPastTheEnd();
                    Assert.That(EventPlayer.Playing, "still playing");
                    Assert.That(EventPlayer.Index, Is.EqualTo(0), "the same event");
                    Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMin).Within(1e-9), "from its beginning again");

                    EventPlayer.AtTheEnd = EventPlayer.EndAction.Next;
                    PlayPastTheEnd();
                    Assert.That(EventPlayer.Playing);
                    Assert.That(EventPlayer.Index, Is.EqualTo(1), "the next event");
                    Assert.That(EventPlayer.AtTheEnd, Is.EqualTo(EventPlayer.EndAction.Next));
                    EventPlayer.Pause();

                    // End holds for the events gone to after it, until the clock is moved again
                    EventPlayer.Show(0, false);
                    EventPlayer.End();
                    Assert.That(EventPlayer.AtEnd);
                    Assert.That(EventPlayer.Next());
                    Event second = EventQueue.Current;
                    Assert.That(EventQueue.Clock, Is.EqualTo(second.TimeMax).Within(1e-9), "the next event at its end too");
                    Assert.That(EventPlayer.Playing, Is.False);
                    Assert.That(EventPlayer.Previous());
                    Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMax).Within(1e-9), "and the one before");
                    EventPlayer.Step(-0.1);
                    Assert.That(EventPlayer.AtEnd, Is.False, "a step lets go of it");
                    EventPlayer.KeepTime = false;
                    Assert.That(EventPlayer.Next());
                    Assert.That(EventQueue.Clock, Is.EqualTo(second.TimeMin).Within(1e-9), "then events start at their beginning again");
                }
                finally
                {
                    EventQueue.Detach(gun);
                }
            }
        }

        [Test]
        public void GoingToAnotherEventKeepsTheTimeButPlayingInTurnDoesNot()
        {
            using (new KeptSession())
            {
                EventPlayer.Listen();
                var gun = new ParticleGun();
                EventQueue.Attach(gun);
                try
                {
                    // Two events of different lengths: a slow particle makes the second longer.
                    Event first = gun.Fire(new List<Shot> { new Shot { Pdg = 211, Charge = 1, Mass = 0.13957, Momentum = Shot.Direction(1, 1.2, 0) } }, new UniformField(new Vec3(0, 0, 1.7)), Short);
                    Event second = gun.Fire(new List<Shot> { new Shot { Pdg = 2212, Charge = 1, Mass = 0.938272, Momentum = Shot.Direction(0.4, 1.2, 0) } }, new UniformField(new Vec3(0, 0, 1.7)), Short);
                    Assert.That(second.TimeMax - second.TimeMin, Is.GreaterThan(first.TimeMax - first.TimeMin));

                    EventPlayer.KeepTime = true;
                    EventPlayer.Show(0, false);
                    EventPlayer.Seek(first.TimeMin + 2.5);
                    Assert.That(EventPlayer.Next());
                    Assert.That(EventQueue.Clock - second.TimeMin, Is.EqualTo(2.5).Within(1e-9), "the next event at the same time into it");
                    EventPlayer.Seek(second.TimeMax);
                    Assert.That(EventPlayer.Previous());
                    Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMax).Within(1e-9), "a time past the end of a shorter event is its end");

                    // Played in turn, each event still starts at its beginning: kept time would end it at once.
                    EventPlayer.Continuous = true;
                    EventPlayer.Loop = false;
                    EventPlayer.Seek(first.TimeMax - 1e-6);
                    EventPlayer.Play();
                    EventPlayer.Advance(1.0);
                    Assert.That(EventPlayer.Index, Is.EqualTo(1));
                    Assert.That(EventQueue.Clock, Is.EqualTo(second.TimeMin).Within(1e-9), "in turn: from its beginning");
                    EventPlayer.Pause();

                    EventPlayer.KeepTime = false;
                    EventPlayer.Seek(second.TimeMin + 1);
                    Assert.That(EventPlayer.Previous());
                    Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMin), "without keeping time, from its beginning");
                }
                finally
                {
                    EventQueue.Detach(gun);
                }
            }
        }

        [Test]
        public void TheClockMovesByTheTimeItIsToldHasPassed()
        {
            using (new KeptSession())
            {
                EventPlayer.Listen();
                EventPlayer.Clear();
                Event first = Three(), second = Three();
                EventPlayer.Add(first);
                EventPlayer.Add(second);
                Assert.That(EventPlayer.Index, Is.EqualTo(-1), "added, not shown");
                EventPlayer.Show(0);
                double span = first.TimeMax - first.TimeMin;
                Assert.That(span, Is.GreaterThan(1));

                EventPlayer.Duration = 4;
                EventPlayer.SecondsPerMicrosecond = 0; // a fixed duration, whatever the event's span
                EventPlayer.Speed = 1;
                EventPlayer.Loop = false;
                EventPlayer.Continuous = false;
                Assert.That(EventPlayer.Advance(1), Is.False, "paused: time does not move");
                EventPlayer.Play();
                Assert.That(EventPlayer.Advance(1));
                Assert.That(EventPlayer.Progress, Is.EqualTo(0.25).Within(1e-12), "a quarter of four seconds");
                EventPlayer.Speed = 2;
                EventPlayer.Advance(0.5);
                Assert.That(EventPlayer.Progress, Is.EqualTo(0.5).Within(1e-12), "at double speed half a second is a quarter more");
                EventPlayer.Speed = 1;

                // To the end: it stops there.
                EventPlayer.Advance(10);
                Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMax));
                Assert.That(EventPlayer.Playing, Is.False);

                // Looping: back to the beginning, still playing.
                EventPlayer.Loop = true;
                EventPlayer.Play();
                Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMin), "played from the end, it starts again");
                EventPlayer.Advance(10);
                Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMin));
                Assert.That(EventPlayer.Playing);

                // Loop wins over In turn: the event shown repeats.
                EventPlayer.Continuous = true;
                EventPlayer.Advance(10);
                Assert.That(EventPlayer.Index, Is.EqualTo(0), "loop and in turn: the same event again");
                Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMin));

                // In turn alone: the end of one event is the beginning of the next, and after the last the first.
                EventPlayer.Loop = false;
                EventPlayer.Advance(10);
                Assert.That(EventPlayer.Index, Is.EqualTo(1));
                Assert.That(EventQueue.Current, Is.SameAs(second));
                Assert.That(EventPlayer.Playing);
                EventPlayer.Advance(10);
                Assert.That(EventPlayer.Index, Is.EqualTo(0), "and round again");
                Assert.That(EventPlayer.Playing);

                // Scrubbing stays inside the event.
                EventPlayer.Seek(first.TimeMax + 100);
                Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMax));
                EventPlayer.Seek(first.TimeMin - 100);
                Assert.That(EventQueue.Clock, Is.EqualTo(first.TimeMin));
            }
        }

        // ---- written out and read back -----------------------------------------------------------

        [Test]
        public void EventsComeBackExactlyAsTheyWereWritten()
        {
            Event gunned = Three();
            var builder = new EventBuilder { Header = new EventHeader { Run = 7, Number = 42, Source = "sim.edm4hep.root", Entry = 5, TimeOrigin = 0.25 } };
            int particle = builder.Add(new Particle { Stage = Stage.Simulation, Collection = "MCParticles", Id = 11, Pdg = 13, Charge = -1, Mass = 0.10566, Status = ParticleStatus.Secondary,
                Vertex = new Vec3(1, 2, 3), Momentum = new Vec3(0.1, -0.2, 3.3), Time = 0.5, Endpoint = new Vec3(4, 5, 600), HasEndpoint = true, Parent = -1 });
            builder.Add(new Hit { Stage = Stage.Simulation, Collection = "VertexBarrelHits", Id = 3, Position = new Vec3(3.6, 0.1, 2), Energy = 1.2e-4, Time = 0.62, CellId = 0xFEDCBA9876543210UL, Particle = particle });
            builder.Add(new Cluster { Stage = Stage.Reconstruction, Collection = "EcalClusters", Id = 1, Position = new Vec3(80, 3, 20), Energy = 2.9, Time = 4.1, Size = 17 });
            int track = builder.Add(new Track { Stage = Stage.Reconstruction, Collection = "CentralTracks", Id = 9, QOverP = -0.31, Theta = 0.07, Phi = -1.1, D0 = 0.002, Z0 = -0.4, Chi2 = 12.5, Ndf = 9, FirstPoint = 0, PointCount = 2 });
            for (int k = 0; k < 2; k++)
                builder.Add(new TrackPoint { Stage = Stage.Reconstruction, Collection = "CentralTracks", Id = k, Position = new Vec3(k, 2 * k, 30 * k), Momentum = new Vec3(0.1, 0.2, 3), HasMomentum = k == 0, Time = k, PathLength = 30.1 * k, Owner = new ItemRef(ItemKind.Track, track) });
            builder.Add(new Link { Stage = Stage.Reconstruction, Collection = "TrackTruth", Id = 0, From = new ItemRef(ItemKind.Track, track), To = new ItemRef(ItemKind.Particle, particle), Weight = 0.97 });
            Event mixed = builder.Build();

            var stream = new MemoryStream();
            EventIO.Write(stream, new[] { gunned, mixed, Event.Empty });
            long size = stream.Length;
            stream.Position = 0;
            List<Event> back = EventIO.Read(stream);
            Assert.That(back.Count, Is.EqualTo(3));
            UnityEngine.Debug.Log($"RootView event file test — {size:N0} bytes for {gunned.ItemCount + mixed.ItemCount:N0} items");

            Same(gunned, back[0]);
            Same(mixed, back[1]);
            Assert.That(back[2].IsEmpty);
            Assert.That(back[1].Header.Source, Is.EqualTo("sim.edm4hep.root"));
            Assert.That(back[1].Header.Number, Is.EqualTo(42));
            Assert.That(back[1].Hits.CellId[0], Is.EqualTo(0xFEDCBA9876543210UL));
            Assert.That(back[1].CollectionName(ItemKind.Cluster, 0), Is.EqualTo("EcalClusters"));
            Assert.That(back[1].TrackPoints.Owner[1], Is.EqualTo(new ItemRef(ItemKind.Track, track)));
            Assert.That(back[1].Links.To[0], Is.EqualTo(new ItemRef(ItemKind.Particle, particle)));

            // A file that is something else, or from another layout, is refused, not misread.
            Assert.Throws<InvalidDataException>(() => EventIO.Read(new MemoryStream(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 })));
            byte[] bytes = stream.ToArray();
            bytes[4] = 99; // the layout's version
            Assert.Throws<InvalidDataException>(() => EventIO.Read(new MemoryStream(bytes)));
        }

        // Every quantity of every item, and the times and counts: bit for bit.
        private static void Same(Event a, Event b)
        {
            Assert.That(b.TimeMin, Is.EqualTo(a.TimeMin));
            Assert.That(b.TimeMax, Is.EqualTo(a.TimeMax));
            Assert.That(b.Header.Entry, Is.EqualTo(a.Header.Entry));
            foreach (ItemKind kind in Enum.GetValues(typeof(ItemKind)))
            {
                Assert.That(b.Count(kind), Is.EqualTo(a.Count(kind)), kind.ToString());
                for (int i = 0; i < a.Count(kind); i++)
                {
                    Assert.That(b.Table(kind).Stage[i], Is.EqualTo(a.Table(kind).Stage[i]));
                    Assert.That(b.Table(kind).Id[i], Is.EqualTo(a.Table(kind).Id[i]));
                    Assert.That(b.CollectionName(kind, i), Is.EqualTo(a.CollectionName(kind, i)));
                }
                foreach (Quantity quantity in Quantities.For(kind))
                    for (int i = 0; i < a.Count(kind); i++)
                    {
                        double was = quantity.Evaluate(a, i), now = quantity.Evaluate(b, i);
                        Assert.That(BitConverter.DoubleToInt64Bits(now), Is.EqualTo(BitConverter.DoubleToInt64Bits(was)), $"{quantity} of item {i}");
                    }
            }
        }
    

        [Test]
        public void ASimulatedEventTakesThePlaceOfTheOneSimulated()
        {
            using (new KeptSession())
            {
                EventPlayer.Listen();
                EventPlayer.Clear();
                Event a = Three(), b = Three(), c = Three(), simulated = Three();
                EventPlayer.Add(a);
                EventPlayer.Add(b);
                EventPlayer.Add(c);
                EventPlayer.Show(1);
                Assert.That(EventPlayer.Replace(b, simulated));
                Assert.That(EventPlayer.Events.Count, Is.EqualTo(3), "in its place, not beside it");
                Assert.That(EventPlayer.Events[1], Is.SameAs(simulated));
                Assert.That(EventPlayer.Events[0], Is.SameAs(a));
                Assert.That(EventPlayer.Events[2], Is.SameAs(c));
                Assert.That(EventPlayer.Index, Is.EqualTo(1));
                Assert.That(EventQueue.Current, Is.SameAs(simulated), "the one shown is shown simulated");
                Assert.That(EventPlayer.Replace(b, Three()), Is.False, "an event no longer kept is not found");
            }
        }
    }
}
