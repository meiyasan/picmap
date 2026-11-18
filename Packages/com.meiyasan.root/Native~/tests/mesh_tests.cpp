// Tessellation checked against closed-form volumes.
//
// A faceted cylinder is not a cylinder: an n-gon prism has (n / 2pi) sin(2pi / n) of the circle's
// area. The tests compare against that exact faceted value, so a pass means the triangles are the
// ones intended, not merely "within a few percent of the smooth solid".
#include "Mesh.h"

#include <TGeoBBox.h>
#include <TGeoBoolNode.h>
#include <TGeoCompositeShape.h>
#include <TGeoCone.h>
#include <TGeoEltu.h>
#include <TGeoManager.h>
#include <TGeoMatrix.h>
#include <TGeoPcon.h>
#include <TGeoScaledShape.h>
#include <TGeoSphere.h>
#include <TGeoTube.h>
#include <TGeoXtru.h>

#include <cmath>
#include <cstdio>
#include <string>

namespace {

int gFailures = 0;

void Check(bool condition, const std::string &what)
{
   if (!condition) {
      ++gFailures;
      std::printf("  FAIL  %s\n", what.c_str());
   }
}

void Near(double got, double want, double rel, const std::string &what)
{
   const double err = std::fabs(got - want) / std::fabs(want);
   if (err > rel) {
      ++gFailures;
      std::printf("  FAIL  %s: got %.12g, want %.12g (rel err %.3g > %.3g)\n", what.c_str(), got, want, err, rel);
   }
}

rb::MeshStats Run(const char *label, TGeoShape *shape, rb::TriMesh &mesh)
{
   rb::TessellationPolicy fixed;
   fixed.fixedSegments = 24; // the closed-form volumes below are for 24-sided circles
   rb::MeshStats s = rb::Tessellate(shape, mesh, fixed);
   std::printf("%-26s ok=%d %-6s tris=%-5zu closed=%d oriented=%d repaired=%d flipped=%d tjunc=%-3zu open=%-3zu earfb=%zu V=%.9g %s\n",
               label, s.ok, s.route.c_str(), s.triangles, s.closed, s.oriented, s.repaired, s.flipped,
               s.tJunctions, s.openEdges, s.earFallbacks, s.volume, s.reason.c_str());
   return s;
}

// Area factor of a regular n-gon inscribed in the unit circle, relative to the circle.
double Facet(int n)
{
   return n / (2 * M_PI) * std::sin(2 * M_PI / n);
}

} // namespace

