// Loading a TGeoManager from GDML or a ROOT file, with the facts Unity needs about what it got.
#pragma once

#include <string>

class TGeoManager;

namespace rb {

struct LoadedGeometry {
   TGeoManager *manager = nullptr;
   std::string path;
   std::string format;      // "gdml" or "root"
   std::string lengthUnit;  // the unit TGeo's numbers are in after import: "cm" or "mm"
   double toCentimetres = 1.0;
};

// Fails the process (rb::Fail) if the file is missing, the format is unsupported by this build,
// or ROOT cannot produce a closed geometry with a top volume. `statedUnit` ("mm", "cm" or "m"; empty:
// what ROOT used) is the unit the file's numbers really are in, for a file that has it wrong — a
// geometry written in millimetres into a ROOT file, which ROOT then reads as centimetres.
LoadedGeometry LoadGeometry(const std::string &path, const std::string &statedUnit = "");

} // namespace rb
