using System;
using System.Collections.Generic;
using NUnit.Framework;
using RootView.EditorTools;
using RootView.Physics;
using RootView.Plots;

namespace RootView.Tests
{
    /// <summary>
    /// Histograms that fill as events play: the same at a given time however the clock got there,
    /// and identical, bin for bin, to the histogram ROOT itself books and fills from the same values.
    /// </summary>
    public sealed class PlotTests
    {
        private static Event WithHits()
        {
            var gun = new ParticleGun { Surfaces = ScoringSurface.Example() };
            var shots = new List<Shot>();
            var random = new System.Random(5);
            for (int i = 0; i < 40; i++)
            {
                bool positive = random.Next(2) == 0;
                shots.Add(new Shot
                {
                    Pdg = positive ? 211 : -211, Charge = positive ? 1 : -1, Mass = 0.13957, Time = 0.05 * i,
                    Momentum = Shot.Direction(0.3 + 3 * random.NextDouble(), 0.4 + 2.3 * random.NextDouble(), -Math.PI + 2 * Math.PI * random.NextDouble()),
                });
            }
            StepperOptions options = StepperOptions.Default;
            options.MaxPathCm = 400;
            return gun.Build(shots, new UniformField(new Vec3(0, 0, -1.7), 160, 200), options);
        }

        private static bool Same(Hist1D a, Hist1D b)
        {
            if (a.Entries != b.Entries || a.Underflow != b.Underflow || a.Overflow != b.Overflow) return false;
            for (int bin = 0; bin < a.X.Bins; bin++)
                if (a.Content(bin) != b.Content(bin)) return false;
            return true;
        }

        private static Hist1D Copy(Hist1D from)
        {
            var copy = new Hist1D("copy", from.X);
            copy.Add(from);
            return copy;
        }

        [Test]
        public void ABinHoldsItsLowerEdgeAndNotItsUpper()
        {
            var bins = new Binning(4, 0, 2);
            Assert.That(bins.Find(0), Is.EqualTo(0));
            Assert.That(bins.Find(0.5), Is.EqualTo(1), "an edge belongs to the bin above it");
            Assert.That(bins.Find(1.9999999), Is.EqualTo(3));
            Assert.That(bins.Find(2), Is.EqualTo(4), "the top edge is overflow");
            Assert.That(bins.Find(-1e-12), Is.EqualTo(-1));
            Assert.That(bins.Find(double.NaN), Is.EqualTo(4));
            Assert.That(AxisTicks.Step(0, 5), Is.EqualTo(1));
            Assert.That(AxisTicks.Step(0, 0.37), Is.EqualTo(0.05).Within(1e-12));
            Assert.That(AxisTicks.Step(-120, 340), Is.EqualTo(100));
            Assert.That(AxisTicks.First(-120, 100), Is.EqualTo(-100));
            Assert.That(AxisTicks.Label(0.15, 0.05), Is.EqualTo("0.15"));
            // ROOT's own way of writing titles, shown as text.
            Assert.That(RootText.Plain("#eta"), Is.EqualTo("η"));
            Assert.That(RootText.Plain("p_{T} [GeV]"), Is.EqualTo("pT [GeV]"));
            Assert.That(RootText.Plain("#chi^{2}"), Is.EqualTo("χ²"));
            Assert.That(RootText.Plain("N_{hits}"), Is.EqualTo("Nhits"));
            Assert.That(RootText.Plain("t [ns]"), Is.EqualTo("t [ns]"));
        }

