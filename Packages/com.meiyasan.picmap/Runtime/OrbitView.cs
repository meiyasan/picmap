// Generated from Forge Toolkit 0.5.0 (Runtime/OrbitView.cs): do not edit.
// This plugin's own copy, so it needs no toolkit. Change the toolkit's file, then decouple again.
// OrbitView.cs
//
// The orbit every Forge camera shares, as numbers alone: two angles and a distance round a point, and what a drag
// and the wheel do to them. OrbitCamera moves a camera by it; a view that turns its content instead of its camera
// (a map of points drawn by a fixed camera) turns the content by ModelRotation, and looks the same.
//
//   Turn    a drag: sideways turns round the vertical, up and down tilts, held within the limit (never over the top)
//   Zoom    the wheel: closer or back by a share of the distance a notch
//
// Nothing here reads the mouse or touches an object: it has no dependency, so a plugin can carry its own copy.

using UnityEngine;

namespace Picmap
{
    public static class OrbitView
    {
        /// <summary>Degrees per pixel dragged, and the share of the distance per wheel notch, when a view names none.</summary>
        public const float TurnSpeed = 0.25f, ZoomSpeed = 0.1f, PitchLimit = 85f;

        /// <summary>The angles after a drag of so many pixels (x right, y up): yaw round the vertical, pitch up and
        /// down (positive looks down), held within the limit.</summary>
        public static void Turn(ref float yaw, ref float pitch, Vector2 pixels, float turnSpeed = TurnSpeed, float pitchLimit = PitchLimit)
        {
            yaw += pixels.x * turnSpeed;
            pitch = Mathf.Clamp(pitch - pixels.y * turnSpeed, -pitchLimit, pitchLimit);
        }

        /// <summary>The camera's rotation at these angles: yaw round the world's vertical, then pitch about its own
        /// horizontal, so the horizon stays level.</summary>
        public static Quaternion Rotation(float yaw, float pitch) { return Quaternion.Euler(pitch, yaw, 0f); }

        /// <summary>Where the camera stands, looking at the pivot from so far.</summary>
        public static Vector3 Position(Vector3 pivot, float yaw, float pitch, float distance) { return pivot - Rotation(yaw, pitch) * Vector3.forward * distance; }

        /// <summary>The rotation to give the content when the camera stays still, to show what a camera orbiting at
        /// these angles would: the camera's rotation undone (the content turns round its own vertical first, then
        /// tilts about the screen's horizontal).</summary>
        public static Quaternion ModelRotation(float yaw, float pitch) { return Quaternion.Inverse(Rotation(yaw, pitch)); }

        /// <summary>The distance after so many wheel notches (positive: closer), within its limits.</summary>
        public static float Zoom(float distance, float notches, float nearest = 0.01f, float farthest = float.MaxValue, float zoomSpeed = ZoomSpeed)
        {
            return Mathf.Clamp(distance * Mathf.Pow(1f - zoomSpeed, notches), Mathf.Max(0.0001f, nearest), Mathf.Max(nearest, farthest));
        }
    }
}
