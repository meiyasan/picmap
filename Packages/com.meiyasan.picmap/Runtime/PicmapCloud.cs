using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Picmap
{
    /// <summary>
    /// Draws the items: one camera-facing square each, as a dot or as the item's own
    /// picture (a tile of an atlas). The cloud is rotated here, on the CPU, and the squares
    /// are laid along the right and up of the camera looking at them, so no custom shader
    /// is needed. Everything it makes is hidden and never saved with the scene.
    /// </summary>
    public class PicmapCloud
    {
        class Chunk
        {
            public int first, count;
            public Mesh mesh;
            public MeshRenderer renderer;
            public Material dots, pictures;
            public Vector3[] verts;
            public Color32[] cols;
            public Vector2[] uvDot, uvTile;
        }

        readonly List<Chunk> chunks = new List<Chunk>();
        GameObject root;
        Texture2D dot;
        bool showPictures;

        public bool HasPictures { get; private set; }

        /// <summary>Every item's colour is faded by this (1: opaque).</summary>
        public float Opacity = 1f;
        GameObject backdrop;
        Material backdropMat;
        Texture2D black;

        /// <summary>glow: light adds up where items pile up, so density reads as brightness.
        /// lighten: of two overlapping pictures the brighter pixel shows (pictures on a black ground).</summary>
        public void Style(bool glow, bool lighten)
        {
            foreach (Chunk c in chunks)
            {
                Blend(c.dots, glow ? 1 : 0);
                if (c.pictures != null) Blend(c.pictures, lighten ? 2 : glow ? 1 : 0);
            }
        }

        /// <summary>Each colour of the pictures multiplied by its gain (the dots are left as they are).</summary>
        public void Gain(Vector3 gain)
        {
            foreach (Chunk c in chunks)
                if (c.pictures != null && c.pictures.HasProperty("_Gain")) c.pictures.SetVector("_Gain", new Vector4(gain.x, gain.y, gain.z, 1f));
        }

        static void Blend(Material m, int kind)
        {
            if (m == null || !m.HasProperty("_Src")) return;
            m.SetFloat("_Src", (float)BlendMode.SrcAlpha);
            m.SetFloat("_Dst", (float)(kind == 0 ? BlendMode.OneMinusSrcAlpha : BlendMode.One));
            m.SetFloat("_Op", (float)(kind == 2 ? BlendOp.Max : BlendOp.Add));
        }

        /// <summary>A black ground behind the map, for the views that have their own (a Scene view's sky).</summary>
        public void Backdrop(bool on)
        {
            if (root == null) return;
            if (backdrop == null && on)
            {
                Shader s = Resources.Load<Shader>("PicmapPoints");
                Mesh sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
                if (s == null || sphere == null) return;
                black = new Texture2D(1, 1); black.SetPixel(0, 0, Color.black); black.Apply();
                black.hideFlags = HideFlags.HideAndDontSave;
                backdropMat = new Material(s);
                backdropMat.hideFlags = HideFlags.HideAndDontSave;
                backdropMat.mainTexture = black;
                backdropMat.SetFloat("_Src", (float)BlendMode.One);
                backdropMat.SetFloat("_Dst", (float)BlendMode.Zero);
                backdropMat.SetFloat("_Cull", (float)CullMode.Front);        // seen from inside and through its near side
                backdropMat.SetFloat("_ZWrite", 1f);                         // so a sky, drawn where nothing is, stays out
                backdropMat.renderQueue = 2400;
                backdrop = new GameObject("PicmapBackdrop");
                backdrop.hideFlags = HideFlags.HideAndDontSave;
                backdrop.transform.SetParent(root.transform, false);
                backdrop.transform.localScale = Vector3.one * 14f;
                backdrop.AddComponent<MeshFilter>().sharedMesh = sphere;
                MeshRenderer r = backdrop.AddComponent<MeshRenderer>();
                r.sharedMaterial = backdropMat;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                NoOutline(r);
            }
            if (backdrop != null) backdrop.SetActive(on);
        }

        static Shader FindShader()
        {
            Shader own = Resources.Load<Shader>("PicmapPoints");
            if (own != null && own.isSupported) return own;
            string[] names = { "Sprites/Default", "UI/Default", "Unlit/Transparent" };
            foreach (string n in names)
            {
                Shader s = Shader.Find(n);
                if (s != null) return s;
            }
            return null;
        }

        static Texture2D Dot()
        {
            const int S = 64;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, true);
            Color32[] px = new Color32[S * S];
            float c = S / 2f - 0.5f;
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
                    px[y * S + x] = new Color32(255, 255, 255, (byte)(255 * Mathf.Clamp01((1f - d) * 12f)));   // a disc with a 2-3 texel edge
                }
            t.SetPixels32(px);
            t.Apply(true);
            t.wrapMode = TextureWrapMode.Clamp;
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        public void Build(Transform parent, int n, PicAtlas[] atlases, Texture2D[] textures)
        {
            Clear();
            root = new GameObject("PicmapCloud");
            root.hideFlags = HideFlags.HideAndDontSave;
            root.transform.SetParent(parent, false);
            root.layer = parent.gameObject.layer;
            Shader shader = FindShader();
            dot = Dot();
            HasPictures = atlases != null && atlases.Length > 0 && textures != null && textures.Length == atlases.Length;
            int parts = HasPictures ? atlases.Length : 1;
            for (int k = 0; k < parts; k++)
            {
                Chunk c = new Chunk();
                c.first = HasPictures ? atlases[k].first : 0;
                c.count = HasPictures ? atlases[k].count : n;
                c.verts = new Vector3[4 * c.count];
                c.cols = new Color32[4 * c.count];
                c.uvDot = new Vector2[4 * c.count];
                c.uvTile = new Vector2[4 * c.count];
                int[] tri = new int[6 * c.count];
                for (int i = 0; i < c.count; i++)
                {
                    int v = 4 * i;
                    c.uvDot[v] = new Vector2(0, 0); c.uvDot[v + 1] = new Vector2(1, 0);
                    c.uvDot[v + 2] = new Vector2(1, 1); c.uvDot[v + 3] = new Vector2(0, 1);
                    if (HasPictures)
                    {
                        Rect r = TileUV(atlases[k], textures[k], i);
                        c.uvTile[v] = new Vector2(r.xMin, r.yMin); c.uvTile[v + 1] = new Vector2(r.xMax, r.yMin);
                        c.uvTile[v + 2] = new Vector2(r.xMax, r.yMax); c.uvTile[v + 3] = new Vector2(r.xMin, r.yMax);
                    }
                    int t = 6 * i;
                    tri[t] = v; tri[t + 1] = v + 2; tri[t + 2] = v + 1; tri[t + 3] = v; tri[t + 4] = v + 3; tri[t + 5] = v + 2;
                }
                c.mesh = new Mesh();
                c.mesh.hideFlags = HideFlags.HideAndDontSave;
                c.mesh.indexFormat = IndexFormat.UInt32;
                c.mesh.MarkDynamic();
                c.mesh.vertices = c.verts;
                c.mesh.uv = c.uvDot;
                c.mesh.colors32 = c.cols;
                c.mesh.triangles = tri;
                c.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
                c.dots = new Material(shader);
                c.dots.hideFlags = HideFlags.HideAndDontSave;
                c.dots.mainTexture = dot;
                if (HasPictures)
                {
                    c.pictures = new Material(shader);
                    c.pictures.hideFlags = HideFlags.HideAndDontSave;
                    c.pictures.mainTexture = textures[k];
                }
                GameObject go = new GameObject("chunk " + k);
                go.hideFlags = HideFlags.HideAndDontSave;
                go.transform.SetParent(root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = c.mesh;
                c.renderer = go.AddComponent<MeshRenderer>();
                c.renderer.sharedMaterial = c.dots;
                c.renderer.shadowCastingMode = ShadowCastingMode.Off;
                c.renderer.receiveShadows = false;
                NoOutline(c.renderer);
                chunks.Add(c);
            }
            showPictures = false;
        }

        /// <summary>Where item i (counted inside its atlas) sits in the atlas texture.</summary>
        public static Rect TileUV(PicAtlas a, Texture2D tex, int i)
        {
            int row = i / a.columns, col = i % a.columns;
            float w = (float)a.tile / tex.width, h = (float)a.tile / tex.height;
            return new Rect(col * w, 1f - (row + 1) * h, w, h);
        }

        public void Pictures(bool on)
        {
            on = on && HasPictures;
            if (on == showPictures) return;
            showPictures = on;
            foreach (Chunk c in chunks)
            {
                c.mesh.uv = on ? c.uvTile : c.uvDot;
                c.renderer.sharedMaterial = on ? c.pictures : c.dots;
            }
        }

        /// <summary>pos: the items in the map's own space; rot turns the cloud; right, up: the camera's,
        /// in the cloud's space; half: half a square's side; scale: per item (0 hides it).
        /// A perspective camera at `eye` (in the cloud's space) with `perUnit` > 0 sizes each square by its
        /// distance, so every item is as many pixels across whatever its depth.</summary>
        public void Draw(Vector3[] pos, Quaternion rot, Vector3 right, Vector3 up, float half, Color32[] color, float[] scale,
                         Vector3 eye = default(Vector3), float perUnit = 0f)
        {
            foreach (Chunk c in chunks)
            {
                for (int i = 0; i < c.count; i++)
                {
                    int k = c.first + i, v = 4 * i;
                    Vector3 p = rot * pos[k];
                    float s = (perUnit > 0f ? perUnit * Vector3.Distance(p, eye) : half) * scale[k];
                    Vector3 a = (right + up) * s, b = (right - up) * s;
                    c.verts[v] = p - a;
                    c.verts[v + 1] = p + b;
                    c.verts[v + 2] = p + a;
                    c.verts[v + 3] = p - b;
                    Color32 col = Shown(color[k]);
                    if (Opacity < 1f) col.a = (byte)(col.a * Opacity);
                    c.cols[v] = col; c.cols[v + 1] = col; c.cols[v + 2] = col; c.cols[v + 3] = col;
                }
                c.mesh.vertices = c.verts;
                c.mesh.colors32 = c.cols;
            }
        }

        /// <summary>Selecting the viewer's object must not draw the editor's selection outline around every item.</summary>
        public static void NoOutline(Renderer r)
        {
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetSelectedRenderState(r, UnityEditor.EditorSelectedRenderState.Hidden);
#endif
        }

        static byte[] toLinear;

        /// <summary>A colour as the eye should see it, for a mesh: in a linear-colour project a mesh's colours
        /// are taken as linear values, so they are converted first; else they come out pale.</summary>
        public static Color32 Shown(Color32 c)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear) return c;
            if (toLinear == null)
            {
                toLinear = new byte[256];
                for (int v = 0; v < 256; v++) toLinear[v] = (byte)Mathf.RoundToInt(255f * Mathf.GammaToLinearSpace(v / 255f));
            }
            return new Color32(toLinear[c.r], toLinear[c.g], toLinear[c.b], c.a);
        }

        public Transform Root
        {
            get { return root != null ? root.transform : null; }
        }

        /// <summary>Destroys now when not playing: nothing is left behind in the edited scene.</summary>
        public static void Kill(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }

        public void Clear()
        {
            foreach (Chunk c in chunks)
            {
                Kill(c.mesh);
                Kill(c.dots);
                Kill(c.pictures);
            }
            chunks.Clear();
            Kill(dot);
            Kill(backdropMat);
            Kill(black);
            Kill(root);
            backdrop = null; backdropMat = null; black = null;
            dot = null;
            root = null;
            HasPictures = false;
        }
    }
}
