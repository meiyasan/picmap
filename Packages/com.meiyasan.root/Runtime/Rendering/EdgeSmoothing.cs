using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// Anti-aliasing for the Scene view: FXAA on the finished picture, after each Scene view camera
    /// has rendered (Hidden/RootView/EdgeSmoothing). URP turns anti-aliasing off for that camera
    /// whatever is asked, and multisampling breaks the cut faces (their images are single-sample:
    /// measured, a striped cut face on the beam pipe), so it is done here, on colours alone.
    /// Handles, gizmos and names are drawn afterwards and stay sharp. Cameras of any other kind —
    /// the tests', the captures that compare with ROOT — are left exactly as rendered.
    /// </summary>
    public static class EdgeSmoothing
    {
        /// <summary>Whether Scene view pictures are smoothed. The editor keeps the choice.</summary>
        public static bool On = true;

        /// <summary>How many pictures were smoothed: for checking.</summary>
        public static int Smoothed { get; private set; }

        private static Material material;
        private static bool listening;
        private static readonly int SourceId = Shader.PropertyToID("_RVSmoothSource");

        public static void Listen()
        {
            if (listening) return;
            listening = true;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
        }

        private static void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!On || camera.cameraType != CameraType.SceneView) return;
            Smooth(context, camera);
        }

        /// <summary>Smooths what a camera has just rendered into its target texture. Public so that a capture can be smoothed as the Scene view is.</summary>
        public static void Smooth(ScriptableRenderContext context, Camera camera)
        {
            RenderTexture target = camera.targetTexture;
            if (target == null || target.antiAliasing > 1) return;
            if (material == null)
            {
                Shader shader = Resources.Load<Shader>("RootView/EdgeSmoothing");
                if (shader == null) return;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, name = "RootView edge smoothing" };
            }
            var commands = new CommandBuffer { name = "RootView edge smoothing" };
            commands.GetTemporaryRT(SourceId, target.width, target.height, 0, FilterMode.Bilinear, target.format);
            commands.Blit(target, SourceId);
            commands.Blit(SourceId, target, material);
            commands.ReleaseTemporaryRT(SourceId);
            context.ExecuteCommandBuffer(commands);
            context.Submit();
            commands.Release();
            Smoothed++;
        }
    }
}
