using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>Small drawings for a HUD's switches, each in a square of about 20: a tag, a home view, a cloud of
    /// points, a bin, a move cross, a lasso, a selection box. Drawn with the painter's own stroke and fill
    /// colours.</summary>
    public static class HudGlyphs
    {
        static Vector2 At(Rect r, float x, float y) { return new Vector2(r.x + r.width * x, r.y + r.height * y); }

        static void Lines(Painter2D p, Rect r, bool close, params float[] xy)
        {
            p.BeginPath();
            p.MoveTo(At(r, xy[0], xy[1]));
            for (int i = 2; i + 1 < xy.Length; i += 2) p.LineTo(At(r, xy[i], xy[i + 1]));
            if (close) p.ClosePath();
            p.Stroke();
        }

        /// <summary>A label tag: names shown or not.</summary>
        public static void Tag(Painter2D p, Rect r)
        {
            Lines(p, r, true, 0.08f, 0.5f, 0.36f, 0.2f, 0.92f, 0.2f, 0.92f, 0.8f, 0.36f, 0.8f);
            p.BeginPath(); p.Arc(At(r, 0.38f, 0.5f), r.width * 0.07f, 0f, 360f); p.Fill();
        }

        /// <summary>The view brought back: four corners closing on a point in the middle.</summary>
        public static void Home(Painter2D p, Rect r)
        {
            Lines(p, r, false, 0.08f, 0.34f, 0.08f, 0.08f, 0.34f, 0.08f);
            Lines(p, r, false, 0.66f, 0.08f, 0.92f, 0.08f, 0.92f, 0.34f);
            Lines(p, r, false, 0.92f, 0.66f, 0.92f, 0.92f, 0.66f, 0.92f);
            Lines(p, r, false, 0.34f, 0.92f, 0.08f, 0.92f, 0.08f, 0.66f);
            p.BeginPath(); p.Arc(At(r, 0.5f, 0.5f), r.width * 0.11f, 0f, 360f); p.Fill();
        }

        /// <summary>A cloud of points: the reference glitches, shown or not.</summary>
        public static void Cloud(Painter2D p, Rect r)
        {
            float[] xy = { 0.16f, 0.6f, 0.3f, 0.32f, 0.36f, 0.78f, 0.5f, 0.52f, 0.62f, 0.2f, 0.68f, 0.76f, 0.84f, 0.44f };
            float[] size = { 0.07f, 0.08f, 0.06f, 0.1f, 0.07f, 0.08f, 0.07f };
            for (int i = 0; i < size.Length; i++) { p.BeginPath(); p.Arc(At(r, xy[2 * i], xy[2 * i + 1]), r.width * size[i], 0f, 360f); p.Fill(); }
        }

        /// <summary>A bin: taken away.</summary>
        public static void Bin(Painter2D p, Rect r)
        {
            Lines(p, r, false, 0.1f, 0.26f, 0.9f, 0.26f);
            Lines(p, r, false, 0.36f, 0.26f, 0.4f, 0.1f, 0.6f, 0.1f, 0.64f, 0.26f);
            Lines(p, r, false, 0.2f, 0.26f, 0.26f, 0.92f, 0.74f, 0.92f, 0.8f, 0.26f);
            Lines(p, r, false, 0.4f, 0.42f, 0.42f, 0.76f);
            Lines(p, r, false, 0.6f, 0.42f, 0.58f, 0.76f);
        }

        /// <summary>A cross of four arrows: the map moved.</summary>
        public static void Move(Painter2D p, Rect r)
        {
            Lines(p, r, false, 0.5f, 0.06f, 0.5f, 0.94f);
            Lines(p, r, false, 0.06f, 0.5f, 0.94f, 0.5f);
            Lines(p, r, false, 0.36f, 0.2f, 0.5f, 0.06f, 0.64f, 0.2f);
            Lines(p, r, false, 0.36f, 0.8f, 0.5f, 0.94f, 0.64f, 0.8f);
            Lines(p, r, false, 0.2f, 0.36f, 0.06f, 0.5f, 0.2f, 0.64f);
            Lines(p, r, false, 0.8f, 0.36f, 0.94f, 0.5f, 0.8f, 0.64f);
        }

        /// <summary>A loop with its end hanging: drawn round the points.</summary>
        public static void Lasso(Painter2D p, Rect r)
        {
            p.BeginPath();
            const int n = 20;
            for (int i = 0; i <= n; i++)
            {
                float a = i / (float)n * Mathf.PI * 2f;
                Vector2 q = At(r, 0.5f + 0.42f * Mathf.Cos(a), 0.4f + 0.28f * Mathf.Sin(a));
                if (i == 0) p.MoveTo(q); else p.LineTo(q);
            }
            p.Stroke();
            Lines(p, r, false, 0.3f, 0.64f, 0.24f, 0.8f, 0.34f, 0.94f);
        }

        /// <summary>A dashed rectangle: a box drawn round the points.</summary>
        public static void Box(Painter2D p, Rect r)
        {
            float[] ends = { 0.1f, 0.34f, 0.42f, 0.58f, 0.66f, 0.9f };
            for (int k = 0; k < 6; k += 2)
            {
                Lines(p, r, false, ends[k], 0.14f, ends[k + 1], 0.14f);
                Lines(p, r, false, ends[k], 0.86f, ends[k + 1], 0.86f);
                Lines(p, r, false, 0.1f, 0.14f + (ends[k] - 0.1f) * 0.9f, 0.1f, 0.14f + (ends[k + 1] - 0.1f) * 0.9f);
                Lines(p, r, false, 0.9f, 0.14f + (ends[k] - 0.1f) * 0.9f, 0.9f, 0.14f + (ends[k + 1] - 0.1f) * 0.9f);
            }
        }
    }
}
