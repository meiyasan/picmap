#pragma once

#include "Output.h"

#include <string>

class TGeoManager;

namespace rb {

// Changes to a geometry, kept apart from the file it came from and applied to ROOT's own model of
// it after loading: parts left out, volumes given another material. Whatever is then made from the
// model — the bundle Unity draws, a GDML file for Geant4 — has the changes in it.
//
// The file is JSON:
//   { "remove":    ["name of a daughter of the world", ...],
//     "materials": { "volume name": "material name", ... },
//     "move":      { "name of a daughter of the world": [dx, dy, dz], ... } }   (centimetres)
// A material is one the geometry already has. `toCentimetres` is the geometry's length unit, so
// that a move given in centimetres is applied in whatever unit the geometry is held in.
// Returns what was done and what was not found.
Json ApplyEdits(TGeoManager *manager, const std::string &path, double toCentimetres = 1.0);

} // namespace rb
