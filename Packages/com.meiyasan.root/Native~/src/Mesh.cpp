#include "Mesh.h"

#include <TBuffer3D.h>
#include <TBuffer3DTypes.h>
#include <TGeoBBox.h>
#include <TGeoBoolNode.h>
#include <TGeoCone.h>
#include <TGeoEltu.h>
#include <TGeoManager.h>
#include <TGeoPcon.h>
#include <TGeoPgon.h>
#include <TGeoSphere.h>
#include <TGeoTorus.h>
#include <TGeoTube.h>
#include <TGeoCompositeShape.h>
#include <TGeoHalfSpace.h>
#include <TGeoMatrix.h>
#include <TGeoScaledShape.h>
#include <TGeoShape.h>
#include <TGeoShapeAssembly.h>

#if RB_HAS_CSG
#include <CsgOps.h>
#endif

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <array>
#include <cmath>
#include <memory>
#include <queue>
#include <unordered_map>

namespace rb {

namespace {

// ---------------------------------------------------------------------------------------------
// Small maths. Everything is double: TGeo is double, and volumes of metre-scale solids lose
// digits fast in float.
// ---------------------------------------------------------------------------------------------

struct V3 {
   double x = 0, y = 0, z = 0;
};
V3 operator-(V3 a, V3 b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
V3 Cross(V3 a, V3 b) { return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x}; }
double Dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }

// An affine map applied by this module itself. TGeoMatrix::LocalToMaster ignores scale, and a
// TGeoScaledShape inside a boolean needs it, so matrices are flattened to rotation*scale + shift
// here and applied by hand.
struct Affine {
   double r[9] = {1, 0, 0, 0, 1, 0, 0, 0, 1};
   double t[3] = {0, 0, 0};

   static Affine From(const TGeoMatrix *m)
   {
      Affine a;
      if (!m)
         return a;
      const double *rot = m->GetRotationMatrix();
      const double *sc = m->GetScale();
      const double *tr = m->GetTranslation();
      for (int i = 0; i < 3; ++i) {
         for (int j = 0; j < 3; ++j)
            a.r[i * 3 + j] = rot[i * 3 + j] * sc[j];
         a.t[i] = tr[i];
      }
      return a;
   }

   // this ∘ inner: apply inner first, then this.
   Affine Then(const Affine &inner) const
   {
      Affine out;
      for (int i = 0; i < 3; ++i) {
         for (int j = 0; j < 3; ++j) {
            out.r[i * 3 + j] = 0;
            for (int k = 0; k < 3; ++k)
               out.r[i * 3 + j] += r[i * 3 + k] * inner.r[k * 3 + j];
         }
         out.t[i] = t[i];
         for (int k = 0; k < 3; ++k)
            out.t[i] += r[i * 3 + k] * inner.t[k];
      }
      return out;
   }

   void Apply(double *p) const
   {
      const double x = p[0], y = p[1], z = p[2];
      p[0] = r[0] * x + r[1] * y + r[2] * z + t[0];
      p[1] = r[3] * x + r[4] * y + r[5] * z + t[1];
      p[2] = r[6] * x + r[7] * y + r[8] * z + t[2];
   }

   // Inverse of a general (invertible) affine map.
   Affine Inverse() const
   {
      const double det = Determinant();
      Affine inv;
      inv.r[0] = (r[4] * r[8] - r[5] * r[7]) / det;
      inv.r[1] = (r[2] * r[7] - r[1] * r[8]) / det;
      inv.r[2] = (r[1] * r[5] - r[2] * r[4]) / det;
      inv.r[3] = (r[5] * r[6] - r[3] * r[8]) / det;
      inv.r[4] = (r[0] * r[8] - r[2] * r[6]) / det;
      inv.r[5] = (r[2] * r[3] - r[0] * r[5]) / det;
      inv.r[6] = (r[3] * r[7] - r[4] * r[6]) / det;
      inv.r[7] = (r[1] * r[6] - r[0] * r[7]) / det;
      inv.r[8] = (r[0] * r[4] - r[1] * r[3]) / det;
      for (int i = 0; i < 3; ++i)
         inv.t[i] = -(inv.r[i * 3] * t[0] + inv.r[i * 3 + 1] * t[1] + inv.r[i * 3 + 2] * t[2]);
      return inv;
   }

