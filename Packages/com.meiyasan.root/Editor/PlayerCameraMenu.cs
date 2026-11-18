using RootView.Player;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>Puts the figure-following camera on the scene's main camera for good: an ordinary, undoable change to the scene.</summary>
    internal static class PlayerCameraMenu
    {
        [MenuItem("ROOT/Player/Camera follows the figure")]
        private static void Attach()
        {
            Camera main = Camera.main;
            if (main == null)
            {
                EditorUtility.DisplayDialog("RootView", "The scene has no camera tagged MainCamera. Play makes one and puts the player camera on it.", "OK");
                return;
            }
            PlayerCamera rig = main.GetComponent<PlayerCamera>();
            if (rig == null) rig = Undo.AddComponent<PlayerCamera>(main.gameObject);
            Selection.activeObject = main.gameObject;
            EditorGUIUtility.PingObject(main.gameObject);
        }

        [MenuItem("ROOT/Player/Camera follows the figure", true)]
        private static bool CanAttach() => !EditorApplication.isPlaying;
    }
}
