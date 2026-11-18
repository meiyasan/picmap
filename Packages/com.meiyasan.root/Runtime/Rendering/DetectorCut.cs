using System.Collections.Generic;
using UnityEngine;

namespace RootView.Rendering
{
    public enum CutShape
    {
        /// <summary>Everything within a radius of the object is removed.</summary>
        Sphere = 0,
        /// <summary>A box turned as the object is: half as wide, high and deep as the radius times its proportions.</summary>
        Box = 1,
        /// <summary>A cylinder along the object's own up: the radius across (times the proportions' x and z), times y in half-height.</summary>
        Cylinder = 2,
    }

    /// <summary>
    /// A cut carried by an object: put this on anything in the scene and the detector is opened
    /// around it, wherever it is moved. What is inside the shape is removed, and the solids the
    /// shape passes through show their cross-sections on its surface.
    ///
    /// It is the object that is the cut — not the camera and not the detector — so the same opening
    /// is seen from every viewpoint, and moving it is moving the object.
    ///
    /// At most <see cref="Limit"/> cuts act at once (each needs a channel in the images cut faces
    /// are decided from); the first enabled ones do, and <see cref="IsActing"/> says which.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class DetectorCut : MonoBehaviour
    {
        public const int Limit = 2;

        private static readonly List<DetectorCut> active = new List<DetectorCut>();

        /// <summary>Every enabled cut, in the order they were enabled.</summary>
        public static IReadOnlyList<DetectorCut> All => active;

        /// <summary>Raised when a cut starts or stops acting, so that what draws the detector can follow.</summary>
        public static event System.Action Changed;

        [SerializeField] private CutShape shape = CutShape.Sphere;

        [Tooltip("Size, in metres: the sphere's radius; for a box or a cylinder, what the proportions below are multiplied by.")]
        [SerializeField, Min(0f)] private float radius = 1f;

        [Tooltip("A box's half width, height and depth, or a cylinder's radius (x, z) and half height (y), as multiples of the size. A sphere has none.")]
        [SerializeField] private Vector3 proportions = Vector3.one;

        [Tooltip("Where the shape's centre is, in the object's own frame. Zero is the object's origin; a figure's origin is at its feet, so its cut is centred higher.")]
        [SerializeField] private Vector3 centre;

        public CutShape Shape { get => shape; set => shape = value; }
        /// <summary>A box's or cylinder's half extents as multiples of <see cref="Radius"/>; never less than a hundredth.</summary>
        public Vector3 Proportions
        {
            get => new Vector3(Mathf.Max(0.01f, proportions.x), Mathf.Max(0.01f, proportions.y), Mathf.Max(0.01f, proportions.z));
            set => proportions = value;
        }
        /// <summary>The half extents of a box or cylinder, world units.</summary>
        public Vector3 HalfExtents => Proportions * radius;
        /// <summary>The shape as the shaders are told it: 0 sphere, 1 box, 2 cylinder.</summary>
        public float ShapeCode => (float)(int)shape;
        /// <summary>World to the shape's own frame, in which a box is the cube from −1 to 1 and a cylinder has radius 1 and runs from y = −1 to 1.</summary>
        public Matrix4x4 ToLocal => radius > 0f ? Matrix4x4.TRS(WorldCentre, transform.rotation, HalfExtents).inverse : Matrix4x4.identity;

        /// <summary>True if a point of the world is inside the shape.</summary>
        public bool Contains(Vector3 world)
        {
            if (radius <= 0f) return false;
            if (shape == CutShape.Sphere) return (world - WorldCentre).sqrMagnitude < radius * radius;
            Vector3 p = ToLocal.MultiplyPoint3x4(world);
            if (shape == CutShape.Box) return Mathf.Abs(p.x) < 1f && Mathf.Abs(p.y) < 1f && Mathf.Abs(p.z) < 1f;
            return p.x * p.x + p.z * p.z < 1f && Mathf.Abs(p.y) < 1f;
        }
        public float Radius { get => radius; set => radius = Mathf.Max(0f, value); }
        public Vector3 Centre { get => centre; set => centre = value; }
        /// <summary>The shape's centre in world space.</summary>
        public Vector3 WorldCentre => transform.TransformPoint(centre);

        /// <summary>True if this cut is among those that act; false if there are too many before it.</summary>
        public bool IsActing => active.IndexOf(this) is int index && index >= 0 && index < Limit;

        /// <summary>The cut as the shaders are told it: centre in world space and radius in world units.</summary>
        public Vector4 Sphere
        {
            get
            {
                Vector3 at = WorldCentre;
                return new Vector4(at.x, at.y, at.z, radius);
            }
        }

        private void OnEnable()
        {
            if (!active.Contains(this)) active.Add(this);
            Changed?.Invoke();
        }

        private void OnDisable()
        {
            active.Remove(this);
            Changed?.Invoke();
        }

        // The cut itself is an absence, so the object shows where it is: its shape in wire, which can
        // be clicked to select the object and then moved with the ordinary tools.
        private void OnDrawGizmos()
        {
            if (!enabled) return; // a cut that is switched off removes nothing, and shows nothing
            Gizmos.color = IsActing ? new Color(1f, 0.85f, 0.2f, 0.9f) : new Color(0.6f, 0.6f, 0.6f, 0.6f);
            if (shape == CutShape.Sphere) Gizmos.DrawWireSphere(WorldCentre, radius);
            else
            {
                // In the shape's own frame: the cube from -1 to 1, or the unit cylinder as two rings and four lines.
                Matrix4x4 was = Gizmos.matrix;
                Gizmos.matrix = Matrix4x4.TRS(WorldCentre, transform.rotation, HalfExtents);
                if (shape == CutShape.Box) Gizmos.DrawWireCube(Vector3.zero, 2f * Vector3.one);
                else
                {
                    const int sides = 32;
                    for (int k = 0; k < sides; k++)
                    {
                        float a = 2f * Mathf.PI * k / sides, b = 2f * Mathf.PI * (k + 1) / sides;
                        var from = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                        var to = new Vector3(Mathf.Cos(b), 0f, Mathf.Sin(b));
                        Gizmos.DrawLine(from + Vector3.up, to + Vector3.up);
                        Gizmos.DrawLine(from - Vector3.up, to - Vector3.up);
                        if (k % (sides / 4) == 0) Gizmos.DrawLine(from - Vector3.up, from + Vector3.up);
                    }
                }
                Gizmos.matrix = was;
            }
            Gizmos.DrawSphere(WorldCentre, Mathf.Max(0.02f, 0.03f * radius));
        }
    }
}
