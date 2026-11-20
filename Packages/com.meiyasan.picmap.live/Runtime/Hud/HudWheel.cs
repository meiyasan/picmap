// Generated from Forge Toolkit 0.5.0 (Runtime/Hud/HudWheel.cs): do not edit.
// This plugin's own copy, so it needs no toolkit. Change the toolkit's file, then decouple again.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>
    /// The wheel (and two fingers on a trackpad) for a game HUD without Play. Out of Play the Game view takes the
    /// wheel for its own zoom - its Scale slider - before the game sees it, so a HUD's lists never scroll, its plots
    /// never zoom, and the whole page is scaled instead. A HUD that takes the wheel here is handed it first: where
    /// the pointer is (the game's pixels, y down from the top-left corner, as <c>Event.mousePosition</c> in a
    /// game's OnGUI with no GUI matrix) and how far it turned; when it says it used it the Game view never sees
    /// it, and its Scale stays as it was. In Play the game's own events have the wheel and nothing is done here.
    /// </summary>
    public static class HudWheel
    {
        /// <summary>A wheel at a point of the game (its pixels, y down), turned by delta (rows, down positive):
        /// true when it was used.</summary>
        public delegate bool Handler(Vector2 at, Vector2 delta);

        static readonly List<KeyValuePair<object, Handler>> takers = new List<KeyValuePair<object, Handler>>();

        /// <summary>The wheel of every Game view handed to the handler, until <see cref="Release"/> (an owner takes it
        /// once: taken again, its handler is replaced). Call it from OnEnable, Release from OnDisable.</summary>
        public static void Take(object owner, Handler handler)
        {
            if (owner == null || handler == null) return;
            Release(owner);
            takers.Add(new KeyValuePair<object, Handler>(owner, handler));
#if UNITY_EDITOR
            Hook();
            UnityEditor.EditorApplication.update -= Watch;
            UnityEditor.EditorApplication.update += Watch;
#endif
        }

        /// <summary>The wheel given back to the Game view (when no one else holds it).</summary>
        public static void Release(object owner)
        {
            takers.RemoveAll(kv => kv.Key == null || ReferenceEquals(kv.Key, owner) || (kv.Key is UnityEngine.Object o && o == null));
#if UNITY_EDITOR
            if (takers.Count == 0) Unhook();
#endif
        }

        /// <summary>How many wheel events were handed to a HUD and kept from the Game view (for tests).</summary>
        public static int Taken { get; private set; }

#if UNITY_EDITOR
        static readonly Type GameViewType = typeof(UnityEditor.EditorWindow).Assembly.GetType("UnityEditor.GameView");
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        static readonly System.Reflection.PropertyInfo MouseOffset = GameViewType?.GetProperty("gameMouseOffset", Any);
        static readonly System.Reflection.PropertyInfo MouseScale = GameViewType?.GetProperty("gameMouseScale", Any);
        static readonly Dictionary<VisualElement, EventCallback<WheelEvent>> hooked = new Dictionary<VisualElement, EventCallback<WheelEvent>>();
        static double nextLook;

        // Game views opened later (or rebuilt by a layout change) are found twice a second
        static void Watch()
        {
            if (takers.Count == 0) { UnityEditor.EditorApplication.update -= Watch; return; }
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (now < nextLook) return;
            nextLook = now + 0.5;
            Hook();
        }

        static void Hook()
        {
            if (GameViewType == null || MouseOffset == null || MouseScale == null) return;
            // (a view closed: its element dropped)
            var gone = new List<VisualElement>();
            foreach (var kv in hooked) if (kv.Key.panel == null) gone.Add(kv.Key);
            foreach (VisualElement g in gone) hooked.Remove(g);
            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(GameViewType))
            {
                var w = o as UnityEditor.EditorWindow;
                // the window's own content and its IMGUI drawing are both under the root's parent: caught there on
                // the way down, before the Game view's zoom
                VisualElement at = w != null && w.rootVisualElement != null ? w.rootVisualElement.parent : null;
                if (at == null || hooked.ContainsKey(at)) continue;
                EventCallback<WheelEvent> take = ev => Wheel(w, at, ev);
                hooked[at] = take;
                at.RegisterCallback(take, TrickleDown.TrickleDown);
            }
        }

        static void Unhook()
        {
            foreach (var kv in hooked) kv.Key.UnregisterCallback(kv.Value, TrickleDown.TrickleDown);
            hooked.Clear();
            UnityEditor.EditorApplication.update -= Watch;
        }

        static void Wheel(UnityEditor.EditorWindow w, VisualElement at, WheelEvent ev)
        {
            if (Application.isPlaying || w == null || takers.Count == 0) return;
            // the window's point, then the game's pixels (as the Game view gives the game its mouse)
            Vector2 local = at.WorldToLocal(ev.mousePosition);
            Vector2 game = (local + (Vector2)MouseOffset.GetValue(w)) * (float)MouseScale.GetValue(w);
            Vector2 delta = new Vector2(ev.delta.x, ev.delta.y);
            bool used = false;
            for (int i = takers.Count - 1; i >= 0 && !used; i--)
            {
                var kv = takers[i];
                if (kv.Key is UnityEngine.Object o && o == null) { takers.RemoveAt(i); continue; }
                try { used = kv.Value(game, delta); }
                catch (Exception e) { Debug.LogException(e); }
            }
            if (!used) return;
            Taken++;
            w.Repaint();
            ev.StopImmediatePropagation();
        }
#endif
    }
}
