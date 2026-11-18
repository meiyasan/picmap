using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace RootView.EditorTools
{
    /// <summary>
    /// One look for RootView's Scene view overlays, which follow the ROOT Viewer's sections (Player,
    /// Camera, Display, Physics, Detector): a row is a word in a column of its own, then its
    /// controls, wrapping under the first of them; a switch is a pill, green while on — as the
    /// ROOT Viewer's rows are.
    /// </summary>
    internal sealed class OverlayRows
    {
        public static readonly Color Lit = new Color(0.18f, 0.58f, 0.32f, 0.95f);
        public const float WordWidth = 72f;

        private readonly VisualElement parent;
        private readonly List<VisualElement> contents = new List<VisualElement>();

        public OverlayRows(VisualElement parent) => this.parent = parent;

        /// <summary>A panel's root: as wide as its rows want up to <paramref name="widest"/>, never wider than the view it is in.</summary>
        public static VisualElement Root(Overlay overlay, float widest, out VisualElement controls, out Label nothing, string nothingText)
        {
            var root = new VisualElement();
            root.style.minWidth = 280;
            root.style.maxWidth = widest;
            root.style.paddingLeft = root.style.paddingRight = 6;
            root.style.paddingTop = root.style.paddingBottom = 4;
            // collapsed into the toolbar it opens as a popup at its icon: one wider than the view ran off its edge
            root.RegisterCallback<GeometryChangedEvent>(_ => Fit(overlay, root, widest));
            nothing = new Label(nothingText) { style = { opacity = 0.7f, whiteSpace = WhiteSpace.Normal } };
            root.Add(nothing);
            controls = new VisualElement();
            root.Add(controls);
            return root;
        }

        public static void Fit(Overlay overlay, VisualElement root, float widest)
        {
            if (overlay.containerWindow == null) return;
            float fit = Mathf.Clamp(overlay.containerWindow.position.width - 60f, 280f, widest);
            if (Mathf.Abs(root.resolvedStyle.maxWidth.value - fit) > 0.5f) root.style.maxWidth = fit;
        }

        /// <summary>A row: its word, then a place for its controls that wraps within the room to the right.</summary>
        public VisualElement Row(string word, string tip)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.FlexStart, marginTop = 2, marginBottom = 1 } };
            row.Add(new Label(word) { tooltip = tip, style = { opacity = 0.75f, width = WordWidth, flexShrink = 0, minHeight = 22, unityTextAlign = TextAnchor.MiddleLeft } });
            var content = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, alignItems = Align.Center, flexGrow = 1, flexShrink = 1 } };
            row.Add(content);
            parent.Add(row);
            contents.Add(content);
            return content;
        }

        /// <summary>
        /// A line within the row above, under the same word: the section's word is not repeated, and
        /// the line says what it is in a faint word of its own before its controls. So that a panel
        /// keeps the ROOT Viewer's sections (Geometry / Magnet / Scoring) however many lines each has.
        /// </summary>
        public VisualElement SubRow(string word, string tip)
        {
            VisualElement content = Row(string.Empty, tip);
            SubWord(content, word, tip);
            return content;
        }

        /// <summary>A section's own line said in a faint word before its controls, as the lines under it are.</summary>
        public static Label SubWord(VisualElement content, string word, string tip)
        {
            // Beside the controls, not among them: a line that wraps goes on under its first control, not under the word.
            var label = new Label(word) { tooltip = tip, style = { opacity = 0.55f, width = SubWordWidth, flexShrink = 0, minHeight = 22, unityTextAlign = TextAnchor.MiddleLeft } };
            content.parent.Insert(content.parent.IndexOf(content), label);
            return label;
        }

        public const float SubWordWidth = 58f;

        /// <summary>Room above a section's first row, to set it off from the section before.</summary>
        public static void StartsSection(VisualElement content) => content.parent.style.marginTop = 7;

        /// <summary>
        /// Keeps a row on one line: its buttons at their size, its note giving way — cut short with an
        /// ellipsis, whole in its tooltip — instead of the last button falling onto a second line.
        /// </summary>
        public static void OneLine(VisualElement content, Label note)
        {
            content.style.flexWrap = Wrap.NoWrap;
            foreach (VisualElement child in content.Children()) child.style.flexShrink = 0;
            note.style.flexShrink = 1;
            note.style.minWidth = 40;
            note.style.overflow = Overflow.Hidden;
            note.style.whiteSpace = WhiteSpace.NoWrap;
            note.style.textOverflow = TextOverflow.Ellipsis;
        }

        /// <summary>A switch or an action, as a pill sized to its word.</summary>
        public static Button Pill(VisualElement row, string text, string tip, System.Action clicked)
        {
            var button = new Button(() =>
            {
                clicked();
                SceneView.RepaintAll();
            }) { text = text, tooltip = tip };
            row.Add(button);
            return button;
        }

        /// <summary>A pill shown on (green) or not, and usable or not.</summary>
        public static void Light(Button pill, bool on, bool enabled = true)
        {
            pill.SetEnabled(enabled);
            pill.style.backgroundColor = on && enabled ? Lit : new StyleColor(StyleKeyword.Null);
        }

        /// <summary>A short note in a row, faint.</summary>
        public static Label Note(VisualElement row)
        {
            var note = new Label { style = { opacity = 0.8f, unityTextAlign = TextAnchor.MiddleLeft } };
            row.Add(note);
            return note;
        }

        /// <summary>Room on the right of every control and none on its left, so a wrapped line starts under the first. Call once the rows are made.</summary>
        public void EvenSpacing()
        {
            foreach (VisualElement content in contents)
                foreach (VisualElement child in content.Children())
                {
                    child.style.marginLeft = 0;
                    child.style.marginRight = 6;
                    child.style.marginTop = 1;
                    child.style.marginBottom = 1;
                }
        }
    }
}
