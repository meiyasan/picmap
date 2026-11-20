using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Picmap
{
    /// <summary>A PicmapDraw painted into a texture of its own, without the editor: for a Canvas in the Game view,
    /// the Scene view or a build. The panel's units (its layout) times `pixels` gives the texture's size, so
    /// text and lines stay sharp however large the panel is shown.</summary>
    public class PicmapDrawTexture : IDisposable
    {
        public const int SmallSize = 10;

        RenderTexture rt;
        static Material plain;
        static Font font;
        static bool rebuilt;

        public RenderTexture Texture { get { return rt; } }

        static Font TheFont
        {
            get
            {
                if (font == null)
                {
                    font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    Font.textureRebuilt += f => { if (f == font) rebuilt = true; };
                }
                return font;
            }
        }

        static Material Plain
        {
            get
            {
                if (plain == null) plain = new Material(Shader.Find("UI/Default")) { hideFlags = HideFlags.HideAndDontSave };
                return plain;
            }
        }

        static FontStyle StyleOf(PicmapFont f) { return f == PicmapFont.Small || f == PicmapFont.SmallRight || f == PicmapFont.SmallCentre || f == PicmapFont.SmallTopRight ? FontStyle.Normal : FontStyle.Bold; }

        /// <summary>A font's size, in panel units.</summary>
        public static int SizeOf(PicmapFont f) { return f == PicmapFont.Title ? 14 : f == PicmapFont.Big ? 22 : f == PicmapFont.Huge ? 34 : SmallSize; }

        /// <summary>Text measured in this font, in the panel's units.</summary>
        public static void Prepare(PicmapDraw d) { d.Measure = Measure; }

        static Vector2 Measure(string text, PicmapFont f)
        {
            text = text ?? "";
            Font fo = TheFont;
            FontStyle st = StyleOf(f);
            int size = SizeOf(f);
            fo.RequestCharactersInTexture(text, size, st);
            float widest = 0f, w = 0f;
            int lines = 1;
            foreach (char c in text)
            {
                if (c == '\n') { widest = Mathf.Max(widest, w); w = 0f; lines++; continue; }
                if (fo.GetCharacterInfo(c, out CharacterInfo ci, size, st)) w += ci.advance;
            }
            return new Vector2(Mathf.Max(widest, w) + 4f, lines * size * 1.3f + 2f);
        }


        /// <summary>The list painted into the texture: `w` x `h` panel units, `pixels` texture pixels per unit,
        /// on `background`.</summary>
        public void Paint(PicmapDraw d, float w, float h, float pixels, Color background)
        {
            int pw = Mathf.Clamp(Mathf.RoundToInt(w * pixels), 8, 4096), ph = Mathf.Clamp(Mathf.RoundToInt(h * pixels), 8, 4096);
            if (rt == null || rt.width != pw || rt.height != ph)
            {
                if (rt != null) { rt.Release(); Gone(rt); }
                rt = new RenderTexture(pw, ph, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { hideFlags = HideFlags.HideAndDontSave, name = "Picmap Live panel" };
                rt.Create();
            }
            Draw(d, rt, w, h, true, background);
        }

        /// <summary>The list painted into `target` (`w` x `h` panel units over its whole size): on `background`
        /// when `clear`, else over what is there (the map a camera drew, under its names).</summary>
        public static void Draw(PicmapDraw d, RenderTexture target, float w, float h, bool clear, Color background)
        {
            float k = target.width / Mathf.Max(1f, w);         // texture pixels per panel unit: the text drawn at the texture's own size
            RequestAll(d, k);
            RenderTexture was = RenderTexture.active;
            RenderTexture.active = target;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, w, h, 0f);
            if (clear) GL.Clear(true, true, Lin(background));
            foreach (PicmapDraw.Item it in d.Items)
            {
                switch (it.kind)
                {
                    case PicmapDraw.Kind.Rect: Quad(it.rect, it.colour); break;
                    case PicmapDraw.Kind.Picture: Picture(it); break;
                    case PicmapDraw.Kind.Text: Text(it.rect, it.text, it.font, it.colour == PicmapDraw.Own ? new Color(0.82f, 0.83f, 0.86f) : it.colour, k); break;
                    case PicmapDraw.Kind.Lines: Lines(it, d); break;
                    case PicmapDraw.Kind.Choice: Choice(it, k); break;
                    case PicmapDraw.Kind.Triangle: Triangle(it, d); break;
                }
            }
            GL.PopMatrix();
            RenderTexture.active = was;
        }

        internal static void Gone(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }

        public void Dispose()
        {
            if (rt != null) { rt.Release(); Gone(rt); }
            rt = null;
        }

        // in a linear project the colours given are the screen's: made linear, as the texture's sRGB writing
        // turns them back; and see-through ones made more so, for the mix over a dark ground to look as the
        // editor's (which mixes on the screen's values): a over black gives a^2.2 there
        static Color Lin(Color c)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear) return c;
            Color l = c.linear;
            l.a = c.a < 1f ? Mathf.Pow(c.a, 2.2f) : c.a;
            return l;
        }

        static int PixelsOf(PicmapFont f, float k) { return Mathf.Max(1, Mathf.RoundToInt(SizeOf(f) * k)); }

        static void RequestAll(PicmapDraw d, float k)
        {
            Font fo = TheFont;
            for (int pass = 0; pass < 2; pass++)
            {
                rebuilt = false;
                foreach (PicmapDraw.Item it in d.Items)
                {
                    if (it.kind == PicmapDraw.Kind.Text) fo.RequestCharactersInTexture(it.text ?? "", PixelsOf(it.font, k), StyleOf(it.font));
                    else if (it.kind == PicmapDraw.Kind.Choice) foreach (string c in it.choices) fo.RequestCharactersInTexture(c, PixelsOf(PicmapFont.BoldCentre, k), StyleOf(PicmapFont.BoldCentre));
                }
                if (!rebuilt) return;             // a rebuild drops what was asked before it: asked once more
            }
        }

        static void Quad(Rect r, Color c)
        {
            Material m = Plain;
            m.mainTexture = Texture2D.whiteTexture;
            m.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(Lin(c));
            GL.TexCoord2(0, 0); GL.Vertex3(r.xMin, r.yMin, 0);
            GL.TexCoord2(1, 0); GL.Vertex3(r.xMax, r.yMin, 0);
            GL.TexCoord2(1, 1); GL.Vertex3(r.xMax, r.yMax, 0);
            GL.TexCoord2(0, 1); GL.Vertex3(r.xMin, r.yMax, 0);
            GL.End();
        }

        static void Picture(PicmapDraw.Item it)
        {
            Material m = Plain;
            m.mainTexture = it.texture;
            m.SetPass(0);
            Rect r = it.rect, uv = it.uv;
            GL.Begin(GL.QUADS);
            GL.Color(Lin(it.colour));
            // the picture upright: its top row (uv y max) at the top of the rectangle
            GL.TexCoord2(uv.xMin, uv.yMax); GL.Vertex3(r.xMin, r.yMin, 0);
            GL.TexCoord2(uv.xMax, uv.yMax); GL.Vertex3(r.xMax, r.yMin, 0);
            GL.TexCoord2(uv.xMax, uv.yMin); GL.Vertex3(r.xMax, r.yMax, 0);
            GL.TexCoord2(uv.xMin, uv.yMin); GL.Vertex3(r.xMin, r.yMax, 0);
            GL.End();
        }

        // lines as thin quads, one panel unit wide (the editor's are one screen pixel)
        static void Lines(PicmapDraw.Item it, PicmapDraw d)
        {
            Material m = Plain;
            m.mainTexture = Texture2D.whiteTexture;
            m.SetPass(0);
            GL.Begin(GL.QUADS);
            float ox = it.rect.x, oy = it.rect.y, half = 0.5f;
            for (int i = 0; i < it.count; i++)
            {
                Vector2 a = d.Ends[it.first + 2 * i] + new Vector2(ox, oy), b = d.Ends[it.first + 2 * i + 1] + new Vector2(ox, oy);
                Vector2 along = b - a;
                if (along.sqrMagnitude < 1e-8f) continue;
                Vector2 n = new Vector2(-along.y, along.x).normalized * half;
                GL.Color(Lin(d.EndColours[it.first / 2 + i]));
                GL.Vertex3(a.x - n.x, a.y - n.y, 0); GL.Vertex3(b.x - n.x, b.y - n.y, 0);
                GL.Vertex3(b.x + n.x, b.y + n.y, 0); GL.Vertex3(a.x + n.x, a.y + n.y, 0);
            }
            GL.End();
        }

        static void Triangle(PicmapDraw.Item it, PicmapDraw d)
        {
            Material m = Plain;
            m.mainTexture = Texture2D.whiteTexture;
            m.SetPass(0);
            GL.Begin(GL.TRIANGLES);
            GL.Color(Lin(it.colour));
            for (int i = 0; i < 3; i++) { Vector2 p = d.Ends[it.first + i]; GL.Vertex3(p.x, p.y, 0); }
            GL.End();
        }

        static void Choice(PicmapDraw.Item it, float k)
        {
            int n = it.choices.Length;
            float bw = it.rect.width / n;
            for (int i = 0; i < n; i++)
            {
                Rect b = new Rect(it.rect.x + i * bw, it.rect.y, bw, it.rect.height);
                Quad(b, new Color(0.1f, 0.1f, 0.1f, 1f));
                Quad(new Rect(b.x + 1, b.y + 1, b.width - 2, b.height - 2), i == it.chosen ? new Color(0.27f, 0.42f, 0.62f) : new Color(0.32f, 0.32f, 0.33f));
                Text(b, it.choices[i], PicmapFont.BoldCentre, i == it.chosen ? Color.white : new Color(0.85f, 0.85f, 0.87f), k);
            }
        }

        static void Text(Rect r, string text, PicmapFont f, Color c, float k)
        {
            if (string.IsNullOrEmpty(text)) return;
            Font fo = TheFont;
            FontStyle st = StyleOf(f);
            int units = SizeOf(f), size = PixelsOf(f, k);
            float scale = (float)units / size;                  // glyph metrics are in texture pixels: back to panel units
            float lineHeight = units * 1.3f;
            string[] lines = text.Split('\n');
            float block = lines.Length * lineHeight;
            bool centre = f == PicmapFont.SmallCentre || f == PicmapFont.BoldCentre, right = f == PicmapFont.SmallRight || f == PicmapFont.SmallTopRight;
            bool middle = f == PicmapFont.SmallRight || f == PicmapFont.BoldCentre;
            float top = middle ? r.y + (r.height - block) / 2f : r.y + 1f;
            fo.material.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(Lin(c));
            for (int l = 0; l < lines.Length; l++)
            {
                float width = 0f;
                foreach (char ch in lines[l]) if (fo.GetCharacterInfo(ch, out CharacterInfo ci, size, st)) width += ci.advance * scale;
                float x = centre ? r.x + (r.width - width) / 2f : right ? r.xMax - width - 2f : r.x + 2f;
                float baseline = top + l * lineHeight + units;
                foreach (char ch in lines[l])
                {
                    if (!fo.GetCharacterInfo(ch, out CharacterInfo ci, size, st)) continue;
                    float x0 = x + ci.minX * scale, x1 = x + ci.maxX * scale, y0 = baseline - ci.maxY * scale, y1 = baseline - ci.minY * scale;
                    GL.TexCoord(ci.uvTopLeft); GL.Vertex3(x0, y0, 0);
                    GL.TexCoord(ci.uvTopRight); GL.Vertex3(x1, y0, 0);
                    GL.TexCoord(ci.uvBottomRight); GL.Vertex3(x1, y1, 0);
                    GL.TexCoord(ci.uvBottomLeft); GL.Vertex3(x0, y1, 0);
                    x += ci.advance * scale;
                }
            }
            GL.End();
        }
    }
}
