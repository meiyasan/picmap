using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RootView.Rendering
{
    /// <summary>
    /// A person, for scale.
    ///
    /// A detector drawn alone has no size: a 30 cm vertex tracker and a 7 m calorimeter fill the
    /// view equally. One human figure beside it settles that at a glance, which is why every
    /// detector drawing made for the public has one.
    ///
    /// The figure is generated, not imported: a few surfaces of revolution and capsules in the
    /// proportions of an adult, scaled to <see cref="height"/>. It stands with its feet at this
    /// object's position, facing along -z of this object.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [SelectionBase] // a click on its body selects the figure, not the mesh object inside it
    public sealed class ScaleFigure : MonoBehaviour
    {
        private const string GeneratedName = "Figure (generated)";

        [Tooltip("Height of the figure in metres.")]
        [SerializeField, Min(0.1f)] private float height = 1.75f;

        [SerializeField] private Color colour = new Color(0.93f, 0.93f, 0.90f, 1f);

        private GameObject generated;
        private Mesh mesh;
        private Material material;

        public float Height
        {
            get => height;
            set { height = Mathf.Max(0.1f, value); Rebuild(); }
        }

        private void OnEnable() => Rebuild();
        private void OnDisable() => Discard();

        private void OnValidate()
        {
            // Objects cannot be created or destroyed from OnValidate; only restyle what exists.
            if (generated != null) generated.transform.localScale = Vector3.one * height;
            if (material != null) material.color = colour;
        }

        private void Discard()
        {
            if (mesh != null) DestroyGenerated(mesh);
            if (material != null) DestroyGenerated(material);
            if (generated != null) DestroyGenerated(generated);
            mesh = null;
            material = null;
            generated = null;
            for (int i = transform.childCount - 1; i >= 0; i--)
                if (transform.GetChild(i).name == GeneratedName) DestroyGenerated(transform.GetChild(i).gameObject);
        }

        private static void DestroyGenerated(Object target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        public void Rebuild()
        {
            Discard();
            mesh = BuildFigure();
            // RootView's own: a figure behind a detector drawn as glass is not seen through it.
            Shader shader = Resources.Load<Shader>("RootView/Figure");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            material = new Material(shader) { name = "Scale figure", hideFlags = HideFlags.DontSave, color = colour };
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.1f);

            generated = new GameObject(GeneratedName) { hideFlags = HideFlags.DontSave };
            generated.transform.SetParent(transform, false);
            generated.transform.localScale = Vector3.one * height;
            generated.AddComponent<MeshFilter>().sharedMesh = mesh;
            var meshRenderer = generated.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
        }

        // ---- the figure, one unit tall, feet at the origin ---------------------------------------

        private static Mesh BuildFigure()
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();

            // Head: a sphere 13% of the height across.
            var head = new List<Vector2>();
            for (int i = 0; i <= 10; i++)
            {
                float a = Mathf.PI * i / 10f;
                head.Add(new Vector2(0.935f - 0.065f * Mathf.Cos(a), 0.065f * Mathf.Sin(a)));
            }
            Lathe(vertices, triangles, head, 0f, 1f, 0.92f);

            // Neck, shoulders, chest, waist, hips: (height, half-width). Flattened front to back.
            var torso = new List<Vector2>
            {
                new Vector2(0.470f, 0.000f), new Vector2(0.475f, 0.085f), new Vector2(0.520f, 0.098f),
                new Vector2(0.600f, 0.084f), new Vector2(0.720f, 0.104f), new Vector2(0.800f, 0.112f),
                new Vector2(0.822f, 0.090f), new Vector2(0.836f, 0.036f), new Vector2(0.875f, 0.032f),
                new Vector2(0.880f, 0.000f),
            };
            Lathe(vertices, triangles, torso, 0f, 1f, 0.58f);

            for (int side = -1; side <= 1; side += 2)
            {
                // Legs: hip to knee to ankle, then a foot pointing forward (-z).
                Limb(vertices, triangles, new Vector3(0.052f * side, 0.500f, 0f), new Vector3(0.056f * side, 0.270f, -0.004f), 0.048f, 0.036f);
                Limb(vertices, triangles, new Vector3(0.056f * side, 0.270f, -0.004f), new Vector3(0.058f * side, 0.035f, 0.004f), 0.036f, 0.024f);
                Limb(vertices, triangles, new Vector3(0.058f * side, 0.018f, 0.020f), new Vector3(0.060f * side, 0.014f, -0.075f), 0.022f, 0.016f);
                // Arms: shoulder to elbow to wrist, hanging slightly away from the body.
                Limb(vertices, triangles, new Vector3(0.128f * side, 0.795f, 0f), new Vector3(0.150f * side, 0.630f, 0.006f), 0.030f, 0.024f);
                Limb(vertices, triangles, new Vector3(0.150f * side, 0.630f, 0.006f), new Vector3(0.158f * side, 0.470f, -0.014f), 0.024f, 0.018f);
                Limb(vertices, triangles, new Vector3(0.158f * side, 0.470f, -0.014f), new Vector3(0.160f * side, 0.415f, -0.018f), 0.020f, 0.012f);
            }

            var figure = new Mesh { name = "Scale figure", hideFlags = HideFlags.DontSave };
            figure.SetVertices(vertices);
            figure.SetTriangles(triangles, 0);
            figure.RecalculateNormals();
            figure.RecalculateBounds();
            return figure;
        }

        /// <summary>A surface of revolution about the vertical through (centreX, 0): profile points are (height, radius).</summary>
        private static void Lathe(List<Vector3> vertices, List<int> triangles, List<Vector2> profile, float centreX, float widthScale, float depthScale)
        {
            const int around = 20;
            int first = vertices.Count;
            foreach (Vector2 point in profile)
                for (int s = 0; s < around; s++)
                {
                    float a = 2f * Mathf.PI * s / around;
                    vertices.Add(new Vector3(centreX + point.y * Mathf.Cos(a) * widthScale, point.x, point.y * Mathf.Sin(a) * depthScale));
                }
            for (int ring = 0; ring + 1 < profile.Count; ring++)
                for (int s = 0; s < around; s++)
                {
                    int a = first + ring * around + s, b = first + ring * around + (s + 1) % around;
                    int c = a + around, d = b + around;
                    // Clockwise seen from outside, which is Unity's front face.
                    triangles.Add(a); triangles.Add(c); triangles.Add(b);
                    triangles.Add(b); triangles.Add(c); triangles.Add(d);
                }
        }

        /// <summary>A tapered limb between two joints, rounded at both ends.</summary>
        private static void Limb(List<Vector3> vertices, List<int> triangles, Vector3 from, Vector3 to, float radiusFrom, float radiusTo)
        {
            const int around = 12, cap = 4;
            Vector3 axis = (to - from).normalized;
            Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 v = Vector3.Cross(axis, u);
            int first = vertices.Count;

            // Rings from the rounded start, along the shaft, to the rounded end.
            var rings = new List<(Vector3 centre, float radius)>();
            for (int i = cap; i >= 1; i--)
            {
                float a = 0.5f * Mathf.PI * i / cap;
                rings.Add((from - axis * (radiusFrom * Mathf.Sin(a)), radiusFrom * Mathf.Cos(a)));
            }
            rings.Add((from, radiusFrom));
            rings.Add((to, radiusTo));
            for (int i = 1; i <= cap; i++)
            {
                float a = 0.5f * Mathf.PI * i / cap;
                rings.Add((to + axis * (radiusTo * Mathf.Sin(a)), radiusTo * Mathf.Cos(a)));
            }

            foreach ((Vector3 centre, float radius) in rings)
                for (int s = 0; s < around; s++)
                {
                    float a = 2f * Mathf.PI * s / around;
                    vertices.Add(centre + (u * Mathf.Cos(a) + v * Mathf.Sin(a)) * radius);
                }
            for (int ring = 0; ring + 1 < rings.Count; ring++)
                for (int s = 0; s < around; s++)
                {
                    int a = first + ring * around + s, b = first + ring * around + (s + 1) % around;
                    int c = a + around, d = b + around;
                    triangles.Add(a); triangles.Add(b); triangles.Add(c);
                    triangles.Add(b); triangles.Add(d); triangles.Add(c);
                }
        }
    }
}