int main()
{
   // Tubes, cones and spheres read their segment count from the current manager.
   auto *manager = new TGeoManager("tests", "mesh tests");
   const int n = 24;
   manager->SetNsegments(n);
   rb::TriMesh mesh;

   {
      TGeoBBox box(1, 2, 3);
      auto s = Run("box", &box, mesh);
      Check(s.ok && s.closed, "box is closed");
      Check(s.triangles == 12, "box has 12 triangles");
      Near(s.volume, 48.0, 1e-12, "box volume");
   }
   {
      TGeoTube tube(0, 5, 10);
      auto s = Run("solid tube", &tube, mesh);
      Check(s.ok && s.closed, "solid tube is closed");
      Near(s.volume, M_PI * 25 * 20 * Facet(n), 1e-9, "solid tube faceted volume");
   }
   {
      TGeoTube tube(2, 5, 10);
      auto s = Run("hollow tube", &tube, mesh);
      Check(s.ok && s.closed, "hollow tube is closed");
      Near(s.volume, M_PI * (25 - 4) * 20 * Facet(n), 1e-9, "hollow tube faceted volume");
   }
   {
      TGeoTubeSeg seg(2, 5, 10, 0, 90);
      auto s = Run("tube segment", &seg, mesh);
      Check(s.ok && s.closed, "tube segment is closed");
      Near(s.volume, M_PI * (25 - 4) * 20 / 4, 0.02, "tube segment volume");
   }
   {
      TGeoCone cone(10, 0, 0, 0, 5); // apex at -z: rmax1 = 0, coincident points to weld
      auto s = Run("cone with apex", &cone, mesh);
      Check(s.ok && s.closed, "cone with apex is closed after welding");
      Near(s.volume, M_PI * 25 * 20 / 3 * Facet(n), 1e-9, "cone faceted volume");
   }
   {
      TGeoSphere sphere(0.0, 4.0); // doubles on purpose: (0, 4) selects the (Double_t *, Int_t) overload
      auto s = Run("sphere", &sphere, mesh);
      Check(s.ok && s.closed, "sphere is closed");
      Near(s.volume, 4.0 / 3 * M_PI * 64, 0.05, "sphere volume");
   }
   {
      TGeoPcon pcon(0, 360, 4);
      pcon.DefineSection(0, -10, 1, 3);
      pcon.DefineSection(1, -2, 1, 5);
      pcon.DefineSection(2, 2, 2, 5);
      pcon.DefineSection(3, 10, 2, 3);
      auto s = Run("polycone", &pcon, mesh);
      Check(s.ok && s.closed, "polycone is closed");
      Near(s.volume, pcon.Capacity() * Facet(n), 1e-6, "polycone faceted volume");
   }
   {
      // A concave L: fan triangulation of its caps would cover the notch. Area 3, height 2.
      TGeoXtru xtru(2);
      double x[] = {0, 2, 2, 1, 1, 0};
      double y[] = {0, 0, 1, 1, 2, 2};
      xtru.DefinePolygon(6, x, y);
      xtru.DefineSection(0, -1);
      xtru.DefineSection(1, 1);
      auto s = Run("concave xtru", &xtru, mesh);
      Check(s.ok && s.closed, "concave xtru is closed");
      Near(s.volume, 6.0, 1e-12, "concave xtru volume");
   }
   {
      TGeoScaledShape scaled("scaled", new TGeoBBox(1, 1, 1), new TGeoScale(1, 2, 3));
      auto s = Run("scaled box", &scaled, mesh);
      Check(s.ok && s.closed, "scaled box is closed");
      Near(s.volume, 48.0, 1e-12, "scaled box volume");
   }
#if RB_HAS_CSG
   {
      // A square hole punched through a cube: 4^3 - 2*2*4.
      auto *outer = new TGeoBBox("outer", 2, 2, 2);
      auto *hole = new TGeoBBox("hole", 1, 1, 3);
      TGeoCompositeShape cut("cut", new TGeoSubtraction(outer, hole));
      auto s = Run("box minus box", &cut, mesh);
      Check(s.ok, "box minus box meshes");
      Check(s.closed, "box minus box is closed");
      Near(s.volume, 48.0, 1e-6, "box minus box volume"); // right operand faces are offset by 2e-8 of the solid
   }
   {
      // Overlapping boxes: 8 + 8 - overlap(1x2x2 = 4).
      auto *a = new TGeoBBox("a", 1, 1, 1);
      auto *b = new TGeoBBox("b", 1, 1, 1);
      auto *shift = new TGeoTranslation(1, 0, 0);
      TGeoCompositeShape both("both", new TGeoUnion(a, b, nullptr, shift));
      auto s = Run("box union box", &both, mesh);
      Check(s.ok, "box union box meshes");
      Check(s.closed, "box union box is closed");
      Near(s.volume, 12.0, 1e-6, "box union box volume"); // coplanar side faces: the measured failure
   }
   {
      // A pocket cut flush with the top face: the operand's top lies in the body's top plane.
      // 4^3 - 2*2*2. Without the nudge RootCsg may leave a lid over the pocket.
      auto *block = new TGeoBBox("block", 2, 2, 2);
      auto *pocket = new TGeoBBox("pocket", 1, 1, 1);
      auto *up = new TGeoTranslation(0, 0, 1);
      TGeoCompositeShape cut("flush", new TGeoSubtraction(block, pocket, nullptr, up));
      auto s = Run("flush pocket", &cut, mesh);
      Check(s.ok && s.closed, "flush pocket is closed");
      Near(s.volume, 56.0, 1e-6, "flush pocket volume");
      // The pocket must be open: some vertex of the result lies strictly below the top plane and
      // inside the pocket's footprint, and no triangle spans the mouth at z = 2.
      bool lid = false;
      for (size_t t = 0; t < mesh.indices.size() / 3 && !lid; ++t) {
         double cx = 0, cy = 0, cz = 0;
         for (int k = 0; k < 3; ++k) {
            const double *p = &mesh.positions[mesh.indices[t * 3 + k] * 3];
            cx += p[0] / 3; cy += p[1] / 3; cz += p[2] / 3;
         }
         lid = std::fabs(cz - 2.0) < 1e-3 && std::fabs(cx) < 0.9 && std::fabs(cy) < 0.9;
      }
      Check(!lid, "flush pocket has no lid over its mouth");
   }
   {
      // A mirrored operand: without winding correction RootCsg sees it inside-out.
      auto *a = new TGeoBBox("ma", 2, 2, 2);
      auto *b = new TGeoBBox("mb", 1, 1, 1);
      auto *mirror = new TGeoCombiTrans("mirror", 2, 0, 0, new TGeoRotation());
      mirror->ReflectZ(kTRUE);
      TGeoCompositeShape cut("mirrored", new TGeoSubtraction(a, b, nullptr, mirror));
      auto s = Run("box minus mirrored box", &cut, mesh);
      Check(s.ok && s.closed, "mirrored subtraction is closed");
      Near(s.volume, 64.0 - 4.0, 1e-6, "mirrored subtraction volume"); // overlap 1 x 2 x 2
   }
   {
      // Elliptical tube with a corner sliced off by a tilted box, the cut passing through an end
      // cap. Measured failure: a fragment of the box outside the tube was kept, because the cap
      // polygons of a solid tube carry coincident points on the axis.
      auto *organ = new TGeoEltu("organ", 14.19, 7.84, 7.21);
      auto *slab = new TGeoBBox("slab", 10, 25, 25);
      auto *tilt = new TGeoCombiTrans("tilt", -16, 0, -6, new TGeoRotation("r", 30, 35, 0));
      TGeoCompositeShape cut("liver", new TGeoSubtraction(organ, slab, nullptr, tilt));
      auto s = Run("eltube minus tilted box", &cut, mesh);
      Check(s.ok && s.closed, "eltube minus tilted box is closed");
      Check(s.volume > 0 && s.volume < organ->Capacity(), "eltube cut is smaller than the eltube");
      double reach = 0;
      for (size_t i = 0; i < mesh.positions.size() / 3; ++i)
         reach = std::max(reach, std::fabs(mesh.positions[i * 3 + 2]));
      Check(reach < 7.21 + 1e-3, "no vertex of the cut eltube lies beyond its end caps");
   }
   {
      // A lower half-sphere joined to an upper hemisphere of nearly the same radius, flat faces
      // in the same plane. Measured failure: debris 1e-8 across at the shared centre point.
      auto *lower = new TGeoSphere("lower", 0.0, 4.0, 90.0, 180.0);
      auto *upper = new TGeoSphere("upper", 0.0, 3.99, 0.0, 90.0);
      TGeoCompositeShape both("heart", new TGeoUnion(lower, upper));
      auto s = Run("two hemispheres", &both, mesh);
      Check(s.ok && s.closed, "two hemispheres are closed");
      Near(s.volume, 2.0 / 3 * M_PI * (64 + 3.99 * 3.99 * 3.99), 0.05, "two hemispheres volume");
   }
   {
      // Two cylinders exactly tangent along a line. Measured failure: winding repair crossed the
      // line of contact and inverted one of them, leaving a closed mesh of zero volume.
      auto *one = new TGeoTube("one", 0, 7, 39);
      auto *other = new TGeoTube("other", 0, 7, 39);
      auto *beside = new TGeoTranslation(14, 0, 0);
      TGeoCompositeShape pair("legs", new TGeoUnion(one, other, nullptr, beside));
      auto s = Run("tangent cylinders", &pair, mesh);
      Check(s.ok && s.closed, "tangent cylinders are closed");
      Near(s.volume, 2 * M_PI * 49 * 78 * Facet(n), 1e-5, "tangent cylinders keep both volumes");
   }
   {
      // Tube with a tube bored through it sideways: no closed form used, only closedness and a
      // sane bound, since this is the curved-surface case that stresses RootCsg.
      auto *body = new TGeoTube("body", 0, 5, 10);
      auto *bore = new TGeoTube("bore", 0, 2, 20);
      auto *across = new TGeoRotation("across", 0, 90, 0);
      TGeoCompositeShape drilled("drilled", new TGeoSubtraction(body, bore, nullptr, across));
      auto s = Run("tube minus crossed tube", &drilled, mesh);
      Check(s.ok, "crossed tubes mesh");
      Check(s.closed, "crossed tubes are closed");
      Check(s.volume > 0 && s.volume < M_PI * 25 * 20, "crossed tubes volume is bounded by the body");
   }
#endif
   {
      // Segment counts follow size: facets stay within the allowed gap of the true surface,
      // whatever the radius, and a partial tube gets only its share of the circle.
      rb::TessellationPolicy byGap;
      byGap.sagitta = 0.05;
      for (double radius : {0.5, 5.0, 50.0, 280.0}) {
         TGeoTube tube(0, radius, 10);
         rb::MeshStats s = rb::Tessellate(&tube, mesh, byGap);
         const double gap = radius * (1 - std::cos(M_PI / s.segments));
         std::printf("adaptive tube R=%-6g segments=%-4d gap=%.4f tris=%zu\n", radius, s.segments, gap, s.triangles);
         Check(s.ok && s.closed, "adaptive tube is closed");
         Check(gap <= byGap.sagitta * 1.0001 || s.segments == byGap.maxSegments || s.segments == byGap.minSegments,
               "adaptive tube stays within the allowed gap");
         Near(s.volume, M_PI * radius * radius * 20 * Facet(s.segments), 1e-9, "adaptive tube faceted volume");
      }
      TGeoTube whole(0, 50, 10);
      TGeoTubeSeg wedge(0, 50, 10, 0, 30);
      const rb::MeshStats full = rb::Tessellate(&whole, mesh, byGap);
      const size_t fullTriangles = full.triangles;
      const rb::MeshStats part = rb::Tessellate(&wedge, mesh, byGap);
      std::printf("adaptive wedge 30deg: segments/circle=%d tris=%zu (full tube %zu)\n", part.segments, part.triangles, fullTriangles);
      Check(part.ok && part.closed, "adaptive wedge is closed");
      Check(part.triangles * 4 < fullTriangles, "a 30 degree wedge uses a small fraction of a full tube's triangles");
      Near(part.volume, M_PI * 2500 * 20 / 12 * Facet(part.segments), 2e-3, "adaptive wedge volume");
   }
   {
      // A shape with no surface must be reported, not crash.
      auto s = rb::Tessellate(nullptr, mesh);
      Check(!s.ok && s.reason == "null-shape", "null shape is reported");
   }

   std::printf("%s (%d failure%s)\n", gFailures ? "FAILED" : "PASSED", gFailures, gFailures == 1 ? "" : "s");
   return gFailures ? 1 : 0;
}
