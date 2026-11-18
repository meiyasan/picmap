// root-bridge hist --values FILE --bins N,LOW,HIGH [--ybins N,LOW,HIGH [--zbins N,LOW,HIGH]]
//                   [--draw OPTION --png FILE [--size W,H] [--title T --xtitle X --ytitle Y --ztitle Z]]
//
// Books a histogram in ROOT itself (TH1D; TH2D with --ybins; TH3D with --zbins too) and fills it
// with the values in FILE, so that a histogram RootView filled can be compared with ROOT's of the
// same definition, bin for bin: the binning rule at edges, under- and overflow, weights, and the
// statistics. With --draw, ROOT also draws it, with that option (COLZ, LEGO2, SURF3, BOX2 …), on a
// canvas written to the PNG: ROOT's own picture of the same histogram, 3D options included, for
// looking at beside RootView's.
//
// FILE is binary, little-endian: an int64 count N, then N doubles of x, then (with --ybins) N of y,
// then (with --zbins) N of z, then N weights. They are filled in that order.
//
// Answer: "contents" by ROOT's own bin number — for one dimension 0 (underflow) to N + 1 (overflow);
// for two, the global bin x + (NX + 2) * y; for three, x + (NX + 2) * (y + (NY + 2) * z) — with
// "errors" (one dimension), "entries", "mean" ("meanY", "meanZ"), "stdDev", "integral" (what is on
// the axes), and "png" when one was drawn.
#include "Commands.h"
#include "Output.h"

#include <TCanvas.h>
#include <TH1D.h>
#include <TF1.h>
#include <TFitResult.h>
#include <TFitResultPtr.h>
#include <algorithm>
#include <TH2D.h>
#include <TH3D.h>
#include <TROOT.h>
#include <TStyle.h>

#include <cstdint>
#include <cstdio>
#include <sstream>
#include <vector>

