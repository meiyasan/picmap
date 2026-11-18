using System.Collections.Generic;
using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// One of the detector's cameras (End, Side, Top, Far forward, Far backward): an object of the
    /// scene under the Detector with a Camera on it — switched off, so it draws nothing by itself —
    /// that Unity lists in the Scene view's Cameras overlay, where it can be previewed or looked
    /// through. It looks along one of the detector's axes without perspective and cuts away the half
    /// of the detector on its side of a plane across that axis, so the whole beamline shows in
    /// section. Whatever looks through it — its own preview, a Scene view aligned to it — gets that
    /// cut; the main view keeps the Detector view's own.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    public sealed class DetectorCamera : MonoBehaviour
    {
        [Tooltip("Which camera this is: End, Side, Top, Far forward or Far backward.")]
        [SerializeField] private string look = "End";
        [Tooltip("The detector axis it looks along and cuts across: 0 x, 1 y, 2 z.")]
        [SerializeField, Range(0, 2)] private int axis = 2;
        [Tooltip("Where the cut plane is along that axis, in metres (detector frame).")]
        [SerializeField] private float cutAt;
        [Tooltip("Cut away the half of the detector on the camera's side. Off: the Detector view's own cuts.")]
        [SerializeField] private bool cut = true;

        private static readonly List<DetectorCamera> all = new List<DetectorCamera>();

        /// <summary>Every detector camera there is (FindObjectsByType misses objects that are not saved).</summary>
        public static IReadOnlyList<DetectorCamera> All => all;

        public string Look { get => look; set => look = value; }
        public int Axis { get => axis; set => axis = Mathf.Clamp(value, 0, 2); }
        public float CutAt { get => cutAt; set => cutAt = value; }
        public bool Cut { get => cut; set => cut = value; }
        public Camera Camera => GetComponent<Camera>();

        private void OnEnable() { if (!all.Contains(this)) all.Add(this); }
        private void OnDisable() => all.Remove(this);

        /// <summary>
        /// The detector camera a camera is looking through: itself, or one a Scene view is aligned to
        /// (the same direction and the same place across the view; how far back along the view, and
        /// how wide, do not matter: zooming keeps the cut). Null if none.
        /// </summary>
        public static DetectorCamera ThroughWhich(Camera camera)
        {
            if (camera == null) return null;
            DetectorCamera own = camera.GetComponent<DetectorCamera>();
            if (own != null) return own;
            if (camera.cameraType != CameraType.SceneView || !camera.orthographic) return null;
            Transform eye = camera.transform;
            foreach (DetectorCamera one in all)
            {
                if (one == null) continue;
                Camera theirs = one.Camera;
                if (theirs == null || !theirs.orthographic) continue;
                if (Quaternion.Angle(eye.rotation, one.transform.rotation) > 0.1f) continue;
                // The same place across the view (to a hundredth of the view's height): Side and the
                // two far cameras look the same way, and are told apart by where they look.
                float size = Mathf.Max(1e-3f, camera.orthographicSize);
                Vector3 across = Vector3.ProjectOnPlane(eye.position - one.transform.position, one.transform.forward);
                if (across.magnitude > 0.01f * size) continue;
                return one;
            }
            return null;
        }
    }
}
