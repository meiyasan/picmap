using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    // In a file of its own, named after it: Unity finds a ScriptableObject's script by the file's
    // name, and one it cannot find shows as an empty Inspector.
    /// <summary>
    /// One of a detector's views, as something the Inspector can show: the section, the camera's
    /// cut, or the exploded view, with all of its settings.
    ///
    /// The Scene view's overlay only switches views on and off; a click on a view's name there
    /// selects its panel, and the fine tuning is done here. A panel is a stand-in, not the detector:
    /// selecting the detector's own object would have Unity outline every one of its solids.
    /// </summary>
    public sealed class DetectorViewPanel : ScriptableObject
    {
        public DetectorView View;
        public ViewPanelKind Kind;

        private static string Title(ViewPanelKind kind)
        {
            switch (kind)
            {
                case ViewPanelKind.Section: return "Section";
                case ViewPanelKind.CameraCut: return "Camera cut";
                case ViewPanelKind.Exploded: return "Exploded view";
                case ViewPanelKind.Field: return "Magnetic field";
                case ViewPanelKind.Events: return "Physics";
                case ViewPanelKind.Plots: return "Plots";
                case ViewPanelKind.Outreach: return "Outreach display";
                case ViewPanelKind.Grid: return "Grid, cameras and background";
                default: return "Geometry";
            }
        }

        /// <summary>Shows a view's settings in the Inspector.</summary>
        public static DetectorViewPanel Show(DetectorView view, ViewPanelKind kind)
        {
            DetectorViewPanel panel = null;
            // One per kind, found again after a script reload instead of made anew.
            foreach (DetectorViewPanel existing in Resources.FindObjectsOfTypeAll<DetectorViewPanel>())
                if (existing != null && existing.Kind == kind) panel = existing;
            if (panel == null)
            {
                panel = CreateInstance<DetectorViewPanel>();
                panel.hideFlags = HideFlags.DontSave;
                panel.Kind = kind;
            }
            panel.name = Title(kind);
            panel.View = view;
            InspectorAccess.Show(panel);
            return panel;
        }
    }
}
