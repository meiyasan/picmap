using System;
using UnityEditor;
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
}
