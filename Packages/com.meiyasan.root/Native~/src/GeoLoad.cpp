#include "GeoLoad.h"
#include "Output.h"

#include <TGeoManager.h>
#include <TGeoVolume.h>
#include <TString.h>
#include <TSystem.h>

#include <algorithm>

namespace rb {

namespace {

std::string LowerExtension(const std::string &path)
{
   auto dot = path.find_last_of('.');
   if (dot == std::string::npos)
      return "";
   std::string ext = path.substr(dot + 1);
   std::transform(ext.begin(), ext.end(), ext.begin(), ::tolower);
   return ext;
}

} // namespace

LoadedGeometry LoadGeometry(const std::string &path, const std::string &statedUnit)
{
   if (path.empty())
      Fail("no geometry file given");
   if (gSystem->AccessPathName(path.c_str()))
      Fail("geometry file not found: " + path);

   // GDML files pull in others by relative path (external entities, <file> references to
   // sub-detector files), resolved against the working directory. Work from the file's own
   // directory, as someone running Geant4 on it would.
   TString absolute = path.c_str();
   gSystem->ExpandPathName(absolute);
   if (!gSystem->IsAbsoluteFileName(absolute))
      absolute = gSystem->ConcatFileName(gSystem->WorkingDirectory(), absolute);
   gSystem->ChangeDirectory(gSystem->GetDirName(absolute));

   LoadedGeometry loaded;
   loaded.path = absolute.Data();
   const std::string ext = LowerExtension(loaded.path);
   if (ext == "gdml") {
      loaded.format = "gdml";
#if !RB_HAS_GDML
      Fail("this ROOT was built without GDML support; rebuild ROOT with -Dgdml=ON or convert the file to .root");
#endif
   } else if (ext == "root") {
      loaded.format = "root";
   } else {
      Fail("unsupported geometry format ." + ext + " (expected .gdml or .root)");
   }

   // The unit mode is a process-wide static in TGeoManager that locks at the first material and
   // is Fatal to change afterwards. The bridge never changes it: one process, one conversion, and
   // the unit ROOT actually used is recorded so the consumer scales explicitly.
   //
   // Known ROOT behaviour worth recording: a GDML length with no `unit` attribute is read in
   // ROOT's default unit (cm), not the GDML schema default (mm). ROOT warns on stderr; files
   // written by Geant4 or DD4hep always carry explicit units, so this is rare in practice.
   loaded.manager = TGeoManager::Import(loaded.path.c_str());
   if (!loaded.manager)
      Fail("ROOT could not import a geometry from " + loaded.path + " (ROOT's reasons are in rootMessages)");
   if (!loaded.manager->GetTopVolume())
      Fail("geometry has no top volume: " + loaded.path);
   if (!loaded.manager->IsClosed())
      loaded.manager->CloseGeometry();

   const bool g4 = TGeoManager::GetDefaultUnits() == TGeoManager::kG4Units;
   loaded.lengthUnit = g4 ? "mm" : "cm";
   loaded.toCentimetres = g4 ? 0.1 : 1.0;
   if (!statedUnit.empty()) {
      if (statedUnit == "mm")
         loaded.toCentimetres = 0.1;
      else if (statedUnit == "cm")
         loaded.toCentimetres = 1.0;
      else if (statedUnit == "m")
         loaded.toCentimetres = 100.0;
      else
         Fail("--unit is mm, cm or m, not " + statedUnit);
      loaded.lengthUnit = statedUnit + " (stated)";
   }
   return loaded;
}

} // namespace rb
