// root-bridge raycast <geometry> --out <file> --center x,y,z --dir x,y,z --up x,y,z
//                     --width W --height H --pixels NX,NY [--vis-level L]
//                     [--section AXIS,AZIMUTH,HALF] [--slab AXIS,OFFSET,SIDE] [--cut-depth D]
//                     [--spheres X,Y,Z,R[;X,Y,Z,R...]]
//
// A reference picture made by ROOT itself, with no triangles involved: parallel rays are sent
// through the geometry with TGeoNavigator, which works on the solids' analytic definitions, and
// the distance to the first drawn surface is recorded for each pixel. Unity renders the same view
// from its triangles; where the two disagree, the triangles (or the frame mapping, or the
// visibility rule) are wrong. This is what makes "the detector is drawn correctly" a number.
//
// The camera is given in the detector's frame, in centimetres: `center` is the middle of the image
// plane, `dir` the viewing direction, `up` the image's vertical; width and height are the size of
// the image on that plane. Rays start one world-diagonal behind the plane. The image's horizontal
// axis is dir x up, which is "right" for a viewer in a right-handed frame.
//
// Output: NX * NY float32, row 0 at the bottom, each the distance in centimetres from the starting
// plane to the first drawn surface, or -1 where the ray meets nothing drawn; then NX * NY int32
// naming the volume met, as indices into the answer's "volumes" list.
//
// With --section, a wedge about an axis through the origin is removed first: AXIS is 0, 1 or 2 for
// x, y, z; AZIMUTH is the direction of the wedge's middle about that axis and HALF is half its
// opening, both in radians. Azimuth is measured from the next axis toward the one after (for z:
// from x toward y). With --slab, everything on one side of a plane across an axis is removed: the
// plane is where that axis' coordinate is OFFSET (centimetres), and SIDE is +1 to remove what lies
// beyond it and -1 to remove what lies before it. With --cut-depth, everything nearer the viewer than a plane across the view is
// removed too: the plane lies D centimetres beyond the image plane's centre, along the viewing
// direction (D may be negative). With --spheres, so is everything inside each sphere (centre and
// radius in centimetres). A ray then stops at the first drawn point that is not removed,
// which is either a solid's own surface or the place where the ray comes out of what was removed
// inside a solid: the solid's cut face. A third image says which: NX * NY int32, 1 on a cut face.
//
// "Drawn" follows the same rule as the Unity renderer, which is ROOT's default: descend to the
// visibility level; a volume is drawn if it is visible and either has no daughters, or is at the
// last level, or does not show its daughters; the world is not drawn.
#include "Commands.h"
#include "GeoLoad.h"
#include "Output.h"

#include <TClass.h>
#include <TGeoBBox.h>
#include <TGeoManager.h>
#include <TGeoNavigator.h>
#include <TGeoNode.h>
#include <TGeoVolume.h>
#include <TMethod.h>
#include <TSystem.h>

#include <algorithm>
#include <chrono>
#include <cerrno>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <sstream>
#include <unordered_map>
#include <vector>

