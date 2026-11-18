// The magnetic fields a DD4hep compact description defines, written as JSON for RootView — evaluated
// by DD4hep itself, so every constant, unit and beam-setting include is as the experiment's software
// sees it. Run with ROOT where DD4hep and the detector's plugins are loaded:
//
//   root -l -b -q 'dd4hep_fields.C("detector.xml", "fields.json")'
//
// or compiled, where the interpreter cannot be used (two ROOT builds in one process):
//
//   c++ -O1 -std=c++17 -x c++ dd4hep_fields.C $(root-config --cflags --libs) -I$DD4HEP/include -L$DD4HEP/lib -lDDCore -o dd4hep_fields
//   ./dd4hep_fields detector.xml fields.json
//
// Written, per field, as DD4hep holds it: MultipoleMagnet (coefficients and skews in T/m^n, B_z, the
// region's solid and placement), ConstantField (direction in T, optional region), and for any other
// type its name and class only. Then DD4hep's own value of the whole field at a few points inside each
// field's region — what RootView checks its evaluation against. Lengths cm, fields tesla.
#include <DD4hep/DetElement.h>
#include <DD4hep/DetType.h>
#include <DD4hep/Detector.h>
#include <DD4hep/FieldTypes.h>
#include <DD4hep/Fields.h>
#include <TClass.h>
#include <TGeoBBox.h>
#include <TGeoTube.h>
#include <TGeoShape.h>

#include <cmath>
#include <cstdio>
#include <functional>
#include <set>
#include <string>
#include <vector>

namespace {

void Matrix(FILE *f, const char *key, const dd4hep::Transform3D &t)
{
   double m[12];
   t.GetComponents(m);
   std::fprintf(f, "\"%s\":[", key);
   for (int i = 0; i < 12; ++i) std::fprintf(f, "%s%.17g", i ? "," : "", i % 4 == 3 ? m[i] / dd4hep::cm : m[i]);
   std::fprintf(f, "]");
}

void Shape(FILE *f, const dd4hep::Solid &solid)
{
   if (!solid.isValid()) { std::fprintf(f, "\"shape\":null"); return; }
   TGeoShape *shape = solid.ptr();
   std::fprintf(f, "\"shape\":{\"class\":\"%s\"", shape->IsA()->GetName());
   if (auto *tube = dynamic_cast<TGeoTube *>(shape))
      std::fprintf(f, ",\"rmin\":%.17g,\"rmax\":%.17g,\"dz\":%.17g", tube->GetRmin() / dd4hep::cm, tube->GetRmax() / dd4hep::cm, tube->GetDz() / dd4hep::cm);
   if (auto *box = dynamic_cast<TGeoBBox *>(shape)) {
      const double *o = box->GetOrigin();
      std::fprintf(f, ",\"dx\":%.17g,\"dy\":%.17g,\"dz_box\":%.17g,\"origin\":[%.17g,%.17g,%.17g]", box->GetDX() / dd4hep::cm, box->GetDY() / dd4hep::cm,
                   box->GetDZ() / dd4hep::cm, o[0] / dd4hep::cm, o[1] / dd4hep::cm, o[2] / dd4hep::cm);
   }
   std::fprintf(f, "}");
}

// DD4hep's whole field at a point (cm), tesla.
void Sample(FILE *f, dd4hep::OverlayedField &all, double x, double y, double z, bool &first)
{
   double pos[3] = {x * dd4hep::cm, y * dd4hep::cm, z * dd4hep::cm}, b[3] = {0, 0, 0};
   all.magneticField(pos, b);
   std::fprintf(f, "%s{\"at\":[%.17g,%.17g,%.17g],\"B\":[%.17g,%.17g,%.17g]}", first ? "" : ",", x, y, z, b[0] / dd4hep::tesla, b[1] / dd4hep::tesla, b[2] / dd4hep::tesla);
   first = false;
}

} // namespace

