using System.IO;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// What used to be the "RootView" (Sources) window: now the Detectors window, wherever a tab of it
    /// was docked — the same content (<see cref="GeometryWindow"/>) under the same name. Also holds the
    /// choice of the geometry file, which the Detectors window's Geometry tab shows at its top.
    /// </summary>
    public sealed class SourcesWindow : EditorWindow
    {
        private GeometryWindow hosted;

        /// <summary>The Detectors window, on its Geometry tab.</summary>
        public static void ShowWindow() => GeometryWindow.ShowWindow(GeometryWindow.GeometryTab);

        private void OnEnable() => titleContent = new GUIContent("Detectors", "The detector: its geometry, its fields, the maps scored on it.");

        private void OnDisable()
        {
            if (hosted != null) DestroyImmediate(hosted);
        }

        private void OnInspectorUpdate() => Repaint();

        private void OnGUI()
        {
            if (hosted == null)
            {
                hosted = CreateInstance<GeometryWindow>();
                hosted.hideFlags = HideFlags.HideAndDontSave;
            }
            hosted.DrawWindow(this);
        }

        // ---- the geometry file: chosen, opened, closed; recent ones --------------------------------

        /// <summary>The geometry file: which is shown, choosing another, opening and closing it.</summary>
        public static void GeometrySource(ref string geometryFile, ref int visLevel)
        {
            ToolchainSettings settings = ToolchainSettings.Load();
            DetectorRenderer shown = null;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null) { shown = renderer; break; }
            if (shown != null && shown.Bundle != null)
            {
                DetectorRenderer.Report report = shown.LastReport;
                EditorGUILayout.LabelField(new GUIContent($"{report.Triangles:N0} triangles · ROOT {shown.Bundle.RootVersion}",
                    $"Showing {Path.GetFileName(shown.Bundle.Source)}: {report.SolidsDrawn:N0} solids, {report.Triangles:N0} triangles at visibility level {report.VisLevel}; made with ROOT {shown.Bundle.RootVersion}"), EditorStyles.miniLabel);
                if (string.IsNullOrEmpty(geometryFile)) geometryFile = shown.Bundle.Source;
                if (visLevel < 0) visLevel = shown.VisLevel;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                geometryFile = EditorGUILayout.TextField(new GUIContent("File", "A GDML file, or a ROOT file holding a TGeoManager."), geometryFile);
                if (GUILayout.Button("Browse…", GUILayout.Width(70)))
                {
                    string start = !string.IsNullOrEmpty(geometryFile) && File.Exists(geometryFile) ? Path.GetDirectoryName(geometryFile) : string.Empty;
                    string picked = EditorUtility.OpenFilePanelWithFilters("Detector geometry", start,
                        new[] { "Detector geometry", "gdml,root,xml", "All files", "*" });
                    if (!string.IsNullOrEmpty(picked)) geometryFile = picked;
                    GUIUtility.ExitGUI();
                }
            }
            visLevel = EditorGUILayout.IntSlider(new GUIContent("Visibility level", "How many levels of the hierarchy are opened, as in ROOT's SetVisLevel."), Mathf.Max(visLevel, 1), 1, 8);

            bool exists = !string.IsNullOrEmpty(geometryFile) && File.Exists(geometryFile);
            bool compact = exists && Path.GetExtension(geometryFile).ToLowerInvariant() == ".xml";
            if (compact)
                EditorGUILayout.HelpBox("A DD4hep compact description (.xml) is not read: ROOT cannot open it without DD4hep. Convert it with DD4hep's own tools (geoConverter, or your experiment's container) and open the TGeo (.root) or GDML export of it.", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!exists || compact || !Toolchain.BridgeIsBuilt))
                    if (GUILayout.Button(shown != null ? "Open in place of it" : "Open", GUILayout.ExpandWidth(false)))
                    {
                        DetectorImport.OpenWithProgress(geometryFile, visLevel);
                        GUIUtility.ExitGUI();
                    }
                using (new EditorGUI.DisabledScope(shown == null))
                    if (GUILayout.Button("Close", GUILayout.Width(70)))
                    {
                        DetectorImport.Close();
                        GUIUtility.ExitGUI();
                    }
            }
            if (!Toolchain.BridgeIsBuilt)
                EditorGUILayout.HelpBox("The bridge to ROOT has not been built: ROOT > Toolchain > Build Bridge.", MessageType.Warning);
            else if (!string.IsNullOrEmpty(geometryFile) && !exists)
                EditorGUILayout.HelpBox("There is no file at that path.", MessageType.Warning);
            if (settings.RecentGeometry.Count > 0)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("Recent", EditorStyles.miniBoldLabel, GUILayout.Width(48));
                    foreach (string recent in settings.RecentGeometry)
                        using (new EditorGUI.DisabledScope(!File.Exists(recent)))
                            if (GUILayout.Button(new GUIContent(Path.GetFileName(recent), recent), EditorStyles.miniButton, GUILayout.ExpandWidth(false))) geometryFile = recent;
                }
        }
    }
}
