#if FORGE_TOOLKIT
using Forge.Toolkit;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// A picture of the detector as a Scene view shows it, as a PNG or an SVG, on no background unless asked:
    /// the Forge Toolkit's Scene Picture (Forge.Toolkit.ScenePicture, which takes it and says how), here from
    /// ROOT > View, the Cameras menu, the detector's Inspector and its line in the Hierarchy. Only where the
    /// toolkit is in the project.
    ///
    /// What is the detector's own is set for each picture: the same cuts (a camera tab's own found by the
    /// camera that stands for it), no grid unless asked, tracks and hits as wide as on the screen whatever the
    /// picture's size, and the screen's edge smoothing left off where the picture is averaged instead.
    /// In the Hierarchy the detector's line has the tracks before its name and the picture's camera, and a
    /// double click on one of the detector's cameras puts the view there with that camera's cut.
    /// </summary>
    [InitializeOnLoad]
    public static class PictureExport
    {
        private const string GridPref = "RootView.Picture.Grid";
        private const string SaveItem = "ROOT/View/Save Picture…", SaveSvgItem = "ROOT/View/Save Picture As SVG…";
        private const string TransparentItem = "ROOT/View/Picture/Transparent Background", GridItem = "ROOT/View/Picture/With The Grid";
        private const string OnceItem = "ROOT/View/Picture/As Large As The View", TwiceItem = "ROOT/View/Picture/Twice As Large", FourItem = "ROOT/View/Picture/Four Times As Large";
        private static readonly int PictureScaleId = Shader.PropertyToID("_RVPictureScale");

        /// <summary>No background behind the detector (else the view's own): the toolkit's setting.</summary>
        public static bool Transparent { get => ScenePicture.Transparent; set => ScenePicture.Transparent = value; }

        /// <summary>How many times larger than the view the picture is, each way: 1, 2 or 4. The toolkit's setting.</summary>
        public static int Scale { get => ScenePicture.Scale; set => ScenePicture.Scale = value; }

        /// <summary>The grid in the picture too.</summary>
        public static bool WithGrid
        {
            get => EditorPrefs.GetBool(GridPref, false);
            set => EditorPrefs.SetBool(GridPref, value);
        }

        private static SceneView View => SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView : ExtraViews.Main;
        private static Texture tracks;

        static PictureExport()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            ScenePicture.Taking += Taking;
            ScenePicture.Taken += Taken;
            // The detector's line in the Hierarchy: the tracks of the band's first button before its name, and the picture's camera.
            HierarchyCameras.Icons.Add(line =>
            {
                if (!line.TryGetComponent(out DetectorRenderer _)) return null;
                if (tracks == null) tracks = RootBand.Icon("EventPlayer");
                return tracks;
            });
            HierarchyCameras.Pictured.Add(line => line.TryGetComponent(out DetectorRenderer _));
            // A double click on a camera: the detector's own with its cut, and "Main" in the Cameras menu brings the view back.
            HierarchyCameras.Looks.Add((camera, view) =>
            {
                if (DetectorRenderer.All.Count == 0) return false;
                ExtraViews.LookThrough(camera, view);
                return true;
            });
        }

        // What a picture changes for its drawing, to put back after.
        private static System.Func<Camera, (int Axis, float Offset)?> ownCut;
        private static bool smoothing;
        private static Camera gridNotFor;

        private static void Taking(ScenePicture.Shot shot)
        {
            ownCut = DetectorView.OwnCutFor;
            smoothing = EdgeSmoothing.On;
            gridNotFor = DetectorGrid.NotFor;
            // Tracks and hits are as wide in the picture as on the screen, whatever its size.
            Shader.SetGlobalFloat(PictureScaleId, shot.Scale);
            // A camera tab's own cut is found by its view's camera: the picture's stands for it.
            // (Through a camera of the scene it is found by where it stands, as that camera's own.)
            System.Func<Camera, (int Axis, float Offset)?> was = ownCut;
            if (was != null && shot.Through == null) DetectorView.OwnCutFor = asked => was(asked == shot.Camera ? shot.Seen : asked);
            // The Scene view's own smoothing looks at contrast, which differs between the two backgrounds.
            if (shot.Averaged) EdgeSmoothing.On = false;
            if (!WithGrid) DetectorGrid.NotFor = shot.Camera;
        }

        private static void Taken(ScenePicture.Shot shot)
        {
            Shader.SetGlobalFloat(PictureScaleId, 0f);
            DetectorGrid.NotFor = gridNotFor;
            EdgeSmoothing.On = smoothing;
            DetectorView.OwnCutFor = ownCut;
        }

        [MenuItem(SaveItem, priority = 40)]
        private static void SaveMenu() => SaveAs(View);

        [MenuItem(SaveItem, true)]
        private static bool SaveMenuValidate() => View != null;

        [MenuItem(SaveSvgItem, priority = 40)]
        private static void SaveSvgMenu() => SaveAs(View, "svg");

        [MenuItem(SaveSvgItem, true)]
        private static bool SaveSvgMenuValidate() => View != null;

        [MenuItem(TransparentItem, priority = 41)]
        private static void ToggleTransparent() => Transparent = !Transparent;

        [MenuItem(TransparentItem, true)]
        private static bool ToggleTransparentValidate() { Menu.SetChecked(TransparentItem, Transparent); return true; }

        [MenuItem(GridItem, priority = 42)]
        private static void ToggleGrid() => WithGrid = !WithGrid;

        [MenuItem(GridItem, true)]
        private static bool ToggleGridValidate() { Menu.SetChecked(GridItem, WithGrid); return true; }

        [MenuItem(OnceItem, priority = 60)]
        private static void Once() => Scale = 1;

        [MenuItem(OnceItem, true)]
        private static bool OnceValidate() { Menu.SetChecked(OnceItem, Scale == 1); return true; }

        [MenuItem(TwiceItem, priority = 61)]
        private static void Twice() => Scale = 2;

        [MenuItem(TwiceItem, true)]
        private static bool TwiceValidate() { Menu.SetChecked(TwiceItem, Scale == 2); return true; }

        [MenuItem(FourItem, priority = 62)]
        private static void Four() => Scale = 4;

        [MenuItem(FourItem, true)]
        private static bool FourValidate() { Menu.SetChecked(FourItem, Scale == 4); return true; }

        /// <summary>Asks where, and saves a picture of that Scene view there as a PNG, as the menu's settings have it.</summary>
        public static void SaveAs(SceneView view) => SaveAs(view, "png");

        /// <summary>The same, as a PNG ("png") or an SVG ("svg"), from where the view looks or through a camera of the scene.</summary>
        public static void SaveAs(SceneView view, string extension, Camera through = null) => ScenePicture.SaveAs(view, extension, through);
    }

    /// <summary>
    /// The detector's Inspector (its object chosen in the Hierarchy): a picture of it saved from there, then its
    /// settings as ever.
    /// </summary>
    [CustomEditor(typeof(DetectorRenderer))]
    internal sealed class DetectorRendererEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Picture", "The Scene view as it is now, saved as a picture: on no background unless ROOT > View > Picture says otherwise, and as large as chosen there."), GUILayout.Width(EditorGUIUtility.labelWidth - 4f));
                SceneView view = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView : ExtraViews.Main;
                using (new EditorGUI.DisabledScope(view == null))
                {
                    if (GUILayout.Button(new GUIContent("Save PNG…", "A PNG of the Scene view."), EditorStyles.miniButtonLeft)) { EditorApplication.delayCall += () => PictureExport.SaveAs(view, "png"); }
                    if (GUILayout.Button(new GUIContent("Save SVG…", "The same picture inside an SVG file, for drawing and layout programs: an image, not lines and shapes."), EditorStyles.miniButtonRight)) { EditorApplication.delayCall += () => PictureExport.SaveAs(view, "svg"); }
                }
            }
            EditorGUILayout.Space(2);
            DrawDefaultInspector();
        }
    }
}
#endif