namespace rb {

namespace {

bool ParseVector(const std::string &text, double out[], int count)
{
   std::stringstream stream(text);
   std::string item;
   for (int i = 0; i < count; ++i) {
      if (!std::getline(stream, item, ','))
         return false;
      char *end = nullptr;
      out[i] = std::strtod(item.c_str(), &end);
      if (end == item.c_str())
         return false;
   }
   return true;
}

// Can ROOT's navigator be trusted for this solid?
//
// Not every solid can be navigated. TGeoTessellated, by its own documentation, "does not provide
// navigation functionality": it inherits inside/outside tests from its bounding box, so a ray
// "hits" a CAD-meshed part wherever it hits the part's box. A reference that is wrong there must
// say so. The test asks ROOT's dictionary rather than naming classes: a solid whose Contains() is
// the bounding box's own, without being a box, has no navigation of its own.
bool HasOwnNavigation(TGeoVolume *volume)
{
   TGeoShape *shape = volume->GetShape();
   TClass *cls = shape ? shape->IsA() : nullptr;
   if (!cls || cls == TGeoBBox::Class())
      return true;
   TMethod *contains = cls->GetMethodAllAny("Contains");
   return !contains || contains->GetClass() != TGeoBBox::Class();
}

// What is removed from the geometry before it is looked at: a wedge about an axis through the
// origin, everything on the near side of a plane, and the insides of spheres.
struct Section {
   bool wedge = false;
   int axis = 2;
   double azimuth = 0, half = 0;
   bool plane = false;
   double normal[3] = {0, 0, 1}; // unit; points with normal . p < offset are removed
   double offset = 0;
   // A plane across an axis: points with (p[slabAxis] - slabOffset) * slabSide > 0 are removed.
   bool slab = false;
   int slabAxis = 2;
   double slabOffset = 0, slabSide = 1;
   struct Sphere {
      double centre[3], radius;
   };
   std::vector<Sphere> spheres;

   bool On() const { return wedge || slab || plane || !spheres.empty(); }

   // The two coordinates that turn about the axis, ordered so that u x v points along it.
   void Around(const double p[3], double &u, double &v) const
   {
      u = p[(axis + 1) % 3];
      v = p[(axis + 2) % 3];
   }

   bool Removes(const double p[3]) const
   {
      if (plane && normal[0] * p[0] + normal[1] * p[1] + normal[2] * p[2] < offset)
         return true;
      if (slab && (p[slabAxis] - slabOffset) * slabSide > 0)
         return true;
      for (const Sphere &sphere : spheres) {
         const double x = p[0] - sphere.centre[0], y = p[1] - sphere.centre[1], z = p[2] - sphere.centre[2];
         if (x * x + y * y + z * z < sphere.radius * sphere.radius)
            return true;
      }
      if (!wedge)
         return false;
      double u, v;
      Around(p, u, v);
      double d = std::atan2(v, u) - azimuth;
      d -= 2 * M_PI * std::floor((d + M_PI) / (2 * M_PI));
      return std::fabs(d) < half;
   }

   // Where a ray crosses the plane, the planes of the wedge's two sides and the spheres: the only
   // places along it where "removed" can change. Unsorted.
   void Crossings(const double start[3], const double dir[3], std::vector<double> &out) const
   {
      out.clear();
      for (const Sphere &sphere : spheres) {
         const double o[3] = {start[0] - sphere.centre[0], start[1] - sphere.centre[1], start[2] - sphere.centre[2]};
         const double b = o[0] * dir[0] + o[1] * dir[1] + o[2] * dir[2];
         const double inRoot = b * b - (o[0] * o[0] + o[1] * o[1] + o[2] * o[2] - sphere.radius * sphere.radius);
         if (inRoot > 0) {
            out.push_back(-b - std::sqrt(inRoot));
            out.push_back(-b + std::sqrt(inRoot));
         }
      }
      if (plane) {
         const double approach = normal[0] * dir[0] + normal[1] * dir[1] + normal[2] * dir[2];
         if (std::fabs(approach) > 1e-14)
            out.push_back((offset - (normal[0] * start[0] + normal[1] * start[1] + normal[2] * start[2])) / approach);
      }
      if (slab && std::fabs(dir[slabAxis]) > 1e-14)
         out.push_back((slabOffset - start[slabAxis]) / dir[slabAxis]);
      if (wedge) {
         double ou, ov, du, dv;
         Around(start, ou, ov);
         Around(dir, du, dv);
         for (int k = 0; k < 2; ++k) {
            const double phi = azimuth + (k == 0 ? -half : half);
            const double nu = -std::sin(phi), nv = std::cos(phi); // normal of that side's plane
            const double approach = nu * du + nv * dv;
            if (std::fabs(approach) > 1e-14)
               out.push_back(-(nu * ou + nv * ov) / approach);
         }
      }
   }

