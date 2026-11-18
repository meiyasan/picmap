using System;
using System.Collections.Generic;

namespace RootView.Physics
{
    /// <summary>A quantity kept between two values: one line of a filter.</summary>
    [Serializable]
    public sealed class QuantityRange
    {
        /// <summary>The <see cref="Physics.Quantity"/>'s name: p, pT, eta, ...</summary>
        public string Quantity = "p";
        public bool On;
        public double Min, Max = 1;

        public QuantityRange() { }

        public QuantityRange(string quantity, double min, double max, bool on = false)
        {
            Quantity = quantity;
            Min = min;
            Max = max;
            On = on;
        }
    }

    /// <summary>
    /// Which particles of an event are shown. Everything that draws or counts a particle asks the
    /// same filter, so that what is seen, listed and (later) plotted is the same selection.
    ///
    /// It is made of the simple switches one reaches for first — charge, stage, primaries only,
    /// kinds of particle switched off, a few quantities kept in a range — and a written selection
    /// over the quantities (<see cref="Expression"/>) for anything else. All of them must hold.
    ///
    /// Plain data, so that it can be kept between sessions and edited in place; call
    /// <see cref="NotifyChanged"/> after editing the current one.
    /// </summary>
    [Serializable]
    public sealed class EventFilter
    {
        public bool Positive = true, Negative = true, Neutral = true;
        public bool Generator = true, Simulation = true, Reconstruction = true;
        /// <summary>Only what the generator made: nothing produced in the detector.</summary>
        public bool PrimariesOnly;
        /// <summary>
        /// The generator has the initial interaction — the incoming beams and what leaves the vertex —
        /// and the simulation takes over from there: while the simulation is shown, a generator
        /// particle that was simulated is not drawn again as the generator's ideal path (the two are
        /// the same particle, and lay over one another); Geant4's transport of it is. Off: both, the
        /// theory's path beside Geant4's.
        /// </summary>
        public bool GeneratorOnlyWhereNotSimulated = true;
        /// <summary>PDG codes switched off, signs included.</summary>
        public List<int> HiddenPdg = new List<int>();

        /// <summary>
        /// Collections (as the file names them: one detector's hits, one algorithm's tracks) switched
        /// off: nothing of them is drawn, counted or plotted. Names, not patterns — what a collection
        /// is called is the file's business.
        /// </summary>
        public List<string> HiddenCollections = new List<string>();
        public List<QuantityRange> Ranges = new List<QuantityRange>
        {
            new QuantityRange("p", 0, 20), new QuantityRange("pT", 0, 20), new QuantityRange("eta", -4, 4),
        };
        /// <summary>A written selection, e.g. <c>pT &gt; 0.2 &amp;&amp; abs(eta) &lt; 1</c>. Empty: none.</summary>
        public string Selection = string.Empty;

        [NonSerialized] private string compiledFrom;
        [NonSerialized] private Expression forParticles, forTracks;
        [NonSerialized] private string error;

        /// <summary>What is wrong with <see cref="Selection"/>, or null. A selection that cannot be read selects everything.</summary>
        public string SelectionError
        {
            get
            {
                Compile();
                return error;
            }
        }

        /// <summary>True if nothing is filtered out.</summary>
        public bool IsOpen
        {
            get
            {
                if (!Positive || !Negative || !Neutral || !Generator || !Simulation || !Reconstruction || PrimariesOnly) return false;
                if (HiddenPdg.Count > 0 || HiddenCollections.Count > 0 || !string.IsNullOrWhiteSpace(Selection)) return false;
                foreach (QuantityRange range in Ranges)
                    if (range != null && range.On) return false;
                return true;
            }
        }

        private void Compile()
        {
            string text = Selection ?? string.Empty;
            if (compiledFrom == text) return;
            compiledFrom = text;
            forParticles = forTracks = null;
            error = null;
            if (text.Trim().Length == 0) return;
            if (!Expression.TryCompile(text, ItemKind.Particle, out forParticles, out error)) return;
            // A reconstructed track has fewer quantities than a particle; a selection that names one
            // it lacks does not apply to it.
            Expression.TryCompile(text, ItemKind.Track, out forTracks, out _);
        }

