// root-bridge flat FILE --map MAP.json [--map ...]                which map fits the file, and what it holds by it
// root-bridge flat FILE --map MAP.json --first N --count M --out FILE.rve [--where EXPR]
//
// Event files that are not podio — an experiment's flat ntuples (CMS NanoAOD, ATLAS and LHCb open-data
// trees, an analysis's own) — read by a map: a small JSON file that says which tree, which branches are
// the event's particles, reconstructed objects or hits, of which stage, in which units. Nothing of any
// experiment is in this code; the maps are data (share/rootview/maps beside the executable, and the
// user's). Each value of a map is a ROOT formula over the tree's branches (TTreeFormula): a branch
// ("Muon_pt"), an expression ("-13*Muon_charge"), or a number ("0.1056584"). A collection's items are the
// instances of its formulas in an entry (a NanoAOD array, nMuon long).
//
// A map:
//   { "name": "...", "tree": "Events",
//     "detect": ["branch", ...],                 all present: the map fits the file
//     "units": { "length": "cm|mm|m", "energy": "GeV|MeV" },
//     "header": { "run": formula, "event": formula },
//     "vertex": { "x": f, "y": f, "z": f },     the primary vertex (one per entry), default 0
//     "collections": [ { "name": "...", "as": "particles|reconstructedParticles|tracks|hits" or a list,
//                        "stage": "generator|simulation|reconstruction",
//                        "pt","eta","phi" | "px","py","pz",  "mass", "charge", "pdg",
//                        "status", "final": [values],   "parent" (index in the same collection),
//                        "vx","vy","vz" (else the vertex),  for hits: "x","y","z","energy","time" } ] }
//
//   particles, reconstructedParticles   particles of the stage (reconstructed: no parent)
//   tracks                              a reconstructed track: one point at its vertex and its momentum,
//                                       followed through the field by RootView (as edm4eic tracks are)
//   hits                                points with an energy deposit, of the stage
//
// Output: RootView's EventIO layout, as `podio` writes it; units cm, GeV, ns.
#include "Commands.h"
#include "Output.h"

#include <TFile.h>
#include <TDirectory.h>
#include <TKey.h>
#include <TTree.h>
#include <TTreeFormula.h>
#include <TError.h>

#include <cmath>
#include <cstdio>
#include <fstream>
#include <memory>
#include <sstream>
#include <string>
#include <vector>