   double Determinant() const
   {
      return r[0] * (r[4] * r[8] - r[5] * r[7]) - r[1] * (r[3] * r[8] - r[5] * r[6]) +
             r[2] * (r[3] * r[7] - r[4] * r[6]);
   }
};

// Polygons as vertex loops: the common form of a decoded TBuffer3D and of a RootCsg result.
struct PolyMesh {
   std::vector<double> v;
   std::vector<std::vector<uint32_t>> polys;
   V3 At(uint32_t i) const { return {v[i * 3], v[i * 3 + 1], v[i * 3 + 2]}; }
};

// ---------------------------------------------------------------------------------------------
// TBuffer3D -> vertex loops.
//
// fPols is "colour, n, s0..s(n-1)" per polygon where each s is a SEGMENT index, and fSegs is
// "colour, p, q" per segment. The walk below is the one RootCsg::ConvertToMesh and the GL viewer
// use: start from the last two segments, find their shared point, then chain backwards. The first
// segment only closes the loop and contributes no new vertex.
// ---------------------------------------------------------------------------------------------

bool DecodeBuffer(const TBuffer3D &buff, PolyMesh &out)
{
   const UInt_t nPnts = buff.NbPnts(), nSegs = buff.NbSegs(), nPols = buff.NbPols();
   if (!nPnts || !nSegs || !nPols || !buff.fPnts || !buff.fSegs || !buff.fPols)
      return false;

   out.v.assign(buff.fPnts, buff.fPnts + nPnts * 3);
   out.polys.clear();
   out.polys.reserve(nPols);

   const Int_t *segs = buff.fSegs;
   const Int_t *pols = buff.fPols;
   auto segEnd = [&](Int_t s, int which) -> Int_t {
      if (s < 0 || UInt_t(s) >= nSegs)
         return -1;
      return segs[s * 3 + 1 + which];
   };

   for (UInt_t pol = 0, j = 1; pol < nPols; ++pol) {
      const Int_t n = pols[j];
      if (n < 3)
         return false;
      Int_t at = j + n;
      const Int_t s1 = pols[at--];
      const Int_t s2 = pols[at--];
      const Int_t e[4] = {segEnd(s1, 0), segEnd(s1, 1), segEnd(s2, 0), segEnd(s2, 1)};
      Int_t first[3];
      if (e[0] == e[2]) {
         first[0] = e[1]; first[1] = e[0]; first[2] = e[3];
      } else if (e[0] == e[3]) {
         first[0] = e[1]; first[1] = e[0]; first[2] = e[2];
      } else if (e[1] == e[2]) {
         first[0] = e[0]; first[1] = e[1]; first[2] = e[3];
      } else {
         first[0] = e[0]; first[1] = e[1]; first[2] = e[2];
      }

      std::vector<uint32_t> loop;
      loop.reserve(n);
      for (Int_t p : first)
         loop.push_back(uint32_t(p));
      Int_t last = first[2];
      for (const Int_t end = j + 1; at != end; --at) {
         const Int_t a = segEnd(pols[at], 0), b = segEnd(pols[at], 1);
         last = (a == last) ? b : a;
         loop.push_back(uint32_t(last));
      }
      for (uint32_t p : loop)
         if (p >= nPnts)
            return false;
      out.polys.push_back(std::move(loop));
      j += n + 2;
   }
   return true;
}

// ---------------------------------------------------------------------------------------------
// Segment counts. See TessellationPolicy in Mesh.h.
// ---------------------------------------------------------------------------------------------

// The radius that governs a primitive's faceting, and the fraction of a full circle it spans.
void Curvature(const TGeoShape *shape, double &radius, double &span)
{
   span = 1.0;
   auto arc = [](double phi1, double phi2) {
      double d = phi2 - phi1;
      while (d <= 0)
         d += 360;
      return std::min(d, 360.0) / 360.0;
   };
   if (dynamic_cast<const TGeoPgon *>(shape)) {
      radius = 0; // a polygon has the sides its definition gives it
   } else if (auto *pcon = dynamic_cast<const TGeoPcon *>(shape)) {
      radius = 0;
      for (int i = 0; i < pcon->GetNz(); ++i)
         radius = std::max(radius, pcon->GetRmax(i));
      span = std::min(std::fabs(pcon->GetDphi()), 360.0) / 360.0;
   } else if (auto *eltube = dynamic_cast<const TGeoEltu *>(shape)) {
      radius = std::max(eltube->GetA(), eltube->GetB());
   } else if (auto *segment = dynamic_cast<const TGeoTubeSeg *>(shape)) {
      radius = segment->GetRmax();
      span = arc(segment->GetPhi1(), segment->GetPhi2());
   } else if (auto *tube = dynamic_cast<const TGeoTube *>(shape)) {
      radius = tube->GetRmax();
   } else if (auto *coneSegment = dynamic_cast<const TGeoConeSeg *>(shape)) {
      radius = std::max(coneSegment->GetRmax1(), coneSegment->GetRmax2());
      span = arc(coneSegment->GetPhi1(), coneSegment->GetPhi2());
   } else if (auto *cone = dynamic_cast<const TGeoCone *>(shape)) {
      radius = std::max(cone->GetRmax1(), cone->GetRmax2());
   } else if (auto *sphere = dynamic_cast<const TGeoSphere *>(shape)) {
      radius = sphere->GetRmax();
      span = arc(sphere->GetPhi1(), sphere->GetPhi2());
   } else if (auto *torus = dynamic_cast<const TGeoTorus *>(shape)) {
      radius = torus->GetR() + torus->GetRmax();
      span = std::min(std::fabs(torus->GetDphi()), 360.0) / 360.0;
   } else if (auto *box = dynamic_cast<const TGeoBBox *>(shape)) {
      // Anything else that may be curved (paraboloid, hyperboloid, ...): its bounding box is a
      // safe stand-in. For flat-sided solids the segment count is simply not used.
      radius = std::max({box->GetDX(), box->GetDY(), box->GetDZ()});
   } else {
      radius = 0;
   }
}

// Segments per full circle that keep facets within the policy's gap of a circle of this radius.
int SegmentsPerCircle(double radius, const TessellationPolicy &policy)
{
   if (policy.fixedSegments > 0)
      return policy.fixedSegments;
   int n = policy.minSegments;
   if (radius > 0 && policy.sagitta > 0 && policy.sagitta < radius) {
      const double exact = M_PI / std::acos(1 - policy.sagitta / radius);
      n = int(std::ceil(exact / 4)) * 4; // multiples of four keep the axes on vertices
   }
   return std::clamp(n, policy.minSegments, policy.maxSegments);
}

// Sets ROOT's segment count for the primitive about to be meshed; returns segments per full circle.
// ROOT applies its count across the solid's own angular range, so a partial solid is given its share.
// `perCircleOverride` > 0 imposes a count instead of deriving one from the primitive's own size.
int ApplySegments(const TGeoShape *primitive, const TessellationPolicy &policy, int perCircleOverride = 0)
{
   double radius, span;
   Curvature(primitive, radius, span);
   const int perCircle = perCircleOverride > 0 ? perCircleOverride : SegmentsPerCircle(radius, policy);
   // A fixed count means ROOT's own behaviour, unscaled, so results can be compared with ROOT's.
   const int divisions = policy.fixedSegments > 0 ? perCircle : std::max(3, int(std::ceil(perCircle * span)));
   if (gGeoManager && gGeoManager->GetNsegments() != divisions)
      gGeoManager->SetNsegments(divisions); // ROOT ignores values below 3
   return perCircle;
}

// The finest segment count any operand of a boolean asks for.
//
// All operands of one boolean are divided alike. Designers build solids from surfaces that
// coincide — a polycone whose outer radius is a tube's inner radius — and such surfaces only stay
// coincident as triangles if both are cut into the same polygon. Giving each operand the count its
// own size asked for was tried: on a muon yoke made that way, a 192-sided and a 168-sided cylinder
// of the same radius interpenetrated all the way round and the union came back in shreds.
int FinestSegments(TGeoShape *shape, const TessellationPolicy &policy)
{
   if (!shape)
      return 0;
   if (auto *scaled = dynamic_cast<TGeoScaledShape *>(shape))
      return FinestSegments(scaled->GetShape(), policy);
   if (auto *composite = dynamic_cast<TGeoCompositeShape *>(shape)) {
      TGeoBoolNode *node = composite->GetBoolNode();
      return node ? std::max(FinestSegments(node->GetLeftShape(), policy), FinestSegments(node->GetRightShape(), policy)) : 0;
   }
   double radius, span;
   Curvature(shape, radius, span);
   return SegmentsPerCircle(radius, policy);
}

const char *NoBufferReason(const TGeoShape *shape)
{
   if (dynamic_cast<const TGeoShapeAssembly *>(shape))
      return "assembly";
   if (dynamic_cast<const TGeoHalfSpace *>(shape))
      return "halfspace";
   return "no-buffer";
}

void Weld(PolyMesh &mesh, double relativeTolerance);
size_t TriangulateLoop(const PolyMesh &mesh, const std::vector<uint32_t> &loop, std::vector<uint32_t> &out);

// Weld tolerances, relative to the solid's extent. A raw TGeo buffer only needs exactly coincident
// points merged. A boolean result is welded ten times coarser than the 2e-8 face offset applied to
// right-hand operands (see COINCIDENT PLANES below), so the offset's lips close flush and the
// fragments RootCsg leaves around degenerate points merge away. On a 10 m solid that is 2 um.
constexpr double kWeldExact = 1e-9;
constexpr double kWeldBooleanDebris = 2e-7;

#if RB_HAS_CSG
// ---------------------------------------------------------------------------------------------
// Booleans, following ROOT's own MakeGeoMesh (geom/webviewer/src/RGeomData.cxx) with the four
// things it lacks: a null check on MakeBuffer3D (ROOT dereferences it), scale support for scaled
// operands, winding correction for reflected operands, and protection from coincident planes.
//
// COINCIDENT PLANES. Where a face of one operand lies in the plane of a face of the other,
// RootCsg cannot decide which side either is on and keeps both fragments: measured on two unit
// cubes overlapping by half, the union came back with the four shared side quads present twice
// and a volume of 14.67 instead of 12. For a subtraction flush with a surface the same ambiguity
// can leave a lid over the hole — closed, right volume, wrong picture — so it cannot be caught
// after the fact. Detector geometry is full of such cases (flush cut-outs, abutting unions).
//
// RootCsg decides "on the plane" with an ABSOLUTE tolerance (onEpsilon = 1e-4 in CsgOps.cxx), so
// its behaviour depends on the units and the size of the solid. Two measures remove both problems:
//
//   1. Every boolean is evaluated in a normalised frame in which the whole solid spans
//      kCsgWorkExtent, then scaled back. The tolerance is then always 2e-7 of the solid's size,
//      whether the file is in cm or mm and whether the solid is a pixel sensor or a magnet yoke.
//   2. Every right-hand operand is grown and shifted (see RightOperandNudge) so that each of its
//      faces moves out by at least kCsgNudge in that frame — ten times the tolerance — and
//      neither coincident planes nor exactly crossing edges ever reach RootCsg.
//
// In real terms a face moves by a few times kCsgNudge / kCsgWorkExtent = 2e-8 of the solid's size. The
// work frame is deliberately large: with a small one (500 units, offset 2e-6) the offset's own
// lips sat at RootCsg's tolerance and came back cracked wherever a cut met a degenerate point —
// the pole of an ellipsoid, two solids sharing an axis. At 5e4 units doubles still resolve 1e-11
// of the frame, seven orders below the tolerance.
//
// The offset does not survive into the result: the boolean's output is welded at
// kWeldBooleanDebris, ten times the offset, which closes the lips flush and merges the debris
// RootCsg leaves around degenerate points. What remains is the solid as designed.
//
// SYMMETRIC SOLIDS. RootCsg decides whether a fragment is inside the other operand by firing a
// ray from the fragment's midpoint along the +X axis and taking the nearest face it hits
// (classify_mesh in CsgOps.cxx). When that ray lands exactly on a seam between two faces it hits
// neither and the fragment is judged outside and dropped. Measured: a tube bored through another
// tube at right angles lost four whole facets of the bore wall, because every facet's midpoint
// lies on the symmetry plane y = 0 and the ray from there runs along a seam of the outer tube.
// Bores centred on an axis are the normal case in a detector.
//
//   3. The work frame is also rotated by a fixed generic rotation, so RootCsg's +X is a direction
//      with no relation to the solid's axes or symmetry planes. Both operands turn together, so
//      the geometry is unchanged; the result is rotated back.
// ---------------------------------------------------------------------------------------------

constexpr double kCsgWorkExtent = 5e4;
constexpr double kCsgNudge = 1e-3;

// The solid's frame -> RootCsg's work frame: a rotation by three unremarkable angles (radians,
// about z, then y, then x) followed by a uniform scale. Any angles that are not simple fractions
// of pi would do; these are fixed so results are reproducible.
Affine CsgWorkFrame(double scale)
{
   const double a = 0.3711, b = 0.5923, c = 0.8377;
   const double ca = std::cos(a), sa = std::sin(a), cb = std::cos(b), sb = std::sin(b), cc = std::cos(c),
                sc = std::sin(c);
   Affine rz, ry, rx, s;
   rz.r[0] = ca; rz.r[1] = -sa; rz.r[3] = sa; rz.r[4] = ca;
   ry.r[0] = cb; ry.r[2] = sb; ry.r[6] = -sb; ry.r[8] = cb;
   rx.r[4] = cc; rx.r[5] = -sc; rx.r[7] = sc; rx.r[8] = cc;
   s.r[0] = s.r[4] = s.r[8] = scale;
   return s.Then(rx).Then(ry).Then(rz);
}

// Moves a right-hand operand out of every alignment with the left one: it is grown so each face of
// its bounding box moves outward by `delta` (in the operand's own frame; per axis, so a thin
// plate's faces move as far as a thick block's), and shifted by up to half of that in a direction
// that is not along any axis.
//
// The growth separates coincident faces. The shift is for what growth cannot move: growing about
// the operand's centre leaves every plane through that centre where it was, and operands are very
// often centred on each other's symmetry planes — a bore through the middle of a plate. Their
// edges then cross exactly, edge on edge, which RootCsg resolves no better than coincident faces.
// Measured on a collider detector: annular end plates with a cylinder bored through on the plane y = 0 came back
// with a strip of faces missing along that plane.
//
// The shift is at most half the growth, so every face still ends up at least half of `delta`
// (five times RootCsg's tolerance) outside where it was. And the whole displacement stays several
// times below the weld that closes it afterwards, at any nesting depth: doubling the growth to make
// room for the shift was tried, reached the weld tolerance in booleans nested five deep, and left
// 60 of that detector's solids open that had been closed.
Affine RightOperandNudge(TGeoShape *right, int depth, double delta)
{
   Affine a;
   // A slightly different offset per nesting level (steps of twice RootCsg's tolerance), so
   // operands that coincide with each other at different levels of the tree are separated too.
   const double d = delta * (1 + 0.2 * depth);
   static const bool noShift = std::getenv("ROOTBRIDGE_NO_NUDGE_SHIFT") != nullptr; // for measuring the shift's effect
   const double k = noShift ? 0.0 : 1.0;
   const double shift[3] = {0.26 * d * k, 0.42 * d * k, 0.50 * d * k};
   auto *box = dynamic_cast<TGeoBBox *>(right);
   for (int i = 0; i < 3; ++i) {
      double factor = 1, centre = 0;
      if (box) {
         const double half = i == 0 ? box->GetDX() : i == 1 ? box->GetDY() : box->GetDZ();
         factor = half > d ? 1 + d / half : 2.0;
         centre = box->GetOrigin()[i];
      }
      a.r[i * 3 + i] = factor;
      a.t[i] = centre * (1 - factor) + shift[i];
   }
   return a;
}

std::unique_ptr<RootCsg::TBaseMesh> BuildCsg(const Affine &placement, TGeoShape *shape, std::string &why,
                                             double delta, const TessellationPolicy &policy, int &segments, int depth = 0)
{
   if (!shape) {
      why = "null-operand";
      return nullptr;
   }
   if (auto *scaled = dynamic_cast<TGeoScaledShape *>(shape))
      return BuildCsg(placement.Then(Affine::From(scaled->GetScale())), scaled->GetShape(), why, delta, policy, segments, depth);

   if (auto *composite = dynamic_cast<TGeoCompositeShape *>(shape)) {
      TGeoBoolNode *node = composite->GetBoolNode();
      if (!node) {
         why = "composite-without-node";
         return nullptr;
      }
      auto left = BuildCsg(placement.Then(Affine::From(node->GetLeftMatrix())), node->GetLeftShape(), why,
                           delta, policy, segments, depth + 1);
      if (!left)
         return nullptr;
      const Affine rightPlacement = placement.Then(Affine::From(node->GetRightMatrix()))
                                       .Then(RightOperandNudge(node->GetRightShape(), depth, delta));
      auto right = BuildCsg(rightPlacement, node->GetRightShape(), why, delta, policy, segments, depth + 1);
      if (!right)
         return nullptr;

      RootCsg::TBaseMesh *result = nullptr;
      switch (node->GetBooleanOperator()) {
      case TGeoBoolNode::kGeoUnion: result = RootCsg::BuildUnion(left.get(), right.get()); break;
      case TGeoBoolNode::kGeoIntersection: result = RootCsg::BuildIntersection(left.get(), right.get()); break;
      case TGeoBoolNode::kGeoSubtraction: result = RootCsg::BuildDifference(left.get(), right.get()); break;
      }
      if (!result)
         why = "csg-failed";
      return std::unique_ptr<RootCsg::TBaseMesh>(result);
   }

   // `segments` arrives holding the count shared by every operand of this boolean.
   ApplySegments(shape, policy, segments);
   std::unique_ptr<TBuffer3D> raw(shape->MakeBuffer3D());
   PolyMesh operand;
   if (!raw || !DecodeBuffer(*raw, operand)) {
      why = std::string(NoBufferReason(shape)) + "-operand";
      return nullptr;
   }
   for (size_t i = 0; i < operand.v.size() / 3; ++i)
      placement.Apply(&operand.v[i * 3]);

   // RootCsg is never given ROOT's raw buffer. It takes each polygon's plane from its first
   // vertices and decides inside/outside from the plane of the nearest polygon a ray hits, so a
   // polygon with coincident points poisons every fragment classified against it. Measured: an
   // elliptical tube cut by a box kept a fragment of the box lying outside the tube, because the
   // tube's cap polygons carry two coincident points on the axis. Operands are therefore welded
   // and triangulated first: every face RootCsg sees is a proper triangle with a real plane.
   Weld(operand, kWeldExact);
   std::vector<uint32_t> triangles;
   for (const auto &loop : operand.polys)
      TriangulateLoop(operand, loop, triangles);

   double lo[3] = {1e300, 1e300, 1e300}, hi[3] = {-1e300, -1e300, -1e300};
   for (size_t i = 0; i < operand.v.size() / 3; ++i)
      for (int c = 0; c < 3; ++c) {
         lo[c] = std::min(lo[c], operand.v[i * 3 + c]);
         hi[c] = std::max(hi[c], operand.v[i * 3 + c]);
      }
   const double extent = std::max({hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2], 1e-12});
   const double minDoubleArea = extent * extent * 1e-14;
   const bool mirrored = placement.Determinant() < 0; // a reflection turns the surface inside out