   // The first distance in [from, to] at which the ray is not removed, or -1 if all of it is.
   double FirstKept(const double start[3], const double dir[3], double from, double to) const
   {
      static thread_local std::vector<double> crossings, edges;
      Crossings(start, dir, crossings);
      edges.assign(1, from);
      for (double crossing : crossings)
         if (crossing > from && crossing < to)
            edges.push_back(crossing);
      std::sort(edges.begin() + 1, edges.end());
      const int count = int(edges.size());
      edges.push_back(to);
      // Between two neighbouring edges nothing changes, so the middle speaks for the whole piece.
      for (int k = 0; k < count; ++k) {
         const double middle = 0.5 * (edges[k] + edges[k + 1]);
         const double p[3] = {start[0] + middle * dir[0], start[1] + middle * dir[1], start[2] + middle * dir[2]};
         if (!Removes(p))
            return edges[k];
      }
      return -1;
   }
};

// The drawn volume the navigator's current point is inside, or null.
TGeoVolume *DrawnVolume(TGeoNavigator *navigator, int visLevel)
{
   const int level = navigator->GetLevel();
   for (int depth = 1; depth <= level && depth <= visLevel; ++depth) {
      TGeoVolume *volume = navigator->GetMother(level - depth)->GetVolume();
      const bool showsDaughters = volume->IsVisibleDaughters() && depth < visLevel && volume->GetNdaughters() > 0;
      if (!showsDaughters)
         return volume->IsVisible() && !volume->IsAssembly() ? volume : nullptr; // the cut ends here, drawn or not
   }
   return nullptr; // in a container whose daughters are shown, but in none of them
}

} // namespace

int CmdRaycast(const Args &args)
{
   const std::string input = Positional(args);
   std::string output = OptionValue(args, "--out");
   double center[3], dir[3], up[3], pixels[2];
   if (output.empty() || !ParseVector(OptionValue(args, "--center"), center, 3) ||
       !ParseVector(OptionValue(args, "--dir"), dir, 3) || !ParseVector(OptionValue(args, "--up"), up, 3) ||
       !ParseVector(OptionValue(args, "--pixels"), pixels, 2))
      Fail("raycast needs --out, --center x,y,z, --dir x,y,z, --up x,y,z, --width, --height and --pixels nx,ny");
   const double width = std::atof(OptionValue(args, "--width").c_str());
   const double height = std::atof(OptionValue(args, "--height").c_str());
   const int nx = int(pixels[0]), ny = int(pixels[1]);
   const int visLevel = std::atoi(OptionValue(args, "--vis-level", "3").c_str());
   Section section;
   if (const std::string text = OptionValue(args, "--section"); !text.empty()) {
      double values[3];
      if (!ParseVector(text, values, 3) || values[0] < 0 || values[0] > 2 || !(values[2] > 0) || !(values[2] <= M_PI + 1e-6))
         Fail("raycast: --section needs axis,azimuth,half with axis 0, 1 or 2 and half between 0 and pi radians");
      section.wedge = true;
      section.axis = int(values[0]);
      section.azimuth = values[1];
      section.half = values[2];
   }
   if (!(width > 0) || !(height > 0) || nx < 1 || ny < 1 || nx > 8192 || ny > 8192)
      Fail("raycast: width and height must be positive and the image between 1 and 8192 pixels a side");

   {
      TString absolute = output.c_str();
      gSystem->ExpandPathName(absolute);
      if (!gSystem->IsAbsoluteFileName(absolute))
         absolute = gSystem->ConcatFileName(gSystem->WorkingDirectory(), absolute);
      output = absolute.Data();
   }

   // An orthonormal camera frame from whatever was given.
   auto normalise = [](double v[3]) {
      const double length = std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
      if (!(length > 0))
         return false;
      for (int i = 0; i < 3; ++i)
         v[i] /= length;
      return true;
   };
   if (!normalise(dir))
      Fail("raycast: --dir is the zero vector");
   const double along = up[0] * dir[0] + up[1] * dir[1] + up[2] * dir[2];
   for (int i = 0; i < 3; ++i)
      up[i] -= along * dir[i];
   if (!normalise(up))
      Fail("raycast: --up is parallel to --dir");
   const double right[3] = {dir[1] * up[2] - dir[2] * up[1], dir[2] * up[0] - dir[0] * up[2],
                            dir[0] * up[1] - dir[1] * up[0]};

   const std::string cutDepth = OptionValue(args, "--cut-depth");
   const std::string slabText = OptionValue(args, "--slab");
   const std::string sphereList = OptionValue(args, "--spheres");

   const auto started = std::chrono::steady_clock::now();
   LoadedGeometry geo = LoadGeometry(input, OptionValue(args, "--unit"));
   TGeoManager *manager = geo.manager;
   TGeoNavigator *navigator = manager->GetCurrentNavigator();
   if (!navigator)
      navigator = manager->AddNavigator();

   // Everything below is in the geometry's own length unit; the answer is converted to cm.
   const double toUnit = 1.0 / geo.toCentimetres;
   auto *world = dynamic_cast<TGeoBBox *>(manager->GetTopVolume()->GetShape());
   const double diagonal = world ? 2 * std::sqrt(world->GetDX() * world->GetDX() + world->GetDY() * world->GetDY() +
                                                 world->GetDZ() * world->GetDZ())
                                 : 1e6;
   const double back = diagonal; // how far behind the image plane the rays start
   {
      std::stringstream list(sphereList);
      std::string item;
      while (std::getline(list, item, ';')) {
         double values[4];
         if (!ParseVector(item, values, 4) || !(values[3] > 0))
            Fail("raycast: --spheres needs x,y,z,r for each sphere, separated by ';', with r positive");
         section.spheres.push_back({{values[0] * toUnit, values[1] * toUnit, values[2] * toUnit}, values[3] * toUnit});
      }
   }
   if (!slabText.empty()) {
      double values[3];
      if (!ParseVector(slabText, values, 3) || values[0] < 0 || values[0] > 2 || values[2] == 0)
         Fail("raycast: --slab needs axis,offset,side with axis 0, 1 or 2 and side +1 or -1");
      section.slab = true;
      section.slabAxis = int(values[0]);
      section.slabOffset = values[1] * toUnit;
      section.slabSide = values[2] > 0 ? 1 : -1;
   }
   if (!cutDepth.empty()) {
      section.plane = true;
      section.offset = std::atof(cutDepth.c_str()) * toUnit;
      for (int k = 0; k < 3; ++k) {
         section.normal[k] = dir[k];
         section.offset += dir[k] * center[k] * toUnit;
      }
   }

   std::vector<float> depth(size_t(nx) * ny, -1.0f);
   // Which volume each ray met, as an index into `names`: what makes a disagreement nameable.
   std::vector<int32_t> hitVolume(size_t(nx) * ny, -1);
   // With a section: 1 where the ray stopped on a solid's cut face and not on a surface of its own.
   std::vector<int32_t> onCutFace(section.On() ? size_t(nx) * ny : 0, 0);
   std::vector<std::string> names;
   std::unordered_map<TGeoVolume *, int32_t> nameIndex;
   uint64_t hits = 0, stuck = 0, cutFaces = 0;
   const int maxSteps = 100000;
   for (int j = 0; j < ny; ++j) {
      const double v = ((j + 0.5) / ny - 0.5) * height * toUnit;
      for (int i = 0; i < nx; ++i) {
         const double u = ((i + 0.5) / nx - 0.5) * width * toUnit;
         double start[3];
         for (int k = 0; k < 3; ++k)
            start[k] = center[k] * toUnit + u * right[k] + v * up[k] - back * dir[k];

         navigator->InitTrack(start, dir);
         double travelled = 0;
         bool entered = false;
         int steps = 0;
         auto record = [&](TGeoVolume *drawn, double distance) {
            auto [found, added] = nameIndex.try_emplace(drawn, int32_t(names.size()));
            if (added)
               names.emplace_back(drawn->GetName());
            hitVolume[size_t(j) * nx + i] = found->second;
            depth[size_t(j) * nx + i] = float(distance * geo.toCentimetres);
            ++hits;
         };
         for (; steps < maxSteps; ++steps) {
            TGeoVolume *drawn = nullptr;
            if (!navigator->IsOutside()) {
               entered = true;
               drawn = DrawnVolume(navigator, visLevel);
               if (drawn && !section.On()) {
                  record(drawn, travelled);
                  break;
               }
            } else if (entered) {
               break; // through the world and out the other side
            }
            navigator->FindNextBoundaryAndStep();
            const double step = navigator->GetStep();
            if (!(step < 1e20))
               break; // nothing ahead
            if (drawn) {
               // The ray is in this solid from `travelled` for `step`. What is seen of it is the
               // first of that stretch the section has left.
               const double kept = section.FirstKept(start, dir, travelled, travelled + step);
               if (kept >= 0) {
                  record(drawn, kept);
                  if (kept > travelled) {
                     onCutFace[size_t(j) * nx + i] = 1;
                     ++cutFaces;
                  }
                  break;
               }
            }
            travelled += step;
         }
         if (steps == maxSteps)
            ++stuck;
      }
   }

   FILE *file = fopen(output.c_str(), "wb");
   if (!file)
      Fail("cannot write " + output + ": " + std::strerror(errno));
   // The distances, then the volume indices, then (with a section) the cut-face flags: images of
   // the same size, one after the other.
   const bool written = fwrite(depth.data(), sizeof(float), depth.size(), file) == depth.size() &&
                        fwrite(hitVolume.data(), sizeof(int32_t), hitVolume.size(), file) == hitVolume.size() &&
                        fwrite(onCutFace.data(), sizeof(int32_t), onCutFace.size(), file) == onCutFace.size();
   if (fclose(file) != 0 || !written)
      Fail("writing " + output + " failed");

   Json out;
   out["ok"] = true;
   out["image"] = output;
   out["width"] = nx;
   out["height"] = ny;
   out["format"] = "float32 distances (row 0 at the bottom, cm from the starting plane, -1 = nothing drawn), "
                   "then int32 indices into 'volumes' (-1 = nothing drawn)"
                   "; with --section, --slab, --cut-depth or --spheres, then int32 flags (1 = the ray stopped on a cut face)";
   if (section.wedge)
      out["section"] = {{"axis", section.axis}, {"azimuth", section.azimuth}, {"half", section.half}};
   if (section.slab)
      out["slab"] = {{"axis", section.slabAxis}, {"offsetCm", section.slabOffset * geo.toCentimetres}, {"side", section.slabSide}};
   if (section.plane)
      out["cutDepthCm"] = std::atof(cutDepth.c_str());
   if (!section.spheres.empty())
      out["spheres"] = section.spheres.size();
   if (section.On())
      out["cutFaceHits"] = cutFaces;
   out["volumes"] = names;
   // Indices into `volumes` of solids ROOT can only navigate as their bounding boxes.
   Json unreliable = Json::array();
   for (auto &[volume, index] : nameIndex)
      if (!HasOwnNavigation(volume))
         unreliable.push_back(index);
   out["volumesWithoutNavigation"] = unreliable;
   out["startBehindPlaneCm"] = back * geo.toCentimetres;
   out["right"] = Json::array({right[0], right[1], right[2]});
   out["up"] = Json::array({up[0], up[1], up[2]});
   out["visLevel"] = visLevel;
   out["hits"] = hits;
   out["raysThatDidNotFinish"] = stuck;
   out["seconds"] = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
   Emit(out);
   return 0;
}

} // namespace rb
