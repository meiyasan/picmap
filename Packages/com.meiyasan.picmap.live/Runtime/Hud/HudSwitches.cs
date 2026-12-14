// Part of this plugin: its own HUD kit.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>
    /// A row of switches for a HUD: buttons that are each on or off (a layer shown or not, a block shown or not),
    /// or of which one is chosen (a tab). What each stands for is the HUD's: asked for at each
    /// <see cref="Refresh"/>, and told when its button is pressed. A switch can carry a colour, drawn as a line
    /// under its name (a channel's, a series').
    /// </summary>
    public sealed class HudSwitches : VisualElement
    {
        /// <summary>The row's class, and its buttons'; "on" is added to those that are on.</summary>
        public const string RowClass = "hud-switches", SwitchClass = "hud-switch";

        public static readonly Color Ink = new Color(0.94f, 0.94f, 0.93f), Dim = new Color(0.66f, 0.68f, 0.72f), Idle = new Color(0.16f, 0.18f, 0.22f, 1f), Lit = new Color(0.36f, 0.42f, 0.53f, 1f);

        readonly List<(Button button, Func<bool> on)> made = new List<(Button, Func<bool>)>();

        public HudSwitches()
        {
            AddToClassList(RowClass);
            style.flexDirection = FlexDirection.Row; style.alignItems = Align.Center;
        }

        /// <summary>How many switches the row holds.</summary>
        public int Count => made.Count;

        /// <summary>A switch added at the row's end.</summary>
        /// <param name="text">Its name.</param>
        /// <param name="on">Whether it is on now.</param>
        /// <param name="pressed">Told when it is pressed (the HUD turns what it stands for on or off, or chooses it).</param>
        /// <param name="tip">Its hint (null: none).</param>
        /// <param name="colour">A line of this colour under its name (null: none).</param>
        /// <param name="gapBefore">Room left before it: the start of another group in the same row.</param>
        public Button Add(string text, Func<bool> on, Action pressed, string tip = null, Color? colour = null, float gapBefore = 0f)
        {
            var b = new Button(() => { pressed?.Invoke(); Refresh(); }) { text = text, tooltip = tip, focusable = false };
            b.AddToClassList(SwitchClass);
            var s = b.style;
            s.height = 34; s.marginLeft = 2 + gapBefore; s.marginRight = 2; s.marginTop = s.marginBottom = 0;
            s.paddingLeft = s.paddingRight = 12; s.paddingTop = s.paddingBottom = 0;
            s.borderLeftWidth = s.borderRightWidth = s.borderTopWidth = 0;
            s.borderBottomWidth = colour.HasValue ? 2 : 0;
            if (colour.HasValue) s.borderBottomColor = colour.Value;
            s.borderTopLeftRadius = s.borderTopRightRadius = 8;
            s.borderBottomLeftRadius = s.borderBottomRightRadius = colour.HasValue ? 2 : 8;
            s.color = Ink;
            made.Add((b, on));
            base.Add(b);
            Show(b, on != null && on());
            return b;
        }

        /// <summary>Where the switches shown end, from the row's left edge, the last one's margin with it: as last laid
        /// out (0 before the first layout).</summary>
        public float ShownEnd
        {
            get
            {
                float end = 0f;
                foreach (var (button, _) in made)
                    if (button.resolvedStyle.display != DisplayStyle.None && !float.IsNaN(button.layout.xMax))
                        end = Mathf.Max(end, button.layout.xMax + button.resolvedStyle.marginRight);
                return end;
            }
        }

        /// <summary>Every switch taken away (the row is built again).</summary>
        public void Empty() { made.Clear(); Clear(); }

        /// <summary>Each switch shown on or off as things are now (call it each frame, or when something changed).</summary>
        public void Refresh() { foreach (var (button, on) in made) Show(button, on != null && on()); }

        static void Show(Button b, bool on)
        {
            b.EnableInClassList("on", on);
            b.style.backgroundColor = on ? Lit : Idle;
            b.style.color = on ? Ink : Dim;        // (never see-through: what is behind a switch must not read through it)
        }
    }
}