   std::vector<uint32_t> kept;
   kept.reserve(triangles.size());
   for (size_t t = 0; t < triangles.size() / 3; ++t) {
      uint32_t a = triangles[t * 3], b = triangles[t * 3 + 1], c = triangles[t * 3 + 2];
      const V3 n = Cross(operand.At(b) - operand.At(a), operand.At(c) - operand.At(a));
      if (a == b || b == c || c == a || Dot(n, n) < minDoubleArea * minDoubleArea)
         continue;
      if (mirrored)
         std::swap(b, c);
      kept.insert(kept.end(), {a, b, c});
   }
   if (kept.empty()) {
      why = "empty-operand";
      return nullptr;
   }

   // Back into the only form RootCsg accepts. Each triangle (a, b, c) becomes the three segments
   // (a,c), (c,b), (b,a): RootCsg walks a polygon's segments last to first, which reads them back
   // as a, b, c.
   const UInt_t nPnts = UInt_t(operand.v.size() / 3), nTris = UInt_t(kept.size() / 3);
   TBuffer3D clean(TBuffer3DTypes::kGeneric, nPnts, nPnts * 3, nTris * 3, nTris * 9, nTris, nTris * 5);
   std::copy(operand.v.begin(), operand.v.end(), clean.fPnts);
   for (UInt_t t = 0; t < nTris; ++t) {
      const Int_t a = Int_t(kept[t * 3]), b = Int_t(kept[t * 3 + 1]), c = Int_t(kept[t * 3 + 2]);
      const Int_t ends[3][2] = {{a, c}, {c, b}, {b, a}};
      for (int k = 0; k < 3; ++k) {
         Int_t *seg = clean.fSegs + (t * 3 + k) * 3;
         seg[0] = 0;
         seg[1] = ends[k][0];
         seg[2] = ends[k][1];
      }
      Int_t *pol = clean.fPols + t * 5;
      pol[0] = 0;
      pol[1] = 3;
      pol[2] = Int_t(t * 3);
      pol[3] = Int_t(t * 3 + 1);
      pol[4] = Int_t(t * 3 + 2);
   }
   return std::unique_ptr<RootCsg::TBaseMesh>(RootCsg::ConvertToMesh(clean));
}

