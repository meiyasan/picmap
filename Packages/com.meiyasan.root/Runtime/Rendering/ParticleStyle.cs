using System;
using System.Collections.Generic;
using RootView.Physics;
using UnityEngine;

namespace RootView.Rendering
{
    public enum ChargeSign
    {
        Any = 0,
        Positive = 1,
        Negative = 2,
        Neutral = 3,
    }

    /// <summary>
    /// One line of a particle style: which particles it is for, and how they are drawn. The
    /// attributes are ROOT's TAttLine — colour, width in pixels, line style 1 to 10 — with Geant4's
    /// "visible" beside them, so that a rule which hides is a filter.
    /// </summary>
    /// <summary>Which particles by where they come from.</summary>
    public enum ParticleOrigin
    {
        Any,
        /// <summary>No parent in the event: what the generator (or the gun) made.</summary>
        Primary,
        /// <summary>Made by another particle of the event.</summary>
        Secondary,
    }

    [Serializable]
    public sealed class StyleRule
    {
        public string Name = "rule";

        [Tooltip("0 matches any particle; otherwise the PDG code, sign included.")]
        public int Pdg;
        public ChargeSign Charge = ChargeSign.Any;
        [Tooltip("Off: any stage. On: only the stage below.")]
        public bool OneStage;
        public Stage Stage = Stage.Generator;

        [Tooltip("Primaries (no parent in the event), secondaries, or any.")]
        public ParticleOrigin Origin = ParticleOrigin.Any;
        [Tooltip("Momentum at the vertex (GeV) at least this; 0: no lower limit.")]
        public double MinP;
        [Tooltip("Momentum at the vertex (GeV) below this; 0: no upper limit.")]
        public double MaxP;

        public Color Colour = Color.white;
        [Min(0.5f)] public float Width = 2f;
        [Range(1, 10)] public int LineStyle = 1;
        public bool Visible = true;

        /// <summary>A rule that asks where a particle comes from or how fast it goes needs the particle itself.</summary>
        public bool AsksForTheParticle => Origin != ParticleOrigin.Any || MinP > 0 || MaxP > 0;

        /// <summary>Whether it matches a particle of an event (its code, charge, stage, origin, momentum).</summary>
        public bool Matches(Physics.Event source, int particle)
        {
            ParticleTable particles = source.Particles;
            if (!Matches(particles.Pdg[particle], particles.Charge[particle], particles.Stage[particle])) return false;
            if (Origin == ParticleOrigin.Primary && particles.Parent[particle] >= 0) return false;
            if (Origin == ParticleOrigin.Secondary && particles.Parent[particle] < 0) return false;
            if (MinP > 0 || MaxP > 0)
            {
                double p = particles.Momentum[particle].Magnitude;
                if (MinP > 0 && p < MinP) return false;
                if (MaxP > 0 && p >= MaxP) return false;
            }
            return true;
        }

        /// <summary>Whether it matches by code, charge and stage alone; a rule that asks for more (<see cref="AsksForTheParticle"/>) does not match then.</summary>
        public bool Matches(int pdg, double charge, Stage stage)
        {
            if (Pdg != 0 && Pdg != pdg) return false;
            if (OneStage && Stage != stage) return false;
            switch (Charge)
            {
                case ChargeSign.Positive: return charge > 0;
                case ChargeSign.Negative: return charge < 0;
                case ChargeSign.Neutral: return charge == 0;
                default: return true;
            }
        }
    }

    /// <summary>
    /// How particles are drawn: an ordered list of rules, the first that matches winning, and a
    /// default for what none matches. One table is current; changing it tells every layer.
    /// </summary>
    [Serializable]
    public sealed class ParticleStyleTable
    {
        public string Name = "style";
        public List<StyleRule> Rules = new List<StyleRule>();
        public StyleRule Default = new StyleRule { Name = "everything else", Colour = new Color(0.75f, 0.75f, 0.75f), Width = 1.5f };
        [Tooltip("Multiplies every width, as Geant4's globalLineWidthScale does.")]
        [Min(0.1f)] public float WidthScale = 1f;

        /// <summary>A dot at every point of a track (Geant4's step points): drawn or not, how big (pixels), in what colour.</summary>
        public bool StepMarkers;
        [Min(0.5f)] public float StepMarkerSize = 2f;
        public Color StepMarkerColour = new Color(1f, 1f, 0f, 1f);

