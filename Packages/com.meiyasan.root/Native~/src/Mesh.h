// Triangles for any TGeoShape, with the evidence that they are right.
//
// TGeo describes solids analytically; a renderer needs triangles. ROOT's own viewers get them from
// TBuffer3D polygons (n-gons that reference segments, with no normals and no winding guarantee),
// and booleans from RootCsg. This module does the same, then checks its own work: is the surface
// closed, is it consistently oriented, and does its enclosed volume match TGeoShape::Capacity()?
// Those three facts travel with the mesh, because the cutaway needs closed solids to cap and a
// wrong winding turns a detector inside out.
#pragma once

#include <cstdint>
#include <string>
#include <vector>

class TGeoShape;

namespace rb {

struct TriMesh {
   std::vector<double> positions;   // x,y,z per vertex, shape-local frame, TGeo length units
   std::vector<uint32_t> indices;   // three per triangle, counter-clockwise seen from outside
};

struct MeshStats {
   bool ok = false;
   std::string reason;          // why not, when !ok: "assembly", "halfspace", "no-buffer", "csg-failed", ...
   std::string route;           // "buffer" (TBuffer3D) or "csg" (RootCsg boolean)
   int segments = 0;            // segments per full circle used for the solid (the largest, for a boolean)
   size_t vertices = 0;
   size_t triangles = 0;
   bool closed = false;         // watertight: every edge is used by an even number of triangles
   bool oriented = false;       // ...and as often in one direction as the other (after repair, if any)
   bool repaired = false;       // winding was inconsistent as delivered and was fixed by propagation
   bool flipped = false;        // the whole mesh was inside-out and was reversed
   size_t earFallbacks = 0;     // polygons where ear clipping gave up and a fan was used
   size_t tJunctions = 0;       // vertices inserted into a neighbour's edge to make the surface edge-closed
   double weld = 0;             // weld tolerance used, relative to the solid's extent
   size_t openEdges = 0;        // edges used an odd number of times, after all repairs: the surface's boundary
   size_t pinchEdges = 0;       // edges where the solid touches itself (four or more triangles): closed, not open
   double volume = 0;           // enclosed volume of the final mesh
};

// How finely curved surfaces are divided.
//
// ROOT divides every circle into the same number of segments (20 by default). That is wrong both
// ways: a 24-sided "cylinder" 2.8 m in radius lies 2.4 cm inside the real one — measured against
// ROOT's own ray cast on a collider detector, that faceting was 3% of all pixels disagreeing by ~10 cm at grazing
// incidence — while a 1 mm fibre gets 24 sides it can never show.
//
// So the count follows the size: enough segments that the facets stay within `sagitta` of the true
// surface. For a radius R and n segments round a full circle the gap is R (1 - cos(pi / n)).
// Solids spanning part of a circle (tube and cone segments, polycones) get the share they need:
// ROOT spreads its segment count across the solid's own angular range, so a 10 degree wedge at the
// full count would be divided 36 times finer than a full tube of the same radius.
struct TessellationPolicy {
   int fixedSegments = 0;   // > 0: this many segments per full circle for every solid, as ROOT does
   double sagitta = 0.05;   // otherwise the largest gap allowed, in the geometry's own length unit
   int minSegments = 12;    // per full circle
   int maxSegments = 192;
};

// Tessellates one shape. Never throws and never aborts: an unsupported shape comes back with
// ok == false and a reason, so a geometry with one exotic solid still converts.
MeshStats Tessellate(TGeoShape *shape, TriMesh &mesh, const TessellationPolicy &policy = {});

} // namespace rb
