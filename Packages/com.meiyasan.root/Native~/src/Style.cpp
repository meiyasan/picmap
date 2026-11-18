// ROOT's look, read from the ROOT that is installed instead of retyped into Unity.
//
// Colour indices, the named palettes, the dash patterns behind TAttLine styles and the default
// TStyle values all change between ROOT versions (the default palette changed in 6.04; palettes
// and colours have been added since). Nothing here names a palette or a colour: the enumerators
// are read through ROOT's own reflection (TEnum), so a ROOT that gains a palette gains it here
// with no change to this file. Unity caches the document as a RootStyle asset stamped with the
// version it came from and refreshes it when `capabilities` reports a different ROOT.
#include "Commands.h"
#include "Output.h"

#include <TColor.h>
#include <TEnum.h>
#include <TEnumConstant.h>
#include <TObjArray.h>
#include <TROOT.h>
#include <TStyle.h>

#include <string>
#include <vector>

namespace rb {

namespace {

Json ColourEntry(const TColor *c)
{
   Float_t r, g, b;
   c->GetRGB(r, g, b);
   return Json{{"index", c->GetNumber()}, {"name", c->GetName()}, {"r", r}, {"g", g}, {"b", b},
               {"a", c->GetAlpha()}};
}

// The colours of whatever palette is current, as [r,g,b] triples.
Json CurrentPaletteColours()
{
   Json stops = Json::array();
   const int n = TColor::GetNumberOfColors();
   for (int i = 0; i < n; ++i) {
      const TColor *c = gROOT->GetColor(TColor::GetColorPalette(i));
      if (!c)
         continue;
      Float_t r, g, b;
      c->GetRGB(r, g, b);
      stops.push_back(Json::array({r, g, b}));
   }
   return stops;
}

// Name/value pairs of a ROOT enum, via the dictionary. Empty if this ROOT has no such enum.
std::vector<std::pair<std::string, long long>> EnumConstants(const char *enumName)
{
   std::vector<std::pair<std::string, long long>> result;
   TEnum *e = TEnum::GetEnum(enumName);
   if (!e)
      return result;
   TIter next(e->GetConstants());
   while (auto *c = dynamic_cast<TEnumConstant *>(next()))
      result.emplace_back(c->GetName(), c->GetValue());
   return result;
}

} // namespace

int CmdStyle(const Args &)
{
   // Colour wheel: every TColor ROOT knows at startup, by index.
   Json colours = Json::array();
   TIter nextColour(gROOT->GetListOfColors());
   while (TObject *entry = nextColour())
      if (auto *c = dynamic_cast<TColor *>(entry))
         colours.push_back(ColourEntry(c));

   // Named colour constants (kRed, kAzure, ...), so a style rule can say "kRed+1" and mean what
   // this ROOT means.
   Json named = Json::object();
   for (auto &[name, value] : EnumConstants("EColor"))
      named[name] = value;

   // Line styles as ROOT's dash strings: space-separated on/off lengths, style 1 being solid
   // (no numbers). TStyle has more slots than ROOT defines, and the unset ones read back blank
   // like the solid line does, so the list ends at the first blank slot after style 1 rather
   // than at an assumed count.
   Json lineStyles = Json::array();
   for (int i = 1; i <= 64; ++i) {
      std::string dash = gStyle->GetLineStyleString(i) ? gStyle->GetLineStyleString(i) : "";
      const auto first = dash.find_first_not_of(' ');
      dash = first == std::string::npos ? "" : dash.substr(first, dash.find_last_not_of(' ') - first + 1);
      if (i > 1 && dash.empty())
         break;
      lineStyles.push_back(Json{{"style", i}, {"dash", dash}});
   }

   // The palette ROOT starts with, captured before anything changes it.
   const Json startupColours = CurrentPaletteColours();

   Json palettes = Json::array();
   std::string defaultName;
   long long defaultId = -1;
   for (auto &[name, id] : EnumConstants("EColorPalette")) {
      TColor::SetPalette(int(id), nullptr);
      Json stops = CurrentPaletteColours();
      if (defaultId < 0 && stops == startupColours) {
         defaultName = name;
         defaultId = id;
      }
      palettes.push_back(Json{{"name", name}, {"id", id}, {"colors", std::move(stops)}});
   }
   if (defaultId >= 0)
      TColor::SetPalette(int(defaultId), nullptr);
   if (palettes.empty())
      Note("EColorPalette is not known to this ROOT's dictionary; only the startup palette is reported");

   Json defaults;
   defaults["lineWidth"] = gStyle->GetLineWidth();
   defaults["histLineColor"] = gStyle->GetHistLineColor();
   defaults["histFillColor"] = gStyle->GetHistFillColor();
   defaults["histLineWidth"] = gStyle->GetHistLineWidth();
   defaults["markerStyle"] = gStyle->GetMarkerStyle();
   defaults["markerSize"] = gStyle->GetMarkerSize();
   defaults["canvasColor"] = gStyle->GetCanvasColor();
   defaults["padColor"] = gStyle->GetPadColor();
   defaults["frameLineWidth"] = gStyle->GetFrameLineWidth();
   defaults["titleFont"] = gStyle->GetTitleFont();
   defaults["labelSize"] = gStyle->GetLabelSize();
   defaults["titleSize"] = gStyle->GetTitleSize();
   defaults["tickLength"] = gStyle->GetTickLength();
   defaults["ndivisions"] = gStyle->GetNdivisions();
   defaults["optStat"] = gStyle->GetOptStat();
   defaults["optTitle"] = gStyle->GetOptTitle();
   defaults["statFormat"] = gStyle->GetStatFormat();
   defaults["paintTextFormat"] = gStyle->GetPaintTextFormat();

   Json out;
   out["ok"] = true;
   out["rootVersion"] = gROOT->GetVersion();
   out["colors"] = colours;
   out["namedColors"] = named;
   out["lineStyles"] = lineStyles;
   out["palettes"] = palettes;
   out["defaultPalette"] = Json{{"name", defaultName}, {"id", defaultId}, {"colors", startupColours}};
   out["style"] = defaults;
   Emit(out);
   return 0;
}

} // namespace rb
