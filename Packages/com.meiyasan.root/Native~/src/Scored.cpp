// root-bridge scored FILE                 the two- and three-dimensional histograms FILE holds
// root-bridge scored FILE --object PATH   one of them, every bin
//
// Scored maps (dose, fluence …) are published as ROOT histograms: an r–z map as a TH2, a map in x, y, z
// as a TH3. The list says, for each, its path in the file, class, title, axis titles and binning, so
// the user can tell which axis is which. The dump gives the bin edges of each axis as stored (uniform
// or not), the contents without under- and overflow with x running fastest, then y, then z, and the
// errors. Nothing is interpreted here: which axis is r, φ or z, and the unit, are the user's to confirm.
#include "Commands.h"
#include "Output.h"

#include <TClass.h>
#include <TDirectory.h>
#include <TFile.h>
#include <TH2.h>
#include <TH3.h>
#include <TKey.h>

#include <memory>
#include <string>
#include <vector>

namespace rb {

namespace {

Json AxisOf(const TAxis *axis)
{
   Json a{{"title", axis->GetTitle()}, {"bins", axis->GetNbins()}, {"low", axis->GetXmin()}, {"high", axis->GetXmax()}};
   std::vector<double> edges;
   for (int i = 1; i <= axis->GetNbins() + 1; i++) edges.push_back(axis->GetBinLowEdge(i));
   a["edges"] = edges;
   return a;
}

void List(TDirectory *dir, const std::string &prefix, Json &found)
{
   TIter next(dir->GetListOfKeys());
   while (TKey *key = static_cast<TKey *>(next()))
   {
      TClass *cls = TClass::GetClass(key->GetClassName());
      std::string path = prefix.empty() ? key->GetName() : prefix + "/" + key->GetName();
      if (cls && cls->InheritsFrom(TDirectory::Class()))
      {
         if (auto *sub = dynamic_cast<TDirectory *>(key->ReadObj())) List(sub, path, found);
         continue;
      }
      if (!cls || !(cls->InheritsFrom(TH2::Class()) || cls->InheritsFrom(TH3::Class()))) continue;
      std::unique_ptr<TObject> object(key->ReadObj());
      auto *h = dynamic_cast<TH1 *>(object.get());
      if (!h) continue;
      Json row{{"path", path}, {"class", key->GetClassName()}, {"title", h->GetTitle()}, {"dimensions", h->GetDimension()},
               {"x", AxisOf(h->GetXaxis())}, {"y", AxisOf(h->GetYaxis())}};
      if (h->GetDimension() == 3) row["z"] = AxisOf(h->GetZaxis());
      for (Json *axis : {&row["x"], &row["y"]}) axis->erase("edges");
      if (row.contains("z")) row["z"].erase("edges");
      found.push_back(row);
   }
}

} // namespace

int CmdScored(const Args &args)
{
   std::string path = Positional(args, 0);
   if (path.empty()) Fail("usage: root-bridge scored FILE [--object PATH]");
   std::unique_ptr<TFile> file(TFile::Open(path.c_str(), "READ"));
   if (!file || file->IsZombie()) Fail("cannot open " + path);
   std::string objectPath = OptionValue(args, "--object");
   Json out{{"file", path}};
   if (objectPath.empty())
   {
      Json found = Json::array();
      List(file.get(), "", found);
      out["histograms"] = found;
      out["ok"] = true;
      Emit(out);
      return 0;
   }
   std::unique_ptr<TObject> object(file->Get(objectPath.c_str()));
   auto *h = dynamic_cast<TH1 *>(object.get());
   if (!h || h->GetDimension() < 2) Fail("no two- or three-dimensional histogram at " + objectPath + " in " + path);
   int nx = h->GetNbinsX(), ny = h->GetNbinsY(), nz = h->GetDimension() == 3 ? h->GetNbinsZ() : 1;
   std::vector<double> contents, errors;
   contents.reserve(size_t(nx) * ny * nz);
   errors.reserve(contents.capacity());
   for (int k = 1; k <= nz; k++)
      for (int j = 1; j <= ny; j++)
         for (int i = 1; i <= nx; i++)
         {
            int bin = h->GetDimension() == 3 ? h->GetBin(i, j, k) : h->GetBin(i, j);
            contents.push_back(h->GetBinContent(bin));
            errors.push_back(h->GetBinError(bin));
         }
   out["path"] = objectPath;
   out["class"] = h->ClassName();
   out["title"] = h->GetTitle();
   out["dimensions"] = h->GetDimension();
   out["entries"] = h->GetEntries();
   out["x"] = AxisOf(h->GetXaxis());
   out["y"] = AxisOf(h->GetYaxis());
   if (h->GetDimension() == 3) out["z"] = AxisOf(h->GetZaxis());
   out["contents"] = contents;
   out["errors"] = errors;
   out["ok"] = true;
   Emit(out);
   return 0;
}

} // namespace rb
