// root-bridge propagate --p px,py,pz [--v x,y,z] --charge Q
//                       (--field bx,by,bz | --map FILE [--scale S])
//                       [--max-r R] [--max-z Z] [--max-step S] [--stepper helix|rk]
//
// A charged particle followed through a magnetic field by ROOT's own track propagator
// (ROOT::Experimental::REveTrackPropagator, the one its event display draws tracks with), so that
// RootView's stepper has something other than itself to be compared with. Momentum in GeV/c,
// lengths in centimetres, field in tesla; the charge in units of e (an integer: ROOT's propagator
// takes no other).
//
// The field is uniform (--field) or a map symmetric about z (--map: a text table of r, z, Br, Bz
// in cm and tesla on a regular grid, interpolated linearly), optionally scaled.
//
// Answer: the points ROOT's propagator went through, each [x, y, z].
#include "Commands.h"
#include "Output.h"

#include <cmath>
#include <fstream>
#include <set>
#include <sstream>
#include <vector>

#if RB_HAS_EVE
#include <ROOT/REveTrackPropagator.hxx>
#include <ROOT/REveVector.hxx>
#endif

namespace rb {

namespace {

bool Numbers(const std::string &text, double out[], int count)
{
   std::stringstream stream(text);
   std::string item;
   for (int i = 0; i < count; ++i) {
      if (!std::getline(stream, item, ','))
         return false;
      try {
         out[i] = std::stod(item);
      } catch (...) {
         return false;
      }
   }
   return true;
}

#if RB_HAS_EVE
using namespace ROOT::Experimental;

// A field symmetric about z on a regular (r, z) grid, as a field map file gives it.
class MapField : public REveMagField {
public:
   double rMin = 0, rStep = 1, zMin = 0, zStep = 1, scale = 1, largest = 0;
   int nr = 0, nz = 0;
   std::vector<double> br, bz; // index ir * nz + iz

   bool Load(const std::string &path)
   {
      std::ifstream file(path);
      if (!file)
         return false;
      std::vector<double> rows;
      std::set<double> rs, zs;
      std::string line;
      while (std::getline(file, line)) {
         std::stringstream stream(line);
         double r, z, a, b;
         if (!(stream >> r >> z >> a >> b))
            continue;
         rows.insert(rows.end(), {r, z, a, b});
         rs.insert(r);
         zs.insert(z);
      }
      if (rs.size() < 2 || zs.size() < 2)
         return false;
      nr = int(rs.size());
      nz = int(zs.size());
      rMin = *rs.begin();
      zMin = *zs.begin();
      rStep = (*rs.rbegin() - rMin) / (nr - 1);
      zStep = (*zs.rbegin() - zMin) / (nz - 1);
      br.assign(size_t(nr) * nz, 0);
      bz.assign(size_t(nr) * nz, 0);
      for (size_t row = 0; row + 3 < rows.size(); row += 4) {
         const long i = std::lround((rows[row] - rMin) / rStep), k = std::lround((rows[row + 1] - zMin) / zStep);
         if (i < 0 || i >= nr || k < 0 || k >= nz)
            continue;
         br[size_t(i) * nz + k] = rows[row + 2];
         bz[size_t(i) * nz + k] = rows[row + 3];
         largest = std::max(largest, std::hypot(rows[row + 2], rows[row + 3]));
      }
      return true;
   }

   Double_t GetMaxFieldMag() const override { return largest * std::fabs(scale); }

