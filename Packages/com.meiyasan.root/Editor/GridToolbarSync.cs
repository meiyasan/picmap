using System.Collections.Generic;
using System.Reflection;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Unity's own Grid Visual (the Scene view toolbar's grid button: plane X, Y or Z, and on/off)
    /// drives the detector's grid, so that there is one grid control, not two. Choosing a plane
    /// there shows the detector's grid on that plane alone (the floor for Y, at its height);
    /// Unity's grid button switches the detector's grid off and on (Unity's own stays off: it
    /// follows the view and fades, the detector's does not). Unity keeps the plane in a member it
    /// does not publish (SceneView.sceneViewGrids.gridAxis); looked up once, and if it is not
    /// there this does nothing. The grid button itself switches the detector's grid off and on.
    /// </summary>
    [InitializeOnLoad]
    internal static class GridToolbarSync
    {
        private static readonly PropertyInfo Grids = typeof(SceneView).GetProperty("sceneViewGrids", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
        private static readonly Dictionary<SceneView, string> seen = new Dictionary<SceneView, string>();

        static GridToolbarSync()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            SceneView.duringSceneGui -= OnSceneGui;
            SceneView.duringSceneGui += OnSceneGui;
        }

        /// <summary>The plane Unity's grid is set to in a Scene view: 0 x, 1 y, 2 z; -1 if it cannot be read.</summary>
        public static int UnityAxis(SceneView view)
        {
            object grids = Grids?.GetValue(view);
            object axis = grids?.GetType().GetProperty("gridAxis", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(grids);
            switch (axis?.ToString())
            {
                case "X": return 0;
                case "Y": return 1;
                case "Z": return 2;
                default: return -1;
            }
        }

        /// <summary>The opacity of Unity's grid in a Scene view (its Grid Visual slider); -1 if it cannot be read.</summary>
        public static float UnityOpacity(SceneView view)
        {
            object grids = Grids?.GetValue(view);
            object value = grids?.GetType().GetProperty("gridOpacity", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(grids);
            return value is float f ? f : -1f;
        }

        /// <summary>Sets the opacity of Unity's grid in a Scene view; nothing if it cannot be written.</summary>
        public static void SetUnityOpacity(SceneView view, float opacity)
        {
            object grids = Grids?.GetValue(view);
            PropertyInfo own = grids?.GetType().GetProperty("gridOpacity", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (own != null && own.CanWrite) own.SetValue(grids, Mathf.Clamp01(opacity));
        }

        private static readonly Dictionary<SceneView, float> seenOpacity = new Dictionary<SceneView, float>();

        private static void OnSceneGui(SceneView view)
        {
            if (Event.current.type != EventType.Layout) return;
            DetectorGrid grid = null;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null) grid = renderer.GetComponent<DetectorGrid>();
            if (grid == null) return;
            // Unity's grid size and opacity (the Grid and Snap settings, the Grid Visual slider) are the detector grid's too.
            grid.Cell = EditorSnapSettings.gridSize.x;
            // Its opacity and Unity's (the Grid Visual slider) are one, whichever was moved: Unity's slider
            // moved since the last look sets the grid's; otherwise the grid's own (its Strength, its number in
            // the Inspector, the scene's as opened) is written to Unity's slider. Unity's taken at every look,
            // as before, put the grid's own back as soon as it was moved.
            float opacity = UnityOpacity(view);
            if (opacity >= 0f)
            {
                bool looked = seenOpacity.TryGetValue(view, out float last);
                if (looked && !Mathf.Approximately(opacity, last)) grid.Opacity = opacity;
                else if (!Mathf.Approximately(opacity, grid.Opacity)) { SetUnityOpacity(view, grid.Opacity); opacity = UnityOpacity(view); }
                seenOpacity[view] = opacity;
            }
            int axis = UnityAxis(view);
            string now = axis + "/" + view.showGrid;
            bool known = seen.TryGetValue(view, out string before);
            seen[view] = now;
            if (!known)
            {
                // First look at this view: nothing was pressed yet. Unity's grid off if it is on, ours as it is.
                if (view.showGrid) { view.showGrid = false; seen[view] = axis + "/False"; }
                return;
            }
            if (before == now) return;
            if (view.showGrid)
            {
                // Unity's grid button pressed: it switches the detector's grid off, or back on as it
                // was. Unity's own grid stays off (it would draw a second grid that follows the view),
                // so the button itself does not stay lit; the Detector view's Grid line says which.
                view.showGrid = false;
                seen[view] = axis + "/False";
                Toggle(grid);
                DetectorView owner = grid.GetComponent<DetectorView>();
                if (owner != null) DetectorImport.RememberView(owner);
                SceneView.RepaintAll();
                return;
            }
            if (axis >= 0 && before != null && !before.StartsWith(axis + "/")) Choose(grid, axis);
            DetectorView detector = grid.GetComponent<DetectorView>();
            if (detector != null) DetectorImport.RememberView(detector);
            SceneView.RepaintAll();
        }

        // What the grid showed before Unity's button switched it off, to bring back.
        private static bool hadFloor, hadAcross, hadAlong, hadFacing = true, remembered;

        /// <summary>Switches the detector's grid off, or back on with the planes it had (the one facing the view if none were known).</summary>
        public static void Toggle(DetectorGrid grid)
        {
            if (grid.Any)
            {
                hadFloor = grid.Floor; hadAcross = grid.Across; hadAlong = grid.Along; hadFacing = grid.FacingView;
                remembered = true;
                grid.FacingView = false; grid.Floor = false; grid.Across = false; grid.Along = false;
                return;
            }
            if (!remembered) { grid.FacingView = true; return; }
            grid.Floor = hadFloor; grid.Across = hadAcross; grid.Along = hadAlong; grid.FacingView = hadFacing;
            if (!grid.Any) grid.FacingView = true;
        }

        /// <summary>The detector's grid on one plane alone (0 x, 1 y the floor, 2 z), fixed.</summary>
        public static void Choose(DetectorGrid grid, int axis)
        {
            grid.FacingView = false;
            grid.Along = axis == 0;
            grid.Floor = axis == 1;
            grid.Across = axis == 2;
        }
    }
}