void FromCsg(const RootCsg::TBaseMesh &mesh, const Affine &fromWork, PolyMesh &out)
{
   const UInt_t nv = mesh.NumberOfVertices(), np = mesh.NumberOfPolys();
   out.v.resize(size_t(nv) * 3);
   for (UInt_t i = 0; i < nv; ++i) {
      const Double_t *p = mesh.GetVertex(i);
      out.v[i * 3] = p[0];
      out.v[i * 3 + 1] = p[1];
      out.v[i * 3 + 2] = p[2];
      fromWork.Apply(&out.v[i * 3]);
   }
   out.polys.clear();
   out.polys.reserve(np);
   for (UInt_t p = 0; p < np; ++p) {
      const UInt_t n = mesh.SizeOfPoly(p);
      std::vector<uint32_t> loop(n);
      for (UInt_t k = 0; k < n; ++k)
         loop[k] = uint32_t(mesh.GetVertexIndex(p, k));
      out.polys.push_back(std::move(loop));
   }
}
#endif

// ---------------------------------------------------------------------------------------------
// Welding. TGeo emits coincident points with different indices wherever a radius is zero (the
// apex of a cone, the axis of a solid tube), and RootCsg duplicates vertices along cuts. Topology
// is only meaningful after they are merged.
// ---------------------------------------------------------------------------------------------

