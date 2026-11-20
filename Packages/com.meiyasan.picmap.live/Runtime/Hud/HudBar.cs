// Generated from Forge Toolkit 0.5.0 (Runtime/Hud/HudBar.cs): do not edit.
// This plugin's own copy, so it needs no toolkit. Change the toolkit's file, then decouple again.
using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>
    /// The bar of a game's HUD (from Sim Weaver): back, play or pause, on, and the button that shows or hides the
    /// panels, drawn as shapes (no font, no image). What each does is the game's: given here as actions, and what the
    /// buttons show (playing or not, the panels shown or not, back possible or not) read from it at each Refresh.
    /// Laid out as a row on a dark rounded ground; put it where the HUD wants it.
    /// </summary>
    public sealed class HudBar : VisualElement
    {
        /// <summary>The bar's class, and its buttons' names: back, play, on, hud.</summary>
        public const string BarClass = "hud-bar";

        public static readonly Color Ink = new Color(1f, 1f, 1f, 0.9f), Idle = new Color(0.19f, 0.21f, 0.26f, 0.95f), Lit = new Color(0.36f, 0.42f, 0.53f, 1f);

        readonly Func<bool> playing, panelsShown, canBack;
        readonly Button back, play, on, panels;

        /// <param name="stepBack">Back one step (null: no back button).</param>
        /// <param name="playing">Whether the game runs now.</param>
        /// <param name="playPause">Runs it, or pauses it.</param>
        /// <param name="stepOn">On one step (null: no on button).</param>
        /// <param name="panelsShown">Whether the panels are shown now.</param>
        /// <param name="showPanels">Shows them, or hides them.</param>
        /// <param name="canBack">Whether a step back can be taken now (null: always).</param>
        public HudBar(Action stepBack, Func<bool> playing, Action playPause, Action stepOn, Func<bool> panelsShown, Action showPanels, Func<bool> canBack = null)
        {
            this.playing = playing; this.panelsShown = panelsShown; this.canBack = canBack;
            name = BarClass;
            AddToClassList(BarClass);
            var s = style;
            s.flexDirection = FlexDirection.Row; s.alignItems = Align.Center;
            s.paddingLeft = s.paddingRight = 6; s.paddingTop = s.paddingBottom = 6;
            s.backgroundColor = new Color(0.06f, 0.07f, 0.09f, 0.82f);
            s.borderTopLeftRadius = s.borderTopRightRadius = s.borderBottomLeftRadius = s.borderBottomRightRadius = 12;
            s.borderLeftWidth = s.borderRightWidth = s.borderTopWidth = s.borderBottomWidth = 1;
            s.borderLeftColor = s.borderRightColor = s.borderTopColor = s.borderBottomColor = new Color(1f, 1f, 1f, 0.12f);
            if (stepBack != null) { back = Icon("back", "Step back", stepBack, (p, r) => { Bar(p, r, -0.34f); Triangle(p, r, 0.1f, -1f); }); Add(back); }
            if (playPause != null)
            {
                play = Icon("play", "Pause", playPause, (p, r) =>
                {
                    if (this.playing != null && this.playing()) { Bar(p, r, -0.2f, 0.16f); Bar(p, r, 0.2f, 0.16f); }
                    else Triangle(p, r, 0.04f, 1f, 0.36f);
                });
                Add(play);
            }
            if (stepOn != null) { on = Icon("on", "Step on", stepOn, (p, r) => { Triangle(p, r, -0.1f, 1f); Bar(p, r, 0.34f); }); Add(on); }
            if (showPanels != null)
            {
                if (childCount > 0)
                {
                    var gap = new VisualElement();
                    gap.style.width = 1; gap.style.height = 22; gap.style.marginLeft = gap.style.marginRight = 6;
                    gap.style.backgroundColor = new Color(1f, 1f, 1f, 0.16f);
                    Add(gap);
                }
                panels = Icon("hud", "Show the panels", showPanels, Panels);
                Add(panels);
            }
            Refresh();
        }

        bool wasPlaying, wasShown, wasBack, first = true;
        Color idle = Idle, lit = Lit;

        /// <summary>The bar without a frame of its own: its buttons alone, as tall and of the same colours as a row of
        /// <see cref="HudSwitches"/>, for a HUD whose other controls stand free on the same line.</summary>
        public HudBar Bare()
        {
            var s = style;
            s.paddingLeft = s.paddingRight = s.paddingTop = s.paddingBottom = 0;
            s.backgroundColor = Color.clear;
            s.borderLeftWidth = s.borderRightWidth = s.borderTopWidth = s.borderBottomWidth = 0;
            idle = HudSwitches.Idle; lit = HudSwitches.Lit;
            foreach (VisualElement c in Children())
                if (c is Button b) { b.style.backgroundColor = idle; b.style.marginLeft = 2; b.style.marginRight = 2; }
            first = true;
            Refresh();
            return this;
        }

        /// <summary>The buttons shown again as the game is now (call it each frame, or when something changed: only
        /// what changed is drawn again).</summary>
        public void Refresh()
        {
            bool isPlaying = playing != null && playing(), isShown = panelsShown != null && panelsShown(), mayBack = canBack == null || canBack();
            if (play != null && (first || isPlaying != wasPlaying))
            {
                play.tooltip = isPlaying ? "Pause" : "Play";
                foreach (var c in play.Children()) c.MarkDirtyRepaint();
            }
            if (panels != null && (first || isShown != wasShown))
            {
                panels.tooltip = isShown ? "Hide the panels" : "Show the panels";
                panels.EnableInClassList("on", isShown);
                Tint(panels, isShown);
            }
            if (back != null && (first || mayBack != wasBack)) back.SetEnabled(mayBack);
            wasPlaying = isPlaying; wasShown = isShown; wasBack = mayBack; first = false;
        }

        void Tint(Button b, bool on) { b.style.backgroundColor = on ? lit : idle; }

        static Button Icon(string name, string tip, Action click, Action<Painter2D, Rect> draw)
        {
            var b = new Button(click) { name = name, tooltip = tip, focusable = false, text = "" };
            var s = b.style;
            s.width = 40; s.height = 34; s.marginLeft = s.marginRight = 2; s.marginTop = s.marginBottom = 0;
            s.paddingLeft = s.paddingRight = s.paddingTop = s.paddingBottom = 0;
            s.borderLeftWidth = s.borderRightWidth = s.borderTopWidth = s.borderBottomWidth = 0;
            s.borderTopLeftRadius = s.borderTopRightRadius = s.borderBottomLeftRadius = s.borderBottomRightRadius = 8;
            s.backgroundColor = Idle;
            var glyph = new VisualElement { pickingMode = PickingMode.Ignore };
            glyph.style.flexGrow = 1;
            glyph.generateVisualContent += ctx => { var p = ctx.painter2D; p.fillColor = Ink; p.strokeColor = Ink; draw(p, glyph.contentRect); };
            b.Add(glyph);
            return b;
        }

        // The drawings, in parts of the button's height round its middle.
        static void Triangle(Painter2D p, Rect r, float at, float way, float size = 0.26f)
        {
            float h = r.height; var c = r.center + new Vector2(at * h, 0f);
            p.BeginPath();
            p.MoveTo(c + new Vector2(-way * size * h * 0.8f, -size * h));
            p.LineTo(c + new Vector2(way * size * h, 0f));
            p.LineTo(c + new Vector2(-way * size * h * 0.8f, size * h));
            p.ClosePath(); p.Fill();
        }

        static void Bar(Painter2D p, Rect r, float at, float width = 0.1f)
        {
            float h = r.height; var c = r.center + new Vector2(at * h, 0f);
            p.BeginPath();
            p.MoveTo(c + new Vector2(-width * h * 0.5f, -0.26f * h)); p.LineTo(c + new Vector2(width * h * 0.5f, -0.26f * h));
            p.LineTo(c + new Vector2(width * h * 0.5f, 0.26f * h)); p.LineTo(c + new Vector2(-width * h * 0.5f, 0.26f * h));
            p.ClosePath(); p.Fill();
        }

        // A panel at the side of a frame: the HUD.
        static void Panels(Painter2D p, Rect r)
        {
            float h = r.height; var c = r.center; float w = 0.42f * h, t = 0.27f * h;
            p.lineWidth = 1.6f;
            p.BeginPath();
            p.MoveTo(c + new Vector2(-w, -t)); p.LineTo(c + new Vector2(w, -t)); p.LineTo(c + new Vector2(w, t)); p.LineTo(c + new Vector2(-w, t));
            p.ClosePath(); p.Stroke();
            p.BeginPath();
            p.MoveTo(c + new Vector2(w * 0.3f, -t)); p.LineTo(c + new Vector2(w, -t)); p.LineTo(c + new Vector2(w, t)); p.LineTo(c + new Vector2(w * 0.3f, t));
            p.ClosePath(); p.Fill();
        }
    }
}