namespace rb {

namespace {

bool Three(const std::string &text, double out[3])
{
   std::stringstream stream(text);
   std::string item;
   for (int i = 0; i < 3; ++i) {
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

// ROOT's picture of the histogram, with the option asked, as a PNG.
void Draw(TH1 &h, const Args &args, Json &out)
{
   const std::string option = OptionValue(args, "--draw"), png = OptionValue(args, "--png");
   if (option.empty() || png.empty()) return;
   gROOT->SetBatch(kTRUE);
   gStyle->SetOptStat(h.GetDimension() == 1 ? 1111 : 0);
   gStyle->SetPalette(kBird);
   double size[3] = {800, 600, 0};
   const std::string sizeText = OptionValue(args, "--size");
   if (!sizeText.empty()) {
      std::stringstream s(sizeText);
      std::string item;
      if (std::getline(s, item, ',')) size[0] = std::atof(item.c_str());
      if (std::getline(s, item, ',')) size[1] = std::atof(item.c_str());
   }
   h.SetTitle(OptionValue(args, "--title", h.GetTitle()).c_str());
   if (!OptionValue(args, "--xtitle").empty()) h.GetXaxis()->SetTitle(OptionValue(args, "--xtitle").c_str());
   if (!OptionValue(args, "--ytitle").empty()) h.GetYaxis()->SetTitle(OptionValue(args, "--ytitle").c_str());
   if (!OptionValue(args, "--ztitle").empty()) h.GetZaxis()->SetTitle(OptionValue(args, "--ztitle").c_str());
   TCanvas canvas("c", "", int(size[0]), int(size[1]));
   h.Draw(option.c_str());
   canvas.Update();
   canvas.SaveAs(png.c_str());
   out["png"] = png;
   out["drawn"] = option;
}

} // namespace

int CmdHist(const Args &args)
{
   double xb[3], yb[3], zb[3];
   if (!Three(OptionValue(args, "--bins"), xb) || xb[0] < 1 || !(xb[2] > xb[1]))
      Fail("hist needs --bins n,low,high with high above low");
   const std::string ybins = OptionValue(args, "--ybins"), zbins = OptionValue(args, "--zbins");
   const bool two = !ybins.empty(), three = two && !zbins.empty();
   if (two && (!Three(ybins, yb) || yb[0] < 1 || !(yb[2] > yb[1])))
      Fail("hist: --ybins needs n,low,high with high above low");
   if (three && (!Three(zbins, zb) || zb[0] < 1 || !(zb[2] > zb[1])))
      Fail("hist: --zbins needs n,low,high with high above low");
   const std::string path = OptionValue(args, "--values");
   FILE *file = path.empty() ? nullptr : std::fopen(path.c_str(), "rb");
   if (!file)
      Fail("hist needs --values FILE (binary: int64 count, then x, [y, [z,]] weights as doubles)");
   int64_t count = 0;
   if (std::fread(&count, sizeof(count), 1, file) != 1 || count < 0 || count > (int64_t(1) << 31))
      Fail("hist: the values file does not begin with a count");
   std::vector<double> x(count), y(two ? count : 0), z(three ? count : 0), w(count);
   bool read = std::fread(x.data(), sizeof(double), count, file) == size_t(count);
   if (two)
      read = read && std::fread(y.data(), sizeof(double), count, file) == size_t(count);
   if (three)
      read = read && std::fread(z.data(), sizeof(double), count, file) == size_t(count);
   read = read && std::fread(w.data(), sizeof(double), count, file) == size_t(count);
   std::fclose(file);
   if (!read)
      Fail("hist: the values file is shorter than its count says");

   TH1::AddDirectory(kFALSE);
   Json out;
   Json contents = Json::array(), errors = Json::array();
   if (!two) {
      TH1D h("h", "", int(xb[0]), xb[1], xb[2]);
      h.Sumw2();
      for (int64_t i = 0; i < count; ++i)
         h.Fill(x[i], w[i]);
      for (int bin = 0; bin <= h.GetNbinsX() + 1; ++bin) {
         contents.push_back(h.GetBinContent(bin));
         errors.push_back(h.GetBinError(bin));
      }
      out["entries"] = h.GetEntries();
      out["mean"] = h.GetMean();
      out["stdDev"] = h.GetStdDev();
      out["integral"] = h.Integral();
      out["class"] = h.ClassName();
      // A fit, by ROOT itself: any formula a TF1 takes (gaus, expo, landau, pol2, "[0]*exp(-x/[1])" ...),
      // over the whole axis or a part of it. The parameters with their errors, the chi-square, and
      // the curve as points, so that whoever draws it need not know the formula.
      const std::string formula = OptionValue(args, "--fit");
      if (!formula.empty()) {
         double lo = xb[1], hi = xb[2], range[3];
         if (Three(OptionValue(args, "--fit-range") + ",0", range) && range[1] > range[0]) {
            lo = std::max(lo, range[0]);
            hi = std::min(hi, range[1]);
         }
         Json fit;
         fit["formula"] = formula;
         fit["low"] = lo;
         fit["high"] = hi;
         TF1 f("f", formula.c_str(), lo, hi);
         if (!f.IsValid()) {
            fit["problem"] = "ROOT cannot read the formula";
         } else {
            const std::string how = OptionValue(args, "--fit-method", "chi2") == "likelihood" ? "QNSRL" : "QNSR";
            TFitResultPtr r = h.Fit(&f, how.c_str());
            const int status = int(r);
            fit["status"] = status;
            fit["method"] = how.find('L') != std::string::npos ? "likelihood" : "chi2";
            Json names = Json::array(), values = Json::array(), errs = Json::array();
            for (int i = 0; i < f.GetNpar(); ++i) {
               names.push_back(f.GetParName(i));
               values.push_back(f.GetParameter(i));
               errs.push_back(f.GetParError(i));
            }
            fit["names"] = names;
            fit["values"] = values;
            fit["errors"] = errs;
            fit["chi2"] = f.GetChisquare();
            fit["ndf"] = f.GetNDF();
            fit["probability"] = f.GetProb();
            Json px = Json::array(), py = Json::array();
            const int points = 240;
            for (int i = 0; i <= points; ++i) {
               const double x = lo + (hi - lo) * i / points;
               px.push_back(x);
               py.push_back(f.Eval(x));
            }
            fit["x"] = px;
            fit["y"] = py;
         }
         out["fit"] = fit;
      }
      Draw(h, args, out);
   } else if (!three) {
      TH2D h("h", "", int(xb[0]), xb[1], xb[2], int(yb[0]), yb[1], yb[2]);
      for (int64_t i = 0; i < count; ++i)
         h.Fill(x[i], y[i], w[i]);
      for (int by = 0; by <= h.GetNbinsY() + 1; ++by)
         for (int bx = 0; bx <= h.GetNbinsX() + 1; ++bx)
            contents.push_back(h.GetBinContent(bx, by));
      out["entries"] = h.GetEntries();
      out["mean"] = h.GetMean(1);
      out["meanY"] = h.GetMean(2);
      out["integral"] = h.Integral();
      out["class"] = h.ClassName();
      Draw(h, args, out);
   } else {
      TH3D h("h", "", int(xb[0]), xb[1], xb[2], int(yb[0]), yb[1], yb[2], int(zb[0]), zb[1], zb[2]);
      for (int64_t i = 0; i < count; ++i)
         h.Fill(x[i], y[i], z[i], w[i]);
      for (int bz = 0; bz <= h.GetNbinsZ() + 1; ++bz)
         for (int by = 0; by <= h.GetNbinsY() + 1; ++by)
            for (int bx = 0; bx <= h.GetNbinsX() + 1; ++bx)
               contents.push_back(h.GetBinContent(bx, by, bz));
      out["entries"] = h.GetEntries();
      out["mean"] = h.GetMean(1);
      out["meanY"] = h.GetMean(2);
      out["meanZ"] = h.GetMean(3);
      out["integral"] = h.Integral();
      out["class"] = h.ClassName();
      Draw(h, args, out);
   }
   out["ok"] = true;
   out["filled"] = count;
   out["contents"] = contents;
   if (!two)
      out["errors"] = errors;
   Emit(out);
   return 0;
}

} // namespace rb