        /// <summary>One stage alone shown: what a picture for the public shows, so that the generator's truth, a simulation and a reconstruction are never taken for one another.</summary>
        public void ShowOnly(Stage stage)
        {
            Generator = stage == Stage.Generator;
            Simulation = stage == Stage.Simulation;
            Reconstruction = stage == Stage.Reconstruction;
        }

        /// <summary>How many of the three stages are shown.</summary>
        public int StagesShown => (Generator ? 1 : 0) + (Simulation ? 1 : 0) + (Reconstruction ? 1 : 0);

        /// <summary>
        /// Keeps one picture only, for the public: the reconstruction, or the event as it happened —
        /// the generator's interaction with the simulation's transport, which are one story (the
        /// simulation takes over where the generator ends) — never the reconstruction over them.
        /// Reconstruction if the event has any and it is shown, else what happened. True if anything changed.
        /// </summary>
        public bool KeepOneStage(Event e)
        {
            if (StagesShown <= 1) return false; // one picture; or none, which is the user's to choose
            if (!Reconstruction && StagesShown == 2) return false; // generator and simulation together: one picture
            bool Has(Stage s) => e != null && (e.Count(ItemKind.Hit, s) > 0 || e.Count(ItemKind.Particle, s) > 0 || e.Count(ItemKind.Track, s) > 0 || e.Count(ItemKind.Cluster, s) > 0);
            if (Has(Stage.Reconstruction)) ShowOnly(Stage.Reconstruction);
            else ShowWhatHappened();
            return true;
        }

        /// <summary>The generator's interaction and the simulation's transport together; no reconstruction.</summary>
        public void ShowWhatHappened()
        {
            Generator = Simulation = true;
            Reconstruction = false;
        }

        public bool Passes(Stage stage)
        {
            switch (stage)
            {
                case Stage.Generator: return Generator;
                case Stage.Simulation: return Simulation;
                default: return Reconstruction;
            }
        }

        private bool PassesCharge(double charge) => charge > 0 ? Positive : charge < 0 ? Negative : Neutral;

        /// <summary>True unless the item's collection is switched off.</summary>
        public bool PassesCollection(Event source, ItemKind kind, int index) =>
            HiddenCollections.Count == 0 || !HiddenCollections.Contains(source.CollectionName(kind, index));

        /// <summary>True if a particle of an event is to be shown.</summary>
        public bool PassesParticle(Event source, int index)
        {
            ParticleTable particles = source.Particles;
            if (index < 0 || index >= particles.Count) return true;
            if (!Passes(particles.Stage[index]) || !PassesCharge(particles.Charge[index])) return false;
            if (PrimariesOnly && particles.Status[index] != ParticleStatus.Primary) return false;
            if (HiddenPdg.Count > 0 && HiddenPdg.Contains(particles.Pdg[index])) return false;
            if (!PassesCollection(source, ItemKind.Particle, index)) return false;
            if (!PassesRanges(source, ItemKind.Particle, index)) return false;
            if (GeneratorOnlyWhereNotSimulated && Simulation && particles.Stage[index] == Stage.Generator && particles.Status[index] == ParticleStatus.Primary && WasSimulated(source, index)) return false;
            Compile();
            return forParticles == null || forParticles.Passes(source, index);
        }

        [NonSerialized] private Event simulatedIn;
        [NonSerialized] private bool[] simulated;

        /// <summary>
        /// Whether a generator primary has a simulated copy in the event. A simulation's primaries
        /// are the generator's primaries sent to it in order (EventMerge, Geant4Tools.Primaries), so
        /// the first n generator primaries, for n simulated primaries, are the ones simulated.
        /// </summary>
        public bool WasSimulated(Event source, int index)
        {
            if (!ReferenceEquals(source, simulatedIn) || simulated == null || simulated.Length != source.Particles.Count)
            {
                simulatedIn = source;
                ParticleTable p = source.Particles;
                simulated = new bool[p.Count];
                int simulatedPrimaries = 0;
                for (int i = 0; i < p.Count; i++)
                    if (p.Stage[i] == Stage.Simulation && p.Status[i] == ParticleStatus.Primary) simulatedPrimaries++;
                for (int i = 0; i < p.Count && simulatedPrimaries > 0; i++)
                    if (p.Stage[i] == Stage.Generator && p.Status[i] == ParticleStatus.Primary)
                    {
                        simulated[i] = true;
                        simulatedPrimaries--;
                    }
            }
            return index >= 0 && index < simulated.Length && simulated[index];
        }

