using System;
using System.Collections.Generic;
using RootView.Physics;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// What Fire does, step by step: generation (the particle gun, or the generator particles of an
    /// event file), then simulation (Geant4 in the geometry and field shown) — each with its state,
    /// a line saying what came of it, and its full log, kept until the next Fire and shown in the
    /// Physics window's Gun tab. Reconstruction is an experiment's own algorithms: it is read from
    /// files, never run here. A step that cannot run says why instead.
    /// </summary>
    [InitializeOnLoad]
    public static class FireRun
    {
        public enum State { Idle, Running, Done, Skipped, Failed }

        public sealed class Step
        {
            public string Name;
            public Stage Stage;
            public State State;
            public string Summary = string.Empty;
            public string Log = string.Empty;
            public double Seconds;
        }

        public static readonly Step Generation = new Step { Name = "Generation", Stage = Stage.Generator };
        public static readonly Step Simulation = new Step { Name = "Simulation", Stage = Stage.Simulation };
        public static IReadOnlyList<Step> Steps { get; } = new[] { Generation, Simulation };

        /// <summary>True from Fire until the last step that can run has run.</summary>
        public static bool Running => Generation.State == State.Running || Simulation.State == State.Running;

        private static double simulationStarted;

        static FireRun()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update -= Update;
            EditorApplication.update += Update;
        }

        /// <summary>Why the simulation step cannot run now, or null if it can.</summary>
        public static string SimulationUnavailable =>
            Geant4Tools.UsesNpsim ? "npsim and ddsim are not run from RootView yet: choose RootView's Geant4 run under Simulation."
            : Geant4Tools.Unavailable;

        /// <summary>
        /// Fires: <paramref name="generate"/> makes the events (null and a reason if it cannot), then
        /// they are simulated, as far as that can be done here.
        /// </summary>
        public static void Start(string what, Func<(List<Physics.Event> Made, string Problem)> generate)
        {
            foreach (Step step in Steps) { step.State = State.Idle; step.Summary = string.Empty; step.Log = string.Empty; step.Seconds = 0; }
            double t0 = EditorApplication.timeSinceStartup;
            Generation.State = State.Running;
            List<Physics.Event> made;
            string problem;
            try { (made, problem) = generate(); }
            catch (Exception failure) { made = null; problem = failure.Message; }
            Generation.Seconds = EditorApplication.timeSinceStartup - t0;
            if (made == null || made.Count == 0)
            {
                Generation.State = State.Failed;
                Generation.Summary = problem ?? "Nothing was generated.";
                Simulation.State = State.Skipped;
                Simulation.Summary = "Nothing to simulate: the generation failed.";
                return;
            }
            int primaries = 0;
            var log = new System.Text.StringBuilder();
            foreach (Physics.Event one in made)
            {
                List<int> theirs = Geant4Tools.Primaries(one);
                primaries += theirs.Count;
                log.AppendLine(EventPlayer.Describe(one));
                foreach (int i in theirs)
                {
                    Vec3 p = one.Particles.Momentum[i];
                    log.AppendLine($"  {(EventTools.Particle(one.Particles.Pdg[i])?.Name ?? one.Particles.Pdg[i].ToString())}  p = {p.Magnitude:G4} GeV/c  ({p.X:G3}, {p.Y:G3}, {p.Z:G3})  at ({one.Particles.Vertex[i].X:G3}, {one.Particles.Vertex[i].Y:G3}, {one.Particles.Vertex[i].Z:G3}) cm");
                }
            }
            Generation.State = State.Done;
            Generation.Summary = $"{what}: {made.Count} event" + (made.Count == 1 ? "" : "s") + $", {primaries} primar" + (primaries == 1 ? "y" : "ies") + $" ({Generation.Seconds:F1} s)";
            Generation.Log = log.ToString();

            string cannot = SimulationUnavailable;
            if (cannot != null)
            {
                Simulation.State = State.Skipped;
                Simulation.Summary = cannot;
                return;
            }
            simulationStarted = EditorApplication.timeSinceStartup;
            if (!Geant4Tools.Simulate(made))
            {
                Simulation.State = State.Failed;
                Simulation.Summary = Geant4Tools.Status;
                return;
            }
            Simulation.State = State.Running;
            Simulation.Summary = Geant4Tools.Status;
        }

        private static void Update()
        {
            if (Simulation.State != State.Running) return;
            Simulation.Seconds = EditorApplication.timeSinceStartup - simulationStarted;
            if (Geant4Tools.Running) { Simulation.Summary = Geant4Tools.Status; return; }
            Simulation.State = Geant4Tools.LastFailed ? State.Failed : State.Done;
            Simulation.Summary = Geant4Tools.Status;
            Simulation.Log = Geant4Tools.LastLog;
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
    }
}