struct KeyHash {
   size_t operator()(const std::array<long long, 3> &k) const
   {
      size_t h = 1469598103934665603ull;
      for (long long c : k) {
         h ^= size_t(c);
         h *= 1099511628211ull;
      }
      return h;
   }
};

// Greedy clustering on a grid of cell size = tolerance, looking in the 27 neighbouring cells so
// two points closer than the tolerance merge even when a cell boundary falls between them.
void Weld(PolyMesh &mesh, double relativeTolerance)
{
   const size_t n = mesh.v.size() / 3;
   if (!n)
      return;
   double lo[3] = {1e300, 1e300, 1e300}, hi[3] = {-1e300, -1e300, -1e300};
   for (size_t i = 0; i < n; ++i)
      for (int c = 0; c < 3; ++c) {
         lo[c] = std::min(lo[c], mesh.v[i * 3 + c]);
         hi[c] = std::max(hi[c], mesh.v[i * 3 + c]);
      }
   const double extent = std::max({hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2], 1e-12});
   const double tolerance = extent * relativeTolerance;

   std::unordered_map<std::array<long long, 3>, std::vector<uint32_t>, KeyHash> grid;
   std::vector<uint32_t> remap(n);
   std::vector<double> kept;
   kept.reserve(mesh.v.size());
   for (size_t i = 0; i < n; ++i) {
      const double *p = &mesh.v[i * 3];
      std::array<long long, 3> cell{};
      for (int c = 0; c < 3; ++c)
         cell[c] = (long long)std::floor((p[c] - lo[c]) / tolerance);

      long long best = -1;
      double bestDistance2 = tolerance * tolerance;
      for (long long dx = -1; dx <= 1; ++dx)
         for (long long dy = -1; dy <= 1; ++dy)
            for (long long dz = -1; dz <= 1; ++dz) {
               auto found = grid.find({cell[0] + dx, cell[1] + dy, cell[2] + dz});
               if (found == grid.end())
                  continue;
               for (uint32_t candidate : found->second) {
                  const double *q = &kept[candidate * 3];
                  const double d2 = (p[0] - q[0]) * (p[0] - q[0]) + (p[1] - q[1]) * (p[1] - q[1]) +
                                    (p[2] - q[2]) * (p[2] - q[2]);
                  if (d2 <= bestDistance2) {
                     bestDistance2 = d2;
                     best = candidate;
                  }
               }
            }
      if (best < 0) {
         best = (long long)(kept.size() / 3);
         kept.insert(kept.end(), {p[0], p[1], p[2]});
         grid[cell].push_back(uint32_t(best));
      }
      remap[i] = uint32_t(best);
   }
   mesh.v = std::move(kept);

   for (auto &loop : mesh.polys) {
      std::vector<uint32_t> cleaned;
      cleaned.reserve(loop.size());
      for (uint32_t p : loop) {
         const uint32_t q = remap[p];
         if (cleaned.empty() || cleaned.back() != q)
            cleaned.push_back(q);
      }
      while (cleaned.size() > 1 && cleaned.front() == cleaned.back())
         cleaned.pop_back();
      loop = std::move(cleaned);
   }
}

// ---------------------------------------------------------------------------------------------
// T-junctions. RootCsg splits a face where the other operand cuts it but leaves the neighbouring
// face whole, so the neighbour's long edge passes straight through the new vertices. The surface
// is watertight to the eye and open to any edge-based test (and to the cutaway's cap logic, and
// to shading, which cracks along such edges). Each vertex lying on another polygon's open edge is
// inserted into that edge; ear clipping copes with the resulting collinear corners.
// ---------------------------------------------------------------------------------------------

uint64_t EdgeKey(uint32_t a, uint32_t b)
{
   return (uint64_t(std::min(a, b)) << 32) | std::max(a, b);
}

size_t ResolveTJunctions(PolyMesh &mesh, double relativeTolerance)
{
   std::unordered_map<uint64_t, int> use;
   for (const auto &loop : mesh.polys)
      for (size_t k = 0; k < loop.size(); ++k)
         ++use[EdgeKey(loop[k], loop[(k + 1) % loop.size()])];

   std::vector<uint32_t> openVerts;
   size_t openEdges = 0;
   {
      std::vector<bool> marked(mesh.v.size() / 3, false);
      for (auto &[key, count] : use) {
         if (count == 2)
            continue;
         ++openEdges;
         for (uint32_t p : {uint32_t(key >> 32), uint32_t(key & 0xffffffffu)})
            if (!marked[p]) {
               marked[p] = true;
               openVerts.push_back(p);
            }
      }
   }
   // Quadratic in the open boundary, which is short for anything but a pathological result.
   if (openVerts.empty() || double(openEdges) * double(openVerts.size()) > 2e8)
      return 0;

   double lo[3] = {1e300, 1e300, 1e300}, hi[3] = {-1e300, -1e300, -1e300};
   for (size_t i = 0; i < mesh.v.size() / 3; ++i)
      for (int c = 0; c < 3; ++c) {
         lo[c] = std::min(lo[c], mesh.v[i * 3 + c]);
         hi[c] = std::max(hi[c], mesh.v[i * 3 + c]);
      }
   const double extent = std::max({hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2], 1e-12});
   const double tolerance = extent * relativeTolerance;

   size_t inserted = 0;
   std::vector<std::pair<double, uint32_t>> onEdge;
   for (auto &loop : mesh.polys) {
      std::vector<uint32_t> rebuilt;
      rebuilt.reserve(loop.size());
      for (size_t k = 0; k < loop.size(); ++k) {
         const uint32_t a = loop[k], b = loop[(k + 1) % loop.size()];
         rebuilt.push_back(a);
         if (use[EdgeKey(a, b)] == 2)
            continue;
         const V3 pa = mesh.At(a), d = mesh.At(b) - pa;
         const double length2 = Dot(d, d);
         if (length2 <= 0)
            continue;
         onEdge.clear();
         for (uint32_t q : openVerts) {
            if (q == a || q == b)
               continue;
            const V3 w = mesh.At(q) - pa;
            const double t = Dot(w, d) / length2;
            if (t <= 1e-9 || t >= 1 - 1e-9)
               continue;
            const V3 off{w.x - t * d.x, w.y - t * d.y, w.z - t * d.z};
            if (Dot(off, off) < tolerance * tolerance)
               onEdge.emplace_back(t, q);
         }
         std::sort(onEdge.begin(), onEdge.end());
         for (auto &[t, q] : onEdge)
            if (rebuilt.back() != q) {
               rebuilt.push_back(q);
               ++inserted;
            }
      }
      loop = std::move(rebuilt);
   }
   return inserted;
}

