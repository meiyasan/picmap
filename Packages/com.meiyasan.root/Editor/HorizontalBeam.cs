using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The beam across the picture in a view from above or below. Unity's own Top and Bottom views
    /// (the orientation gizmo's) put z up the screen, so a collider's beamline stands on end; when a
    /// Scene view arrives at either, it is turned a quarter about the view so that the beam runs
    /// across with +z to the right — as RootView's own Top camera has it, and as the side views
    /// (looking along x) have it already. Nothing else is touched; switched off, Unity's are kept.
    /// </summary>
    [InitializeOnLoad]
    public static class HorizontalBeam
    {
        private const string Key = "RootView.HorizontalBeam";

        /// <summary>Whether views from above and below are turned so that the beam runs across.</summary>
        public static bool On
        {
            get => EditorPrefs.GetBool(Key, true);
            set => EditorPrefs.SetBool(Key, value);
        }

        // Unity's Top and Bottom, and what they become: looking down (up) with +z to the right.
        private static readonly Quaternion UnityTop = Quaternion.Euler(90, 0, 0), UnityBottom = Quaternion.Euler(-90, 0, 0);
        public static readonly Quaternion Top = Quaternion.LookRotation(Vector3.down, Vector3.left);
        public static readonly Quaternion Bottom = Quaternion.LookRotation(Vector3.up, Vector3.left);

        static HorizontalBeam()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // see ToolchainSettings.Save
            SceneView.duringSceneGui -= Turn;
            SceneView.duringSceneGui += Turn;
        }

        private static void Turn(SceneView view)
        {
            if (!On || view is DetectorCameraView) return;
            Quaternion now = view.rotation;
            // Only once the gizmo's turn has arrived (it is animated): exactly at Top or Bottom.
            if (Quaternion.Angle(now, UnityTop) < 0.01f) view.rotation = Top;
            else if (Quaternion.Angle(now, UnityBottom) < 0.01f) view.rotation = Bottom;
        }
    }
}
