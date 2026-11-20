// Generated from Forge Toolkit 0.5.0 (Runtime/Hud/HudParts.cs): do not edit.
// This plugin's own copy, so it needs no toolkit. Change the toolkit's file, then decouple again.
using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>
    /// Small parts a HUD's panel shares (from Sim Weaver): a button that puts the settings back as they were, and marks on a
    /// slider at the values worth landing on, which catch it when it comes near one.
    /// </summary>
    public static class HudParts
    {
        /// <summary>The classes a reset button and a slider's marks carry: how a panel that has its own is told.</summary>
        public const string ResetClass = "hud-reset", MarksClass = "hud-marks";

        /// <summary>
        /// A small round button with a turning arrow: the settings back to their defaults. Laid at the right of a
        /// row (a panel's title): it takes no room of the row's own.
        /// </summary>
        public static Button ResetButton(Action click, string tip = "Back to the default settings")
        {
            var b = new Button(click) { tooltip = tip, focusable = false, text = "" };
            b.AddToClassList("btn"); b.AddToClassList("small");   // (the panel's own buttons' look, where its sheet has one)
            b.AddToClassList(ResetClass);
            b.style.width = 26; b.style.height = 26; b.style.minWidth = 26;
            b.style.paddingLeft = b.style.paddingRight = b.style.paddingTop = b.style.paddingBottom = 0;
            b.style.marginLeft = 8; b.style.flexShrink = 0;
            b.style.borderTopLeftRadius = b.style.borderTopRightRadius = b.style.borderBottomLeftRadius = b.style.borderBottomRightRadius = 6;
            var glyph = new VisualElement { pickingMode = PickingMode.Ignore };
            glyph.style.flexGrow = 1;
            glyph.generateVisualContent += ctx =>
            {
                var r = glyph.contentRect; var c = r.center; float rad = Mathf.Min(r.width, r.height) * 0.3f;
                var p = ctx.painter2D;
                p.strokeColor = new Color(1f, 1f, 1f, 0.85f); p.lineWidth = 1.8f; p.lineCap = LineCap.Round;
                // Three quarters of a circle, from the top round to the left, and an arrowhead at its start.
                p.BeginPath(); p.Arc(c, rad, Angle.Degrees(-60f), Angle.Degrees(210f)); p.Stroke();
                var tip = c + new Vector2(Mathf.Cos(-60f * Mathf.Deg2Rad), Mathf.Sin(-60f * Mathf.Deg2Rad)) * rad;
                p.fillColor = new Color(1f, 1f, 1f, 0.85f);
                p.BeginPath(); p.MoveTo(tip + new Vector2(4.5f, -1f)); p.LineTo(tip + new Vector2(-1.5f, -4.5f)); p.LineTo(tip + new Vector2(-0.5f, 2.5f)); p.ClosePath(); p.Fill();
            };
            b.Add(glyph);
            return b;
        }

        /// <summary>A row: a title on the left and, at its right, the reset button.</summary>
        public static VisualElement TitleWithReset(Label title, Action reset, string tip = "Back to the default settings")
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row; row.style.alignItems = Align.Center;
            title.style.flexGrow = 1;
            row.Add(title); row.Add(ResetButton(reset, tip));
            return row;
        }

        /// <summary>The value, or the stop it is within <paramref name="within"/> of (the nearest).</summary>
        public static float Snap(float value, float[] stops, float within)
        {
            float best = value, bestD = within;
            foreach (float s in stops) { float d = Mathf.Abs(value - s); if (d <= bestD) { bestD = d; best = s; } }
            return best;
        }

        /// <summary>
        /// Thin vertical marks on a slider's track at <paramref name="stops"/> (in the slider's own values), the one
        /// of <paramref name="major"/> taller and brighter.
        /// </summary>
        public static void Marks(Slider slider, float[] stops, float major = float.NaN)
        {
            var marks = new VisualElement { pickingMode = PickingMode.Ignore };
            marks.AddToClassList(MarksClass);
            marks.style.position = Position.Absolute; marks.style.left = 0; marks.style.right = 0; marks.style.top = 0; marks.style.bottom = 0;
            marks.generateVisualContent += ctx =>
            {
                var r = marks.contentRect;
                var knob = slider.Q(className: "unity-base-slider__dragger");
                float w = knob != null && knob.resolvedStyle.width > 0f ? knob.resolvedStyle.width : 10f;
                var p = ctx.painter2D; p.lineWidth = 1.5f;
                foreach (float stop in stops)
                {
                    // (Where the cursor's middle is at that value.)
                    float x = w * 0.5f + Mathf.InverseLerp(slider.lowValue, slider.highValue, stop) * (r.width - w);
                    bool big = Mathf.Approximately(stop, major);
                    p.strokeColor = new Color(1f, 1f, 1f, big ? 0.9f : 0.5f);
                    float half = big ? 9f : 6f;
                    p.BeginPath(); p.MoveTo(new Vector2(x, r.center.y - half)); p.LineTo(new Vector2(x, r.center.y + half)); p.Stroke();
                }
            };
            var track = slider.Q(className: "unity-base-slider__drag-container") ?? slider;
            track.Insert(0, marks);
        }
    }
}
