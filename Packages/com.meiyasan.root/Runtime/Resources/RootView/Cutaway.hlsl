// Cutting the detector open so its inside can be seen, with every cut solid shown as solid.
//
// Three kinds of cut, which can all be on together:
//   - the section: a wedge removed about an axis, or everything on one side of a plane across an
//     axis. Worked out in the DETECTOR's frame (right-handed, centimetres), reached through
//     _RVWorldToDetector, because azimuth turns the other way round in Unity's mirrored frame;
//   - the camera's cut: everything nearer the eye than a plane across the view;
//   - cut objects: a sphere, a box or a cylinder carried by an object in the scene, which removes
//     what is inside it. (All convex: a ray comes out of one at most once, which is what the
//     counting of cut faces below relies on.)
//
// Included by every pass that writes depth, so what is cut away never hides anything behind it.
#ifndef ROOTVIEW_CUTAWAY_INCLUDED
#define ROOTVIEW_CUTAWAY_INCLUDED

float4x4 _RVWorldToDetector; // world position -> detector frame, cm
float4 _RVSection;           // x: 1 while a wedge is cut   y: axis (0 x, 1 y, 2 z)
                             // z: azimuth of the wedge's middle, radians   w: half its opening, radians
                             // x: 2 while a plane across an axis cuts   y: that axis
                             // z: where the plane is along it, cm   w: +1 removes what lies beyond it, -1 what lies before
float4 _RVSectionOrigin;     // xyz: the point of the detector (its frame, cm) the wedge's axis passes through
float4 _RVCameraCut;         // x: 1 while the camera's cut is on   y: its distance in front of the eye, world units
#define RV_SPHERES 2
float4 _RVSpheres[RV_SPHERES]; // cut objects: xyz centre in world space, w radius in world units (0: none)
float4 _RVCutShapes[RV_SPHERES];     // x: 0 a sphere (the line above says all), 1 a box, 2 a cylinder along its own y
float4x4 _RVCutToLocal[RV_SPHERES];  // for a box or a cylinder: world -> its own frame, in which it is the unit shape
                                     // (the cube from -1 to 1; the cylinder of radius 1 from y = -1 to 1)
float4 _RVCameraPosition;    // the eye, world space
float4 _RVCameraForward;     // xyz: where it looks; w: 1 if orthographic
float _RVProbe;              // 1 while the picture is being measured, not looked at

#define RV_NOWHERE 1e30

// The two coordinates that turn about the axis, ordered so that u x v points along it.
float2 RVAround(float3 p)
{
    return _RVSection.y < 0.5 ? p.yz : (_RVSection.y < 1.5 ? p.zx : p.xy);
}

// The reverse, with nothing along the axis.
float3 RVFromAround(float2 uv)
{
    return _RVSection.y < 0.5 ? float3(0, uv.x, uv.y) : (_RVSection.y < 1.5 ? float3(uv.y, 0, uv.x) : float3(uv.x, uv.y, 0));
}

// The coordinate along the axis.
float RVAlong(float3 p)
{
    return _RVSection.y < 0.5 ? p.x : (_RVSection.y < 1.5 ? p.y : p.z);
}

float3 RVAxis()
{
    return _RVSection.y < 0.5 ? float3(1, 0, 0) : (_RVSection.y < 1.5 ? float3(0, 1, 0) : float3(0, 0, 1));
}

// True where the section has removed the detector: inside the wedge (any opening from 0 to 360
// degrees), or on the removed side of the plane.
bool RVInWedge(float3 positionWS)
{
    if (_RVSection.x < 0.5) return false;
    float3 p = mul(_RVWorldToDetector, float4(positionWS, 1)).xyz;
    if (_RVSection.x > 1.5) return (RVAlong(p) - _RVSection.z) * _RVSection.w > 0;
    float2 uv = RVAround(p - _RVSectionOrigin.xyz);
    float d = atan2(uv.y, uv.x) - _RVSection.z;
    d -= 6.28318530718 * floor((d + 3.14159265359) / 6.28318530718); // into (-pi, pi]
    return abs(d) < _RVSection.w;
}

bool RVInCameraCut(float3 positionWS)
{
    return _RVCameraCut.x > 0.5 && dot(positionWS - _RVCameraPosition.xyz, _RVCameraForward.xyz) < _RVCameraCut.y;
}

