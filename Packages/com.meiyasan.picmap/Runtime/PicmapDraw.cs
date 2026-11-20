using System;
using System.Collections.Generic;
using UnityEngine;

namespace Picmap
{
    /// <summary>The kinds of text a panel writes: small, or small and bold, each with its alignment in its box; a
    /// title; a big number.</summary>
    public enum PicmapFont { Small, SmallRight, SmallCentre, SmallTopRight, Bold, BoldCentre, Title, Big, Huge }

    /// <summary>What a panel draws, in order, in the panel's own pixels (y down): coloured rectangles,
    /// pictures, text, batches of lines and choices of a few buttons. A panel describes itself once; an editor
    /// window, a Scene view overlay or a Canvas then draws the same list, each in its own way (PicmapDrawTexture
    /// paints it into a texture).</summary>
    public class PicmapDraw
    {
        public enum Kind { Rect, Picture, Text, Lines, Choice, Triangle }

        public struct Item
        {
            public Kind kind;
            public Rect rect;            // where; for lines, the area they are clipped to (their ends are inside it)
            public Color colour;         // a rectangle's or the text's colour, a picture's tint; Own: the font's own
            public Texture texture;
            public Rect uv;
            public bool blend;           // a picture: drawn see-through where its alpha says
            public string text;
            public PicmapFont font;
            public string[] choices;     // a choice: the buttons' names, side by side, the same width
            public int chosen;
            public int first, count;     // lines: their ends in Ends, two per line
        }

        /// <summary>A text colour meaning "the font's own".</summary>
        public static readonly Color Own = new Color(0f, 0f, 0f, 0f);

        public readonly List<Item> Items = new List<Item>();
        public readonly List<Vector2> Ends = new List<Vector2>();
        public readonly List<Color> EndColours = new List<Color>();

        /// <summary>The size a text takes in a font: given by whoever draws the list.</summary>
        public Func<string, PicmapFont, Vector2> Measure = (t, f) => new Vector2(6.5f * (t ?? "").Length, 14f);

        int linesItem = -1;

        public void Clear() { Items.Clear(); Ends.Clear(); EndColours.Clear(); linesItem = -1; }

        public void Rect(Rect r, Color c) { Items.Add(new Item { kind = Kind.Rect, rect = r, colour = c }); }

        public void Picture(Rect r, Texture t, Rect uv, bool blend, Color tint)
        {
            if (t != null) Items.Add(new Item { kind = Kind.Picture, rect = r, texture = t, uv = uv, blend = blend, colour = tint });
        }

        public void Picture(Rect r, Texture t, Rect uv, bool blend) { Picture(r, t, uv, blend, Color.white); }

        public void Text(Rect r, string text, PicmapFont font, Color c) { Items.Add(new Item { kind = Kind.Text, rect = r, text = text, font = font, colour = c }); }

        public Vector2 Size(string text, PicmapFont font) { return Measure(text, font); }

        /// <summary>Lines from here to EndLines, with their ends relative to `clip`'s corner and cut at its edges.</summary>
        public void BeginLines(Rect clip)
        {
            linesItem = Items.Count;
            Items.Add(new Item { kind = Kind.Lines, rect = clip, first = Ends.Count });
        }

        public void Line(float x0, float y0, float x1, float y1, Color c)
        {
            Ends.Add(new Vector2(x0, y0)); Ends.Add(new Vector2(x1, y1));
            EndColours.Add(c);
        }

        public void EndLines()
        {
            if (linesItem < 0) return;
            Item it = Items[linesItem];
            it.count = (Ends.Count - it.first) / 2;
            Items[linesItem] = it;
            linesItem = -1;
        }

        /// <summary>A filled triangle (an icon's arrow), in the panel's units.</summary>
        public void Triangle(Vector2 a, Vector2 b, Vector2 c, Color colour)
        {
            Items.Add(new Item { kind = Kind.Triangle, first = Ends.Count, count = 1, colour = colour });
            Ends.Add(a); Ends.Add(b); Ends.Add(c); Ends.Add(c);     // four: the lines' ends stay in pairs, one colour a pair
            EndColours.Add(colour); EndColours.Add(colour);
        }

        public void Choice(Rect r, string[] choices, int chosen) { Items.Add(new Item { kind = Kind.Choice, rect = r, choices = choices, chosen = chosen }); }

        /// <summary>A progress bar: `text` over it; `progress` 0..1, or below 0 for work under way whose end is
        /// unknown (a block sliding along, at the time `now` in seconds).</summary>
        public void Progress(Rect r, string text, float progress, float now)
        {
            Color ground = new Color(0.05f, 0.06f, 0.08f, 0.85f), fill = new Color(0.24f, 0.45f, 0.75f, 0.95f);
            Rect(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), new Color(0.45f, 0.5f, 0.6f, 0.9f));
            Rect(r, ground);
            if (progress >= 0f) Rect(new Rect(r.x, r.y, r.width * Mathf.Clamp01(progress), r.height), fill);
            else
            {
                float at = Mathf.Repeat(now * 0.45f, 1.3f) - 0.3f, a = Mathf.Max(0f, at), b = Mathf.Min(1f, at + 0.3f);
                if (b > a) Rect(new Rect(r.x + r.width * a, r.y, r.width * (b - a), r.height), fill);
            }
            Text(r, text, PicmapFont.BoldCentre, Color.white);
        }

        /// <summary>Which of a choice's buttons is at `p`, or -1.</summary>
        public static int ChoiceAt(Rect r, int count, Vector2 p)
        {
            if (!r.Contains(p) || count <= 0) return -1;
            return Mathf.Clamp((int)((p.x - r.x) / r.width * count), 0, count - 1);
        }
    }
}
