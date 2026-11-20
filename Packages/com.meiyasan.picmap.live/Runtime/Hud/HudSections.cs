// Generated from Forge Toolkit 0.5.0 (Runtime/Hud/HudSections.cs): do not edit.
// This plugin's own copy, so it needs no toolkit. Change the toolkit's file, then decouple again.
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>
    /// Foldable sections for a HUD's panels (from Sim Weaver): a panel laid out as section labels, each followed by its controls, is
    /// turned into sections whose header (an arrow, the title, and when folded a summary of what is set: the chosen
    /// item of a dropdown, the text of a slider's label, the buttons that are on) folds the controls away on a click.
    /// What is folded is remembered (PlayerPrefs) per panel and section. Built once the panel is; build it again after
    /// the panel is rebuilt.
    /// </summary>
    public static class HudSections
    {
        public const string SectionClass = "hud-section", HeaderClass = "hud-section-header", BodyClass = "hud-section-body",
            ArrowClass = "hud-section-arrow", SummaryClass = "hud-section-summary";

        static readonly Color Muted = new(0.62f, 0.68f, 0.78f, 0.9f);

        /// <summary>
        /// Folds a panel's sections: each child carrying <paramref name="titleClass"/> starts one, and the children up
        /// to the next go in it. <paramref name="key"/> names the panel for remembering what is folded. Returns the
        /// sections made.
        /// </summary>
        public static List<VisualElement> Fold(VisualElement panel, string key, string titleClass = "section")
        {
            var made = new List<VisualElement>();
            if (panel == null) return made;
            var children = new List<VisualElement>(panel.Children());
            VisualElement body = null;
            foreach (var child in children)
            {
                if (child.ClassListContains(titleClass) && child is Label title)
                {
                    var section = Make(title, $"{key}.{title.text}", out body);
                    panel.Insert(panel.IndexOf(title), section);
                    title.RemoveFromHierarchy();
                    section.Q(className: HeaderClass).Insert(1, title);
                    made.Add(section);
                }
                else if (body != null)
                {
                    child.RemoveFromHierarchy();
                    body.Add(child);
                }
            }
            return made;
        }

        static VisualElement Make(Label title, string remembered, out VisualElement body)
        {
            var section = new VisualElement();
            section.AddToClassList(SectionClass);
            var header = new VisualElement { pickingMode = PickingMode.Position };
            header.AddToClassList(HeaderClass);
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.borderBottomWidth = 1f;
            header.style.borderBottomColor = new Color(1f, 1f, 1f, 0.08f);
            header.style.marginTop = 4f;
            // The arrow is a triangle drawn with borders, not a character: a HUD's font may not have ▸ and ▾.
            var arrow = new VisualElement { pickingMode = PickingMode.Ignore };
            arrow.AddToClassList(ArrowClass);
            arrow.style.width = 16f; arrow.style.alignItems = Align.Center; arrow.style.justifyContent = Justify.Center;
            var tip = new VisualElement { pickingMode = PickingMode.Ignore };
            tip.style.width = 0f; tip.style.height = 0f;
            arrow.Add(tip);
            void Point(bool right)
            {
                var clear = new Color(0f, 0f, 0f, 0f);
                // Right: a wide left border between clear top and bottom ones; down: a wide top border between clear sides.
                tip.style.borderLeftWidth = right ? 7f : 5f; tip.style.borderRightWidth = right ? 0f : 5f;
                tip.style.borderTopWidth = right ? 5f : 7f; tip.style.borderBottomWidth = right ? 5f : 0f;
                tip.style.borderLeftColor = right ? Muted : clear; tip.style.borderRightColor = clear;
                tip.style.borderTopColor = right ? clear : Muted; tip.style.borderBottomColor = clear;
            }
            var summary = new Label { pickingMode = PickingMode.Ignore };
            summary.AddToClassList(SummaryClass);
            summary.style.flexGrow = 1f; summary.style.flexShrink = 1f; summary.style.marginLeft = 10f;
            summary.style.unityTextAlign = TextAnchor.MiddleRight; summary.style.color = Muted; summary.style.fontSize = 12f;
            summary.style.overflow = Overflow.Hidden; summary.style.textOverflow = TextOverflow.Ellipsis; summary.style.whiteSpace = WhiteSpace.NoWrap;
            title.style.flexShrink = 0f;
            header.Add(arrow); header.Add(summary);
            section.Add(header);
            var content = new VisualElement();
            content.AddToClassList(BodyClass);
            section.Add(content);
            body = content;

            string pref = "Forge.Hud.Fold." + remembered;
            void Apply(bool folded)
            {
                content.style.display = folded ? DisplayStyle.None : DisplayStyle.Flex;
                Point(folded);
                summary.text = folded ? Summary(content) : "";
                section.EnableInClassList("folded", folded);
            }
            Apply(PlayerPrefs.GetInt(pref, 0) == 1);
            header.RegisterCallback<ClickEvent>(e =>
            {
                bool folded = content.style.display != DisplayStyle.None;
                PlayerPrefs.SetInt(pref, folded ? 1 : 0);
                Apply(folded);
                e.StopPropagation();
            });
            // A folded section's summary follows what is changed elsewhere (a key, a preset).
            section.schedule.Execute(() => { if (content.style.display == DisplayStyle.None) summary.text = Summary(content); }).Every(500);
            return section;
        }

        /// <summary>What a section's controls are set to, in a line: dropdowns' choices, sliders' labels, toggles that are on, buttons that are on.</summary>
        public static string Summary(VisualElement body)
        {
            var parts = new List<string>();
            body.Query<VisualElement>().ForEach(e =>
            {
                if (parts.Count >= 4) return;
                switch (e)
                {
                    case DropdownField d when !string.IsNullOrEmpty(d.value): parts.Add(Short(d.value)); break;
                    case Toggle t when t.value && !string.IsNullOrEmpty(t.label): parts.Add(Short(t.label)); break;
                    case Button b when b.ClassListContains("on") && !string.IsNullOrEmpty(b.text): parts.Add(b.text); break;
                    case Label l when l.ClassListContains("slider-name") && !string.IsNullOrEmpty(l.text): parts.Add(Short(l.text)); break;
                }
            });
            var sb = new StringBuilder();
            foreach (var p in parts) { if (sb.Length > 0) sb.Append(" · "); sb.Append(p); }
            return sb.ToString();
        }

        static string Short(string s)
        {
            int cut = s.IndexOf("  (", System.StringComparison.Ordinal);
            s = cut > 0 ? s.Substring(0, cut) : s;
            return s.Length > 28 ? s.Substring(0, 27) + "…" : s;
        }
    }
}
