using System;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>The player's buttons, the same wherever they are: the previous trigger, play / pause, the next
    /// trigger, back to live, the speed. Space, ← and → do the same in every Live window.</summary>
    public static class LivePlayerBar
    {
        public static readonly float[] Speeds = { 0.25f, 0.5f, 1f, 2f, 5f, 10f, 30f };

        /// <summary>One row of buttons (the caller's horizontal group); `small`: for a toolbar.</summary>
        public static void Draw(PicmapLive live, bool small)
        {
            GUIStyle left = small ? EditorStyles.toolbarButton : EditorStyles.miniButtonLeft, mid = small ? EditorStyles.toolbarButton : EditorStyles.miniButtonMid, right = small ? EditorStyles.toolbarButton : EditorStyles.miniButtonRight;
            if (GUILayout.Button(new GUIContent("|◀", "The previous trigger of the detector shown (←)"), left, GUILayout.Width(28))) live.StepTrigger(-1);
            if (GUILayout.Button(new GUIContent(live.Paused ? "▶" : "❚❚", live.Paused ? "Run again: live, or playing on from the cursor (Space)" : "Pause: the cursor stays where it is (Space)"), mid, GUILayout.Width(30))) live.TogglePause();
            if (GUILayout.Button(new GUIContent("▶|", "The next trigger of the detector shown (→)"), right, GUILayout.Width(28))) live.StepTrigger(1);
            using (new EditorGUI.DisabledScope(live.Following))
                if (GUILayout.Button(new GUIContent("live", "Back to the newest data, following it"), small ? EditorStyles.toolbarButton : EditorStyles.miniButton, GUILayout.Width(36))) live.Follow();
            int si = Array.IndexOf(Speeds, live.Speed);
            int pick = EditorGUILayout.Popup(si < 0 ? 2 : si, Array.ConvertAll(Speeds, x => "×" + x), small ? EditorStyles.toolbarPopup : EditorStyles.popup, GUILayout.Width(50));
            if (pick != si) live.Speed = Speeds[pick];
        }

        /// <summary>Space, ← and →, when no text field has the keyboard: true when one was used.</summary>
        public static bool Keys(PicmapLive live)
        {
            Event e = Event.current;
            if (live == null || e.type != EventType.KeyDown || GUIUtility.keyboardControl != 0 || EditorGUIUtility.editingTextField) return false;
            if (e.keyCode == KeyCode.Space) live.TogglePause();
            else if (e.keyCode == KeyCode.LeftArrow) live.StepTrigger(-1);
            else if (e.keyCode == KeyCode.RightArrow) live.StepTrigger(1);
            else return false;
            e.Use();
            return true;
        }

        /// <summary>Where the cursor is, in a few words.</summary>
        public static string State(PicmapLive live) { return LivePlayerView.StateText(live); }
    }

    /// <summary>The player as an overlay of the Scene view (a "gizmo" panel, dark like the map): the same player as
    /// a Canvas's Player panel (LivePlayerView) - the buttons, the speed, the detector, the time kept as a track,
    /// where the cursor is - in the view being worked in.</summary>
    [Overlay(typeof(SceneView), "picmap-live-player", "Picmap Live", defaultDisplay = true)]
    public class PicmapLivePlayerOverlay : IMGUIOverlay
    {
        readonly LivePlayerView view = new LivePlayerView();
        readonly PicmapDraw draw = new PicmapDraw();
        double lastRepaint;

        public override void OnCreated()
        {
            // an icon in the view's overlay bar, not the name's initials
            collapsedIcon = PicmapIcons.Live;
            PicmapLive.Changed += Repaint;
        }
        public override void OnWillBeDestroyed() { PicmapLive.Changed -= Repaint; }

        // live, Changed comes every frame: the Scene view is drawn again at most ten times a second for it
        void Repaint()
        {
            if (!displayed || containerWindow == null) return;
            double now = EditorApplication.timeSinceStartup;
            if (now - lastRepaint < 0.1) return;
            lastRepaint = now;
            containerWindow.Repaint();
        }

        public override void OnGUI()
        {
            PicmapLive live = PicmapLive.Current;
            if (live == null) { GUILayout.Label("No Picmap Live in the open scene.", EditorStyles.miniLabel); return; }
            float w = Mathf.Max(330f, 8f + 3 * 26f + 6f + 84f + 6f + 36f * live.Detectors.Count + 8f);
            Rect r = GUILayoutUtility.GetRect(w, w, 64f, 64f);
            if (Event.current.type == EventType.MouseMove && containerWindow != null) containerWindow.Repaint();
            LiveDrawGui.Show(view, live, draw, r, containerWindow);
        }
    }
}
