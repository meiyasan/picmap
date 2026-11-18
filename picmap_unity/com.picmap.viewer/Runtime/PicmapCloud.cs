using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Picmap
{
    /// <summary>
    /// Draws the items: one camera-facing square each, as a dot or as the item's own
    /// picture (a tile of an atlas). The camera never turns; the cloud is rotated here,
    /// on the CPU, so the squares always face it and no custom shader is needed.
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

        static Shader FindShader()
        {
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
            const int S = 32;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, true);
            Color32[] px = new Color32[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float d = Mathf.Sqrt((x - 15.5f) * (x - 15.5f) + (y - 15.5f) * (y - 15.5f)) / 15.5f;
                    px[y * S + x] = new Color32(255, 255, 255, (byte)(255 * Mathf.Clamp01((1f - d) * 4f)));
                }
            t.SetPixels32(px);
            t.Apply(true);
            t.wrapMode = TextureWrapMode.Clamp;
            return t;
        }

        public void Build(Transform parent, int n, PicAtlas[] atlases, Texture2D[] textures)
        {
            Clear();
            root = new GameObject("PicmapCloud");
            root.transform.SetParent(parent, false);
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
                c.mesh.indexFormat = IndexFormat.UInt32;
                c.mesh.MarkDynamic();
                c.mesh.vertices = c.verts;
                c.mesh.uv = c.uvDot;
                c.mesh.colors32 = c.cols;
                c.mesh.triangles = tri;
                c.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
                c.dots = new Material(shader);
                c.dots.mainTexture = dot;
                if (HasPictures)
                {
                    c.pictures = new Material(shader);
                    c.pictures.mainTexture = textures[k];
                }
                GameObject go = new GameObject("chunk " + k);
                go.transform.SetParent(root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = c.mesh;
                c.renderer = go.AddComponent<MeshRenderer>();
                c.renderer.sharedMaterial = c.dots;
                c.renderer.shadowCastingMode = ShadowCastingMode.Off;
                c.renderer.receiveShadows = false;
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

        /// <summary>pos: the items in the map's own space; rot turns the cloud; half: half a square's
        /// side in world units; scale: per item (0 hides it).</summary>
        public void Draw(Vector3[] pos, Quaternion rot, float half, Color32[] color, float[] scale)
        {
            foreach (Chunk c in chunks)
            {
                for (int i = 0; i < c.count; i++)
                {
                    int k = c.first + i, v = 4 * i;
                    Vector3 p = rot * pos[k];
                    float s = half * scale[k];
                    c.verts[v] = new Vector3(p.x - s, p.y - s, p.z);
                    c.verts[v + 1] = new Vector3(p.x + s, p.y - s, p.z);
                    c.verts[v + 2] = new Vector3(p.x + s, p.y + s, p.z);
                    c.verts[v + 3] = new Vector3(p.x - s, p.y + s, p.z);
                    Color32 col = color[k];
                    c.cols[v] = col; c.cols[v + 1] = col; c.cols[v + 2] = col; c.cols[v + 3] = col;
                }
                c.mesh.vertices = c.verts;
                c.mesh.colors32 = c.cols;
            }
        }

        public void Clear()
        {
            foreach (Chunk c in chunks)
            {
                Object.Destroy(c.mesh);
                Object.Destroy(c.dots);
                if (c.pictures != null) Object.Destroy(c.pictures);
            }
            chunks.Clear();
            if (dot != null) Object.Destroy(dot);
            if (root != null) Object.Destroy(root);
            root = null;
            HasPictures = false;
        }
    }
}