namespace rb {

namespace {

struct Writer {
   std::FILE *file = nullptr;
   void Bytes(const void *data, size_t size) { std::fwrite(data, 1, size, file); }
   void U8(uint8_t v) { Bytes(&v, 1); }
   void Bool(bool v) { U8(v ? 1 : 0); }
   void I32(int32_t v) { Bytes(&v, 4); }
   void U32(uint32_t v) { Bytes(&v, 4); }
   void I64(int64_t v) { Bytes(&v, 8); }
   void U64(uint64_t v) { Bytes(&v, 8); }
   void F64(double v) { Bytes(&v, 8); }
   void V(const double *v) { F64(v[0]); F64(v[1]); F64(v[2]); }
   void S(const std::string &s)
   {
      uint32_t n = uint32_t(s.size());
      while (n >= 0x80) { U8(uint8_t(n | 0x80)); n >>= 7; }
      U8(uint8_t(n));
      Bytes(s.data(), s.size());
   }
};

constexpr uint8_t kGenerator = 0, kSimulation = 1, kReconstruction = 2;
constexpr uint8_t kStatusPrimary = 1, kStatusSecondary = 2, kStatusIntermediate = 3;
constexpr uint8_t kItemParticle = 0, kItemTrack = 4;

uint8_t StageOf(const std::string &s)
{
   if (s == "generator" || s == "generation") return kGenerator;
   if (s == "simulation") return kSimulation;
   return kReconstruction;
}

double LengthToCm(const std::string &unit) { return unit == "mm" ? 0.1 : unit == "m" ? 100.0 : 1.0; }
double EnergyToGeV(const std::string &unit) { return unit == "MeV" ? 1e-3 : unit == "keV" ? 1e-6 : unit == "TeV" ? 1e3 : 1.0; }

// A formula of the map over the tree; absent, a constant.
class Value {
public:
   Value() = default;
   Value(TTree *tree, const std::string &name, const std::string &text, double fallback) : fallback_(fallback)
   {
      if (text.empty()) return;
      formula_ = std::make_unique<TTreeFormula>(name.c_str(), text.c_str(), tree);
      if (formula_->GetNdim() == 0) { problem_ = "\"" + text + "\" is not a formula of this tree"; formula_.reset(); }
      else formula_->SetQuickLoad(true);
   }
   bool Exists() const { return formula_ != nullptr; }
   const std::string &Problem() const { return problem_; }
   int Size() const { return formula_ ? formula_->GetNdata() : 0; }
   double At(int i) const
   {
      if (!formula_) return fallback_;
      int n = formula_->GetNdata();
      if (n <= 0) return fallback_;
      return formula_->EvalInstance(n == 1 ? 0 : i); // a number, or one value per entry, is the same for every item
   }

private:
   std::unique_ptr<TTreeFormula> formula_;
   double fallback_ = 0;
   std::string problem_;
};

std::string Text(const Json &j, const char *key)
{
   if (!j.contains(key)) return std::string();
   const Json &v = j[key];
   if (v.is_string()) return v.get<std::string>();
   if (v.is_number()) { std::ostringstream o; o.precision(17); o << v.get<double>(); return o.str(); }
   return std::string();
}

struct Mapped {
   std::string name;
   std::vector<std::string> as;
   uint8_t stage = kReconstruction;
   Value pt, eta, phi, px, py, pz, mass, charge, pdg, status, parent, vx, vy, vz, x, y, z, energy, time;
   std::vector<double> finals;
   bool cartesian = false, present = true;
   // a collection in a tree of its own, its rows tied to the event by a column ("event"), some kept
   // ("where"): an AO2D's tracks, each naming its collision
   TTree *tree = nullptr;
   std::vector<std::vector<long long>> rows;
   std::vector<std::string> problems;
};

Json ReadJsonFile(const std::string &path)
{
   std::ifstream in(path);
   if (!in) Fail("flat: cannot read the map " + path);
   try { return Json::parse(in); }
   catch (const std::exception &e) { Fail("flat: the map " + path + " is not JSON: " + e.what()); }
}

// Every value given with --map (any number of them).
std::vector<std::string> MapsOf(const Args &args)
{
   std::vector<std::string> maps;
   for (size_t i = 0; i + 1 < args.size(); ++i)
      if (args[i] == "--map") maps.push_back(args[i + 1]);
   return maps;
}

// Every branch of a tree switched on: a tree saved with some switched off (an LHCb masterclass
// ntuple) refuses formulas on them otherwise.
TTree *Enabled(TTree *tree)
{
   if (tree) tree->SetBranchStatus("*", true);
   return tree;
}

// A tree by its path in the file; a directory may be given by its beginning and "*" (an AO2D's
// "DF_2454460078003130951" as "DF_*"): the first directory that matches.
TTree *FindTree(TFile &file, const std::string &path)
{
   const size_t slash = path.rfind('/');
   if (slash == std::string::npos) return Enabled(dynamic_cast<TTree *>(file.Get(path.c_str())));
   std::string dir = path.substr(0, slash);
   const std::string name = path.substr(slash + 1);
   if (!dir.empty() && dir.back() == '*') {
      const std::string prefix = dir.substr(0, dir.size() - 1);
      TIter next(file.GetListOfKeys());
      while (auto *key = static_cast<TKey *>(next())) {
         if (std::string(key->GetName()).rfind(prefix, 0) != 0) continue;
         if (auto *d = dynamic_cast<TDirectory *>(key->ReadObj()))
            if (auto *t = dynamic_cast<TTree *>(d->Get(name.c_str()))) return Enabled(t);
      }
      return nullptr;
   }
   return Enabled(dynamic_cast<TTree *>(file.Get(path.c_str())));
}

// Whether a map fits a file: its tree is there and every branch it names to detect is a branch of it.
bool Fits(TFile &file, const Json &map, std::string &why)
{
   const std::string treeName = map.value("tree", std::string("Events"));
   auto *tree = FindTree(file, treeName);
   if (!tree) { why = "no tree \"" + treeName + "\""; return false; }
   if (map.contains("detect"))
      for (const Json &b : map["detect"]) {
         const std::string name = b.get<std::string>();
         if (!tree->GetBranch(name.c_str()) && !tree->GetLeaf(name.c_str())) { why = "no branch \"" + name + "\""; return false; }
      }
   return true;
}

} // namespace

int CmdFlat(const Args &args)
{
   const std::string path = Positional(args);
   if (path.empty()) Fail("flat: no file given");
   const std::vector<std::string> maps = MapsOf(args);
   if (maps.empty()) Fail("flat: no --map given");
   std::unique_ptr<TFile> file(TFile::Open(path.c_str(), "READ"));
   if (!file || file->IsZombie()) Fail("flat: cannot open " + path);

   // The first map that fits.
   Json map;
   std::string chosen;
   Json tried = Json::array();
   for (const std::string &m : maps) {
      Json candidate = ReadJsonFile(m);
      std::string why;
      if (Fits(*file, candidate, why)) { map = candidate; chosen = m; break; }
      tried.push_back({{"map", m}, {"name", candidate.value("name", m)}, {"why", why}});
   }
   if (chosen.empty()) {
      // What is in the file, to write a map from.
      Json trees = Json::array();
      TIter next(file->GetListOfKeys());
      while (auto *key = static_cast<TKey *>(next())) {
         auto *tree = dynamic_cast<TTree *>(key->ReadObj());
         if (!tree) continue;
         Json branches = Json::array();
         int n = 0;
         for (auto *b : *tree->GetListOfBranches()) { if (n++ < 400) branches.push_back(b->GetName()); }
         trees.push_back({{"name", tree->GetName()}, {"entries", (long long)tree->GetEntries()}, {"branches", branches}});
      }
      Emit({{"ok", true}, {"file", path}, {"fits", false}, {"tried", tried}, {"trees", trees}});
      return 0;
   }

   const std::string treeName = map.value("tree", std::string("Events"));
   TTree *tree = FindTree(*file, treeName);
   const long long entries = tree->GetEntries();
   const Json units = map.value("units", Json::object());
   const double cm = LengthToCm(units.value("length", std::string("cm")));
   const double gev = EnergyToGeV(units.value("energy", std::string("GeV")));

   // ---- the map's formulas ----
   gErrorIgnoreLevel = kFatal; // a formula that does not compile is said in the reply, not on stderr
   const Json header = map.value("header", Json::object()), vertex = map.value("vertex", Json::object());
   Value run(tree, "run", Text(header, "run"), 0), number(tree, "event", Text(header, "event"), -1);
   Value pvx(tree, "pvx", Text(vertex, "x"), 0), pvy(tree, "pvy", Text(vertex, "y"), 0), pvz(tree, "pvz", Text(vertex, "z"), 0);
   std::vector<std::unique_ptr<Mapped>> collections;
   Json listed = Json::array(), problems = Json::array();
   for (const Json &c : map.value("collections", Json::array())) {
      auto m = std::make_unique<Mapped>();
      m->name = c.value("name", std::string("collection"));
      if (c.contains("as") && c["as"].is_array()) for (const Json &a : c["as"]) m->as.push_back(a.get<std::string>());
      else m->as.push_back(c.value("as", std::string("reconstructedParticles")));
      m->stage = StageOf(c.value("stage", std::string("reconstruction")));
      TTree *own = tree;
      if (c.contains("tree")) {
         own = FindTree(*file, c["tree"].get<std::string>());
         if (!own) { problems.push_back(m->name + ": not in this file (no tree \"" + c["tree"].get<std::string>() + "\")"); continue; }
         m->tree = own;
         // which rows are whose: the event column read once for every row, the kept ones
         Value event(own, m->name + ".event", Text(c, "event"), -1), keep(own, m->name + ".where", Text(c, "where"), 1);
         if (!event.Exists()) { problems.push_back(m->name + ": no \"event\" column to tie its rows to events"); continue; }
         m->rows.assign(size_t(entries), {});
         const long long n = own->GetEntries();
         for (long long r = 0; r < n; ++r) {
            own->LoadTree(r);
            event.Size(); keep.Size();
            const long long e = (long long)std::llround(event.At(0));
            if (e < 0 || e >= entries || keep.At(0) == 0) continue;
            m->rows[size_t(e)].push_back(r);
         }
      }
      auto value = [&](const char *key, double fallback) { return Value(own, m->name + "." + key, Text(c, key), fallback); };
      m->cartesian = c.contains("px");
      if (m->cartesian) { m->px = value("px", 0); m->py = value("py", 0); m->pz = value("pz", 0); }
      else { m->pt = value("pt", 0); m->eta = value("eta", 0); m->phi = value("phi", 0); }
      m->mass = value("mass", 0); m->charge = value("charge", 0); m->pdg = value("pdg", 0);
      m->status = value("status", 1); m->parent = value("parent", -1);
      m->vx = value("vx", 0); m->vy = value("vy", 0); m->vz = value("vz", 0);
      m->x = value("x", 0); m->y = value("y", 0); m->z = value("z", 0); m->energy = value("energy", 0); m->time = value("time", 0);
      if (c.contains("final")) for (const Json &f : c["final"]) m->finals.push_back(f.get<double>());
      // a collection whose leading branch the file lacks is not in it (collision data have no GenPart):
      // said once; otherwise each field that did not read is said
      const Value &lead = m->cartesian ? m->px : !Text(c, "pt").empty() ? m->pt : !Text(c, "x").empty() ? m->x : m->energy;
      m->present = lead.Exists();
      if (!m->present) problems.push_back(m->name + ": not in this file (" + lead.Problem() + ")");
      else
         for (const Value *v : {&m->pt, &m->eta, &m->phi, &m->px, &m->py, &m->pz, &m->mass, &m->charge, &m->pdg, &m->status, &m->parent,
                                &m->vx, &m->vy, &m->vz, &m->x, &m->y, &m->z, &m->energy, &m->time})
            if (!v->Problem().empty()) { m->problems.push_back(v->Problem()); problems.push_back(m->name + ": " + v->Problem()); }
      for (const std::string &as : m->as) {
         if (!m->present) break;
         // what a collection is read as, in podio's words (so RootView spreads the branches out the same way)
         const std::string kind = as == "hits" ? (m->stage == kReconstruction ? "trackerHits" : "simTrackerHits") : as;
         listed.push_back({{"name", m->name}, {"kind", kind}, {"type", map.value("name", std::string("flat")) + ": " + as}});
      }
      collections.push_back(std::move(m));
   }

   const std::string out = OptionValue(args, "--out");
   if (out.empty()) {
      // What the file holds, as podio's answer is shaped.
      Json kinds = Json::object();
      for (const Json &c : listed) kinds[c["kind"].get<std::string>()] = kinds.value(c["kind"].get<std::string>(), 0) + 1;
      Emit({{"ok", true}, {"file", path}, {"fits", true}, {"map", chosen}, {"mapName", map.value("name", chosen)}, {"layout", "flat TTree \"" + treeName + "\""},
            {"entries", entries}, {"collections", listed}, {"kinds", kinds}, {"versions", Json::object()}, {"problems", problems}, {"unknownTypes", Json::array()}});
      return 0;
   }

   // ---- which entries ----
   std::vector<long long> toRead;
   long long first = std::atoll(OptionValue(args, "--first", "0").c_str());
   long long count = std::atoll(OptionValue(args, "--count", "10").c_str());
   const std::string where = OptionValue(args, "--where");
   std::unique_ptr<TTreeFormula> selection;
   if (!where.empty()) {
      selection = std::make_unique<TTreeFormula>("where", where.c_str(), tree);
      if (selection->GetNdim() == 0) Fail("flat: the selection \"" + where + "\" is not a formula of this tree");
   }
   for (long long e = std::max(0LL, first); e < entries && (long long)toRead.size() < count; ++e) {
      if (selection) {
         tree->LoadTree(e);
         selection->GetNdata();
         if (selection->EvalInstance(0) == 0) continue;
      }
      toRead.push_back(e);
   }

   Writer w;
   w.file = std::fopen(out.c_str(), "wb");
   if (!w.file) Fail("flat: cannot write " + out);
   w.U32(0x56455652); // "RVEV"
   w.I32(2);
   w.I32(int32_t(toRead.size()));
   const std::string sourceName = path.substr(path.find_last_of('/') + 1);
   long totalParticles = 0, totalTracks = 0, totalHits = 0;

   std::vector<std::string> names;
   for (const auto &m : collections) names.push_back(m->name);

   for (long long entry : toRead) {
      tree->LoadTree(entry);
      struct P { uint8_t stage, status; int32_t collection, pdg, parent; int64_t id; double charge, mass, time, v[3], p[3]; };
      struct T { int32_t collection; int64_t id; double qop, theta, phi, d0, z0; double pos[3], mom[3]; };
      struct H { uint8_t stage; int32_t collection; int64_t id; double pos[3], energy, time; };
      std::vector<P> particles;
      std::vector<T> tracks;
      std::vector<H> hits;
      run.Size(); number.Size(); pvx.Size(); pvy.Size(); pvz.Size();
      const double pv[3] = {pvx.At(0) * cm, pvy.At(0) * cm, pvz.At(0) * cm};
      for (size_t ci = 0; ci < collections.size(); ++ci) {
         Mapped &m = *collections[ci];
         // how many items: the instances of its momentum (or position, or energy) — never of a number
         // such as a photon's PDG code, which would make one item of nothing in every entry
         if (!m.present) continue;
         Value *all[] = {&m.pt, &m.eta, &m.phi, &m.px, &m.py, &m.pz, &m.mass, &m.charge, &m.pdg, &m.status, &m.parent, &m.vx, &m.vy, &m.vz, &m.x, &m.y, &m.z, &m.energy, &m.time};
         int n = 0;
         const std::vector<long long> *rows = m.tree ? &m.rows[size_t(entry)] : nullptr;
         if (rows) n = int(rows->size());
         else {
            for (Value *v : {&m.pt, &m.px, &m.x, &m.energy}) n = std::max(n, v->Size());
            for (Value *v : all) v->Size();
         }
         const int base = int(particles.size());
         for (int item = 0; item < n; ++item) {
            // a row of its own tree: loaded, and its values are the row's (instance 0)
            int i = item;
            if (rows) { m.tree->LoadTree((*rows)[size_t(item)]); for (Value *v : all) v->Size(); i = 0; }
            double p[3];
            if (m.cartesian) { p[0] = m.px.At(i) * gev; p[1] = m.py.At(i) * gev; p[2] = m.pz.At(i) * gev; }
            else {
               const double pt = m.pt.At(i) * gev, eta = m.eta.At(i), phi = m.phi.At(i);
               p[0] = pt * std::cos(phi); p[1] = pt * std::sin(phi); p[2] = pt * std::sinh(eta);
            }
            const double v[3] = {m.vx.Exists() ? m.vx.At(i) * cm : pv[0], m.vy.Exists() ? m.vy.At(i) * cm : pv[1], m.vz.Exists() ? m.vz.At(i) * cm : pv[2]};
            for (const std::string &as : m.as) {
               if (as == "hits") {
                  hits.push_back({m.stage, int32_t(ci), int64_t(item), {m.x.At(i) * cm, m.y.At(i) * cm, m.z.At(i) * cm}, m.energy.At(i) * gev, m.time.At(i)});
               } else if (as == "tracks") {
                  const double pp = std::sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]), q = m.charge.At(i);
                  if (pp <= 0 || q == 0) continue; // a neutral object is no track
                  const double phi = std::atan2(p[1], p[0]);
                  tracks.push_back({int32_t(ci), int64_t(item), q / pp, std::acos(std::max(-1.0, std::min(1.0, p[2] / pp))), phi,
                                    -v[0] * std::sin(phi) + v[1] * std::cos(phi), v[2], {v[0], v[1], v[2]}, {p[0], p[1], p[2]}});
               } else {
                  P part{};
                  part.stage = as == "reconstructedParticles" ? kReconstruction : m.stage;
                  part.collection = int32_t(ci);
                  part.id = item;
                  part.pdg = int32_t(std::lround(m.pdg.At(i)));
                  part.charge = m.charge.At(i);
                  part.mass = m.mass.At(i) * gev;
                  part.time = 0;
                  for (int k = 0; k < 3; ++k) { part.v[k] = v[k]; part.p[k] = p[k]; }
                  if (part.stage == kReconstruction) { part.status = kStatusPrimary; part.parent = -1; }
                  else {
                     const double s = m.status.At(i);
                     bool final = m.finals.empty() ? s == 1 : false;
                     for (double f : m.finals) final |= s == f;
                     part.status = final ? kStatusPrimary : part.stage == kSimulation ? kStatusSecondary : kStatusIntermediate;
                     const int parent = int(std::lround(m.parent.At(i)));
                     part.parent = parent >= 0 && parent < n ? base + parent : -1;
                  }
                  particles.push_back(part);
               }
            }
         }
      }