        [Tooltip("Colour particles by one of their quantities (p, pT, eta, ...) through the palette, instead of by the rules' colours. Empty: by the rules. Width, line style and visibility are the rules' either way.")]
        public string ColourBy = string.Empty;
        [Tooltip("The quantity's values at the two ends of the palette. Equal: the smallest and largest in the event shown.")]
        public double ColourLow, ColourHigh;

        /// <summary>
        /// The colour a particle is drawn in: its rule's, or — if particles are coloured by a
        /// quantity — that quantity's value through the palette, between <paramref name="low"/> and
        /// <paramref name="high"/> (see <see cref="ColourRange"/>).
        /// </summary>
        public Color ColourOf(Physics.Event source, int particle, StyleRule rule, Quantity by, double low, double high)
        {
            if (by == null || particle < 0 || particle >= source.Particles.Count) return rule.Colour;
            double value = by.Evaluate(source, particle);
            if (double.IsNaN(value)) return rule.Colour;
            Color colour = RootPalette.Sample(high > low ? (float)((value - low) / (high - low)) : 0.5f);
            colour.a = rule.Colour.a;
            return colour;
        }

        /// <summary>The quantity particles are coloured by and the range it is spread over for an event; false if they are coloured by the rules.</summary>
        public bool ColourRange(Physics.Event source, out Quantity by, out double low, out double high)
        {
            by = null;
            low = ColourLow;
            high = ColourHigh;
            if (string.IsNullOrEmpty(ColourBy) || !Quantities.TryGet(ItemKind.Particle, ColourBy, out by)) return false;
            if (high > low) return true;
            low = double.PositiveInfinity;
            high = double.NegativeInfinity;
            for (int i = 0; i < source.Particles.Count; i++)
            {
                double value = by.Evaluate(source, i);
                if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                if (value < low) low = value;
                if (value > high) high = value;
            }
            if (low > high) low = high = 0;
            return true;
        }

        public StyleRule Resolve(int pdg, double charge, Stage stage)
        {
            foreach (StyleRule rule in Rules)
                if (rule != null && !rule.AsksForTheParticle && rule.Matches(pdg, charge, stage)) return rule;
            return Default;
        }

        /// <summary>The first rule matching a particle of an event — by everything a rule can ask, origin and momentum included.</summary>
        public StyleRule Resolve(Physics.Event source, int particle)
        {
            foreach (StyleRule rule in Rules)
                if (rule != null && rule.Matches(source, particle)) return rule;
            return Default;
        }

        /// <summary>The same table, apart: changing one does not change the other.</summary>
        public ParticleStyleTable Copy() => JsonUtility.FromJson<ParticleStyleTable>(JsonUtility.ToJson(this));

        private static ParticleStyleTable current;

        /// <summary>The table in use. Never null.</summary>
        public static ParticleStyleTable Current
        {
            get => current ?? (current = ByCharge());
            set
            {
                current = value ?? ByCharge();
                EventQueue.NotifyStyleChanged();
            }
        }

        /// <summary>Call after editing the current table in place.</summary>
        public static void NotifyChanged() => EventQueue.NotifyStyleChanged();

        /// <summary>
        /// Geant4's default trajectory model, drawByCharge: positive blue, negative red, neutral green.
        /// </summary>
        public static ParticleStyleTable ByCharge() => new ParticleStyleTable
        {
            Name = "By charge (Geant4 drawByCharge)",
            Rules =
            {
                new StyleRule { Name = "positive", Charge = ChargeSign.Positive, Colour = new Color(0.25f, 0.45f, 1f), Width = 2f },
                new StyleRule { Name = "negative", Charge = ChargeSign.Negative, Colour = new Color(1f, 0.25f, 0.25f), Width = 2f },
                new StyleRule { Name = "neutral", Charge = ChargeSign.Neutral, Colour = new Color(0.3f, 0.9f, 0.35f), Width = 1.5f, LineStyle = 2 },
            },
        };