        /// <summary>True if a reconstructed track of an event is to be shown.</summary>
        public bool PassesTrack(Event source, int index)
        {
            TrackTable tracks = source.Tracks;
            if (index < 0 || index >= tracks.Count) return true;
            if (!Passes(tracks.Stage[index]) || !PassesCharge(Math.Sign(tracks.QOverP[index]))) return false;
            if (!PassesCollection(source, ItemKind.Track, index)) return false;
            if (!PassesRanges(source, ItemKind.Track, index)) return false;
            Compile();
            return forTracks == null || forTracks.Passes(source, index);
        }

        /// <summary>True if a hit of an event is to be shown: its stage and collection, and its particle where it has one.</summary>
        public bool PassesHit(Event source, int index)
        {
            HitTable hits = source.Hits;
            if (index < 0 || index >= hits.Count) return true;
            if (!Passes(hits.Stage[index]) || !PassesCollection(source, ItemKind.Hit, index)) return false;
            int particle = hits.Particle[index];
            return particle < 0 || particle >= source.Particles.Count || PassesParticle(source, particle);
        }

        /// <summary>True if a cluster of an event is to be shown.</summary>
        public bool PassesCluster(Event source, int index)
        {
            if (index < 0 || index >= source.Clusters.Count) return true;
            return Passes(source.Clusters.Stage[index]) && PassesCollection(source, ItemKind.Cluster, index);
        }

        /// <summary>True if what a trajectory belongs to — a particle or a reconstructed track — is to be shown.</summary>
        public bool Passes(Event source, ItemRef owner, Stage stage)
        {
            // The incoming beams are the generator's: the initial interaction is its to show, and the
            // simulation's part begins where the particles leave it. So they are drawn with the
            // generator and not with the simulation alone. (They are not final state, which is why
            // "primaries only" is not asked of them.)
            if (owner.Kind == ItemKind.Particle && Paths.IsBeam(source, owner.Index))
                return Generator && PassesCharge(source.Particles.Charge[owner.Index]) && PassesCollection(source, ItemKind.Particle, owner.Index)
                    && (HiddenPdg.Count == 0 || !HiddenPdg.Contains(source.Particles.Pdg[owner.Index]));
            if (!Passes(stage)) return false;
            switch (owner.Kind)
            {
                case ItemKind.Particle: return PassesParticle(source, owner.Index);
                case ItemKind.Track: return PassesTrack(source, owner.Index);
                default: return true;
            }
        }

        private bool PassesRanges(Event source, ItemKind kind, int index)
        {
            foreach (QuantityRange range in Ranges)
            {
                if (range == null || !range.On) continue;
                if (!Quantities.TryGet(kind, range.Quantity, out Quantity quantity)) continue;
                double value = quantity.Evaluate(source, index);
                if (!(value >= range.Min && value <= range.Max)) return false;
            }
            return true;
        }

        /// <summary>How many particles of an event pass.</summary>
        public int CountPassing(Event source)
        {
            int n = 0;
            for (int i = 0; i < source.Particles.Count; i++)
                if (PassesParticle(source, i)) n++;
            return n;
        }

        private static EventFilter current;

        /// <summary>The filter in use. Never null.</summary>
        public static EventFilter Current
        {
            get => current ?? (current = new EventFilter());
            set
            {
                current = value ?? new EventFilter();
                EventQueue.NotifyStyleChanged();
            }
        }

        /// <summary>Call after editing the current filter in place: what is shown changed, the data did not.</summary>
        public static void NotifyChanged() => EventQueue.NotifyStyleChanged();
    }
}
