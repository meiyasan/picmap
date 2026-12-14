using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>The look the Picmap Inspectors share: sections under a header the width of the Inspector - fold
    /// arrow, title, and on the right what the section holds, readable while it is folded.</summary>
    public static class PicmapStyle
    {
        static GUIStyle title, summary;

        /// <summary>A section's header; a click folds or unfolds it (remembered on this machine under `key`).
        /// True when its body is to be drawn.</summary>
        public static bool Section(string key, string name, string holds, string tip = null, bool openAtFirst = true)
        {
            string pref = "Picmap.Section." + key;
            bool open = EditorPrefs.GetBool(pref, openAtFirst);
            Rect bar = Bar(name, holds, tip, true, open);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && bar.Contains(e.mousePosition))
            {
                EditorPrefs.SetBool(pref, !open);
                e.Use();
            }
            // folded or unfolded from the next event: this one's passes must all lay out the same
            if (open) GUILayout.Space(4f);
            return open;
        }

        /// <summary>A section's header that does not fold: its body always drawn under it (closed by End).</summary>
        public static void Heading(string name, string holds, string tip = null)
        {
            Bar(name, holds, tip, false, true);
            GUILayout.Space(4f);
        }

        // the header's bar, the width of the Inspector: the fold arrow when it folds, the title, what it holds
        static Rect Bar(string name, string holds, string tip, bool folds, bool open)
        {
            if (title == null)
            {
                title = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleLeft };
                summary = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip };
            }
            GUILayout.Space(2f);
            Rect bar = GUILayoutUtility.GetRect(0f, 24f, GUILayout.ExpandWidth(true));
            bar.xMin = 0f;
            bar.xMax = EditorGUIUtility.currentViewWidth;
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                bool dark = EditorGUIUtility.isProSkin;
                EditorGUI.DrawRect(bar, dark ? new Color(0.24f, 0.24f, 0.24f) : new Color(0.80f, 0.80f, 0.80f));
                EditorGUI.DrawRect(new Rect(bar.x, bar.y, bar.width, 1f), dark ? new Color(0.10f, 0.10f, 0.10f) : new Color(0.60f, 0.60f, 0.60f));
                if (folds && bar.Contains(e.mousePosition)) EditorGUI.DrawRect(bar, new Color(1f, 1f, 1f, dark ? 0.04f : 0.15f));
                if (folds) EditorStyles.foldout.Draw(new Rect(bar.x + 6f, bar.y + 4f, 14f, 16f), GUIContent.none, false, false, open, false);
            }
            GUIContent t = new GUIContent(name, tip);
            float tw = title.CalcSize(t).x, tx = folds ? 22f : 8f;
            GUI.Label(new Rect(bar.x + tx, bar.y, tw + 4f, bar.height), t, title);
            GUI.Label(new Rect(bar.x + tx + 8f + tw, bar.y, bar.width - tw - tx - 30f, bar.height), new GUIContent(holds, holds), summary);     // clear of the Inspector's scrollbar
            return bar;
        }

        /// <summary>The space closing an open section's body.</summary>
        public static void End()
        {
            GUILayout.Space(6f);
        }
    }
}