bool RVInSphere(float3 positionWS, int index)
{
    float4 sphere = _RVSpheres[index];
    if (sphere.w <= 0) return false;
    float shape = _RVCutShapes[index].x;
    if (shape > 0.5)
    {
        float3 p = mul(_RVCutToLocal[index], float4(positionWS, 1)).xyz;
        if (shape < 1.5) return all(abs(p) < 1);
        return dot(p.xz, p.xz) < 1 && abs(p.y) < 1;
    }
    float3 offset = positionWS - sphere.xyz;
    return dot(offset, offset) < sphere.w * sphere.w;
}

// The side of a box or a cylinder at a point of its surface, as a direction pointing back into it
// (a cut face is seen from inside what was removed), in world space.
float3 RVShapeInwardNormal(float3 positionWS, int index)
{
    float3 p = mul(_RVCutToLocal[index], float4(positionWS, 1)).xyz;
    float3 n;
    if (_RVCutShapes[index].x < 1.5)
    {
        float3 a = abs(p);
        n = a.x >= a.y && a.x >= a.z ? float3(-sign(p.x), 0, 0) : (a.y >= a.z ? float3(0, -sign(p.y), 0) : float3(0, 0, -sign(p.z)));
    }
    else
    {
        float r = length(p.xz);
        n = abs(p.y) >= r ? float3(0, -sign(p.y), 0) : float3(-p.x, 0, -p.z) / max(r, 1e-6);
    }
    // A plane's normal goes back to world space through the transpose of the matrix that took points the other way.
    return normalize(mul(transpose((float3x3)_RVCutToLocal[index]), n));
}

// Where a ray comes out of the unit box or cylinder, given in that shape's own frame: the distance
// along the ray is the same in both frames, the direction being carried over unnormalised. -1 if it
// does not pass through.
float RVLeavesUnitShape(float3 o, float3 d, float shape)
{
    float enter = -RV_NOWHERE, leave = RV_NOWHERE;
    // Between two planes across an axis: all three for a box, y alone for a cylinder.
    for (int axis = 0; axis < 3; axis++)
    {
        if (shape > 1.5 && axis != 1) continue;
        float oa = axis == 0 ? o.x : (axis == 1 ? o.y : o.z);
        float da = axis == 0 ? d.x : (axis == 1 ? d.y : d.z);
        if (abs(da) < 1e-9)
        {
            if (abs(oa) >= 1) return -1; // along the planes and outside them
            continue;
        }
        float t0 = (-1 - oa) / da, t1 = (1 - oa) / da;
        enter = max(enter, min(t0, t1));
        leave = min(leave, max(t0, t1));
    }
    if (shape > 1.5)
    {
        // The round side: |o.xz + t d.xz| = 1.
        float a = dot(d.xz, d.xz);
        float c = dot(o.xz, o.xz) - 1;
        if (a < 1e-12)
        {
            if (c >= 0) return -1; // along the axis and outside it
        }
        else
        {
            float b = dot(o.xz, d.xz);
            float inRoot = b * b - a * c;
            if (inRoot <= 0) return -1;
            float root = sqrt(inRoot);
            enter = max(enter, (-b - root) / a);
            leave = min(leave, (-b + root) / a);
        }
    }
    return leave > enter ? leave : -1;
}

// The cuts are numbered as the channels of the images below: 0 the camera's, 1 the wedge,
// 2 and 3 the spheres. True where any cut but one has removed the detector (-1: any cut at all).
bool RVRemovedBut(float3 positionWS, int skip)
{
    if (skip != 0 && RVInCameraCut(positionWS)) return true;
    if (skip != 1 && RVInWedge(positionWS)) return true;
    if (skip != 2 && RVInSphere(positionWS, 0)) return true;
    if (skip != 3 && RVInSphere(positionWS, 1)) return true;
    return false;
}

bool RVRemoved(float3 positionWS) { return RVRemovedBut(positionWS, -1); }

// ---- the eye ray through a fragment ----------------------------------------------------------------

struct RVRay
{
    float3 origin; // where it starts: the eye, or for an orthographic view the point of the eye's plane it leaves from
    float3 dir;    // unit
    float t;       // how far along it the fragment is
};