        /// <summary>
        /// One look per kind of particle, in the manner of Geant4's drawByParticleID. Geant4 sets no
        /// colours for that model by itself; these are RootView's choice, and a table one edits.
        /// </summary>
        public static ParticleStyleTable ByParticle() => new ParticleStyleTable
        {
            Name = "By particle",
            Rules =
            {
                new StyleRule { Name = "e-", Pdg = 11, Colour = new Color(1f, 0.3f, 0.25f), Width = 2f },
                new StyleRule { Name = "e+", Pdg = -11, Colour = new Color(0.3f, 0.5f, 1f), Width = 2f },
                new StyleRule { Name = "mu-", Pdg = 13, Colour = new Color(1f, 0.6f, 0.1f), Width = 2.5f },
                new StyleRule { Name = "mu+", Pdg = -13, Colour = new Color(1f, 0.8f, 0.2f), Width = 2.5f },
                new StyleRule { Name = "pi+", Pdg = 211, Colour = new Color(0.9f, 0.35f, 0.95f), Width = 2f },
                new StyleRule { Name = "pi-", Pdg = -211, Colour = new Color(0.65f, 0.3f, 0.9f), Width = 2f },
                new StyleRule { Name = "K+", Pdg = 321, Colour = new Color(0.2f, 0.85f, 0.85f), Width = 2f },
                new StyleRule { Name = "K-", Pdg = -321, Colour = new Color(0.15f, 0.6f, 0.7f), Width = 2f },
                new StyleRule { Name = "proton", Pdg = 2212, Colour = new Color(0.95f, 0.95f, 0.95f), Width = 2.5f },
                new StyleRule { Name = "antiproton", Pdg = -2212, Colour = new Color(0.6f, 0.6f, 0.6f), Width = 2.5f },
                new StyleRule { Name = "gamma", Pdg = 22, Colour = new Color(0.35f, 0.95f, 0.4f), Width = 1.5f, LineStyle = 2 },
                new StyleRule { Name = "neutron", Pdg = 2112, Colour = new Color(0.7f, 0.9f, 0.3f), Width = 1.5f, LineStyle = 3 },
            },
        };
    }

    /// <summary>
    /// ROOT's line styles as dash patterns: for style 1 to 10, the run of lengths "drawn, gap,
    /// drawn, gap, ..." that ROOT calls the style's string. They are asked of the installed ROOT
    /// (the editor fills this in from the bridge) and not typed in here; until they are known every
    /// style draws solid, and <see cref="Known"/> says so.
    ///
    /// A length is in ROOT's own unit, which is a quarter of the line's width: "12 12" is three
    /// widths drawn and three left out.
    /// </summary>
    public static class RootLineStyles
    {
        public const int Count = 11; // index 0 unused, so that a style is its own index
        private static readonly float[][] patterns = new float[Count][];
        private static readonly int DashA = Shader.PropertyToID("_RVDashA"), DashB = Shader.PropertyToID("_RVDashB"), DashPeriod = Shader.PropertyToID("_RVDashPeriod");

        /// <summary>True once the patterns have come from a ROOT installation.</summary>
        public static bool Known { get; private set; }
        /// <summary>Which ROOT they came from.</summary>
        public static string Source { get; private set; } = "not loaded: every style is drawn solid";

        public static IReadOnlyList<float> Pattern(int style) =>
            style >= 1 && style < Count && patterns[style] != null ? patterns[style] : Array.Empty<float>();

        /// <summary>The length after which a style's pattern repeats, in ROOT's unit; 0 for a solid line.</summary>
        public static float Period(int style)
        {
            float total = 0;
            foreach (float length in Pattern(style)) total += length;
            return total;
        }

        /// <summary>Sets a style's pattern from ROOT's string for it, e.g. "12 12". An empty string is a solid line.</summary>
        public static void Set(int style, string rootString)
        {
            if (style < 1 || style >= Count) return;
            var lengths = new List<float>();
            foreach (string part in (rootString ?? string.Empty).Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
                if (float.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float length) && length > 0)
                    lengths.Add(length);
            if (lengths.Count > 8) lengths.RemoveRange(8, lengths.Count - 8); // what the shader walks
            patterns[style] = lengths.ToArray();
        }

        /// <summary>Hands the patterns to the shaders. Call after <see cref="Set"/>.</summary>
        public static void Publish(string source)
        {
            var a = new Vector4[Count];
            var b = new Vector4[Count];
            var period = new float[Count];
            for (int style = 1; style < Count; style++)
            {
                IReadOnlyList<float> p = Pattern(style);
                float At(int k) => k < p.Count ? p[k] : 0f;
                a[style] = new Vector4(At(0), At(1), At(2), At(3));
                b[style] = new Vector4(At(4), At(5), At(6), At(7));
                period[style] = Period(style);
            }
            Shader.SetGlobalVectorArray(DashA, a);
            Shader.SetGlobalVectorArray(DashB, b);
            Shader.SetGlobalFloatArray(DashPeriod, period);
            if (source != null)
            {
                Known = true;
                Source = source;
            }
        }
    }
}