   REveVectorD GetField(Double_t x, Double_t y, Double_t z) const override
   {
      const double r = std::hypot(x, y);
      const double sr = (r - rMin) / rStep, sz = (z - zMin) / zStep;
      if (!(sr >= 0) || sr > nr - 1 || !(sz >= 0) || sz > nz - 1)
         return REveVectorD(0, 0, 0);
      const int i = std::min(int(sr), nr - 2), k = std::min(int(sz), nz - 2);
      const double fr = sr - i, fz = sz - k;
      auto mix = [&](const std::vector<double> &v) {
         const size_t at = size_t(i) * nz + k;
         return (v[at] * (1 - fr) + v[at + nz] * fr) * (1 - fz) + (v[at + 1] * (1 - fr) + v[at + nz + 1] * fr) * fz;
      };
      const double radial = mix(br) * scale, axial = mix(bz) * scale;
      if (r < 1e-9)
         return REveVectorD(0, 0, axial);
      return REveVectorD(radial * x / r, radial * y / r, axial);
   }
};
#endif

} // namespace

int CmdPropagate(const Args &args)
{
#if !RB_HAS_EVE
   (void)args;
   Fail("this ROOT has no ROOTEve library; its track propagator is unavailable");
#else
   double p[3], v[3] = {0, 0, 0}, b[3] = {0, 0, 0};
   if (!Numbers(OptionValue(args, "--p"), p, 3))
      Fail("propagate needs --p px,py,pz (GeV/c)");
   if (const std::string text = OptionValue(args, "--v"); !text.empty() && !Numbers(text, v, 3))
      Fail("propagate: --v needs x,y,z (cm)");
   const int charge = std::atoi(OptionValue(args, "--charge", "1").c_str());
   const std::string mapFile = OptionValue(args, "--map");
   const std::string uniform = OptionValue(args, "--field");
   const std::string stepper = OptionValue(args, "--stepper", "rk");

   auto *propagator = new REveTrackPropagator();
   std::string fieldSaid;
   if (!mapFile.empty()) {
      auto *map = new MapField();
      if (!map->Load(mapFile))
         Fail("propagate: --map is not a table of r, z, Br, Bz on a grid: " + mapFile);
      map->scale = std::atof(OptionValue(args, "--scale", "1").c_str());
      propagator->SetMagFieldObj(map, kTRUE);
      fieldSaid = "map " + std::to_string(map->nr) + " x " + std::to_string(map->nz);
   } else if (Numbers(uniform, b, 3)) {
      propagator->SetMagFieldObj(new REveMagFieldConst(b[0], b[1], b[2]), kTRUE);
      fieldSaid = "uniform";
   } else
      Fail("propagate needs --field bx,by,bz (tesla) or --map FILE");

   propagator->SetStepper(stepper == "helix" ? REveTrackPropagator::kHelix : REveTrackPropagator::kRungeKutta);
   propagator->SetMaxR(std::atof(OptionValue(args, "--max-r", "300").c_str()));
   propagator->SetMaxZ(std::atof(OptionValue(args, "--max-z", "500").c_str()));
   propagator->SetMaxOrbs(std::atof(OptionValue(args, "--max-orbs", "2").c_str()));
   propagator->SetMaxStep(std::atof(OptionValue(args, "--max-step", "1").c_str()));
   propagator->SetMaxAng(std::atof(OptionValue(args, "--max-angle", "1").c_str())); // degrees
   propagator->SetDelta(std::atof(OptionValue(args, "--delta", "0.0001").c_str()));   // cm

   propagator->InitTrack(REveVectorD(v[0], v[1], v[2]), charge);
   REveVectorD momentum(p[0], p[1], p[2]);
   propagator->GoToBounds(momentum);
   propagator->ResetTrack();

   Json points = Json::array();
   for (const REveVector4D &point : propagator->GetLastPoints())
      points.push_back({point.fX, point.fY, point.fZ});

   Json out;
   out["ok"] = true;
   out["engine"] = "ROOT::Experimental::REveTrackPropagator";
   out["stepper"] = stepper == "helix" ? "helix" : "rungeKutta";
   out["field"] = fieldSaid;
   out["charge"] = charge;
   out["momentumEnd"] = {momentum.fX, momentum.fY, momentum.fZ};
   out["points"] = points;
   Emit(out);
   return 0;
#endif
}

} // namespace rb