// ---------------------------------------------------------------------------------------------
// Triangulation by ear clipping. A fan is only valid for convex polygons, and TGeoXtru emits each
// end cap as one concave n-gon, so ROOT's web viewer (which fans) draws those wrong.
// ---------------------------------------------------------------------------------------------

size_t TriangulateLoop(const PolyMesh &mesh, const std::vector<uint32_t> &loop, std::vector<uint32_t> &out)
{
   const size_t n = loop.size();
   if (n < 3)
      return 0;
   if (n == 3) {
      out.insert(out.end(), loop.begin(), loop.end());
      return 0;
   }

   // Newell normal: robust for non-convex and slightly non-planar loops.
   V3 normal;
   for (size_t i = 0; i < n; ++i) {
      const V3 a = mesh.At(loop[i]), b = mesh.At(loop[(i + 1) % n]);
      normal.x += (a.y - b.y) * (a.z + b.z);
      normal.y += (a.z - b.z) * (a.x + b.x);
      normal.z += (a.x - b.x) * (a.y + b.y);
   }
   const double ax = std::fabs(normal.x), ay = std::fabs(normal.y), az = std::fabs(normal.z);
   auto fan = [&]() {
      for (size_t i = 1; i + 1 < n; ++i)
         out.insert(out.end(), {loop[0], loop[i], loop[i + 1]});
   };
   if (ax + ay + az < 1e-300) {
      fan();
      return 1;
   }

   // Project along the dominant axis so the loop is counter-clockwise in 2D.
   int drop = (ax >= ay && ax >= az) ? 0 : (ay >= az ? 1 : 2);
   const double sign = (drop == 0 ? normal.x : drop == 1 ? normal.y : normal.z) > 0 ? 1.0 : -1.0;
   std::vector<std::array<double, 2>> p(n);
   for (size_t i = 0; i < n; ++i) {
      const V3 q = mesh.At(loop[i]);
      double u, v;
      if (drop == 0) { u = q.y; v = q.z; }
      else if (drop == 1) { u = q.z; v = q.x; }
      else { u = q.x; v = q.y; }
      p[i] = {u, sign * v};
   }
   auto cross2 = [&](size_t a, size_t b, size_t c) {
      return (p[b][0] - p[a][0]) * (p[c][1] - p[a][1]) - (p[b][1] - p[a][1]) * (p[c][0] - p[a][0]);
   };

   std::vector<size_t> ring(n);
   for (size_t i = 0; i < n; ++i)
      ring[i] = i;

   size_t fallbacks = 0;
   while (ring.size() > 3) {
      bool clipped = false;
      const size_t m = ring.size();
      for (size_t i = 0; i < m; ++i) {
         const size_t a = ring[(i + m - 1) % m], b = ring[i], c = ring[(i + 1) % m];
         if (cross2(a, b, c) <= 0)
            continue; // reflex or degenerate corner
         bool empty = true;
         for (size_t k = 0; k < m && empty; ++k) {
            const size_t q = ring[k];
            if (q == a || q == b || q == c)
               continue;
            if (loop[q] == loop[a] || loop[q] == loop[b] || loop[q] == loop[c])
               continue;
            if (cross2(a, b, q) >= 0 && cross2(b, c, q) >= 0 && cross2(c, a, q) >= 0)
               empty = false;
         }
         if (!empty)
            continue;
         out.insert(out.end(), {loop[a], loop[b], loop[c]});
         ring.erase(ring.begin() + i);
         clipped = true;
         break;
      }
      if (!clipped) {
         // Degenerate input (collinear runs, self-touching loop). Fan what is left and say so.
         for (size_t i = 1; i + 1 < ring.size(); ++i)
            out.insert(out.end(), {loop[ring[0]], loop[ring[i]], loop[ring[i + 1]]});
         ring.clear();
         fallbacks = 1;
      }
   }
   if (ring.size() == 3)
      out.insert(out.end(), {loop[ring[0]], loop[ring[1]], loop[ring[2]]});
   return fallbacks;
}

// ---------------------------------------------------------------------------------------------
// Topology: closedness, orientation, repair.
// ---------------------------------------------------------------------------------------------

struct EdgeUse {
   uint32_t forward = 0, backward = 0; // times traversed low->high and high->low
   uint32_t tri[2] = {0, 0};
};

using EdgeMap = std::unordered_map<uint64_t, EdgeUse>;

EdgeMap BuildEdges(const std::vector<uint32_t> &idx)
{
   EdgeMap edges;
   edges.reserve(idx.size());
   for (size_t t = 0; t < idx.size() / 3; ++t)
      for (int k = 0; k < 3; ++k) {
         const uint32_t a = idx[t * 3 + k], b = idx[t * 3 + (k + 1) % 3];
         EdgeUse &use = edges[EdgeKey(a, b)];
         const uint32_t count = use.forward + use.backward;
         if (count < 2)
            use.tri[count] = uint32_t(t);
         (a < b ? use.forward : use.backward)++;
      }
   return edges;
}

