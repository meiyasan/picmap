using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RootView.EditorTools;
using RootView.Physics;
using RootView.Rendering;
using UnityEngine;
using Event = RootView.Physics.Event;
using Outcome = RootView.EditorTools.G4MacroImporter.Outcome;

namespace RootView.Tests
{
    /// <summary>
    /// Geant4 vis.mac files read into RootView's look, against the vocabulary of the Geant4 in use:
    /// a macro written for the purpose, every example macro Geant4 ships, and the step markers they ask for.
    /// </summary>
    public sealed class G4MacroTests
    {
        private static Geant4Vocabulary Vocabulary()
        {
            Geant4Vocabulary vocabulary = Geant4Vocabulary.Current(out string problem);
            Assume.That(vocabulary, Is.Not.Null, problem);
            return vocabulary;
        }

        [Test]
        public void AMacroBecomesTheStyleAndTheFilter()
        {
            Geant4Vocabulary vocabulary = Vocabulary();
            const string macro = @"
/run/initialize
/vis/open TSG
/vis/modeling/trajectories/create/drawByCharge
/vis/modeling/trajectories/create/drawByParticleID mine
/vis/modeling/trajectories/mine/set e- red
/vis/modeling/trajectories/mine/setRGBA gamma 0 1 0 0.5
/vis/modeling/trajectories/mine/set kaon+ magenta
/vis/modeling/trajectories/mine/default/setDrawStepPts true
/vis/modeling/trajectories/mine/default/setStepPtsSize 4
/vis/modeling/trajectories/mine/default/setLineWidth 3
/vis/modeling/trajectories/mine/default/setTimeSliceInterval 0.01 ns
/vis/modeling/trajectories/mine/default/setNothingAtAll 1
/vis/modeling/trajectories/mine/set H2O2 blue
/vis/modeling/trajectories/list
/vis/filtering/trajectories/create/particleFilter
/vis/filtering/trajectories/particleFilter-0/add gamma
/vis/filtering/trajectories/particleFilter-0/invert true
/vis/filtering/trajectories/create/attributeFilter
/vis/filtering/trajectories/attributeFilter-0/setAttribute IMag
/vis/filtering/trajectories/attributeFilter-0/addInterval 2.5 MeV 1000 MeV
";
            G4MacroImporter.Result result = G4MacroImporter.Import(macro, vocabulary);
            Outcome At(string start) => result.Lines.First(l => l.Text.StartsWith(start, StringComparison.Ordinal)).Outcome;

            Assert.AreEqual(2, result.Count(Outcome.Aside), "the run and the viewer are left aside");
            Assert.AreEqual(Outcome.Mapped, At("/vis/modeling/trajectories/mine/set e- red"));
            Assert.AreEqual(Outcome.Rejected, At("/vis/modeling/trajectories/mine/default/setTimeSliceInterval"));
            Assert.AreEqual(Outcome.Rejected, At("/vis/modeling/trajectories/mine/default/setNothingAtAll"), "not a command of this Geant4");
            Assert.AreEqual(Outcome.Rejected, At("/vis/modeling/trajectories/mine/set H2O2"), "not a particle of this Geant4's physics list");
            Assert.AreEqual(Outcome.NoEffect, At("/vis/modeling/trajectories/list"));
            Assert.IsTrue(result.Lines.Where(l => l.Outcome == Outcome.Rejected || l.Outcome == Outcome.Approximated).All(l => !string.IsNullOrEmpty(l.Reason)), "every rejection says why");

            // The style: the model made last, with its own defaults from Geant4 and the macro's changes.
            ParticleStyleTable style = result.Style;
            Assert.IsNotNull(style);
            StyleRule electron = style.Resolve(11, -1, Stage.Simulation), photon = style.Resolve(22, 0, Stage.Simulation), kaon = style.Resolve(321, 1, Stage.Simulation);
            Assert.AreEqual(Color.red, electron.Colour);
            Assert.AreEqual(new Color(0, 1, 0, 0.5f), photon.Colour);
            Assert.AreEqual(vocabulary.Colours["magenta"], kaon.Colour, "kaon+ is Geant4's name for PDG 321");
            Assert.AreEqual(3f, electron.Width);
            Assert.IsTrue(style.StepMarkers);
            Assert.AreEqual(4f, style.StepMarkerSize);
            StyleRule proton = style.Resolve(2212, 1, Stage.Simulation);
            Assert.AreEqual(vocabulary.Defaults["drawByParticleID"].Scheme.First(e => e.Key == "proton").Value, proton.Colour, "what the macro leaves is Geant4's own default");

            // The filter: photons left out, momentum from 2.5 MeV to 1 GeV.
            EventFilter filter = result.Filter;
            Assert.IsNotNull(filter);
            CollectionAssert.Contains(filter.HiddenPdg, 22);
            Assert.That(filter.Selection, Does.Contain("p >= 0.0025").And.Contain("p <= 1"));
            Assert.IsNull(filter.SelectionError, "the selection is one RootView reads");
        }

