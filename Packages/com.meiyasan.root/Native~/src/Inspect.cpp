// root-bridge inspect <geometry> [--sagitta CM | --nseg N] [--per-shape] [--no-mesh] [--no-reference]
//
// The first milestone's measuring instrument: load a geometry, count what is in it, tessellate
// every solid, and report how trustworthy the triangles are. Nothing is written but the report.
//
// Counting works on TGeo's DAG (unique volumes with daughter lists), not on the expanded tree: a
// calorimeter with 10^6 placed cells is a few thousand unique volumes, and walking placements
// would be both slow and the wrong mental model for everything downstream.
#include "Commands.h"
#include "GeoLoad.h"
#include "Mesh.h"
#include "Output.h"

#include <TColor.h>
#include <TGeoBoolNode.h>
#include <TGeoCompositeShape.h>
#include <TGeoManager.h>
#include <TGeoMaterial.h>
#include <TGeoMatrix.h>
#include <TGeoMedium.h>
#include <TGeoNode.h>
#include <TGeoScaledShape.h>
#include <TGeoShape.h>
#include <TGeoVolume.h>
#include <TClass.h>
#include <TMethod.h>
#include <TROOT.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <map>
#include <set>
#include <unordered_map>

namespace rb {

namespace {

struct Subtree {
   uint64_t nodes = 0;      // placed nodes below this volume, not counting the volume itself
   uint64_t reflected = 0;  // of those, how many sit in a mirrored frame relative to this volume
   int depth = 0;           // levels below this volume
};

// Memoised over unique volumes: cost is the size of the DAG, whatever the placement count.
const Subtree &Measure(TGeoVolume *volume, std::unordered_map<TGeoVolume *, Subtree> &memo,
                       std::vector<TGeoVolume *> &order, uint64_t &reflectingNodes)
{
   auto found = memo.find(volume);
   if (found != memo.end())
      return found->second;

   Subtree mine;
   const int n = volume->GetNdaughters();
   for (int i = 0; i < n; ++i) {
      TGeoNode *node = volume->GetNode(i);
      const Subtree child = Measure(node->GetVolume(), memo, order, reflectingNodes); // copy: memo may rehash
      const bool mirror = node->GetMatrix() && node->GetMatrix()->IsReflection();
      if (mirror)
         ++reflectingNodes;
      mine.nodes += 1 + child.nodes;
      // A mirroring placement flips the parity of everything beneath it.
      mine.reflected += mirror ? 1 + (child.nodes - child.reflected) : child.reflected;
      mine.depth = std::max(mine.depth, 1 + child.depth);
   }
   order.push_back(volume);
   return memo.emplace(volume, mine).first->second;
}

// TGeoShape::Capacity() is the reference the mesh volume is checked against, but it is not equally
// good for every class, and which classes are affected changes between ROOT versions. So the
// method is found out from the ROOT that is loaded rather than listed here:
//
//   "analytic"   the class implements Capacity() itself and returns the same value every time.
//   "sampled"    two calls disagree: ROOT is estimating by Monte Carlo (TGeoCompositeShape does,
//                "with 1% error"). The mean of several calls is used and the error is noise-limited.
//   "inherited"  the class does not implement Capacity() and gets a base class's answer — for
//                TGeoTessellated that is its bounding box. Not a reference; excluded from the check.
struct Reference {
   double volume = 0;
   const char *method = "analytic";
};

Reference ReferenceVolume(TGeoShape *shape)
{
   Reference ref;
   TClass *cls = shape->IsA();
   if (TMethod *method = cls ? cls->GetMethodAllAny("Capacity") : nullptr)
      if (method->GetClass() != cls) {
         ref.method = "inherited";
         ref.volume = shape->Capacity();
         return ref;
      }
   const double first = shape->Capacity(), second = shape->Capacity();
   if (first == second) {
      ref.volume = first;
      return ref;
   }
   ref.method = "sampled";
   double sum = first + second;
   const int calls = 8;
   for (int i = 2; i < calls; ++i)
      sum += shape->Capacity();
   ref.volume = sum / calls;
   return ref;
}

// A boolean solid's make-up in one line, e.g. "(Tube - Box) + Tube": which primitives, combined
// how. Enough to see what kind of solid a mesh problem belongs to without opening the file.
std::string Composition(TGeoShape *shape, int depth = 0)
{
   if (!shape)
      return "?";
   if (auto *scaled = dynamic_cast<TGeoScaledShape *>(shape))
      return "scaled(" + Composition(scaled->GetShape(), depth) + ")";
   auto *composite = dynamic_cast<TGeoCompositeShape *>(shape);
   if (!composite || !composite->GetBoolNode()) {
      std::string name = shape->ClassName();
      return name.rfind("TGeo", 0) == 0 ? name.substr(4) : name;
   }
   if (depth > 6)
      return "...";
   TGeoBoolNode *node = composite->GetBoolNode();
   const char *op = node->GetBooleanOperator() == TGeoBoolNode::kGeoUnion ? " + "
                    : node->GetBooleanOperator() == TGeoBoolNode::kGeoSubtraction ? " - " : " * ";
   return "(" + Composition(node->GetLeftShape(), depth + 1) + op + Composition(node->GetRightShape(), depth + 1) + ")";
}

double Percentile(std::vector<double> values, double q)
{
   if (values.empty())
      return 0;
   std::sort(values.begin(), values.end());
   const double at = q * (values.size() - 1);
   const size_t lo = size_t(std::floor(at)), hi = size_t(std::ceil(at));
   return values[lo] + (values[hi] - values[lo]) * (at - lo);
}

} // namespace

int CmdInspect(const Args &args)
{
   const std::string path = Positional(args);
   const bool perShape = HasFlag(args, "--per-shape");
   const bool noMesh = HasFlag(args, "--no-mesh");
   // Checking volumes against ROOT is slow for booleans (ROOT estimates theirs by Monte Carlo);
   // skipping it makes a per-shape survey of a large detector take seconds instead of a minute.
   const bool noReference = HasFlag(args, "--no-reference");
   const std::string nsegText = OptionValue(args, "--nseg");

   LoadedGeometry geo = LoadGeometry(path, OptionValue(args, "--unit"));
   TGeoManager *manager = geo.manager;
   TessellationPolicy policy;
   policy.fixedSegments = nsegText.empty() ? 0 : std::max(3, std::atoi(nsegText.c_str()));
   const double sagittaCm = std::atof(OptionValue(args, "--sagitta", "0.05").c_str());
   policy.sagitta = (sagittaCm > 0 ? sagittaCm : 0.05) / geo.toCentimetres;

   // ---- structure -------------------------------------------------------------------------
   std::unordered_map<TGeoVolume *, Subtree> memo;
   std::vector<TGeoVolume *> volumes; // reachable from the top, children before parents
   uint64_t reflectingNodes = 0;
   TGeoVolume *top = manager->GetTopVolume();
   const Subtree whole = Measure(top, memo, volumes, reflectingNodes);

   uint64_t uniqueNodes = 0, assemblies = 0, visible = 0;
   std::set<TGeoShape *> shapeSet;
   std::vector<TGeoShape *> shapes;
   std::map<int, uint64_t> colourUse;
   std::map<std::string, uint64_t> materialUse;
   uint64_t transparent = 0;
   for (TGeoVolume *v : volumes) {
      uniqueNodes += v->GetNdaughters();
      if (v->IsAssembly())
         ++assemblies;
      if (v->IsVisible()) {
         ++visible;
         ++colourUse[v->GetLineColor()];
         if (v->GetTransparency() > 0)
            ++transparent;
      }
      if (v->GetMedium() && v->GetMedium()->GetMaterial())
         ++materialUse[v->GetMedium()->GetMaterial()->GetName()];
      if (TGeoShape *s = v->GetShape(); s && shapeSet.insert(s).second)
         shapes.push_back(s);
   }

   Json counts;
   counts["placedNodes"] = whole.nodes + 1; // + the top node itself
   counts["uniqueVolumes"] = volumes.size();
   counts["uniqueNodes"] = uniqueNodes;
   counts["uniqueShapes"] = shapes.size();
   counts["materials"] = manager->GetListOfMaterials() ? manager->GetListOfMaterials()->GetSize() : 0;
   counts["maxDepth"] = whole.depth;
   counts["assemblyVolumes"] = assemblies;
   counts["visibleVolumes"] = visible;
   counts["transparentVolumes"] = transparent;
   counts["reflectingNodes"] = reflectingNodes;
   counts["placedInMirroredFrame"] = whole.reflected;
   // ROOT's own count, as an independent check of the DAG arithmetic. It walks placements, so it
   // is skipped for geometries large enough to make that slow.
   if (whole.nodes < 20'000'000)
      counts["rootCountNodes"] = manager->CountNodes();
   counts["managerVolumes"] = manager->GetListOfVolumes() ? manager->GetListOfVolumes()->GetEntries() : 0;
   counts["managerShapes"] = manager->GetListOfShapes() ? manager->GetListOfShapes()->GetEntries() : 0;

   // Colours as this ROOT resolves them. GDML carries none; ROOT assigns a scheme on import.
   Json colours = Json::array();
   for (auto &[index, uses] : colourUse) {
      Json entry{{"index", index}, {"volumes", uses}};
      if (const TColor *c = gROOT->GetColor(index)) {
         Float_t r, g, b;
         c->GetRGB(r, g, b);
         entry["rgba"] = Json::array({r, g, b, c->GetAlpha()});
      } else {
         entry["rgba"] = nullptr; // index unknown to this ROOT process: a custom colour was lost
      }
      colours.push_back(entry);
   }

   Json materials = Json::array();
   for (auto &[name, uses] : materialUse) {
      Json entry{{"name", name}, {"volumes", uses}};
      if (TGeoMaterial *m = manager->GetMaterial(name.c_str())) {
         entry["density"] = m->GetDensity();
         entry["Z"] = m->GetZ();
         entry["A"] = m->GetA();
      }
      materials.push_back(entry);
   }

   // ---- tessellation ----------------------------------------------------------------------
   Json meshes = nullptr;
   if (!noMesh) {
      struct ClassTally {
         uint64_t shapes = 0, meshed = 0, closed = 0, triangles = 0;
      };
      std::map<std::string, ClassTally> byClass;
      std::map<std::string, uint64_t> unmeshed;
      std::vector<double> errors, sampledErrors;
      uint64_t unverifiable = 0;
      Json shapeRows = Json::array();
      Json worst = Json::array();
      std::vector<std::pair<double, Json>> ranked;

      uint64_t meshed = 0, closed = 0, orientedAsDelivered = 0, repaired = 0, flipped = 0;
      uint64_t triangles = 0, vertices = 0, earFallbacks = 0, withError = 0, over5 = 0;

      const auto start = std::chrono::steady_clock::now();
      TriMesh mesh;
      for (TGeoShape *shape : shapes) {
         const std::string cls = shape->ClassName();
         ClassTally &tally = byClass[cls];
         ++tally.shapes;

         MeshStats s = Tessellate(shape, mesh, policy);
         Json row{{"name", shape->GetName()}, {"class", cls}, {"route", s.route}, {"ok", s.ok}};
         if (!s.ok) {
            ++unmeshed[s.reason];
            row["reason"] = s.reason;
            if (perShape)
               shapeRows.push_back(row);
            continue;
         }
         ++meshed;
         ++tally.meshed;
         tally.triangles += s.triangles;
         triangles += s.triangles;
         vertices += s.vertices;
         earFallbacks += s.earFallbacks;
         if (s.closed) { ++closed; ++tally.closed; }
         if (s.oriented) ++orientedAsDelivered;
         if (s.repaired) ++repaired;
         if (s.flipped) ++flipped;

         row["triangles"] = s.triangles;
         row["closed"] = s.closed;
         row["oriented"] = s.oriented;
         row["repaired"] = s.repaired;
         row["flipped"] = s.flipped;
         row["segments"] = s.segments;
         if (s.route == "csg")
            row["composition"] = Composition(shape);
         row["weld"] = s.weld;
         row["openEdges"] = s.openEdges;
         row["pinchEdges"] = s.pinchEdges;
         row["tJunctions"] = s.tJunctions;
         row["volume"] = s.volume;

         // Volume is only a meaningful check for a closed surface with a trustworthy reference.
         if (s.closed && !noReference) {
            const Reference ref = ReferenceVolume(shape);
            row["capacity"] = ref.volume;
            row["capacityMethod"] = ref.method;
            if (std::string(ref.method) == "inherited") {
               ++unverifiable;
            } else if (ref.volume > 0 && std::isfinite(ref.volume)) {
               const double err = std::fabs(s.volume - ref.volume) / ref.volume;
               row["relVolumeError"] = err;
               if (std::string(ref.method) == "sampled") {
                  sampledErrors.push_back(err);
               } else {
                  errors.push_back(err);
                  ++withError;
                  if (err > 0.05)
                     ++over5;
               }
               ranked.emplace_back(err, row);
            }
         }
         if (perShape)
            shapeRows.push_back(row);
      }
      const double seconds =
         std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count();

      std::sort(ranked.begin(), ranked.end(), [](auto &a, auto &b) { return a.first > b.first; });
      for (size_t i = 0; i < std::min<size_t>(10, ranked.size()); ++i)
         worst.push_back(ranked[i].second);

      Json classes = Json::object();
      for (auto &[cls, t] : byClass)
         classes[cls] = Json{{"shapes", t.shapes}, {"meshed", t.meshed}, {"closed", t.closed},
                             {"triangles", t.triangles}};
      Json reasons = Json::object();
      for (auto &[reason, n] : unmeshed)
         reasons[reason] = n;

      meshes = Json::object();
      meshes["nsegments"] = policy.fixedSegments; // 0: segment counts follow size
      meshes["sagittaCm"] = policy.fixedSegments > 0 ? 0.0 : policy.sagitta * geo.toCentimetres;
      meshes["shapes"] = shapes.size();
      meshes["meshed"] = meshed;
      meshes["unmeshedByReason"] = reasons;
      meshes["closed"] = closed;
      meshes["closedFraction"] = meshed ? double(closed) / meshed : 0.0;
      meshes["orientedAsDelivered"] = orientedAsDelivered;
      meshes["windingRepaired"] = repaired;
      meshes["flippedInsideOut"] = flipped;
      meshes["earClipFallbacks"] = earFallbacks;
      meshes["triangles"] = triangles;
      meshes["vertices"] = vertices;
      // Against an exact reference: the error is the faceting of curved surfaces and nothing else.
      meshes["volumeChecked"] = withError;
      meshes["medianRelVolumeError"] = Percentile(errors, 0.5);
      meshes["p90RelVolumeError"] = Percentile(errors, 0.9);
      meshes["maxRelVolumeError"] = errors.empty() ? 0.0 : *std::max_element(errors.begin(), errors.end());
      meshes["over5PercentError"] = over5;
      // Against ROOT's Monte Carlo estimate (booleans): limited by the estimate's own noise.
      meshes["sampledChecked"] = sampledErrors.size();
      meshes["sampledMedianRelVolumeError"] = Percentile(sampledErrors, 0.5);
      meshes["sampledMaxRelVolumeError"] =
         sampledErrors.empty() ? 0.0 : *std::max_element(sampledErrors.begin(), sampledErrors.end());
      // Closed, but ROOT offers no usable reference volume for the class.
      meshes["noReferenceVolume"] = unverifiable;
      meshes["seconds"] = seconds;
      meshes["byClass"] = classes;
      meshes["worst"] = worst;
      if (perShape)
         meshes["perShape"] = shapeRows;
   }

   Json out;
   out["ok"] = true;
   out["file"] = geo.path;
   out["format"] = geo.format;
   out["rootVersion"] = gROOT->GetVersion();
   out["lengthUnit"] = geo.lengthUnit;
   out["toCentimetres"] = geo.toCentimetres;
   out["manager"] = manager->GetName();
   out["topVolume"] = top->GetName();
   out["counts"] = counts;
   out["colors"] = colours;
   out["materials"] = materials;
   out["meshes"] = meshes;
   Emit(out);
   return 0;
}

} // namespace rb