        [Test]
        public void APlotIsTheSameAtATimeHoweverTheClockGotThere()
        {
            using (new KeptSession())
            {
                Event made = WithHits();
                Assert.That(made.Hits.Count, Is.GreaterThan(80));
                var plot = new LiveHistogram(new HistogramDef { Name = "hit radius", Kind = ItemKind.Hit, X = "r", XBins = new Binning(16, 0, 80) });
                Assert.That(plot.Problem, Is.Null);
                plot.Listen();
                try
                {
                    EventQueue.Push(made);
                    Assert.That(plot.Selected, Is.EqualTo(made.Hits.Count));
                    Assert.That(plot.Filled, Is.EqualTo(0).Or.LessThan(3), "at the event's beginning next to nothing has happened");

                    // The whole event, reached in one go.
                    EventQueue.SetClock(made.TimeMax);
                    Hist1D whole = Copy(plot.OneDimensional);
                    Assert.That(whole.Entries, Is.EqualTo(made.Hits.Count));

                    // Half way, reached forwards in many steps, backwards from the end, and in one jump.
                    // (Half the hits, not half the event: the hits are over long before the tracks have run out.)
                    var hitTimes = new List<double>();
                    for (int i = 0; i < made.Hits.Count; i++) hitTimes.Add(made.Hits.Time[i]);
                    hitTimes.Sort();
                    double half = hitTimes[hitTimes.Count / 2];
                    EventQueue.SetClock(half); // from the end: backwards
                    Hist1D back = Copy(plot.OneDimensional);
                    EventQueue.SetClock(made.TimeMin);
                    Assert.That(plot.OneDimensional.Entries, Is.LessThan(3));
                    for (int step = 1; step <= 50; step++) EventQueue.SetClock(made.TimeMin + (half - made.TimeMin) * step / 50);
                    Hist1D forward = Copy(plot.OneDimensional);
                    EventQueue.SetClock(made.TimeMin);
                    EventQueue.SetClock(half);
                    Hist1D jump = Copy(plot.OneDimensional);
                    Assert.That(forward.Entries, Is.GreaterThan(10).And.LessThan(made.Hits.Count));
                    Assert.That(Same(forward, back), "played forward to half way and scrubbed back to it");
                    Assert.That(Same(forward, jump), "and jumped to it");

                    // Played on to the end again: the whole event, as before.
                    for (int step = 1; step <= 30; step++) EventQueue.SetClock(half + (made.TimeMax - half) * step / 30);
                    Assert.That(Same(plot.OneDimensional, whole), "a replay ends where the first play did");

                    // The filter: hits go with their particles.
                    int negative = 0;
                    for (int i = 0; i < made.Hits.Count; i++)
                        if (made.Particles.Charge[made.Hits.Particle[i]] < 0) negative++;
                    EventFilter.Current = new EventFilter { Positive = false };
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(negative));
                    EventFilter.Current = new EventFilter();
                    Assert.That(Same(plot.OneDimensional, whole));
                }
                finally
                {
                    plot.StopListening();
                }
            }
        }