        [Test]
        public void EveryExampleMacroOfGeant4IsAccountedFor()
        {
            Geant4Vocabulary vocabulary = Vocabulary();
            // The example macros of a Geant4 on this machine, if there is one with examples.
            string examples = Directory.Exists("/Users/marcomeyer/Software/geant") ? Directory.GetDirectories("/Users/marcomeyer/Software/geant", "examples", SearchOption.AllDirectories).FirstOrDefault() : null;
            Assume.That(examples, Is.Not.Null, "no Geant4 examples on this machine");
            int lines = 0, mapped = 0, approximated = 0, rejected = 0, noEffect = 0, unknownCommands = 0, macros = 0;
            foreach (string file in Directory.GetFiles(examples, "*.mac", SearchOption.AllDirectories))
            {
                G4MacroImporter.Result result = G4MacroImporter.Import(File.ReadAllText(file), vocabulary);
                if (result.AboutTrajectories == 0) continue;
                macros++;
                lines += result.AboutTrajectories;
                mapped += result.Count(Outcome.Mapped);
                approximated += result.Count(Outcome.Approximated);
                rejected += result.Count(Outcome.Rejected);
                noEffect += result.Count(Outcome.NoEffect);
                unknownCommands += result.Lines.Count(l => l.Reason != null && l.Reason.StartsWith("not a command of", StringComparison.Ordinal));
                foreach (G4MacroImporter.Line line in result.Lines)
                    if (line.Outcome == Outcome.Rejected || line.Outcome == Outcome.Approximated)
                        Assert.IsNotEmpty(line.Reason, $"{file}:{line.Number} {line.Text}");
            }
            Debug.Log($"RootView: Geant4's example macros — {macros} about trajectories, {lines} lines: {mapped} mapped, {approximated} approximated, {rejected} rejected, {noEffect} of no effect; {unknownCommands} unknown to Geant4 {vocabulary.Geant4}");
            Assert.AreEqual(lines, mapped + approximated + rejected + noEffect, "every line about trajectories has an outcome");
            Assert.AreEqual(0, unknownCommands, "every command the examples use is one this Geant4 has");
            Assert.Greater(mapped, 0.85 * lines, "most are reproduced as Geant4 would draw them");
        }

        [Test]
        public void StepMarkersAreDrawnAtEveryPointOfATrack()
        {
            var host = new GameObject("RootView test tracks") { hideFlags = HideFlags.HideAndDontSave };
            ParticleStyleTable style = ParticleStyleTable.Current;
            try
            {
                using (new KeptSession())
                {
                    var layer = host.AddComponent<TrackLayer>();
                    StepperOptions options = StepperOptions.Default;
                    options.MaxPathCm = 100;
                    Event e = new ParticleGun().Build(new List<Shot> { new Shot { Pdg = 211, Charge = 1, Mass = 0.13957, Momentum = Shot.Direction(1, Math.PI / 2, 0) } }, new UniformField(new Vec3(0, 0, 1.7)), options);
                    ParticleStyleTable markers = ParticleStyleTable.ByCharge();
                    markers.StepMarkers = true;
                    ParticleStyleTable.Current = markers;
                    layer.OnEvent(e);
                    Assert.AreEqual(1, layer.Tracks);
                    Assert.AreEqual(layer.Points, layer.StepMarkers, "a marker at every point of the track");
                    markers.StepMarkers = false;
                    layer.Rebuild();
                    Assert.AreEqual(0, layer.StepMarkers);
                }
            }
            finally
            {
                ParticleStyleTable.Current = style;
                UnityEngine.Object.DestroyImmediate(host);
            }
        }
    }
}