RVRay RVRayTo(float3 positionWS)
{
    RVRay ray;
    float3 offset = positionWS - _RVCameraPosition.xyz;
    if (_RVCameraForward.w > 0.5)
    {
        ray.dir = _RVCameraForward.xyz;
        ray.t = dot(offset, ray.dir);
    }
    else
    {
        ray.t = length(offset);
        ray.dir = offset / max(ray.t, 1e-9);
    }
    ray.origin = positionWS - ray.dir * ray.t;
    return ray;
}

// ---- where a ray comes out of what was removed ------------------------------------------------------
//
// A cut solid shows its cross-section where the eye ray comes out of the removed region INSIDE the
// solid. Each cut is a region a ray comes out of at most once (a half-space, a sphere; a wedge is
// left once, or what a wedge has left is entered once; the section's plane is a half-space), so there is at most one such place per
// cut — and it only counts if no other cut has removed that place too.

struct RVCaps
{
    float4 t;             // per cut: how far along the ray it comes out of that cut into what is kept; -1 if it does not
    float3 wedgeNormalWS; // of the wedge's side there, facing back into the opening
};

// How far along the ray it comes out of a sphere into what is kept, or -1.
float RVLeavesSphere(RVRay ray, int index)
{
    float4 sphere = _RVSpheres[index];
    if (sphere.w <= 0) return -1;
    float shape = _RVCutShapes[index].x;
    if (shape > 0.5)
    {
        float3 lo = mul(_RVCutToLocal[index], float4(ray.origin, 1)).xyz;
        float3 ld = mul((float3x3)_RVCutToLocal[index], ray.dir);
        float out_ = RVLeavesUnitShape(lo, ld, shape);
        return out_ > 0 && !RVRemovedBut(ray.origin + ray.dir * out_, 2 + index) ? out_ : -1;
    }
    float3 o = ray.origin - sphere.xyz;
    float b = dot(o, ray.dir);
    float inRoot = b * b - (dot(o, o) - sphere.w * sphere.w);
    if (inRoot <= 0) return -1;                                // the ray misses it
    float leaves = -b + sqrt(inRoot);
    return leaves > 0 && !RVRemovedBut(ray.origin + ray.dir * leaves, 2 + index) ? leaves : -1;
}

RVCaps RVFindCaps(RVRay ray)
{
    RVCaps caps;
    caps.t = -1;
    caps.wedgeNormalWS = -ray.dir;

    if (_RVCameraCut.x > 0.5)
    {
        float along = _RVCameraForward.w > 0.5 ? 1.0 : max(dot(ray.dir, _RVCameraForward.xyz), 1e-6);
        float tc = _RVCameraCut.y / along;
        if (!RVRemovedBut(ray.origin + ray.dir * tc, 0)) caps.t.x = tc;
    }

    if (_RVSection.x > 1.5)
    {
        // A plane across the axis: the ray comes out where it crosses it going toward the kept side.
        float o = RVAlong(mul(_RVWorldToDetector, float4(ray.origin, 1)).xyz);
        float d = RVAlong(mul((float3x3)_RVWorldToDetector, ray.dir));
        if (d * _RVSection.w < -1e-9)
        {
            float tp = (_RVSection.z - o) / d;
            if (tp > 0 && !RVRemovedBut(ray.origin + ray.dir * tp, 1))
            {
                caps.t.y = tp;
                // Facing back into what was removed.
                caps.wedgeNormalWS = normalize(mul(transpose((float3x3)_RVWorldToDetector), RVAxis() * _RVSection.w));
            }
        }
    }
    // A wedge of the full 360 degrees leaves nothing to come out into.
    else if (_RVSection.x > 0.5 && _RVSection.w < 3.14149)
    {
        float2 o = RVAround(mul(_RVWorldToDetector, float4(ray.origin, 1)).xyz - _RVSectionOrigin.xyz);
        float2 d = RVAround(mul((float3x3)_RVWorldToDetector, ray.dir)); // detector units per world unit along the ray
        float2 normal = float2(1, 0);
        float found = -1;
        for (int k = 0; k < 2; k++)
        {
            float side = k == 0 ? -1.0 : 1.0;
            float phi = _RVSection.z + side * _RVSection.w;
            float2 along = float2(cos(phi), sin(phi));         // in that side's plane, away from the axis
            float2 outward = side * float2(-along.y, along.x); // out of the wedge, into what is kept
            float leaving = dot(outward, d);
            if (leaving <= 1e-9) continue;                     // not going out through this side
            float tk = -dot(outward, o) / leaving;
            if (tk <= 0 || tk <= found) continue;
            if (dot(o + tk * d, along) < 0) continue;          // beyond the axis: the other half of that plane
            found = tk;
            normal = outward;
        }
        if (found > 0 && !RVRemovedBut(ray.origin + ray.dir * found, 1))
        {
            caps.t.y = found;
            // A plane's normal goes to world space through the transpose of the matrix that took
            // points the other way.
            caps.wedgeNormalWS = -normalize(mul(transpose((float3x3)_RVWorldToDetector), RVFromAround(normal)));
        }
    }

    caps.t.z = RVLeavesSphere(ray, 0);
    caps.t.w = RVLeavesSphere(ray, 1);
    return caps;
}

