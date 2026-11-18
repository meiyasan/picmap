using RootView.Rendering;
using UnityEditor;
using UnityEngine;
using Vec3 = RootView.Physics.Vec3;

namespace RootView.EditorTools
{
    /// <summary>
    /// Scene view navigation around a detector: the scroll wheel zooms toward what the pointer is on.
    ///
    /// Unity's own zoom moves toward the middle of the view. On a detector that is rarely where one
    /// is looking: to get to a tracker layer one zooms, pans, zooms, pans. Here the point of the
    /// detector under the pointer stays under the pointer while everything scales about it, so
    /// pointing and scrolling is enough.
    ///
    /// The point is found with <see cref="DetectorRenderer.Pick"/> — a ray against what is drawn,
    /// passing through whatever a sectional view has cut away — so no colliders exist for this.
    /// </summary>
    [InitializeOnLoad]
    public static class DetectorSceneInput
    {
        private const string EnabledPref = "RootView.ZoomToPointer";

        /// <summary>The last zoom, for checking over MCP: what was under the pointer and where it was on screen.</summary>
        public static Vector3 LastTarget { get; private set; }
        public static bool LastTargetOnDetector { get; private set; }

        public static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledPref, true);
            set => EditorPrefs.SetBool(EnabledPref, value);
        }

        static DetectorSceneInput()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            SceneView.duringSceneGui -= OnSceneGui;
            SceneView.duringSceneGui += OnSceneGui;
        }

        private static void OnSceneGui(SceneView view)
        {
            Event current = Event.current;
            if (current.type != EventType.ScrollWheel || !Enabled || current.alt) return;
            if (DetectorRenderer.All.Count == 0) return; // no detector: leave Unity's zoom alone
            // Scrolling down is positive and zooms out; a mouse notch is about 3, a trackpad much finer.
            float factor = Mathf.Exp(current.delta.y * 0.035f);
            ZoomAlong(view, HandleUtility.GUIPointToWorldRay(current.mousePosition), factor);
            current.Use();
        }

        /// <summary>
        /// Scales the view by <paramref name="factor"/> (below 1 zooms in) about the point the ray
        /// meets: the detector's surface if it meets one, otherwise the point at the pivot's depth.
        /// </summary>
        public static void ZoomAlong(SceneView view, Ray ray, float factor)
        {
            Vector3 target;
            LastTargetOnDetector = TryPick(view.camera, ray, out target);
            if (!LastTargetOnDetector)
            {
                // Nothing under the pointer: the point on the ray level with the pivot, so the
                // pointer still stays where it is.
                Vector3 forward = view.rotation * Vector3.forward;
                float along = Vector3.Dot(ray.direction, forward);
                target = Mathf.Abs(along) > 1e-6f
                    ? ray.origin + ray.direction * (Vector3.Dot(view.pivot - ray.origin, forward) / along)
                    : view.pivot;
            }
            LastTarget = target;
            ZoomAbout(view, target, factor);
        }

        /// <summary>
        /// Scales the view about a world point. Pivot and size shrink toward the point together, and
        /// the view's rotation does not change, so the point keeps its place on screen — in
        /// perspective and orthographic views alike.
        /// </summary>
        /// <summary>
        /// The smallest a view is zoomed to, metres: 2 cm, finer than any solid is drawn. Scaling had
        /// no floor but 1e-4 m, and zooming in toward empty space reached it; each notch out then
        /// multiplied a tenth of a millimetre by 1.1 and the view seemed stuck where it was.
        /// </summary>
        public const float SmallestSize = 0.02f;

        public static void ZoomAbout(SceneView view, Vector3 worldPoint, float factor)
        {
            factor = Mathf.Clamp(factor, 0.05f, 20f);
            float from = Mathf.Max(view.size, SmallestSize); // a view already below the floor zooms out from it
            float size = Mathf.Clamp(from * factor, SmallestSize, 1e5f);
            if (Mathf.Approximately(size, view.size)) return;
            factor = size / from; // the pivot moves as the size does from where zooming starts, not from below the floor
            view.LookAtDirect(ZoomedPivot(view.pivot, view.rotation, view.orthographic, worldPoint, factor, DepthOfDetector()), view.rotation, size);
        }

        /// <summary>
        /// Where the pivot goes when the view is scaled by <paramref name="factor"/> about a point.
        /// In perspective, toward the point in every direction (a dolly). In an orthographic view
        /// only across the view: how deep the pivot lies changes nothing on screen, and scaling that
        /// too let it run away — out with each zoom out over the detector, never back with a zoom in
        /// beside it (the target then being level with the pivot) — until it stood 15 km off and the
        /// grid, drawn about the pivot, and the shaders' precision went with it. There it is kept at
        /// the detector's depth (<paramref name="depthOf"/>), which also brings back one that ran.
        /// </summary>
        public static Vector3 ZoomedPivot(Vector3 pivot, Quaternion rotation, bool orthographic, Vector3 worldPoint, float factor, Vector3? depthOf)
        {
            Vector3 scaled = worldPoint + (pivot - worldPoint) * factor;
            if (!orthographic) return scaled;
            Vector3 forward = rotation * Vector3.forward;
            Vector3 level = depthOf ?? pivot;
            return scaled + forward * Vector3.Dot(level - scaled, forward);
        }

        // The shown detector's origin, if there is one: the depth an orthographic view's pivot is kept at.
        private static Vector3? DepthOfDetector()
        {
            foreach (DetectorRenderer shown in DetectorRenderer.All)
                if (shown != null && shown.isActiveAndEnabled) return shown.transform.position;
            return null;
        }

        /// <summary>The nearest visible detector surface along a world ray, across all shown detectors.</summary>
        public static bool TryPick(Camera camera, Ray ray, out Vector3 worldPoint) => TryPick(camera, ray, out worldPoint, out _, out _);

        /// <summary>The same, also saying which detector was met and what part of it.</summary>
        public static bool TryPick(Camera camera, Ray ray, out Vector3 worldPoint, out DetectorRenderer met, out DetectorRenderer.Hit metAt) =>
            TryPick(camera, ray, null, -1, out worldPoint, out met, out metAt);

        /// <summary>The same, on one detector and one of its parts only (null, -1: any).</summary>
        public static bool TryPick(Camera camera, Ray ray, DetectorRenderer only, int onlySubsystem, out Vector3 worldPoint, out DetectorRenderer met, out DetectorRenderer.Hit metAt)
        {
            worldPoint = default;
            met = null;
            metAt = default;
            double nearest = double.MaxValue;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null || renderer.Bundle == null || (only != null && renderer != only)) continue;
                Transform host = renderer.transform;
                // An orthographic view's rays start on its near plane, which Unity keeps close to
                // what is looked at — inside the detector, when zoomed in. What is drawn nearer
                // than that (DetectorView.IncludeWholeDetector sees to it that it is drawn) must be
                // met too: the ray is started from behind the whole detector instead.
                if (camera != null && camera.orthographic)
                {
                    Bounds bounds = renderer.LastReport.WorldBounds;
                    float back = Vector3.Dot(ray.origin - bounds.center, ray.direction) + bounds.extents.magnitude * 2.5f + 1f;
                    if (back > 0f) ray = new Ray(ray.origin - ray.direction * back, ray.direction);
                }
                Vec3 origin = DetectorFrame.ToDetector(host.InverseTransformPoint(ray.origin));
                Vector3 local = host.InverseTransformDirection(ray.direction);
                // A direction crosses the mirror like a position, without the change of unit: with it
                // of unit length in world space, distances along the ray come out in centimetres.
                var direction = new Vec3(-local.x, local.y, local.z);
                DetectorView section = renderer.GetComponent<DetectorView>();
                System.Func<Vec3, bool> hidden = null;
                if (section != null && section.isActiveAndEnabled && section.AnyCut && camera != null)
                    hidden = point => section.IsCutAway(point, camera);
                if (!renderer.Pick(origin, direction, out DetectorRenderer.Hit hit, hidden, onlySubsystem)) continue;
                double metres = hit.Distance * DetectorFrame.MetresPerCentimetre * host.lossyScale.x;
                if (metres >= nearest) continue;
                nearest = metres;
                worldPoint = host.TransformPoint(DetectorFrame.Point(hit.Point));
                met = renderer;
                metAt = hit;
            }
            return nearest < double.MaxValue;
        }

        [MenuItem("ROOT/View/Zoom To Pointer")]
        private static void Toggle() => Enabled = !Enabled;

        [MenuItem("ROOT/View/Zoom To Pointer", true)]
        private static bool ToggleValidate()
        {
            Menu.SetChecked("ROOT/View/Zoom To Pointer", Enabled);
            return true;
        }
    }
}
