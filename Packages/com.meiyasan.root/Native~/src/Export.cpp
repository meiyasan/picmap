// root-bridge export <geometry> --out FILE [--edits EDITS.json]
// root-bridge materials <geometry> [--edits EDITS.json]
//
// export: the geometry written out again by ROOT, in the format FILE's extension names — .gdml
// (what Geant4 reads), .root (a TGeoManager) or .C (a ROOT macro that rebuilds it) — with the
// edits applied first, if any are given. It is how a geometry that has been changed in Unity gets
// to anything else.
//
// materials: every material the geometry has, as ROOT holds them: density, state, the effective Z
// and A, radiation and interaction lengths, and for a mixture its elements with their fractions by
// mass; and how many volumes are made of each.
#include "Commands.h"
#include "Edits.h"
#include "GeoLoad.h"
#include "Output.h"

#include <TGeoElement.h>
#include <TGeoManager.h>
#include <TGeoMaterial.h>
#include <TGeoMatrix.h>
#include <TGeoMedium.h>
#include <TGeoNode.h>
#include <TGeoVolume.h>
#include <TObjArray.h>
#include <TSystem.h>

#include <chrono>
#include <fstream>
#include <map>
#include <set>
#include <string>
#include <vector>

namespace rb {

Json ApplyEdits(TGeoManager *manager, const std::string &path, double toCentimetres)
{
   Json report = {{"removed", Json::array()}, {"materialsChanged", 0}, {"moved", 0}, {"turned", 0}, {"notFound", Json::array()}};
   if (path.empty())
      return report;
   std::ifstream file(path);
   if (!file)
      Fail("the edits file cannot be read: " + path);
   Json edits;
   try {
      file >> edits;
   } catch (const std::exception &problem) {
      Fail(std::string("the edits file is not JSON: ") + problem.what());
   }

   // Parts left out: daughters of the world, by name.
   if (edits.contains("remove") && edits["remove"].is_array()) {
      TGeoVolume *top = manager->GetTopVolume();
      for (const Json &name : edits["remove"]) {
         const std::string wanted = name.get<std::string>();
         TGeoNode *found = nullptr;
         for (int i = 0; i < top->GetNdaughters(); ++i)
            if (wanted == top->GetNode(i)->GetName())
               found = top->GetNode(i);
         if (!found) {
            report["notFound"].push_back("part " + wanted);
            continue;
         }
         top->RemoveNode(found);
         report["removed"].push_back(wanted);
      }
   }

   // Parts turned about the detector's origin: the placement's rotation and translation both turned.
   // Before the moves, which are added afterwards: a part is turned where the file puts it, then moved.
   if (edits.contains("turn") && edits["turn"].is_object()) {
      TGeoVolume *top = manager->GetTopVolume();
      int turned = 0;
      for (auto &[partName, by] : edits["turn"].items()) {
         if (!by.is_array() || by.size() != 9)
            continue;
         TGeoNode *found = nullptr;
         for (int i = 0; i < top->GetNdaughters(); ++i)
            if (partName == top->GetNode(i)->GetName())
               found = top->GetNode(i);
         auto *placed = dynamic_cast<TGeoNodeMatrix *>(found);
         if (!placed) {
            report["notFound"].push_back("part " + partName);
            continue;
         }
         double r[9];
         for (int k = 0; k < 9; ++k)
            r[k] = by[k].get<double>();
         TGeoHMatrix turn;
         turn.SetRotation(r);
         auto *matrix = new TGeoHMatrix(turn * TGeoHMatrix(*placed->GetMatrix()));
         matrix->RegisterYourself();
         placed->SetMatrix(matrix);
         ++turned;
      }
      report["turned"] = turned;
   }

   // Parts moved from where the file puts them: the placement's own matrix, with the move added.
   if (edits.contains("move") && edits["move"].is_object()) {
      TGeoVolume *top = manager->GetTopVolume();
      int moved = 0;
      for (auto &[partName, by] : edits["move"].items()) {
         if (!by.is_array() || by.size() != 3)
            continue;
         TGeoNode *found = nullptr;
         for (int i = 0; i < top->GetNdaughters(); ++i)
            if (partName == top->GetNode(i)->GetName())
               found = top->GetNode(i);
         auto *placed = dynamic_cast<TGeoNodeMatrix *>(found);
         if (!placed) {
            report["notFound"].push_back("part " + partName);
            continue;
         }
         auto *matrix = new TGeoHMatrix(*placed->GetMatrix());
         const double *was = matrix->GetTranslation();
         const double now[3] = {was[0] + by[0].get<double>() / toCentimetres, was[1] + by[1].get<double>() / toCentimetres,
                                was[2] + by[2].get<double>() / toCentimetres};
         matrix->SetTranslation(now);
         matrix->RegisterYourself();
         placed->SetMatrix(matrix);
         ++moved;
      }
      report["moved"] = moved;
   }

   // Volumes given another material: one the geometry has, found by the material's or its medium's name.
   if (edits.contains("materials") && edits["materials"].is_object()) {
      int changed = 0;
      for (auto &[volumeName, materialName] : edits["materials"].items()) {
         const std::string wanted = materialName.get<std::string>();
         TGeoMedium *medium = nullptr;
         TIter nextMedium(manager->GetListOfMedia());
         while (auto *candidate = static_cast<TGeoMedium *>(nextMedium())) {
            if (wanted == candidate->GetName() || (candidate->GetMaterial() && wanted == candidate->GetMaterial()->GetName())) {
               medium = candidate;
               break;
            }
         }
         if (!medium) {
            report["notFound"].push_back("material " + wanted);
            continue;
         }
         bool any = false;
         TIter nextVolume(manager->GetListOfVolumes());
         while (auto *volume = static_cast<TGeoVolume *>(nextVolume())) {
            if (volumeName != volume->GetName())
               continue;
            volume->SetMedium(medium);
            any = true;
            ++changed;
         }
         if (!any)
            report["notFound"].push_back("volume " + volumeName);
      }
      report["materialsChanged"] = changed;
   }
   return report;
}

int CmdExport(const Args &args)
{
   const std::string input = Positional(args);
   std::string output = OptionValue(args, "--out");
   if (input.empty() || output.empty())
      Fail("export needs a geometry file and --out FILE (.gdml, .root or .C)");
   const auto dot = output.find_last_of('.');
   const std::string extension = dot == std::string::npos ? "" : output.substr(dot + 1);
   if (extension != "gdml" && extension != "root" && extension != "C")
      Fail("export writes .gdml, .root or .C; not ." + extension);
   {
      TString absolute = output.c_str();
      gSystem->ExpandPathName(absolute);
      if (!gSystem->IsAbsoluteFileName(absolute))
         absolute = gSystem->ConcatFileName(gSystem->WorkingDirectory(), absolute);
      output = absolute.Data();
   }

   const auto started = std::chrono::steady_clock::now();
   LoadedGeometry geo = LoadGeometry(input, OptionValue(args, "--unit"));
   Json edits = ApplyEdits(geo.manager, OptionValue(args, "--edits"), geo.toCentimetres);
   const int written = geo.manager->Export(output.c_str());
   Long_t id = 0, flags = 0, modified = 0;
   Long64_t size = 0;
   const bool there = gSystem->GetPathInfo(output.c_str(), &id, &size, &flags, &modified) == 0;
   if (!there || size <= 0)
      Fail("ROOT wrote nothing to " + output);

   // Beside it, which volumes lie under which part (a daughter of the world): "part<TAB>volume", a
   // line for each. A simulation that flattens assemblies — Geant4 does — loses the parts' names
   // from its own tree, and finds from this which part a volume it stopped in belongs to.
   {
      std::ofstream parts(output + ".parts");
      TGeoVolume *top = geo.manager->GetTopVolume();
      for (int i = 0; i < top->GetNdaughters(); ++i) {
         TGeoNode *part = top->GetNode(i);
         std::set<std::string> seen;
         std::vector<TGeoVolume *> pending{part->GetVolume()};
         while (!pending.empty()) {
            TGeoVolume *volume = pending.back();
            pending.pop_back();
            if (!seen.insert(volume->GetName()).second)
               continue;
            parts << part->GetName() << '\t' << volume->GetName() << '\n';
            for (int k = 0; k < volume->GetNdaughters(); ++k)
               pending.push_back(volume->GetNode(k)->GetVolume());
         }
      }
   }

   Json out;
   out["ok"] = true;
   out["out"] = output;
   out["partsFile"] = output + ".parts";
   out["format"] = extension;
   out["bytes"] = size;
   out["rootReturned"] = written;
   out["volumes"] = geo.manager->GetListOfVolumes()->GetEntries();
   out["parts"] = geo.manager->GetTopVolume()->GetNdaughters();
   out["sourceFormat"] = geo.format;
   out["lengthUnit"] = geo.lengthUnit;
   out["edits"] = edits;
   out["seconds"] = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
   Emit(out);
   return 0;
}

int CmdMaterials(const Args &args)
{
   const std::string input = Positional(args);
   if (input.empty())
      Fail("materials needs a geometry file");
   LoadedGeometry geo = LoadGeometry(input, OptionValue(args, "--unit"));
   Json edits = ApplyEdits(geo.manager, OptionValue(args, "--edits"), geo.toCentimetres);

   // How many volumes are made of each.
   std::map<TGeoMaterial *, int> used;
   TIter nextVolume(geo.manager->GetListOfVolumes());
   while (auto *volume = static_cast<TGeoVolume *>(nextVolume()))
      if (volume->GetMedium() && volume->GetMedium() != TGeoVolume::DummyMedium() && volume->GetMedium()->GetMaterial())
         ++used[volume->GetMedium()->GetMaterial()];

   static const char *states[] = {"undefined", "solid", "liquid", "gas"};
   Json materials = Json::array();
   TIter nextMaterial(geo.manager->GetListOfMaterials());
   while (auto *material = static_cast<TGeoMaterial *>(nextMaterial())) {
      Json one;
      one["name"] = material->GetName();
      one["density"] = material->GetDensity(); // g/cm3
      one["z"] = material->GetZ();
      one["a"] = material->GetA();
      // Lengths are in the geometry's own unit.
      one["radiationLengthCm"] = material->GetRadLen() * geo.toCentimetres;
      one["interactionLengthCm"] = material->GetIntLen() * geo.toCentimetres;
      const int state = int(material->GetState());
      one["state"] = states[state >= 0 && state < 4 ? state : 0];
      one["temperatureK"] = material->GetTemperature();
      one["mixture"] = material->IsMixture();
      one["volumes"] = used.count(material) ? used[material] : 0;
      Json elements = Json::array();
      if (material->IsMixture()) {
         auto *mixture = static_cast<TGeoMixture *>(material);
         for (int i = 0; i < mixture->GetNelements(); ++i) {
            TGeoElement *element = mixture->GetElement(i);
            elements.push_back({{"name", element ? element->GetName() : "?"},
                                {"z", mixture->GetZmixt()[i]},
                                {"a", mixture->GetAmixt()[i]},
                                {"fraction", mixture->GetWmixt()[i]}});
         }
      } else if (TGeoElement *element = material->GetElement()) {
         elements.push_back({{"name", element->GetName()}, {"z", material->GetZ()}, {"a", material->GetA()}, {"fraction", 1.0}});
      }
      one["elements"] = elements;
      materials.push_back(one);
   }

   Json out;
   out["ok"] = true;
   out["materials"] = materials;
   out["count"] = materials.size();
   out["edits"] = edits;
   Emit(out);
   return 0;
}

} // namespace rb
