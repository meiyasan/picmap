using UnityEditor;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>A Live panel in the editor's own drawing (an editor window, a Scene view overlay): its list is
    /// built and drawn at each repaint, in the editor's fonts; presses, drags and releases go to the panel.</summary>
    public static class LiveDrawGui
    {
        static GUIStyle[] styles;
        static Color[] own;
        static Material lines;

        static GUIStyle Style(PicmapFont f)
        {
            if (styles == null || styles[0] == null)
            {
                styles = new[]
                {
                    new GUIStyle(EditorStyles.miniLabel),
                    new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight },
                    new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperCenter },
                    new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperRight },
                    new GUIStyle(EditorStyles.miniBoldLabel),
                    new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter },
                    new GUIStyle(EditorStyles.boldLabel) { fontSize = 14 },
                    new GUIStyle(EditorStyles.boldLabel) { fontSize = 22 },
                    new GUIStyle(EditorStyles.boldLabel) { fontSize = 34 },
                };
                own = new Color[styles.Length];
                for (int i = 0; i < styles.Length; i++) own[i] = styles[i].normal.textColor;
            }
            return styles[(int)f];
        }

        /// <summary>Text measured in the editor's fonts.</summary>
        public static void Prepare(PicmapDraw d) { d.Measure = (t, f) => Style(f).CalcSize(new GUIContent(t)); }

        /// <summary>The list drawn, in order (at a repaint).</summary>
        public static void Paint(PicmapDraw d)
        {
            foreach (PicmapDraw.Item it in d.Items)
            {
                switch (it.kind)
                {
                    case PicmapDraw.Kind.Rect:
                        EditorGUI.DrawRect(it.rect, it.colour);
                        break;
                    case PicmapDraw.Kind.Picture:
                        Color was = GUI.color;
                        GUI.color = it.colour;
                        GUI.DrawTextureWithTexCoords(it.rect, it.texture, it.uv, it.blend);
                        GUI.color = was;
                        break;
                    case PicmapDraw.Kind.Text:
                        GUIStyle s = Style(it.font);
                        s.normal.textColor = it.colour == PicmapDraw.Own ? own[(int)it.font] : it.colour;
                        GUI.Label(it.rect, it.text, s);
                        break;
                    case PicmapDraw.Kind.Lines:
                        Lines(it, d);
                        break;
                    case PicmapDraw.Kind.Triangle:
                        Triangle(it, d);
                        break;
                    case PicmapDraw.Kind.Choice:
                        GUI.Toolbar(it.rect, it.chosen, it.choices, EditorStyles.miniButton);
                        break;
                }
            }
        }

        static void Triangle(PicmapDraw.Item it, PicmapDraw d)
        {
            Material m = LineMaterial();
            m.SetPass(0);
            GL.PushMatrix();
            GL.Begin(GL.TRIANGLES);
            GL.Color(it.colour);
            for (int i = 0; i < 3; i++) { Vector2 p = d.Ends[it.first + i]; GL.Vertex3(p.x, p.y, 0f); }
            GL.End();
            GL.PopMatrix();
        }

        static Material LineMaterial()
        {
            if (lines == null)
            {
                lines = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
                lines.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                lines.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            }
            return lines;
        }

        static void Lines(PicmapDraw.Item it, PicmapDraw d)
        {
            if (lines == null)
            {
                lines = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
                lines.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            GUI.BeginClip(it.rect);
            GL.PushMatrix();
            lines.SetPass(0);
            GL.Begin(GL.LINES);
            for (int i = 0; i < it.count; i++)
            {
                Vector2 a = d.Ends[it.first + 2 * i], b = d.Ends[it.first + 2 * i + 1];
                GL.Color(d.EndColours[it.first / 2 + i]);
                GL.Vertex3(a.x, a.y, 0f);
                GL.Vertex3(b.x, b.y, 0f);
            }
            GL.End();
            GL.PopMatrix();
            GUI.EndClip();
        }

        /// <summary>One panel in `area` of the current GUI: built and drawn at a repaint; the pointer passed to it
        /// otherwise, and `window` repainted when it used it.</summary>
        public static void Show(LiveView view, PicmapLive live, PicmapDraw d, Rect area, EditorWindow window)
        {
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                Prepare(d);
                d.Clear();
                view.Build(live, d, area, e.mousePosition);
                Paint(d);
                return;
            }
            if (e.type == EventType.ScrollWheel && area.Contains(e.mousePosition))
            {
                if (view.Scroll(live, e.mousePosition, e.delta.y)) { e.Use(); if (window != null) window.Repaint(); }
                return;
            }
            LivePointer kind;
            if (e.type == EventType.MouseDown) kind = LivePointer.Down;
            else if (e.type == EventType.MouseDrag) kind = LivePointer.Drag;
            else if (e.type == EventType.MouseUp) kind = LivePointer.Up;
            else return;
            if (view.Pointer(live, kind, e.mousePosition, e.button))
            {
                e.Use();
                if (window != null) window.Repaint();
            }
        }
    }
}