// ---- is the ray inside a solid there? ---------------------------------------------------------------
//
// Counted, not measured. Along a ray, every solid has as many faces turned toward the eye as away
// from it. Beyond a point INSIDE a solid there is one more face turned away — the one the ray
// leaves that solid by. So before a camera renders, every face of the detector, cut away or not, is
// drawn into _RVInsideCount adding +1 if it faces away and -1 if it faces the eye, counting only
// what lies beyond the place the ray comes out of the removed region. More than zero: the ray comes
// out inside a solid, and the pixel shows a cut face.
//
// Which solid: the one whose away-facing surface is the first beyond that place. _RVNearestBack
// holds that distance, and the fragment that finds its own there draws the cut face in its colour.
//
// Nothing here compares the positions of two different surfaces, which is what an earlier version
// did (is there a front face nearer than this back face?). Where solids touch — calorimeter cells
// stacked by the thousand — that comparison is between two equal numbers and went either way from
// one pixel to the next: a dotted cut face. Counting does not care how close surfaces are.
//
// Each image has four channels, one for each cut a ray can come out of: x the camera's cut, y the
// wedge, z and w the spheres.

TEXTURE2D(_RVInsideCount);
TEXTURE2D(_RVNearestBack);
float4 _RVInsideSize;             // xy: size of both in pixels
float4x4 _RVInsideViewProjection; // the matrix they were drawn with: world to clip

int2 RVInsidePixel(float3 positionWS)
{
    float4 clip = mul(_RVInsideViewProjection, float4(positionWS, 1));
    float2 ndc = clip.xy / clip.w;
    // Pixel rows run downward where texture coordinates start at the top.
#if UNITY_UV_STARTS_AT_TOP
    float2 uv = float2(0.5 + 0.5 * ndc.x, 0.5 - 0.5 * ndc.y);
#else
    float2 uv = 0.5 + 0.5 * ndc;
#endif
    return clamp(int2(uv * _RVInsideSize.xy), int2(0, 0), int2(_RVInsideSize.xy) - 1);
}

// The count at a pixel, with gaps narrower than a pixel closed.
//
// A calorimeter is thousands of cells with a fraction of a millimetre between them. Where the cut
// plane crosses one of those gaps the ray is, truthfully, inside nothing — and with one ray per
// pixel a gap far narrower than a pixel still takes a whole pixel whenever the pixel's centre lands
// in it. The cut face then looks sprinkled with dots, which is sampling noise and not the detector.
// So a pixel that is inside nothing, but lies between two pixels that are inside something (left
// and right, or above and below), is drawn as cut face too. A gap two pixels wide or more is left
// open, as is the edge of every cut face; zooming in on a closed gap opens it.
float4 RVInsideCount(int2 pixel)
{
    float4 here = LOAD_TEXTURE2D(_RVInsideCount, pixel);
    if (all(here > 0.5)) return here;
    int2 last = int2(_RVInsideSize.xy) - 1;
    float4 left = LOAD_TEXTURE2D(_RVInsideCount, clamp(pixel + int2(-1, 0), int2(0, 0), last));
    float4 right = LOAD_TEXTURE2D(_RVInsideCount, clamp(pixel + int2(1, 0), int2(0, 0), last));
    float4 below = LOAD_TEXTURE2D(_RVInsideCount, clamp(pixel + int2(0, -1), int2(0, 0), last));
    float4 above = LOAD_TEXTURE2D(_RVInsideCount, clamp(pixel + int2(0, 1), int2(0, 0), last));
    return max(here, max(min(left, right), min(below, above)));
}