// Watertight and consistently wound, stated correctly.
//
// A surface encloses a volume when it has no boundary: every edge is used by an even number of
// triangles. Usually that number is two, but a solid may touch itself along a line — a cut-out
// exactly tangent to a face, two parts of a union meeting edge to edge — and there four (or six)
// triangles share the edge. Such "pinch" edges are closed. Demanding exactly two, as this code
// first did, called 243 of one detector's solids open over a single pinch edge each.
//
// It is consistently wound when every edge is traversed as often one way as the other.
void Classify(const EdgeMap &edges, bool &closed, bool &oriented, size_t *openEdges = nullptr, size_t *pinchEdges = nullptr)
{
   size_t open = 0, pinch = 0;
   oriented = true;
   for (auto &[key, use] : edges) {
      const uint32_t uses = use.forward + use.backward;
      if (uses % 2 != 0)
         ++open;
      else if (use.forward != use.backward)
         oriented = false;
      if (uses > 2 && uses % 2 == 0)
         ++pinch;
   }
   closed = !edges.empty() && open == 0;
   oriented = oriented && closed;
   if (openEdges)
      *openEdges = open;
   if (pinchEdges)
      *pinchEdges = pinch;
}

bool HasDirectedEdge(const std::vector<uint32_t> &idx, uint32_t tri, uint32_t a, uint32_t b)
{
   for (int k = 0; k < 3; ++k)
      if (idx[tri * 3 + k] == a && idx[tri * 3 + (k + 1) % 3] == b)
         return true;
   return false;
}

// Makes winding consistent across every two-triangle edge by flood fill. Within each connected
// component the orientation kept is the one most of ROOT's triangles already had, since ROOT's
// buffers are mostly right and a hollow solid legitimately has an inward-facing inner surface.
// Returns false if the surface cannot be consistently oriented.
bool RepairOrientation(std::vector<uint32_t> &idx, const EdgeMap &edges)
{
   const size_t nTri = idx.size() / 3;
   std::vector<int8_t> state(nTri, 0); // 0 unvisited, +1 kept, -1 flipped
   bool consistent = true;

   for (size_t seed = 0; seed < nTri; ++seed) {
      if (state[seed])
         continue;
      std::vector<uint32_t> component;
      std::queue<uint32_t> frontier;
      state[seed] = 1;
      frontier.push(uint32_t(seed));
      while (!frontier.empty()) {
         const uint32_t t = frontier.front();
         frontier.pop();
         component.push_back(t);
         for (int k = 0; k < 3; ++k) {
            uint32_t a = idx[t * 3 + k], b = idx[t * 3 + (k + 1) % 3];
            auto found = edges.find(EdgeKey(a, b));
            if (found == edges.end() || found->second.forward + found->second.backward != 2)
               continue;
            const uint32_t other = found->second.tri[0] == t ? found->second.tri[1] : found->second.tri[0];
            if (other == t)
               continue;
            // In t's *effective* winding the edge runs a->b (or b->a if t is flipped). A
            // consistent neighbour runs it the other way.
            const bool tRunsAB = state[t] > 0;
            const bool otherRunsAB = HasDirectedEdge(idx, other, a, b);
            const int8_t wanted = (otherRunsAB == tRunsAB) ? int8_t(-1) : int8_t(1);
            if (!state[other]) {
               state[other] = wanted;
               frontier.push(other);
            } else if (state[other] != wanted) {
               consistent = false;
            }
         }
      }
      size_t flipped = 0;
      for (uint32_t t : component)
         if (state[t] < 0)
            ++flipped;
      const bool invert = flipped * 2 > component.size();
      for (uint32_t t : component)
         if ((state[t] < 0) != invert)
            std::swap(idx[t * 3 + 1], idx[t * 3 + 2]);
   }
   return consistent;
}

double SignedVolume(const TriMesh &mesh)
{
   double six = 0;
   for (size_t t = 0; t < mesh.indices.size() / 3; ++t) {
      const double *a = &mesh.positions[mesh.indices[t * 3] * 3];
      const double *b = &mesh.positions[mesh.indices[t * 3 + 1] * 3];
      const double *c = &mesh.positions[mesh.indices[t * 3 + 2] * 3];
      six += Dot({a[0], a[1], a[2]}, Cross({b[0], b[1], b[2]}, {c[0], c[1], c[2]}));
   }
   return six / 6.0;
}

