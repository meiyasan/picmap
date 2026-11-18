using System.Collections.Generic;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    // In a file of its own, named after it: Unity finds the script of a window kept across reloads
    // by the file's name, and cannot bring back one it does not find.
    /// <summary>
    /// A Scene view that is one of RootView's cameras: it remembers which (End, Side, Top, Far
    /// forward, Far backward) across script reloads and editor restarts, and takes that name as its
    /// title again — a plain Scene view comes back as "Scene" and forgets it.
    /// </summary>
    public sealed class DetectorCameraView : SceneView
    {
        [SerializeField] private string look;

        public string Look
        {
            get => look;
            set { look = value; Title(); }
        }

        public override void OnEnable()
        {
            base.OnEnable();
            Title();
        }

        private void Title()
        {
            if (!string.IsNullOrEmpty(look)) titleContent = new GUIContent(look, EditorGUIUtility.IconContent("SceneViewOrtho").image, "RootView camera: " + look);
        }
    }
}