      // ---- the event, in EventIO's layout ----
      w.I64((long long)std::llround(run.At(0)));
      w.I64(number.Exists() ? (long long)std::llround(number.At(0)) : entry);
      w.S(sourceName);
      w.I64(entry);
      w.F64(0.0);
      w.S(std::string());
      w.I64(0);
      w.I32(int32_t(names.size()));
      for (const std::string &name : names) w.S(name);
      w.I32(int32_t(particles.size()));
      for (const P &p : particles) {
         w.U8(p.stage); w.I32(p.collection); w.I64(p.id);
         w.I32(p.pdg); w.F64(p.charge); w.F64(p.mass); w.U8(p.status);
         w.V(p.v); w.V(p.p); w.F64(p.time);
         const double none[3] = {0, 0, 0};
         w.V(none); w.Bool(false); w.I32(p.parent);
      }
      w.I32(int32_t(tracks.size())); // track points: one per track, where it starts
      for (size_t i = 0; i < tracks.size(); ++i) {
         const T &t = tracks[i];
         w.U8(kReconstruction); w.I32(t.collection); w.I64(t.id << 32);
         w.V(t.pos); w.V(t.mom); w.Bool(true); w.F64(0.0); w.F64(0.0);
         w.U8(kItemTrack); w.I32(int32_t(i));
      }
      w.I32(int32_t(hits.size()));
      for (const H &h : hits) {
         w.U8(h.stage); w.I32(h.collection); w.I64(h.id);
         w.V(h.pos); w.F64(h.energy); w.F64(h.time); w.U64(0); w.I32(-1);
      }
      w.I32(0); // clusters
      w.I32(int32_t(tracks.size()));
      for (size_t i = 0; i < tracks.size(); ++i) {
         const T &t = tracks[i];
         w.U8(kReconstruction); w.I32(t.collection); w.I64(t.id);
         w.F64(t.qop); w.F64(t.theta); w.F64(t.phi); w.F64(t.d0); w.F64(t.z0); w.F64(0.0);
         w.I32(0); w.I32(int32_t(i)); w.I32(1);
      }
      w.I32(0); // links
      totalParticles += long(particles.size());
      totalTracks += long(tracks.size());
      totalHits += long(hits.size());
   }
   const bool good = std::ferror(w.file) == 0;
   std::fclose(w.file);
   if (!good) Fail("flat: writing " + out + " failed");
   Emit({{"ok", true}, {"file", path}, {"map", chosen}, {"mapName", map.value("name", chosen)}, {"layout", "flat TTree \"" + treeName + "\""}, {"out", out},
         {"entries", entries}, {"first", first}, {"events", (long long)toRead.size()}, {"particles", totalParticles}, {"hits", totalHits},
         {"clusters", 0}, {"tracks", totalTracks}, {"links", 0}, {"problems", problems}, {"read", toRead}});
   return 0;
}

} // namespace rb