        [Test]
        public void APlotThatAddsUpKeepsEarlierEventsThroughAScrub()
        {
            using (new KeptSession())
            {
                Event first = WithHits(), second = WithHits();
                var plot = new LiveHistogram(new HistogramDef { Name = "p", Kind = ItemKind.Particle, X = "p", XBins = new Binning(10, 0, 4), Accumulate = true, FillWithClock = false });
                plot.Listen();
                try
                {
                    EventQueue.Push(first);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(40), "not filling with the clock: the whole event at once");
                    EventQueue.Push(second);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(80));
                    EventQueue.SetClock(second.TimeMin);
                    EventQueue.SetClock(second.TimeMax);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(80), "moving the clock adds nothing twice");
                    // Going back to an event that has been added up does not count it again.
                    EventQueue.Push(first);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(80), "the first event again: already counted");
                    Assert.That(plot.Events, Is.EqualTo(2));
                    EventQueue.Push(second);
                    EventQueue.Push(first);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(80));
                    plot.Reset();
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(40), "emptied of earlier events: the current one is still there");
                    plot.Accumulate = false;
                    EventQueue.Push(first);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(40), "not adding up: each event from nothing");
                }
                finally
                {
                    plot.StopListening();
                }
            }
        }

        /// <summary>
        /// An event already added up, played again, fills with the clock like a new one: what it added
        /// is taken out while it is shown and put back when it is left. (Before, it showed the sum and
        /// nothing moved — once every kept event had been played, no plot changed while one played.)
        /// </summary>
        [Test]
        public void AnEventAlreadyAddedUpFillsWithTheClockWhenPlayedAgain()
        {
            using (new KeptSession())
            {
                Event first = WithHits(), second = WithHits();
                var plot = new LiveHistogram(new HistogramDef { Name = "p", Kind = ItemKind.Particle, X = "p", XBins = new Binning(10, 0, 4), Accumulate = true, FillWithClock = true });
                plot.Listen();
                try
                {
                    EventQueue.Push(first);
                    EventQueue.SetClock(first.TimeMax);
                    EventQueue.Push(second);
                    EventQueue.SetClock(second.TimeMax);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(80), "both events, whole");
                    // the first again, from its beginning: the second's 40 and none of the first yet
                    EventQueue.Push(first);
                    EventQueue.SetClock(first.TimeMin - 1);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(40), "the first taken out while it plays again");
                    EventQueue.SetClock(1.0); // the particles start 0.05 ns apart from 0: about half of them
                    double halfway = plot.OneDimensional.Entries;
                    Assert.That(halfway, Is.GreaterThan(40).And.LessThan(80), "growing with the clock");
                    EventQueue.SetClock(first.TimeMax);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(80), "whole again at its end");
                    Assert.That(plot.Events, Is.EqualTo(2));
                    // left half played: all of it is back in the sum, once
                    EventQueue.SetClock(1.0); // the particles start 0.05 ns apart from 0: about half of them
                    EventQueue.Push(second);
                    EventQueue.SetClock(second.TimeMax);
                    Assert.That(plot.OneDimensional.Entries, Is.EqualTo(80), "nothing counted twice, nothing lost");
                }
                finally
                {
                    plot.StopListening();
                }
            }
        }

        [Test]
        public void AThreeDimensionalHistogramIsBinForBinRootsWithValuesAtItsEdges()
        {
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge has not been built");
            Assume.That(Toolchain.BridgeCapabilities.Has("histCheck"), "the bridge was built before it could book a histogram: rebuild it");
            // Hit positions as a detector gives them: many exactly on a symmetry plane (0), and some a
            // rounding error to either side of it — where the division alone picks the wrong bin.
            var definition = new HistogramDef { Kind = ItemKind.Hit, X = "x", Y = "y", Z = "z", XBins = new Binning(24, -300, 300), YBins = new Binning(24, -300, 300), ZBins = new Binning(24, -400, 800) };
            Assert.That(definition.Dimensions, Is.EqualTo(3));
            var xs = new List<double>();
            var ys = new List<double>();
            var zs = new List<double>();
            var ws = new List<double>();
            var random = new Random(11);
            double[] near = { 0, 7.1054273576010023e-16, -2.8421709430404009e-15, -8.8817841970012523e-16, 1.4210854715202005e-15, 25, -25, 24.999999999999996, 300, -300, 299.99999999999994 };
            for (int i = 0; i < 4000; i++)
            {
                xs.Add(i % 5 == 0 ? near[random.Next(near.Length)] : random.NextDouble() * 700 - 350);
                ys.Add(i % 7 == 0 ? near[random.Next(near.Length)] : random.NextDouble() * 700 - 350);
                zs.Add(i % 11 == 0 ? near[random.Next(near.Length)] * 2 : random.NextDouble() * 1400 - 500);
                ws.Add(i % 3 == 0 ? 1 : random.NextDouble() * 2);
            }
            Assert.That(new Binning(24, -300, 300).Find(-2.8421709430404009e-15), Is.EqualTo(11), "just below the edge at 0: the bin below, as ROOT has it");
            Assert.That(new Binning(24, -300, 300).Find(0), Is.EqualTo(12));
            RootCheck check = PlotTools.CheckInRoot(definition, xs.ToArray(), ys.ToArray(), ws.ToArray(), zs.ToArray());
            Assert.That(check.Problem, Is.Null, check.Problem);
            Assert.That(check.Bins, Is.EqualTo(26 * 26 * 26), "every bin, under- and overflows included");
            Assert.That(check.Different, Is.EqualTo(0), check.ToString());
        }

        [Test]
        public void ASetOfPlotsIsWrittenAndReadAsItWas()
        {
            // The file's text alone: the plots of the session (and the windows that show them) are not touched.
            var set = new PlotTools.PlotSet { Name = "test set", Note = "a note" };
            set.Plots.Add(new HistogramDef { Name = "one", Id = "abc", Kind = ItemKind.Hit, X = "edep", XBins = new Binning(30, 0, 0.5), Collection = "SomeHits", Weight = "edep", Accumulate = true });
            set.Plots.Add(new HistogramDef { Name = "cube", Kind = ItemKind.Hit, X = "x", Y = "y", Z = "z", ZBins = new Binning(12, -100, 100), DrawOption = DrawOptions.Box2, InDetectorFrame = true });
            set.Spiders.Add(new SpiderDef { Name = "three", Kind = ItemKind.Particle, Quantities = new List<string> { "p", "pT", "eta" } });
            PlotTools.PlotSet read = PlotTools.Read(PlotTools.Write(set), out string problem);
            Assert.That(read, Is.Not.Null, problem);
            Assert.That(read.Name, Is.EqualTo("test set"));
            Assert.That(read.Note, Is.EqualTo("a note"));
            Assert.That(read.Plots.Count, Is.EqualTo(2));
            Assert.That(read.Spiders.Count, Is.EqualTo(1));
            HistogramDef one = read.Plots[0], cube = read.Plots[1];
            Assert.That(one.Kind, Is.EqualTo(ItemKind.Hit));
            Assert.That(one.Collection, Is.EqualTo("SomeHits"));
            Assert.That(one.Weight, Is.EqualTo("edep"));
            Assert.That(one.XBins.Bins, Is.EqualTo(30));
            Assert.That(one.XBins.High, Is.EqualTo(0.5));
            Assert.That(one.Accumulate);
            Assert.That(cube.Dimensions, Is.EqualTo(3));
            Assert.That(cube.Option, Is.EqualTo(DrawOptions.Box2));
            Assert.That(cube.InDetectorFrame);
            Assert.That(cube.ZBins.Low, Is.EqualTo(-100));
            Assert.That(read.Spiders[0].Quantities, Is.EqualTo(new[] { "p", "pT", "eta" }));
            // A plot made from a read definition is the plot that was saved.
            Assert.That(new LiveHistogram(cube).Problem, Is.Null);
            Assert.That(new LiveHistogram(cube).Dimensions, Is.EqualTo(3));

            Assert.That(PlotTools.Read("{ \"something\": \"else\" }", out problem), Is.Null, "a file that is no set");
            Assert.That(problem, Is.Not.Null);
            Assert.That(PlotTools.Read("not json at all", out problem), Is.Null);
            Assert.That(problem, Is.Not.Null);
        }

        [Test]
        public void ADefinitionThatCannotBeMadeSaysWhy()
        {
            Assert.That(new LiveHistogram(new HistogramDef { Kind = ItemKind.Hit, X = "pT" }).Problem, Does.Contain("no quantity 'pT'"));
            Assert.That(new LiveHistogram(new HistogramDef { Selection = "p >" }).Problem, Does.Contain("Selection"));
            Assert.That(new LiveHistogram(new HistogramDef { XBins = new Binning(10, 2, 2) }).Problem, Does.Contain("no length"));
        }

        /// <summary>
        /// The gate: a histogram filled here and ROOT's own TH1D / TH2D of the same binning, filled
        /// with the same values in the same order, hold the same numbers in every bin — at edges,
        /// under and over the axis, with weights of both signs and a value that is not a number.
        /// </summary>
        [Test]
        public void AHistogramIsBinForBinWhatRootMakesOfTheSameValues()
        {
            Toolchain.Refresh();
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge has not been built");
            Assume.That(Toolchain.BridgeCapabilities.Has("histCheck"), "the bridge was built before it could book a histogram: rebuild it");

            // Awkward values on purpose: exact edges, the ends of the axis, beyond them, NaN.
            var xs = new List<double> { 0, 0.25, 0.5, 0.75, 1, -0.1, 1.1, double.NaN, 0.24999999999999997, 0.1 + 0.2, 1 - 1e-16, 0.9999999999999999, -0.0 };
            var ws = new List<double>();
            var random = new System.Random(17);
            for (int i = 0; i < 5000; i++) xs.Add(-0.2 + 1.4 * random.NextDouble());
            for (int i = 0; i < xs.Count; i++) ws.Add(i % 7 == 0 ? -0.5 : 0.25 + random.NextDouble());
            var definition = new HistogramDef { X = "p", XBins = new Binning(37, 0, 1) };
            RootCheck one = PlotTools.CheckInRoot(definition, xs.ToArray(), new double[xs.Count], ws.ToArray());
            UnityEngine.Debug.Log($"RootView plot test — TH1D, {xs.Count} weighted values, 37 bins: {one}");
            Assert.That(one.Problem, Is.Null);
            Assert.That(one.Bins, Is.EqualTo(39));
            Assert.That(one.Identical, one.ToString());

            var ys = new List<double>();
            for (int i = 0; i < xs.Count; i++) ys.Add(i < 13 ? xs[(i + 3) % 13] * 2 - 0.5 : -1 + 3 * random.NextDouble());
            var two = new HistogramDef { X = "p", Y = "eta", XBins = new Binning(21, 0, 1), YBins = new Binning(13, -0.5, 1.5) };
            RootCheck both = PlotTools.CheckInRoot(two, xs.ToArray(), ys.ToArray(), ws.ToArray());
            UnityEngine.Debug.Log($"RootView plot test — TH2D, {xs.Count} weighted values, 21 x 13 bins: {both}");
            Assert.That(both.Problem, Is.Null);
            Assert.That(both.Bins, Is.EqualTo(23 * 15));
            Assert.That(both.Identical, both.ToString());

            // And a live plot of a real event, checked the way the Plots window's button does.
            using (new KeptSession())
            {
                var plot = new LiveHistogram(new HistogramDef { Name = "eta", Kind = ItemKind.Particle, X = "eta", XBins = new Binning(24, -2, 2), Selection = "pT > 0.5", Weight = "p" });
                plot.Listen();
                try
                {
                    Event made = WithHits();
                    EventQueue.Push(made);
                    EventQueue.SetClock(made.TimeMax);
                    RootCheck live = PlotTools.CheckInRoot(plot);
                    UnityEngine.Debug.Log($"RootView plot test — a live plot of eta for pT > 0.5, weighted by p: {plot.Selected} particles; {live}");
                    Assert.That(live.Identical, live.ToString());
                    Assert.That(live.RootEntries, Is.EqualTo(plot.OneDimensional.Entries));
                }
                finally
                {
                    plot.StopListening();
                }
            }
        }
    }
}