// What one face adds to the two images.
void RVCountFace(float3 positionWS, bool frontFace, out float4 count, out float4 nearestBack)
{
    RVRay ray = RVRayTo(positionWS);
    RVCaps caps = RVFindCaps(ray);
    // 1 for each cut the ray comes out of nearer than this face.
    float4 beyond = (caps.t > 0 ? 1.0 : 0.0) * (caps.t < ray.t ? 1.0 : 0.0);
    count = frontFace ? -beyond : beyond;
    nearestBack = !frontFace && beyond.x > 0.5 ? ray.t : RV_NOWHERE;
    nearestBack.y = !frontFace && beyond.y > 0.5 ? ray.t : RV_NOWHERE;
    nearestBack.z = !frontFace && beyond.z > 0.5 ? ray.t : RV_NOWHERE;
    nearestBack.w = !frontFace && beyond.w > 0.5 ? ray.t : RV_NOWHERE;
}

// Applies the cuts to a fragment: discards what is removed, and turns the away-facing fragment that
// stands for a cut solid into that solid's cut face, on the plane of the cut. `depth` is the device
// depth to write.
void RVApplySection(inout float3 positionWS, inout float3 normalWS, bool frontFace, inout float depth, out bool cutFace)
{
    cutFace = false;
    bool removed = RVRemoved(positionWS);
    if (frontFace)
    {
        if (removed) discard;
        return;
    }

    // A face turned away from the eye is drawn even where it is removed: it may be the far side of
    // a solid the ray comes out inside, and then it is what carries that solid's cut face.
    RVRay ray = RVRayTo(positionWS);
    RVCaps caps = RVFindCaps(ray);
    if (any(caps.t > 0))
    {
        int2 pixel = RVInsidePixel(positionWS);
        float4 inside = RVInsideCount(pixel);
        float4 nearest = LOAD_TEXTURE2D(_RVNearestBack, pixel);
        // "Is this the same fragment the image recorded": the same surface in two passes, so equal
        // up to rounding.
        float mine = ray.t - (3e-6 * ray.t + 1e-6);
        // Of the cuts this fragment stands for a cut face of, the one the eye meets first.
        float4 stands = (caps.t > 0 ? 1.0 : 0.0) * (caps.t < ray.t ? 1.0 : 0.0) * (inside > 0.5 ? 1.0 : 0.0) * (nearest >= mine ? 1.0 : 0.0);
        float4 where = stands > 0.5 ? caps.t : RV_NOWHERE;
        float at = min(min(where.x, where.y), min(where.z, where.w));
        int which = at >= RV_NOWHERE ? -1 : (at == where.x ? 0 : (at == where.y ? 1 : (at == where.z ? 2 : 3)));
        if (which >= 0)
        {
            positionWS = ray.origin + ray.dir * at;
            // Every cut face is seen from inside what was removed, and faces back into it.
            if (which == 0) normalWS = -_RVCameraForward.xyz;
            else if (which == 1) normalWS = caps.wedgeNormalWS;
            else if (_RVCutShapes[which - 2].x > 0.5) normalWS = RVShapeInwardNormal(positionWS, which - 2);
            else normalWS = normalize(_RVSpheres[which - 2].xyz - positionWS);
            float4 clip = TransformWorldToHClip(positionWS);
            depth = clip.z / clip.w;
            cutFace = true;
            return;
        }
    }
    // Any other face turned away is hidden behind its own solid's near side, which is there (it was
    // not cut). Drawing it anyway only makes it fight that near side wherever two solids touch —
    // a calorimeter's cells share every face, and the far face of one lies exactly on the near face
    // of the next, so the two took pixels from each other in a speckle. Only a mesh that is not
    // closed is left with a hole here instead of its inside showing.
    discard;
}

#endif