// Polygons -> a checked triangle mesh: weld, close T-junctions, triangulate, cancel folds, examine
// the topology, settle the winding. `weld` is relative to the solid's extent.
MeshStats Finish(PolyMesh polys, double weld, const std::string &route, const char *name, TriMesh &mesh)
{
   MeshStats stats;
   stats.route = route;
   stats.weld = weld;
   Weld(polys, weld);
   // A vertex is taken to lie on an edge only if it is as close as two points that would have been
   // welded. Any wider and a vertex on the far side of a thin sliver is inserted into the near
   // side's edge, which tears the sliver instead of leaving it alone.
   stats.tJunctions = ResolveTJunctions(polys, 2 * weld);

   std::vector<uint32_t> idx;
   for (const auto &loop : polys.polys)
      stats.earFallbacks += TriangulateLoop(polys, loop, idx);

   // Drop triangles that welding collapsed to a line or a point, and cancel folds: two triangles
   // on the same three vertices facing opposite ways enclose nothing (a closed-up offset lip),
   // and two facing the same way are one face stored twice.
   std::vector<uint32_t> kept;
   kept.reserve(idx.size());
   {
      struct Stack {
         int net = 0;              // faces in canonical winding minus faces in the reverse
         uint32_t canonical[3]{};
      };
      std::unordered_map<std::array<long long, 3>, Stack, KeyHash> stacks;
      std::vector<std::array<long long, 3>> order;
      for (size_t t = 0; t < idx.size() / 3; ++t) {
         uint32_t tri[3] = {idx[t * 3], idx[t * 3 + 1], idx[t * 3 + 2]};
         if (tri[0] == tri[1] || tri[1] == tri[2] || tri[2] == tri[0])
            continue;
         // Rotate the smallest index to the front; winding is then decided by the other two.
         const int first = int(std::min_element(tri, tri + 3) - tri);
         const uint32_t a = tri[first], b = tri[(first + 1) % 3], c = tri[(first + 2) % 3];
         const std::array<long long, 3> key{a, std::min(b, c), std::max(b, c)};
         auto [it, added] = stacks.try_emplace(key);
         if (added) {
            order.push_back(key);
            it->second.canonical[0] = a;
            it->second.canonical[1] = std::min(b, c);
            it->second.canonical[2] = std::max(b, c);
         }
         it->second.net += (b < c) ? 1 : -1;
      }
      for (const auto &key : order) {
         const Stack &stack = stacks[key];
         if (stack.net > 0)
            kept.insert(kept.end(), {stack.canonical[0], stack.canonical[1], stack.canonical[2]});
         else if (stack.net < 0)
            kept.insert(kept.end(), {stack.canonical[0], stack.canonical[2], stack.canonical[1]});
      }
   }
   if (kept.empty()) {
      mesh.positions.clear();
      mesh.indices.clear();
      stats.reason = "empty-mesh";
      return stats;
   }

   EdgeMap edges = BuildEdges(kept);
   Classify(edges, stats.closed, stats.oriented, &stats.openEdges, &stats.pinchEdges);
   // Developer diagnostic: where a surface failed to close. Off unless asked for.
   // ROOTBRIDGE_TRACE_OPEN_EDGES=1 traces every solid; any other value traces the solid of that name.
   const char *trace = std::getenv("ROOTBRIDGE_TRACE_OPEN_EDGES");
   if (stats.openEdges && trace && (std::string(trace) == "1" || std::string(trace) == name)) {
      std::fprintf(stderr, "open edges of %s (%zu):\n", name, stats.openEdges);
      for (auto &[key, use] : edges) {
         if ((use.forward + use.backward) % 2 == 0)
            continue;
         const uint32_t a = uint32_t(key >> 32), b = uint32_t(key & 0xffffffffu);
         const V3 pa = polys.At(a), pb = polys.At(b), d = pb - pa;
         std::fprintf(stderr, "  uses=%u  %u(%.6f, %.6f, %.6f) - %u(%.6f, %.6f, %.6f)  length %.3g\n",
                      use.forward + use.backward, a, pa.x, pa.y, pa.z, b, pb.x, pb.y, pb.z, std::sqrt(Dot(d, d)));
      }
   }

   mesh.positions = std::move(polys.v);
   mesh.indices = std::move(kept);

   // Winding repair is tried on closed surfaces whose edges are not all traversed once each way,
   // and kept only if it does not lose enclosed volume. The guard matters: two cylinders tangent
   // along a line come back from RootCsg correctly wound but joined along that line, and
   // propagating winding across the join turned one cylinder inside out — a closed mesh with zero
   // volume. Where the faces ROOT delivered already enclose more, they are right and the join is
   // simply a place where two sheets of surface touch.
   if (stats.closed && !stats.oriented) {
      const double delivered = std::fabs(SignedVolume(mesh));
      std::vector<uint32_t> attempt = mesh.indices;
      if (RepairOrientation(attempt, edges)) {
         TriMesh candidate{mesh.positions, attempt};
         bool closedAgain = false, orientedNow = false;
         Classify(BuildEdges(attempt), closedAgain, orientedNow);
         if (orientedNow && std::fabs(SignedVolume(candidate)) >= delivered * (1 - 1e-9)) {
            mesh.indices = std::move(attempt);
            stats.repaired = true;
            stats.oriented = true;
         }
      }
   }

   double volume = SignedVolume(mesh);
   if (volume < 0) {
      for (size_t t = 0; t < mesh.indices.size() / 3; ++t)
         std::swap(mesh.indices[t * 3 + 1], mesh.indices[t * 3 + 2]);
      volume = -volume;
      stats.flipped = true;
   }

   stats.ok = !mesh.indices.empty();
   if (!stats.ok)
      stats.reason = "empty-mesh";
   stats.vertices = mesh.positions.size() / 3;
   stats.triangles = mesh.indices.size() / 3;
   stats.volume = volume;
   return stats;
}

} // namespace

MeshStats Tessellate(TGeoShape *shape, TriMesh &mesh, const TessellationPolicy &policy)
{
   MeshStats stats;
   mesh.positions.clear();
   mesh.indices.clear();
   if (!shape) {
      stats.reason = "null-shape";
      return stats;
   }

   PolyMesh polys;
   const bool isComposite = dynamic_cast<TGeoCompositeShape *>(shape) != nullptr;
   const auto *scaled = dynamic_cast<TGeoScaledShape *>(shape);
   const bool scaledComposite = scaled && dynamic_cast<TGeoCompositeShape *>(scaled->GetShape());

   if (isComposite || scaledComposite) {
      stats.route = "csg";
#if RB_HAS_CSG
      double extent = 0;
      if (auto *box = dynamic_cast<TGeoBBox *>(shape))
         extent = 2 * std::max({box->GetDX(), box->GetDY(), box->GetDZ()});
      if (!(extent > 0) || !std::isfinite(extent))
         extent = 1;
      const double toWork = kCsgWorkExtent / extent;
      const Affine work = CsgWorkFrame(toWork);

      std::string why;
      int segments = FinestSegments(shape, policy);
      auto csg = BuildCsg(work, shape, why, kCsgNudge / toWork, policy, segments);
      stats.segments = segments;
      if (!csg) {
         stats.reason = why.empty() ? "csg-failed" : why;
         return stats;
      }
      FromCsg(*csg, work.Inverse(), polys);
#else
      stats.reason = "csg-unavailable";
      return stats;
#endif
   } else {
      stats.route = "buffer";
      stats.segments = ApplySegments(shape, policy);
      std::unique_ptr<TBuffer3D> buffer(shape->MakeBuffer3D());
      if (!buffer) {
         stats.reason = NoBufferReason(shape);
         return stats;
      }
      if (!DecodeBuffer(*buffer, polys)) {
         stats.reason = "bad-buffer";
         return stats;
      }
   }

   const int segmentsUsed = stats.segments;
   if (stats.route != "csg") {
      MeshStats finished = Finish(std::move(polys), kWeldExact, stats.route, shape->GetName(), mesh);
      finished.segments = segmentsUsed;
      return finished;
   }

   // Boolean results are welded as finely as closes them. kWeldBooleanDebris is enough unless a
   // cut passes through a degenerate point of an operand — the centre of an elliptical tube's cap,
   // the pole of an ellipsoid — where RootCsg leaves fragments up to ~1e-6 of the solid across.
   // Then, and only then, a coarser weld is tried, and kept only if it closes the surface without
   // changing what it encloses; a solid with genuinely thin walls is never welded coarsely.
   MeshStats best = Finish(polys, kWeldBooleanDebris, stats.route, shape->GetName(), mesh);
   if (best.ok && !best.closed) {
      for (double weld : {10 * kWeldBooleanDebris, 100 * kWeldBooleanDebris}) {
         TriMesh candidate;
         MeshStats attempt = Finish(polys, weld, stats.route, shape->GetName(), candidate);
         if (attempt.ok && attempt.closed && std::fabs(attempt.volume - best.volume) <= 1e-3 * best.volume) {
            best = attempt;
            best.weld = weld;
            mesh = std::move(candidate);
            break;
         }
      }
   }
   best.segments = segmentsUsed;
   return best;
}

} // namespace rb
