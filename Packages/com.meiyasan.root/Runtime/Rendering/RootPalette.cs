using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// The colour scale values are shown through: one of ROOT's palettes, asked of the installed
    /// ROOT by the editor and handed over here — not typed in. Until one has been, a plain grey
    /// scale stands in, and <see cref="Known"/> says so.
    /// </summary>
    public static class RootPalette
    {
        private static readonly int PaletteId = Shader.PropertyToID("_RVPalette");
        private static Texture2D ramp;
        private static Color[] colours;

        /// <summary>True once the colours have come from a ROOT installation.</summary>
        public static bool Known { get; private set; }
        public static string Name { get; private set; } = "grey scale (ROOT's palette not loaded)";

        /// <summary>The scale as a strip one pixel high, low values on the left.</summary>
        public static Texture2D Ramp
        {
            get
            {
                if (ramp == null) Build();
                return ramp;
            }
        }

        /// <summary>Sets the scale from a palette's colours (sRGB, as ROOT gives them), lowest first.</summary>
        public static void Set(string name, Color[] palette)
        {
            if (palette == null || palette.Length < 2) return;
            colours = palette;
            Name = name;
            Known = true;
            Build();
        }

        /// <summary>The colour for a value from 0 to 1.</summary>
        public static Color Sample(float t)
        {
            if (colours == null) return new Color(t, t, t, 1f);
            float at = Mathf.Clamp01(t) * (colours.Length - 1);
            int low = Mathf.Min((int)at, colours.Length - 2);
            return Color.Lerp(colours[low], colours[low + 1], at - low);
        }

        private static void Build()
        {
            const int width = 256;
            if (ramp == null)
                ramp = new Texture2D(width, 1, TextureFormat.RGBA32, false, false)
                {
                    name = "RootView palette", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                };
            var pixels = new Color[width];
            for (int i = 0; i < width; i++) pixels[i] = Sample(i / (width - 1f));
            ramp.SetPixels(pixels);
            ramp.Apply(false);
            Shader.SetGlobalTexture(PaletteId, ramp);
        }

        /// <summary>Hands the scale to the shaders again: globals do not survive everything the editor does.</summary>
        public static void Publish() => Shader.SetGlobalTexture(PaletteId, Ramp);
    }
}
