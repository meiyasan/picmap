using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The few text styles RootView's panels use, so that every panel reads alike: a section's
    /// header (bold, the body's size, a rule beneath), the body (Unity's own controls and labels),
    /// and notes (small, grey, wrapped) for what a section reports rather than asks.
    /// </summary>
    public static class PanelStyle
    {
        private static GUIStyle header, note, subFoldout, tab;

        /// <summary>Bold at the body's size.</summary>
        public static GUIStyle HeaderStyle => header ?? (header = new GUIStyle(EditorStyles.boldLabel) { fontSize = EditorStyles.label.fontSize, margin = new RectOffset(3, 3, 2, 0) });

        /// <summary>Small, grey, wrapped.</summary>
        public static GUIStyle NoteStyle => note ?? (note = new GUIStyle(EditorStyles.wordWrappedMiniLabel)
        {
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.35f, 0.35f, 0.35f) },
        });

        /// <summary>A foldout inside a section: the body's font, not bold.</summary>
        public static GUIStyle SubFoldout => subFoldout ?? (subFoldout = new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Normal });

        /// <summary>The tabs along the top of a panel: they share the width, clipped if it is short.</summary>
        public static GUIStyle Tab => tab ?? (tab = new GUIStyle(EditorStyles.toolbarButton) { fontSize = EditorStyles.label.fontSize, fixedHeight = 22f, clipping = TextClipping.Clip, stretchWidth = true });

        /// <summary>A section's header: space above, its name, a rule beneath. Anything drawn right of it goes in <paramref name="right"/>.</summary>
        public static void Header(string title, string tooltip = null, System.Action right = null, bool first = false)
        {
            if (!first) EditorGUILayout.Space(10);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(title, tooltip ?? string.Empty), HeaderStyle);
                GUILayout.FlexibleSpace();
                right?.Invoke();
            }
            Rect rule = EditorGUILayout.GetControlRect(false, 1f);
            EditorGUI.DrawRect(rule, EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.12f) : new Color(0f, 0f, 0f, 0.18f));
            EditorGUILayout.Space(3);
        }

        /// <summary>What a section reports: small, grey, wrapped.</summary>
        public static void Note(string text, string tooltip = null)
        {
            if (string.IsNullOrEmpty(text)) return;
            EditorGUILayout.LabelField(new GUIContent(text, tooltip ?? string.Empty), NoteStyle);
        }

        /// <summary>A note on the right of a row: small and grey, one line.</summary>
        public static void InlineNote(string text, params GUILayoutOption[] options) =>
            GUILayout.Label(text, new GUIStyle(NoteStyle) { wordWrap = false, alignment = TextAnchor.MiddleLeft }, options);

        /// <summary>One button of a row of switches: its words, whether it is on, whether it can be pressed, what a press does. A menu opens a menu instead and is never lit.</summary>
        public struct Pill
        {
            public GUIContent Content;
            public bool On, Enabled, Menu;
            public System.Action Pressed;

            public static Pill Switch(string text, string tooltip, bool on, System.Action pressed, bool enabled = true) =>
                new Pill { Content = new GUIContent(text, tooltip), On = on, Enabled = enabled, Pressed = pressed };

            public static Pill MenuButton(string text, string tooltip, System.Action pressed, bool enabled = true) =>
                new Pill { Content = new GUIContent(text, tooltip), Enabled = enabled, Menu = true, Pressed = pressed };
        }

        private static readonly Color Lit = new Color(0.45f, 1.1f, 0.6f);

        /// <summary>
        /// A row of switches: a name, then buttons at the width their words need, green when on, on as
        /// many lines as the window's width takes (they wrap rather than being cut short). The look of
        /// every row of switches in RootView's windows.
        /// </summary>
        public static void Pills(GUIContent name, System.Collections.Generic.IList<Pill> pills)
        {
            float nameWidth = EditorGUIUtility.labelWidth > 0 ? Mathf.Min(EditorGUIUtility.labelWidth, 110f) : 80f;
            var widths = new float[pills.Count];
            for (int i = 0; i < pills.Count; i++) widths[i] = (pills[i].Menu ? EditorStyles.miniPullDown : EditorStyles.miniButton).CalcSize(pills[i].Content).x + 8f;
            const float Gap = 6f, LineGap = 4f;
            float lineRoom = EditorGUIUtility.currentViewWidth - 28f - nameWidth, used = 0;
            Color was = GUI.backgroundColor;
            EditorGUILayout.Space(2);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(name, GUILayout.Width(nameWidth));
            for (int i = 0; i < pills.Count; i++)
            {
                if (used > 0 && used + widths[i] > lineRoom)
                {
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.Space(LineGap);
                    EditorGUILayout.BeginHorizontal();
                    // under the first button: the name's width and the label's own margins (measured: 9 pt short with 4)
                    GUILayout.Space(nameWidth + 13f);
                    used = 0;
                }
                else if (i > 0) GUILayout.Space(Gap - 3f); // buttons keep 3 of their own
                Pill pill = pills[i];
                GUI.backgroundColor = pill.On && pill.Enabled && !pill.Menu ? Lit : was;
                using (new EditorGUI.DisabledScope(!pill.Enabled))
                {
                    if (pill.Menu)
                    {
                        if (GUILayout.Button(pill.Content, EditorStyles.miniPullDown, GUILayout.Width(widths[i]))) pill.Pressed?.Invoke();
                    }
                    else if (GUILayout.Toggle(pill.On, pill.Content, EditorStyles.miniButton, GUILayout.Width(widths[i])) != pill.On) pill.Pressed?.Invoke();
                }
                GUI.backgroundColor = was;
                used += widths[i] + Gap;
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(2);
        }

        private static readonly Color Chosen = new Color(0.55f, 0.75f, 1.25f);

        /// <summary>
        /// Tabs that wrap: one chosen of several, each at the width its words need, on as many lines as
        /// the window's width takes (a detector's list of systems is as long as its rules make it).
        /// </summary>
        public static int WrappingTabs(int chosen, System.Collections.Generic.IList<GUIContent> tabs)
        {
            const float Gap = 4f, LineGap = 3f;
            float lineRoom = EditorGUIUtility.currentViewWidth - 24f, used = 0;
            int now = chosen;
            Color was = GUI.backgroundColor;
            EditorGUILayout.Space(2);
            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < tabs.Count; i++)
            {
                float width = EditorStyles.miniButton.CalcSize(tabs[i]).x + 10f;
                if (used > 0 && used + width > lineRoom)
                {
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.Space(LineGap);
                    EditorGUILayout.BeginHorizontal();
                    used = 0;
                }
                else if (i > 0) GUILayout.Space(Gap - 3f);
                GUI.backgroundColor = i == chosen ? Chosen : was;
                if (GUILayout.Toggle(i == chosen, tabs[i], EditorStyles.miniButton, GUILayout.Width(width)) && i != chosen) now = i;
                GUI.backgroundColor = was;
                used += width + Gap;
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(2);
            return now;
        }

        /// <summary>
        /// One of several, as a segmented control: joined buttons at their words' width, the chosen one
        /// lit; on further lines when the window is too narrow for them all.
        /// </summary>
        public static int Segmented(int chosen, System.Collections.Generic.IList<GUIContent> items)
        {
            float room = EditorGUIUtility.currentViewWidth - 24f;
            var widths = new float[items.Count];
            for (int i = 0; i < items.Count; i++) widths[i] = EditorStyles.miniButtonMid.CalcSize(items[i]).x + 12f;
            // the lines: as many items on each as fit
            var lines = new System.Collections.Generic.List<(int From, int To)>();
            int start = 0;
            float used = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (i > start && used + widths[i] > room) { lines.Add((start, i)); start = i; used = 0; }
                used += widths[i];
            }
            lines.Add((start, items.Count));
            int now = chosen;
            Color was = GUI.backgroundColor;
            EditorGUILayout.Space(2);
            foreach ((int from, int to) in lines)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int i = from; i < to; i++)
                    {
                        GUIStyle style = to - from == 1 ? EditorStyles.miniButton : i == from ? EditorStyles.miniButtonLeft : i == to - 1 ? EditorStyles.miniButtonRight : EditorStyles.miniButtonMid;
                        GUI.backgroundColor = i == chosen ? Chosen : was;
                        if (GUILayout.Toggle(i == chosen, items[i], style, GUILayout.Width(widths[i])) && i != chosen) now = i;
                        GUI.backgroundColor = was;
                    }
                    GUILayout.FlexibleSpace();
                }
            }
            EditorGUILayout.Space(2);
            return now;
        }

        /// <summary>A small heading inside a section, grouping the rows under it.</summary>
        public static void Group(string title, string tooltip = null)
        {
            EditorGUILayout.Space(6);
            GUILayout.Label(new GUIContent(title.ToUpperInvariant(), tooltip ?? string.Empty), new GUIStyle(EditorStyles.miniBoldLabel)
            {
                normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.62f, 0.75f, 0.68f) : new Color(0.2f, 0.4f, 0.3f) },
            });
        }

        /// <summary>A row of tabs; returns the one chosen.</summary>
        public static int Tabs(int chosen, GUIContent[] tabs)
        {
            int now;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar, GUILayout.Height(22f)))
                now = GUILayout.Toolbar(chosen, tabs, Tab, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true));
            EditorGUILayout.Space(2);
            return now;
        }
    }
}