void dd4hep_fields(const char *compact, const char *out)
{
   dd4hep::Detector &d = dd4hep::Detector::getInstance();
   d.fromCompact(compact);
   dd4hep::OverlayedField all = d.field();
   FILE *f = std::fopen(out, "w");
   std::fprintf(f, "{\"rootviewFields\":1,\"compact\":\"%s\",\"fields\":[", compact);
   bool firstField = true;
   std::vector<std::pair<dd4hep::Transform3D, double>> regions; // where to sample: placement and size
   for (const auto &entry : d.fields()) {
      dd4hep::CartesianField cf(entry.second);
      if (!cf.isValid()) continue;
      auto *object = cf.ptr();
      std::fprintf(f, "%s{\"name\":\"%s\",\"class\":\"%s\",\"magnetic\":%s", firstField ? "" : ",", entry.first.c_str(), typeid(*object).name(),
                   (cf.fieldType() & dd4hep::CartesianField::MAGNETIC) ? "true" : "false");
      firstField = false;
      if (auto *m = dynamic_cast<dd4hep::MultipoleField *>(object)) {
         std::fprintf(f, ",\"type\":\"multipole\",\"coefficients\":[");
         for (size_t n = 0; n < m->coefficents.size(); ++n)
            std::fprintf(f, "%s%.17g", n ? "," : "", m->coefficents[n] / (dd4hep::tesla / std::pow(dd4hep::m, double(n))));
         std::fprintf(f, "],\"skews\":[");
         for (size_t n = 0; n < m->skews.size(); ++n)
            std::fprintf(f, "%s%.17g", n ? "," : "", m->skews[n] / (dd4hep::tesla / std::pow(dd4hep::m, double(n))));
         std::fprintf(f, "],\"Bz\":%.17g,", m->B_z / dd4hep::tesla);
         Matrix(f, "transform", m->transform);
         std::fprintf(f, ",");
         Matrix(f, "inverse", m->inverse);
         std::fprintf(f, ",");
         Shape(f, m->volume);
         double size = 1;
         if (m->volume.isValid())
            if (auto *box = dynamic_cast<TGeoBBox *>(m->volume.ptr())) size = std::min(box->GetDX(), box->GetDY()) / dd4hep::cm;
         regions.emplace_back(m->transform, size);
      } else if (auto *c = dynamic_cast<dd4hep::ConstantField *>(object)) {
         std::fprintf(f, ",\"type\":\"constant\",\"direction\":[%.17g,%.17g,%.17g],", c->direction.X() / dd4hep::tesla, c->direction.Y() / dd4hep::tesla,
                      c->direction.Z() / dd4hep::tesla);
         Matrix(f, "inverse", c->inverse_pos);
         std::fprintf(f, ",");
         Shape(f, c->volume);
      } else {
         std::fprintf(f, ",\"type\":\"other\"");
      }
      std::fprintf(f, "}");
   }
   // DD4hep's own value of the whole field at points in each multipole's region: on its axis, off it
   // either way, and along it — placed by the region's transform, and by its inverse, so that the
   // check does not depend on which way round the placement is meant.
   std::fprintf(f, "],\"samples\":[");
   bool firstSample = true;
   for (const auto &region : regions) {
      double r = 0.4 * region.second;
      const double local[5][3] = {{0, 0, 0}, {r, 0, 0}, {0, r, 0}, {r, -0.7 * r, 10}, {-0.5 * r, 0.8 * r, -10}};
      for (const auto &p : local) {
         for (const dd4hep::Transform3D &t : {region.first, region.first.Inverse()}) {
            dd4hep::Transform3D::Point g = t * dd4hep::Transform3D::Point(p[0] * dd4hep::cm, p[1] * dd4hep::cm, p[2] * dd4hep::cm);
            Sample(f, all, g.X() / dd4hep::cm, g.Y() / dd4hep::cm, g.Z() / dd4hep::cm, firstSample);
         }
      }
   }
   // And at the centre of the detector and along the beam, where the solenoid (if any) is.
   for (double z : {0.0, 100.0, -100.0, 250.0}) Sample(f, all, 5, 3, z, firstSample);
   // What each sub-detector is, as the description says: its placement (the name a geometry exported
   // from it gives the part), its type flags, its compact type, and its sensitive detector's type.
   std::fprintf(f, "],\"detectors\":[");
   bool firstDetector = true;
   static const std::pair<unsigned, const char *> flags[] = {
      {dd4hep::DetType::TRACKER, "tracker"}, {dd4hep::DetType::CALORIMETER, "calorimeter"}, {dd4hep::DetType::CHERENKOV, "cherenkov"},
      {dd4hep::DetType::ENDCAP, "endcap"}, {dd4hep::DetType::BARREL, "barrel"}, {dd4hep::DetType::FORWARD, "forward"}, {dd4hep::DetType::VERTEX, "vertex"},
      {dd4hep::DetType::STRIP, "strip"}, {dd4hep::DetType::PIXEL, "pixel"}, {dd4hep::DetType::GASEOUS, "gaseous"}, {dd4hep::DetType::WIRE, "wire"},
      {dd4hep::DetType::ELECTROMAGNETIC, "electromagnetic"}, {dd4hep::DetType::HADRONIC, "hadronic"}, {dd4hep::DetType::MUON, "muon"},
      {dd4hep::DetType::SUPPORT, "support"}, {dd4hep::DetType::BEAMPIPE, "beampipe"}, {dd4hep::DetType::COIL, "coil"},
      {dd4hep::DetType::AUXILIARY, "auxiliary"}, {dd4hep::DetType::BACKWARD, "backward"}, {dd4hep::DetType::FAR, "far"},
   };
   // A part's sensitive detectors and flags are its own and those of every detector inside it: an
   // assembly at the top often holds the sensitive layers one level down.
   std::function<void(const dd4hep::DetElement &, std::set<std::string> &, unsigned &, int)> gather =
      [&](const dd4hep::DetElement &de, std::set<std::string> &sensitive, unsigned &type, int depth) {
         type |= de.typeFlag();
         try {
            dd4hep::SensitiveDetector sd = d.sensitiveDetector(de.name());
            if (sd.isValid() && !sd.type().empty()) sensitive.insert(sd.type());
         } catch (...) {
         }
         if (depth < 6)
            for (const auto &c : de.children()) gather(c.second, sensitive, type, depth + 1);
      };
   for (const auto &child : d.world().children()) {
      dd4hep::DetElement de = child.second;
      std::string placed = de.placement().isValid() ? de.placement().name() : std::string();
      std::set<std::string> sensitives;
      unsigned type = 0;
      gather(de, sensitives, type, 0);
      std::string sensitive;
      for (const std::string &s : sensitives) sensitive += (sensitive.empty() ? "" : ",") + s;
      std::fprintf(f, "%s{\"name\":\"%s\",\"placement\":\"%s\",\"type\":\"%s\",\"sensitive\":\"%s\",\"flags\":[", firstDetector ? "" : ",", child.first.c_str(), placed.c_str(),
                   de.type().c_str(), sensitive.c_str());
      firstDetector = false;
      bool firstFlag = true;
      for (const auto &flag : flags)
         if (type & flag.first) {
            std::fprintf(f, "%s\"%s\"", firstFlag ? "" : ",", flag.second);
            firstFlag = false;
         }
      std::fprintf(f, "]}");
   }
   std::fprintf(f, "]}\n");
   std::fclose(f);
   std::printf("rootview: %zu fields written to %s\n", d.fields().size(), out);
}

#ifndef __CLING__
int main(int argc, char **argv)
{
   if (argc < 3) {
      std::fprintf(stderr, "usage: %s detector.xml fields.json\n", argv[0]);
      return 2;
   }
   dd4hep_fields(argv[1], argv[2]);
   return 0;
}
#endif
