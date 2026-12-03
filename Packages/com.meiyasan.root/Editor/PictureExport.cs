using System.IO;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.EditorTools
{
    /// <summary>
    /// A picture of the detector as a Scene view shows it, saved as a PNG to put into slides, a
    /// poster or a web page: on no background at all unless asked, so that it sits on whatever is
    /// behind it there, and with what is see-through in the view (glass, ghosts, the outline of what
    /// a cut removed, field hazes, the soft edges of tracks) see-through in the file.
    ///
    /// The view is drawn again by a camera of its own, placed where the view's is: the same cuts,
    /// the same event at the same moment. What the editor draws over a view is not in it (names,
    /// captions, handles, gizmos, the toolbars), and neither is the grid unless asked.
    ///
    /// How much of each pixel the detector covers is not read from the picture's alpha, which the
    /// shaders blend for the screen and not for this: the view is drawn twice, on black and on
    /// white, and the difference between the two is what showed through. A pixel that comes out the
    /// same on both is solid; one that comes out as the background each time is empty. That is right
    /// for every way of blending there is, the additive ones included.
    ///
    /// Edges are smoothed by drawing at twice the size and averaging, where that fits; the Scene
    /// view's own smoothing looks at contrast, which differs between the two backgrounds.
    /// </summary>
    public static class PictureExport
    {
        private const string TransparentPref = "RootView.Picture.Transparent", GridPref = "RootView.Picture.Grid", ScalePref = "RootView.Picture.Scale", FolderPref = "RootView.Picture.Folder";
        private const string SaveItem = "ROOT/View/Save Picture…", SaveSvgItem = "ROOT/View/Save Picture As SVG…";
        private const string TransparentItem = "ROOT/View/Picture/Transparent Background", GridItem = "ROOT/View/Picture/With The Grid";
        private const string OnceItem = "ROOT/View/Picture/As Large As The View", TwiceItem = "ROOT/View/Picture/Twice As Large", FourItem = "ROOT/View/Picture/Four Times As Large";

        // No more than this many pixels are drawn at once (each is drawn twice and read back): past it, no drawing at twice the size.
        private const long MostDrawn = 72L * 1000 * 1000;
        private static readonly int PictureScaleId = Shader.PropertyToID("_RVPictureScale");

        /// <summary>No background behind the detector (else the view's own).</summary>
        public static bool Transparent
        {
            get => EditorPrefs.GetBool(TransparentPref, true);
            set => EditorPrefs.SetBool(TransparentPref, value);
        }

        /// <summary>The grid in the picture too.</summary>
        public static bool WithGrid
        {
            get => EditorPrefs.GetBool(GridPref, false);
            set => EditorPrefs.SetBool(GridPref, value);
        }

        /// <summary>How many times larger than the view the picture is, each way: 1, 2 or 4.</summary>
        public static int Scale
        {
            get => Mathf.Clamp(EditorPrefs.GetInt(ScalePref, 2), 1, 4);
            set => EditorPrefs.SetInt(ScalePref, value >= 4 ? 4 : value >= 2 ? 2 : 1);
        }

        [MenuItem(SaveItem, priority = 40)]
        private static void SaveMenu() => SaveAs(SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView : ExtraViews.Main);

        [MenuItem(SaveItem, true)]
        private static bool SaveMenuValidate() => SceneView.lastActiveSceneView != null || ExtraViews.Main != null;

        [MenuItem(SaveSvgItem, priority = 40)]
        private static void SaveSvgMenu() => SaveAs(SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView : ExtraViews.Main, "svg");

        [MenuItem(SaveSvgItem, true)]
        private static bool SaveSvgMenuValidate() => SaveMenuValidate();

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

        /// <summary>
        /// The same, as a PNG ("png") or an SVG ("svg"). The SVG holds the same picture, pixels and all, in a
        /// file that drawing and layout programs place and scale as they do any SVG; it is not the detector
        /// redrawn as lines and shapes.
        /// </summary>
        public static void SaveAs(SceneView view, string extension) => SaveAs(view, extension, null);

        /// <summary>
        /// The same, seen through a camera of the scene instead of where the view looks from: the picture is
        /// the view's in size and in what it shows, taken from the camera's place with the camera's lens.
        /// </summary>
        public static void SaveAs(SceneView view, string extension, Camera through)
        {
            if (view == null) return;
            string folder = EditorPrefs.GetString(FolderPref, string.Empty);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Desktop);
            string path = EditorUtility.SaveFilePanel("Save a picture of the detector", folder, (through != null ? through.name : "Detector") + " " + System.DateTime.Now.ToString("yyyy-MM-dd HHmmss"), extension);
            if (string.IsNullOrEmpty(path)) return;
            EditorPrefs.SetString(FolderPref, Path.GetDirectoryName(path));
            if (!Save(view, path, Scale, Transparent, WithGrid, out int width, out int height, out string problem, through))
            {
                EditorUtility.DisplayDialog("Save Picture", problem, "OK");
                return;
            }
            Debug.Log($"RootView: picture saved, {width} x {height}{(Transparent ? ", no background" : "")}: {path}");
            EditorUtility.RevealInFinder(path);
        }

        /// <summary>Saves a picture of a Scene view: an SVG if the path ends in .svg, else a PNG. False, and why, if it could not be.</summary>
        public static bool Save(SceneView view, string path, int scale, bool transparent, bool withGrid, out int width, out int height, out string problem, Camera through = null)
        {
            Color32[] pixels = Render(view, scale, transparent, withGrid, out width, out height, out problem, through);
            if (pixels == null) return false;
            var picture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                picture.SetPixels32(pixels);
                byte[] png = picture.EncodeToPNG();
                if (path.EndsWith(".svg", System.StringComparison.OrdinalIgnoreCase)) File.WriteAllText(path, Svg(png, width, height));
                else File.WriteAllBytes(path, png);
            }
            catch (IOException e)
            {
                problem = e.Message;
                return false;
            }
            finally
            {
                Object.DestroyImmediate(picture);
            }
            return true;
        }

        /// <summary>An SVG of that size holding a PNG: one image, at one unit a pixel.</summary>
        public static string Svg(byte[] png, int width, int height)
        {
            string data = "data:image/png;base64," + System.Convert.ToBase64String(png);
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                   $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">\n" +
                   $"  <image width=\"{width}\" height=\"{height}\" href=\"{data}\" xlink:href=\"{data}\"/>\n" +
                   "</svg>\n";
        }

        /// <summary>
        /// The picture itself: what a Scene view shows, <paramref name="scale"/> times as large each
        /// way, rows from the bottom up. With <paramref name="transparent"/>, each pixel's alpha is
        /// how much of it the detector covers and its colour is the detector's alone. Null, and
        /// why, if it could not be drawn.
        /// </summary>
        public static Color32[] Render(SceneView view, int scale, bool transparent, bool withGrid, out int width, out int height, out string problem, Camera through = null)
        {
            width = height = 0;
            problem = null;
            Camera seen = view != null ? view.camera : null;
            if (seen == null || seen.pixelWidth < 2 || seen.pixelHeight < 2)
            {
                problem = "There is no Scene view to take the picture of.";
                return null;
            }
            scale = Mathf.Max(1, scale);
            width = seen.pixelWidth * scale;
            height = seen.pixelHeight * scale;
            int most = Mathf.Min(SystemInfo.maxTextureSize, 16384);
            if (Mathf.Max(width, height) > most)
            {
                problem = $"A picture of {width} x {height} is more than this graphics card draws at once ({most} across). Choose a smaller size in ROOT > View > Picture.";
                return null;
            }
            // Twice the size and averaged, where that fits; else as the Scene view smooths its own.
            int fine = Mathf.Max(width, height) * 2 <= most && 4L * width * height <= MostDrawn ? 2 : 1;
            int drawnWidth = width * fine, drawnHeight = height * fine;

            var target = new RenderTexture(drawnWidth, drawnHeight, 24, RenderTextureFormat.ARGB32) { name = "RootView picture", antiAliasing = 1, hideFlags = HideFlags.HideAndDontSave };
            var holder = new GameObject("RootView picture camera") { hideFlags = HideFlags.HideAndDontSave };
            Camera camera = holder.AddComponent<Camera>();
            camera.CopyFrom(seen); // where the view's camera is, seeing what it sees
            camera.enabled = false;
            // A Scene view's camera to everything that asks: the stage, the cuts, the detector's cameras.
            camera.cameraType = CameraType.SceneView;
            camera.targetTexture = target;
            camera.rect = new Rect(0f, 0f, 1f, 1f);
            camera.aspect = (float)width / height;
            if (through != null)
            {
                // From a camera of the scene: its place and its lens, the view's size and way of drawing.
                holder.transform.SetPositionAndRotation(through.transform.position, through.transform.rotation);
                camera.orthographic = through.orthographic;
                camera.orthographicSize = through.orthographicSize;
                camera.fieldOfView = through.fieldOfView;
                camera.nearClipPlane = through.nearClipPlane;
                camera.farClipPlane = through.farClipPlane;
            }

            Color ground = Color.clear;
            float pictureScale = (float)drawnHeight / seen.pixelHeight;
            // Added last, so called last: after the stage has given every Scene view camera its background.
            System.Action<ScriptableRenderContext, Camera> before = (context, drawing) =>
            {
                if (drawing != camera) return;
                Shader.SetGlobalFloat(PictureScaleId, pictureScale);
                if (!transparent) return;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = ground;
            };
            // A camera tab's own cut is found by its view's camera: this one stands for it.
            System.Func<Camera, (int Axis, float Offset)?> ownCut = DetectorView.OwnCutFor;
            bool smoothing = EdgeSmoothing.On;
            Camera gridNotFor = DetectorGrid.NotFor;
            try
            {
                // (Through a camera of the scene it is found by where it stands, as that camera's own.)
                if (ownCut != null && through == null) DetectorView.OwnCutFor = asked => ownCut(asked == camera ? seen : asked);
                if (fine > 1) EdgeSmoothing.On = false;
                if (!withGrid) DetectorGrid.NotFor = camera;
                RenderPipelineManager.beginCameraRendering += before;

                Color32[] onBlack, onWhite = null;
                ground = new Color(0f, 0f, 0f, 0f);
                camera.Render();
                onBlack = Read(target);
                if (transparent)
                {
                    ground = new Color(1f, 1f, 1f, 0f);
                    camera.Render();
                    onWhite = Read(target);
                }
                return Matte(onBlack, onWhite, drawnWidth, drawnHeight, fine, QualitySettings.activeColorSpace == ColorSpace.Linear);
            }
            finally
            {
                RenderPipelineManager.beginCameraRendering -= before;
                Shader.SetGlobalFloat(PictureScaleId, 0f);
                DetectorGrid.NotFor = gridNotFor;
                EdgeSmoothing.On = smoothing;
                DetectorView.OwnCutFor = ownCut;
                camera.targetTexture = null;
                Object.DestroyImmediate(holder);
                target.Release();
                Object.DestroyImmediate(target);
                // The keywords and globals the picture's camera left are every view's: have them stated again.
                SceneView.RepaintAll();
            }
        }

        private static Color32[] Read(RenderTexture target)
        {
            RenderTexture was = RenderTexture.active;
            var read = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                return read.GetPixels32();
            }
            finally
            {
                RenderTexture.active = was;
                Object.DestroyImmediate(read);
            }
        }

        /// <summary>
        /// One picture from the same view drawn on black and on white (<paramref name="width"/> by
        /// <paramref name="height"/> each), made <paramref name="fine"/> times smaller each way by
        /// averaging. What differs between the two is background showing through: alpha is what
        /// does not, and the colour is the one on black with the black taken out. Without
        /// <paramref name="onWhite"/> the picture is solid: the first one, made smaller.
        /// <paramref name="linear"/>: the colours were blended as light (a linear-colour project),
        /// so that is how they are taken apart and averaged.
        /// </summary>
        public static Color32[] Matte(Color32[] onBlack, Color32[] onWhite, int width, int height, int fine, bool linear)
        {
            fine = Mathf.Max(1, fine);
            int w = width / fine, h = height / fine;
            var light = new float[256];
            for (int i = 0; i < 256; i++) light[i] = linear ? Mathf.GammaToLinearSpace(i / 255f) : i / 255f;
            const int Steps = 4096;
            var stored = new byte[Steps + 1];
            for (int i = 0; i <= Steps; i++)
            {
                float value = (float)i / Steps;
                stored[i] = (byte)Mathf.RoundToInt(255f * (linear ? Mathf.LinearToGammaSpace(value) : value));
            }
            var result = new Color32[w * h];
            float each = 1f / (fine * fine);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    // Summed as they are on black: colour times cover. Divided by the cover at the end.
                    float r = 0f, g = 0f, b = 0f, cover = 0f;
                    for (int sy = 0; sy < fine; sy++)
                    {
                        int row = (y * fine + sy) * width + x * fine;
                        for (int sx = 0; sx < fine; sx++)
                        {
                            Color32 dark = onBlack[row + sx];
                            float dr = light[dark.r], dg = light[dark.g], db = light[dark.b];
                            float covered = 1f;
                            if (onWhite != null)
                            {
                                Color32 pale = onWhite[row + sx];
                                covered = 1f - Mathf.Clamp01((light[pale.r] - dr + light[pale.g] - dg + light[pale.b] - db) / 3f);
                            }
                            r += dr;
                            g += dg;
                            b += db;
                            cover += covered;
                        }
                    }
                    byte alpha = (byte)Mathf.RoundToInt(255f * cover * each);
                    if (alpha == 0) continue; // nothing there: left clear
                    result[y * w + x] = new Color32(
                        stored[(int)(Mathf.Clamp01(r / cover) * Steps + 0.5f)],
                        stored[(int)(Mathf.Clamp01(g / cover) * Steps + 0.5f)],
                        stored[(int)(Mathf.Clamp01(b / cover) * Steps + 0.5f)],
                        alpha);
                }
            return result;
        }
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

    /// <summary>
    /// A camera at the left of a line in the Hierarchy, before its name: on the detector's, a click saves the Scene
    /// view's picture of it as an SVG, as the view shows it now; on a camera's, the picture is taken from
    /// that camera instead (the place to save it is asked).
    /// </summary>
    [InitializeOnLoad]
    internal static class PictureInHierarchy
    {
        private static GUIContent ofView, ofViewTip, ofCameraTip;
        private const float Column = 32f, Wide = 16f, Side = 13f;
        private static readonly Color ColumnDark = new Color32(49, 49, 49, 255), ColumnLight = new Color32(190, 190, 190, 255);
        private static GUIStyle flat;

        static PictureInHierarchy()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.hierarchyWindowItemOnGUI -= OnItem;
            EditorApplication.hierarchyWindowItemOnGUI += OnItem;
        }

        private static void OnItem(int id, Rect row)
        {
            if (DetectorRenderer.All.Count == 0) return; // no detector in the scene: nothing to take a picture of
            var line = EditorUtility.InstanceIDToObject(id) as GameObject;
            if (line == null) return;
            // The Hierarchy's left column (its eye and its hand) is two places wide and both are taken: a
            // third beside them, the column's own shade, on every object's line and on down below the last.
            // (A selected line keeps its own colour there, as it does under the eye and the hand.)
            if (Event.current.type == EventType.Repaint)
            {
                float from = Selection.Contains(id) ? row.yMax : row.y;
                EditorGUI.DrawRect(new Rect(Column, from, Wide, row.yMax + 4000f - from), EditorGUIUtility.isProSkin ? ColumnDark : ColumnLight);
            }
            Camera through = null;
            if (line.GetComponent<DetectorRenderer>() == null && !line.TryGetComponent(out through)) return;
            if (ofView == null)
            {
                Texture image = EditorGUIUtility.IconContent(EditorGUIUtility.isProSkin ? "d_FrameCapture" : "FrameCapture").image;
                ofView = new GUIContent(image, "Save a picture of the detector as an SVG, as the Scene view shows it now");
                ofViewTip = new GUIContent(string.Empty, ofView.tooltip);
                ofCameraTip = new GUIContent(string.Empty, "Save a picture of the detector as an SVG, seen from this camera");
                flat = new GUIStyle(GUIStyle.none) { alignment = TextAnchor.MiddleCenter };
            }
            // In that column on every line, however deep, before the arrows and the names. Small and faint as those are, bright under the pointer.
            var at = new Rect(Column + 0.5f * (Wide - Side), row.y + 0.5f * (row.height - Side), Side, Side);
            SceneView view = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView : ExtraViews.Main;
            // Shown on the line the pointer is over only, as the Hierarchy's eye is.
            Vector2 pointer = Event.current.mousePosition;
            if (pointer.y < row.y || pointer.y >= row.yMax || pointer.x < 0f || pointer.x > row.xMax) return;
            bool over = at.Contains(pointer);
            Color before = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, view == null ? 0.2f : over ? 1f : 0.45f);
            GUI.DrawTexture(at, ofView.image, ScaleMode.ScaleToFit);
            GUI.color = before;
            if (view != null)
                if (GUI.Button(at, through != null ? ofCameraTip : ofViewTip, flat))
                    EditorApplication.delayCall += () => PictureExport.SaveAs(view, "svg", through);
        }
    }
}
