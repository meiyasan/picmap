// root-bridge podio FILE                                      what the file holds
// root-bridge podio FILE --where EXPR                         which events an RDataFrame selection keeps
// root-bridge podio FILE --first N --count M --out FILE.rve   its events, as RootView's EventIO reads them
//        [--where EXPR]                                       ... only those the selection keeps
//        [--entries a,b,c]                                    ... only these entries
//        [--bz TESLA]                                         field along z for EDM4hep tracks' curvature
//        [--types FILE.json ...]                              how an experiment's own types are read
//
// podio files — EDM4hep (key4hep's common model: npsim, ddsim, k4run, any experiment), and models
// built on it by an experiment — read with ROOT alone: no podio, EDM4hep or experiment library is
// loaded. Both of podio's layouts are read: a TTree, where each collection is split and every field is
// a leaf of its own ("MCParticles.momentum.x"), and an RNTuple, where it is a sub-field
// ("MCParticles._0.momentum.x") read with ROOT's emulation of classes it has no dictionary for.
// Collections are recognised by the type of their elements, never by their names. EDM4hep's types
// are known here; an experiment's are mapped to the EDM4hep kind they are read as in a JSON file —
// share/rootview/podio-types.json beside the executable, then any --types file, later ones winning
// (see that file for the kinds). Nothing of any one experiment is in this code.
//
//   particles                                    generator (generatorStatus > 0) or simulation (0)
//   simTrackerHits                               hits, simulation stage, each with its particle
//   simCalorimeterHits                           hits, simulation stage; time and particle from its contributions
//   trackerHits, calorimeterHits                 hits, reconstruction stage
//   clusters, reconstructedParticles             reconstruction stage
//   helixTracks (edm4hep::Track)                 tracks: the helix of each track state to the next
//   tracks                                       tracks: a point and momentum, followed through the field by RootView
//   trackSegments                                tracks: the points they hold
//   associations (any *Association*, *Link*)     links between the two items related (truth first)
//
// Relations and vector members are (index, collection id) pairs in fields of their own
// ("_SiBarrelHits_particle"). A collection's id is the 32-bit MurmurHash3 of its name (seed 0), as
// podio has made it since 0.17; an id that is no name's hash (older podio) falls back on what files
// of that time show: MCParticles' id is the one its own parent and daughter relations carry.
//
// Units: EDM4hep's mm, GeV, ns in; RootView's cm, GeV, ns out.
#include "Commands.h"
#include "Output.h"

#include <TBranch.h>
#include <TFile.h>
#include <TKey.h>
#include <TLeaf.h>
#include <TTree.h>
#include <TError.h>

#if RB_HAS_DATAFRAME
#include <ROOT/RDataFrame.hxx>
#endif
#if RB_HAS_RNTUPLE
#include <ROOT/RNTuple.hxx>
#include <ROOT/RNTupleReader.hxx>
#include <ROOT/RNTupleView.hxx>
#include <ROOT/RNTupleDescriptor.hxx>
#endif

#ifdef __APPLE__
#include <mach-o/dyld.h>
#else
#include <unistd.h>
#endif

#include <algorithm>
#include <cmath>
#include <fstream>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <functional>
#include <map>
#include <memory>
#include <set>
#include <sstream>
#include <string>
#include <vector>

namespace rb {

namespace {

enum class Kind {
   Particles, SimTrackerHits, SimCaloHits, Contributions, TrackerHits, CaloHits, Clusters, RecoParticles,
   HelixTracks, Tracks, TrackSegments, Associations, Other
};

// The element type of a collection's field: "vector<edm4hep::MCParticleData>" -> "edm4hep::MCParticleData".
std::string ElementOf(const std::string &type)
{
   std::string t = type;
   if (t.rfind("std::", 0) == 0) t = t.substr(5);
   if (t.rfind("vector<", 0) != 0 || t.back() != '>') return std::string();
   t = t.substr(7, t.size() - 8);
   while (!t.empty() && t.back() == ' ') t.pop_back();
   return t;
}

const char *KindName(Kind kind)
{
   switch (kind) {
   case Kind::Particles: return "particles";
   case Kind::SimTrackerHits: return "simTrackerHits";
   case Kind::SimCaloHits: return "simCalorimeterHits";
   case Kind::Contributions: return "calorimeterContributions";
   case Kind::TrackerHits: return "trackerHits";
   case Kind::CaloHits: return "calorimeterHits";
   case Kind::Clusters: return "clusters";
   case Kind::RecoParticles: return "reconstructedParticles";
   case Kind::HelixTracks: return "helixTracks";
   case Kind::Tracks: return "tracks";
   case Kind::TrackSegments: return "trackSegments";
   case Kind::Associations: return "associations";
   default: return "other";
   }
}

// A kind by its name in a types file; Other for a name that is none.
Kind KindNamed(const std::string &name)
{
   for (int k = 0; k <= int(Kind::Other); ++k)
      if (name == KindName(Kind(k))) return Kind(k);
   return Kind::Other;
}

// Element type -> kind. EDM4hep's own types to begin with; types files add or override.
struct TypeTable {
   std::map<std::string, Kind> kinds = {
      {"edm4hep::MCParticleData", Kind::Particles},
      {"edm4hep::SimTrackerHitData", Kind::SimTrackerHits},
      {"edm4hep::SimCalorimeterHitData", Kind::SimCaloHits},
      {"edm4hep::CaloHitContributionData", Kind::Contributions},
      {"edm4hep::TrackerHitData", Kind::TrackerHits},
      {"edm4hep::TrackerHit3DData", Kind::TrackerHits},
      {"edm4hep::TrackerHitPlaneData", Kind::TrackerHits},
      {"edm4hep::CalorimeterHitData", Kind::CaloHits},
      {"edm4hep::ClusterData", Kind::Clusters},
      {"edm4hep::ReconstructedParticleData", Kind::RecoParticles},
      {"edm4hep::TrackData", Kind::HelixTracks},
      {"edm4hep::EventHeaderData", Kind::Other}, // read as the event's header, not as items
   };
   std::vector<std::string> files; // the types files read, in order

   bool Knows(const std::string &element) const { return kinds.count(element) > 0; }

   // Reads a types file; false if it could not be read or is not of the form expected.
   bool Read(const std::string &path)
   {
      std::ifstream in(path);
      if (!in) return false;
      Json doc;
      try {
         in >> doc;
      } catch (const std::exception &) {
         return false;
      }
      if (!doc.is_object() || !doc.contains("types") || !doc["types"].is_object()) return false;
      for (auto it = doc["types"].begin(); it != doc["types"].end(); ++it)
         if (it.value().is_string()) kinds[it.key()] = KindNamed(it.value().get<std::string>());
      files.push_back(path);
      return true;
   }

   // Which kind of collection a field holds, by the type of its elements.
   Kind Of(const std::string &type) const
   {
      const std::string e = ElementOf(type);
      if (e.empty()) return Kind::Other;
      auto f = kinds.find(e);
      if (f != kinds.end()) return f->second;
      if (e != "podio::ObjectID" && (e.find("Association") != std::string::npos || e.find("LinkData") != std::string::npos))
         return Kind::Associations;
      return Kind::Other;
   }
};

// Where this executable is, so that what is installed beside it can be found.
std::string ExecutableDirectory()
{
   std::string path;
#ifdef __APPLE__
   uint32_t size = 0;
   _NSGetExecutablePath(nullptr, &size);
   std::vector<char> buffer(size + 1, 0);
   if (_NSGetExecutablePath(buffer.data(), &size) == 0) path = buffer.data();
#else
   std::vector<char> buffer(4096, 0);
   ssize_t n = readlink("/proc/self/exe", buffer.data(), buffer.size() - 1);
   if (n > 0) path.assign(buffer.data(), size_t(n));
#endif
   const size_t slash = path.find_last_of('/');
   return slash == std::string::npos ? "." : path.substr(0, slash);
}

// podio's collection id: MurmurHash3_x86_32 of the collection's name, seed 0.
uint32_t CollectionId(const std::string &name)
{
   const auto *data = reinterpret_cast<const uint8_t *>(name.data());
   const int length = int(name.size()), blocks = length / 4;
   const uint32_t c1 = 0xcc9e2d51, c2 = 0x1b873593;
   auto rotl = [](uint32_t x, int r) { return (x << r) | (x >> (32 - r)); };
   uint32_t h = 0;
   for (int i = 0; i < blocks; ++i) {
      uint32_t k = uint32_t(data[4 * i]) | uint32_t(data[4 * i + 1]) << 8 | uint32_t(data[4 * i + 2]) << 16 | uint32_t(data[4 * i + 3]) << 24;
      k *= c1; k = rotl(k, 15); k *= c2;
      h ^= k; h = rotl(h, 13); h = h * 5 + 0xe6546b64;
   }
   const uint8_t *tail = data + 4 * blocks;
   uint32_t k = 0;
   switch (length & 3) {
   case 3: k ^= uint32_t(tail[2]) << 16; [[fallthrough]];
   case 2: k ^= uint32_t(tail[1]) << 8; [[fallthrough]];
   case 1: k ^= tail[0]; k *= c1; k = rotl(k, 15); k *= c2; h ^= k;
   }
   h ^= uint32_t(length);
   h ^= h >> 16; h *= 0x85ebca6b; h ^= h >> 13; h *= 0xc2b2ae35; h ^= h >> 16;
   return h;
}

struct Collection {
   std::string name, type;
   Kind kind = Kind::Other;
};

// One field of a collection, for the event loaded: missing fields read as zero.
struct Field {
   TLeaf *leaf = nullptr;
   const std::vector<double> *values = nullptr;
   const std::vector<int64_t> *longs = nullptr;
   bool Exists() const { return leaf || values; }
   int Size() const { return leaf ? leaf->GetLen() : values ? int(values->size()) : 0; }
   double At(int i) const
   {
      if (i < 0) return 0.0;
      if (leaf) return i < leaf->GetLen() ? leaf->GetValue(i) : 0.0;
      return values && i < int(values->size()) ? (*values)[size_t(i)] : 0.0;
   }
   int64_t Long(int i) const
   {
      if (i < 0) return 0;
      if (leaf) return i < leaf->GetLen() ? leaf->GetValueLong64(i) : 0;
      return longs && i < int(longs->size()) ? (*longs)[size_t(i)] : 0;
   }
};

// A podio file's events, as columns of numbers: a TTree or an RNTuple behind the same questions.
class Source {
public:
   explicit Source(const TypeTable &t) : types(t) {}
   virtual ~Source() = default;
   const TypeTable &types;
   virtual const char *Layout() const = 0;
   virtual long long Entries() const = 0;
   virtual void Load(long long entry) = 0;
   // Every collection, relations and vector members left out.
   virtual std::vector<Collection> Collections() const = 0;
   // The relations and vector members of a collection: "_<name>_<what>" for each.
   virtual std::vector<std::string> Relations(const std::string &name) const = 0;
   // A field by its TTree name ("MCParticles.momentum.x", "_MCParticles_parents.index"), for the event loaded.
   virtual Field Column(const std::string &name) = 0;
};

class TreeSource final : public Source {
public:
   TreeSource(TTree *t, const TypeTable &types) : Source(types), tree(t) {}
   const char *Layout() const override { return "TTree"; }
   long long Entries() const override { return tree->GetEntries(); }
   void Load(long long entry) override { tree->GetEntry(entry); }
   std::vector<Collection> Collections() const override
   {
      std::vector<Collection> found;
      for (TObject *object : *tree->GetListOfBranches()) {
         auto *branch = static_cast<TBranch *>(object);
         std::string name = branch->GetName();
         if (name.empty() || name[0] == '_') continue; // relations and vector members
         Collection c;
         c.name = name;
         c.type = branch->GetClassName() ? branch->GetClassName() : "";
         c.kind = types.Of(c.type);
         found.push_back(c);
      }
      return found;
   }
   std::vector<std::string> Relations(const std::string &name) const override
   {
      std::vector<std::string> found;
      const std::string prefix = "_" + name + "_";
      for (TObject *object : *tree->GetListOfBranches()) {
         std::string b = object->GetName();
         if (b.rfind(prefix, 0) == 0 && b.size() > prefix.size()) found.push_back(b);
      }
      return found;
   }
   Field Column(const std::string &name) override
   {
      // Looked up once: TTree::GetLeaf searches every branch by name.
      auto f = leaves.find(name);
      if (f == leaves.end()) f = leaves.emplace(name, tree->GetLeaf(name.c_str())).first;
      Field field;
      field.leaf = f->second;
      return field;
   }

private:
   TTree *tree;
   std::map<std::string, TLeaf *> leaves;
};

#if RB_HAS_RNTUPLE
class NTupleSource final : public Source {
public:
   NTupleSource(std::unique_ptr<ROOT::RNTupleReader> r, const TypeTable &types) : Source(types), reader(std::move(r)) {}
   const char *Layout() const override { return "RNTuple"; }
   long long Entries() const override { return (long long)reader->GetNEntries(); }
   void Load(long long entry) override
   {
      current = entry;
      cache.clear();
   }
   std::vector<Collection> Collections() const override
   {
      std::vector<Collection> found;
      const auto &d = reader->GetDescriptor();
      for (const auto &top : d.GetTopLevelFields()) {
         const std::string name = top.GetFieldName();
         if (name.empty() || name[0] == '_') continue;
         Collection c;
         c.name = name;
         c.type = top.GetTypeName();
         c.kind = types.Of(c.type);
         found.push_back(c);
      }
      return found;
   }
   std::vector<std::string> Relations(const std::string &name) const override
   {
      std::vector<std::string> found;
      const std::string prefix = "_" + name + "_";
      for (const auto &top : reader->GetDescriptor().GetTopLevelFields()) {
         const std::string n = top.GetFieldName();
         if (n.rfind(prefix, 0) == 0 && n.size() > prefix.size()) found.push_back(n);
      }
      return found;
   }
   Field Column(const std::string &name) override
   {
      Field f;
      auto c = cache.find(name);
      if (c == cache.end()) c = cache.emplace(name, Read(name)).first;
      if (!c->second.exists) return f;
      f.values = &c->second.values;
      f.longs = &c->second.longs;
      return f;
   }

private:
   struct Values {
      bool exists = false;
      std::vector<double> values;
      std::vector<int64_t> longs;
   };
   // A view on one number inside a collection's elements, typed as the file stores it.
   struct Reader {
      bool ok = false;
      std::function<void(ROOT::RNTupleLocalIndex, double &, int64_t &)> at;
      std::unique_ptr<ROOT::RNTupleCollectionView> collection;
   };

   template <typename T>
   static std::function<void(ROOT::RNTupleLocalIndex, double &, int64_t &)> Typed(ROOT::RNTupleReader &r, const std::string &path)
   {
      auto view = std::make_shared<ROOT::RNTupleView<T>>(r.GetView<T>(path));
      return [view](ROOT::RNTupleLocalIndex i, double &d, int64_t &l) {
         const T v = (*view)(i);
         d = double(v);
         l = int64_t(v);
      };
   }

   Reader &ReaderFor(const std::string &name)
   {
      auto f = readers.find(name);
      if (f != readers.end()) return f->second;
      Reader &made = readers[name];
      // "Coll.a.b" -> collection "Coll", item field "Coll._0.a.b"
      const size_t dot = name.find('.');
      if (dot == std::string::npos) return made;
      const std::string collection = name.substr(0, dot), path = collection + "._0." + name.substr(dot + 1);
      const auto &d = reader->GetDescriptor();
      if (d.FindFieldId(collection) == ROOT::kInvalidDescriptorId) return made;
      const auto id = d.FindFieldId(path);
      if (id == ROOT::kInvalidDescriptorId) return made;
      std::string type = d.GetFieldDescriptor(id).GetTypeName();
      if (type.rfind("std::", 0) == 0) type = type.substr(5);
      try {
         if (type == "float") made.at = Typed<float>(*reader, path);
         else if (type == "double") made.at = Typed<double>(*reader, path);
         else if (type == "int32_t" || type == "int") made.at = Typed<std::int32_t>(*reader, path);
         else if (type == "uint32_t" || type == "unsigned int") made.at = Typed<std::uint32_t>(*reader, path);
         else if (type == "int64_t" || type == "long") made.at = Typed<std::int64_t>(*reader, path);
         else if (type == "uint64_t" || type == "unsigned long") made.at = Typed<std::uint64_t>(*reader, path);
         else if (type == "int16_t" || type == "short") made.at = Typed<std::int16_t>(*reader, path);
         else if (type == "uint16_t" || type == "unsigned short") made.at = Typed<std::uint16_t>(*reader, path);
         else if (type == "int8_t" || type == "char") made.at = Typed<std::int8_t>(*reader, path);
         else if (type == "uint8_t" || type == "unsigned char") made.at = Typed<std::uint8_t>(*reader, path);
         else if (type == "bool") made.at = Typed<bool>(*reader, path);
         else return made;
         made.collection = std::make_unique<ROOT::RNTupleCollectionView>(reader->GetCollectionView(collection));
         made.ok = true;
      } catch (const std::exception &) {
         made.ok = false;
      }
      return made;
   }

   Values Read(const std::string &name)
   {
      Values v;
      Reader &r = ReaderFor(name);
      if (!r.ok) return v;
      v.exists = true;
      for (auto i : r.collection->GetCollectionRange(ROOT::NTupleSize_t(current))) {
         double d = 0;
         int64_t l = 0;
         r.at(i, d, l);
         v.values.push_back(d);
         v.longs.push_back(l);
      }
      return v;
   }

   std::unique_ptr<ROOT::RNTupleReader> reader;
   std::map<std::string, Reader> readers;
   std::map<std::string, Values> cache;
   long long current = 0;
};
#endif

// ---- RootView's event layout ("RVEV", EventIO.cs) -----------------------------------------------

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
   // .NET's BinaryWriter.Write(string): its UTF-8 length as a 7-bit varint, then the bytes.
   void S(const std::string &s)
   {
      uint32_t n = uint32_t(s.size());
      while (n >= 0x80) { U8(uint8_t(n | 0x80)); n >>= 7; }
      U8(uint8_t(n));
      Bytes(s.data(), s.size());
   }
};

// RootView's enumerations, as numbers (Event.cs).
constexpr uint8_t kGenerator = 0, kSimulation = 1, kReconstruction = 2;
constexpr uint8_t kStatusPrimary = 1, kStatusSecondary = 2, kStatusIntermediate = 3;
constexpr uint8_t kItemParticle = 0, kItemPoint = 1, kItemHit = 2, kItemCluster = 3, kItemTrack = 4;

struct ItemRef { uint8_t kind = 0; int32_t index = -1; };
struct OutParticle { uint8_t stage, status; int32_t collection, pdg, parent; int64_t id; double charge, mass, time, v[3], p[3], e[3]; bool hasEnd; };
struct OutPoint { uint8_t stage; int32_t collection; int64_t id; double pos[3], mom[3]; bool hasMom; double time, path; ItemRef owner; };
struct OutHit { uint8_t stage; int32_t collection, particle; int64_t id; double pos[3], energy, time; uint64_t cell; };
struct OutCluster { uint8_t stage; int32_t collection, size; int64_t id; double pos[3], energy, time; };
struct OutTrack { uint8_t stage; int32_t collection; int64_t id; double qop, theta, phi, d0, z0, chi2; int32_t ndf, first, count; };
struct OutLink { uint8_t stage; int32_t collection; int64_t id; ItemRef from, to; double weight; };

constexpr double kCm = 0.1; // mm to cm
constexpr double kGevPerTeslaMm = 0.299792458e-3; // pT (GeV) = this * B (T) * R (mm)

// Where a collection's items went: which table, from which row, how many, of which stage.
struct Placed { uint8_t kind; int base, count; uint8_t stage; };

std::vector<long long> ParseEntries(const std::string &text)
{
   std::vector<long long> out;
   std::stringstream in(text);
   std::string part;
   while (std::getline(in, part, ','))
      if (!part.empty()) out.push_back(std::atoll(part.c_str()));
   return out;
}

} // namespace

int CmdPodio(const Args &args)
{
   const std::string path = Positional(args, 0);
   if (path.empty())
      Fail("podio needs a file: root-bridge podio FILE [--where EXPR] [--first N --count M --out FILE.rve]");
   // ROOT says, for every class of the file, that it has no dictionary for it and reads it from the
   // file's own description: that is how this reader works, not a fault, so it is not passed on.
   gErrorIgnoreLevel = kError;
   std::unique_ptr<TFile> file(TFile::Open(path.c_str(), "READ"));
   if (!file || file->IsZombie())
      Fail("podio: the file could not be opened: " + path);

   // The types an experiment adds to EDM4hep: the table installed beside the bridge, then the user's.
   TypeTable types;
   types.Read(ExecutableDirectory() + "/../share/rootview/podio-types.json");
   std::vector<std::string> typesNotRead;
   for (size_t i = 0; i + 1 < args.size(); ++i)
      if (args[i] == "--types" && !types.Read(args[i + 1])) typesNotRead.push_back(args[i + 1]);

   std::unique_ptr<Source> source;
   if (auto *tree = file->Get<TTree>("events")) source = std::make_unique<TreeSource>(tree, types);
#if RB_HAS_RNTUPLE
   else if (auto *ntuple = file->Get<ROOT::RNTuple>("events")) {
      ROOT::RNTupleDescriptor::RCreateModelOptions options;
      options.SetEmulateUnknownTypes(true);
      source = std::make_unique<NTupleSource>(ROOT::RNTupleReader::Open(options, *ntuple), types);
   }
#endif
   if (!source) {
#if RB_HAS_RNTUPLE
      Fail("podio: no 'events' TTree or RNTuple: this is not a podio file: " + path);
#else
      Fail("podio: no 'events' TTree, and this ROOT has no RNTuple to look for one: " + path);
#endif
   }
   const std::vector<Collection> collections = source->Collections();
   const long long entries = source->Entries();

   // Every collection's id, so that a relation says by name what it points to.
   std::map<int64_t, std::string> nameOfId;
   for (const Collection &c : collections) nameOfId[int64_t(CollectionId(c.name))] = c.name;

   // The versions podio wrote it with, when the file says (TTree layout).
   Json versions = Json::object();
   if (auto *meta = file->Get<TTree>("podio_metadata")) {
      meta->GetEntry(0);
      // podio's own version, and every data model's ("<model>___Version"): whichever models the file uses.
      std::vector<std::string> named = {"PodioBuildVersion"};
      for (TObject *object : *meta->GetListOfBranches()) {
         const std::string name = object->GetName();
         if (name.size() > 10 && name.compare(name.size() - 10, 10, "___Version") == 0) named.push_back(name);
      }
      for (const std::string &whatName : named) {
         const char *what = whatName.c_str();
         TBranch *branch = meta->GetBranch(what);
         if (!branch) continue;
         // major, minor, patch: sub-branches of the version's branch.
         auto part = [&](const char *p) {
            for (TObject *sub : *branch->GetListOfBranches()) {
               std::string name = sub->GetName();
               if (name == p || (name.size() > std::strlen(p) && name.compare(name.size() - std::strlen(p) - 1, std::string::npos, std::string(".") + p) == 0)) {
                  TLeaf *l = static_cast<TBranch *>(sub)->GetLeaf(sub->GetName());
                  if (!l && static_cast<TBranch *>(sub)->GetListOfLeaves()->GetEntries() > 0) l = static_cast<TLeaf *>(static_cast<TBranch *>(sub)->GetListOfLeaves()->At(0));
                  return l ? int(l->GetValue(0)) : -1;
               }
            }
            return -1;
         };
         versions[what] = std::to_string(part("major")) + "." + std::to_string(part("minor")) + "." + std::to_string(part("patch"));
      }
   }

   // ---- a selection over the events, by RDataFrame on the file's own columns ----
   const std::string where = OptionValue(args, "--where");
   std::vector<long long> chosen;
   bool selecting = false;
   if (!where.empty()) {
#if RB_HAS_DATAFRAME
      selecting = true;
      try {
         ROOT::RDataFrame frame("events", path);
         auto kept = frame.Define("rv_entry_", "(Long64_t)rdfentry_").Filter(where).Take<Long64_t>("rv_entry_");
         for (Long64_t e : *kept) chosen.push_back(e);
         std::sort(chosen.begin(), chosen.end());
      } catch (const std::exception &failure) {
         Fail(std::string("podio: the selection could not be applied: ") + failure.what());
      }
#else
      Fail("podio: this ROOT was built without RDataFrame, so a selection cannot be applied");
#endif
   }
   if (OptionValue(args, "--entries").size() > 0) {
      std::vector<long long> listed = ParseEntries(OptionValue(args, "--entries"));
      if (selecting) {
         std::set<long long> keep(chosen.begin(), chosen.end());
         chosen.clear();
         for (long long e : listed) if (keep.count(e)) chosen.push_back(e);
      } else {
         chosen = listed;
      }
      selecting = true;
   }

   const std::string out = OptionValue(args, "--out");
   if (out.empty()) {
      Json list = Json::array();
      std::map<std::string, int> counts;
      std::set<std::string> unknown; // element types of a data model that no table maps: the user may say how to read them
      for (const Collection &c : collections) {
         const std::string element = ElementOf(c.type);
         if (c.kind == Kind::Other) {
            if (element.empty() || element.rfind("podio::", 0) == 0 || element.find("::") == std::string::npos) continue; // plain vectors, podio's own
            if (element.size() > 4 && element.compare(element.size() - 4, 4, "Data") == 0 && !types.Knows(element)) unknown.insert(element);
         }
         list.push_back({{"name", c.name}, {"type", c.type}, {"kind", KindName(c.kind)}});
         counts[KindName(c.kind)]++;
      }
      Json reply = {{"ok", true}, {"file", path}, {"layout", source->Layout()}, {"entries", entries}, {"collections", list}, {"kinds", counts}, {"versions", versions},
                    {"typesFiles", types.files}, {"typesNotRead", typesNotRead}, {"unknownTypes", std::vector<std::string>(unknown.begin(), unknown.end())}};
      if (!where.empty()) {
         const size_t shown = std::min<size_t>(chosen.size(), 100000);
         reply["where"] = where;
         reply["selected"] = (long long)chosen.size();
         reply["selection"] = std::vector<long long>(chosen.begin(), chosen.begin() + long(shown));
      }
      Emit(reply);
      return 0;
   }

   long long first = std::atoll(OptionValue(args, "--first", "0").c_str());
   long long count = std::atoll(OptionValue(args, "--count", "10").c_str());
   if (first < 0) first = 0;
   std::vector<long long> toRead;
   if (selecting) {
      for (long long e : chosen)
         if (e >= first && e < entries && (count <= 0 || (long long)toRead.size() < count)) toRead.push_back(e);
   } else {
      if (first >= entries) Fail("podio: the file has " + std::to_string(entries) + " events; --first is beyond them");
      if (count <= 0 || first + count > entries) count = entries - first;
      for (long long e = first; e < first + count; ++e) toRead.push_back(e);
   }
   const std::string bzText = OptionValue(args, "--bz");
   const bool haveBz = !bzText.empty();
   const double bz = haveBz ? std::atof(bzText.c_str()) : 0.0;

   Writer w;
   w.file = std::fopen(out.c_str(), "wb");
   if (!w.file) Fail("podio: cannot write " + out);
   w.U32(0x56455652); // "RVEV"
   w.I32(2);
   w.I32(int32_t(toRead.size()));

   long totalParticles = 0, totalHits = 0, totalClusters = 0, totalTracks = 0, totalLinks = 0, unlinked = 0, unresolvedLinks = 0, helixWithoutField = 0;
   const std::string sourceName = path.substr(path.find_last_of('/') + 1);

   for (long long entry : toRead) {
      source->Load(entry);
      auto Leaf = [&](const std::string &n) { return source->Column(n); };
      // The first of these fields the file has (EDM4hep renamed a few between versions).
      auto LeafOf = [&](std::initializer_list<std::string> ns) {
         for (const std::string &n : ns) {
            Field f = Leaf(n);
            if (f.Exists()) return f;
         }
         return Field{};
      };

      std::vector<std::string> names;
      std::map<std::string, int> nameIndex;
      auto collectionIndex = [&](const std::string &n) {
         auto f = nameIndex.find(n);
         if (f != nameIndex.end()) return f->second;
         nameIndex[n] = int(names.size());
         names.push_back(n);
         return int(names.size()) - 1;
      };

      std::vector<OutParticle> particles;
      std::vector<OutPoint> points;
      std::vector<OutHit> hits;
      std::vector<OutCluster> clusters;
      std::vector<OutTrack> tracks;
      std::vector<OutLink> links;
      std::map<std::string, Placed> placed;

      // Older podio numbered collections in order: what MCParticles' own relations carry is its id.
      std::map<int64_t, std::string> idName = nameOfId;
      for (const Collection &c : collections) {
         if (c.kind != Kind::Particles) continue;
         Field parentIds = Leaf("_" + c.name + "_parents.collectionID"), daughterIds = Leaf("_" + c.name + "_daughters.collectionID");
         int64_t id = parentIds.Size() > 0 ? parentIds.Long(0) : daughterIds.Size() > 0 ? daughterIds.Long(0) : -1;
         if (id >= 0 && !idName.count(id)) idName[id] = c.name;
      }
      // What a relation's element points to: the item it became here, or none.
      auto resolve = [&](const std::string &relation, int i) -> ItemRef {
         Field index = Leaf(relation + ".index"), id = Leaf(relation + ".collectionID");
         if (i < 0 || i >= index.Size()) return {};
         auto name = idName.find(id.Long(i));
         if (name == idName.end()) return {};
         auto where = placed.find(name->second);
         if (where == placed.end()) return {};
         const int64_t at = index.Long(i);
         if (at < 0 || at >= where->second.count) return {};
         return {where->second.kind, int32_t(where->second.base + at)};
      };
      auto particleOf = [&](const std::string &relation, int i) -> int32_t {
         ItemRef r = resolve(relation, i);
         return r.kind == kItemParticle ? r.index : -1;
      };
      auto relationNamed = [&](const std::string &n, std::initializer_list<const char *> whats) {
         for (const char *what : whats) {
            const std::string r = "_" + n + "_" + what;
            if (Leaf(r + ".index").Exists()) return r;
         }
         return std::string();
      };

      // ---- particles first (hits and links point to them) ----
      for (const Collection &c : collections) {
         if (c.kind != Kind::Particles) continue;
         const std::string &n = c.name;
         Field pdg = LeafOf({n + ".PDG", n + ".pdg"}), gen = Leaf(n + ".generatorStatus"), charge = Leaf(n + ".charge"), time = Leaf(n + ".time"),
               mass = Leaf(n + ".mass"), vx = Leaf(n + ".vertex.x"), vy = Leaf(n + ".vertex.y"), vz = Leaf(n + ".vertex.z"),
               ex = Leaf(n + ".endpoint.x"), ey = Leaf(n + ".endpoint.y"), ez = Leaf(n + ".endpoint.z"),
               px = Leaf(n + ".momentum.x"), py = Leaf(n + ".momentum.y"), pz = Leaf(n + ".momentum.z"),
               pBegin = Leaf(n + ".parents_begin"), pEnd = Leaf(n + ".parents_end"), parents = Leaf("_" + n + "_parents.index");
         const int collection = collectionIndex(n), base = int(particles.size());
         for (int i = 0; i < pdg.Size(); ++i) {
            OutParticle p{};
            const int status = int(gen.At(i));
            p.stage = status != 0 ? kGenerator : kSimulation;
            p.status = status == 1 ? kStatusPrimary : status != 0 ? kStatusIntermediate : kStatusSecondary;
            p.collection = collection;
            p.id = i;
            p.pdg = int32_t(pdg.At(i));
            p.charge = charge.At(i);
            p.mass = mass.At(i);
            p.time = time.At(i);
            p.v[0] = vx.At(i) * kCm; p.v[1] = vy.At(i) * kCm; p.v[2] = vz.At(i) * kCm;
            p.e[0] = ex.At(i) * kCm; p.e[1] = ey.At(i) * kCm; p.e[2] = ez.At(i) * kCm;
            p.p[0] = px.At(i); p.p[1] = py.At(i); p.p[2] = pz.At(i);
            p.hasEnd = p.e[0] != 0 || p.e[1] != 0 || p.e[2] != 0;
            const int begin = int(pBegin.At(i)), end = int(pEnd.At(i));
            p.parent = end > begin && begin < parents.Size() ? int32_t(base + parents.Long(begin)) : -1;
            particles.push_back(p);
         }
         placed[n] = {kItemParticle, base, int(particles.size()) - base, kSimulation};
      }

      // ---- everything else, in the file's order ----
      for (const Collection &c : collections) {
         const std::string &n = c.name;
         switch (c.kind) {
         case Kind::SimTrackerHits: {
            Field x = Leaf(n + ".position.x"), y = Leaf(n + ".position.y"), z = Leaf(n + ".position.z"), e = LeafOf({n + ".eDep", n + ".EDep"}),
                  t = Leaf(n + ".time"), cell = Leaf(n + ".cellID");
            // EDM4hep 0.99 named the relation "particle"; earlier ones "MCParticle".
            const std::string relation = relationNamed(n, {"particle", "MCParticle"});
            const int collection = collectionIndex(n), base = int(hits.size());
            for (int i = 0; i < x.Size(); ++i) {
               OutHit h{kSimulation, collection, relation.empty() ? -1 : particleOf(relation, i), i, {x.At(i) * kCm, y.At(i) * kCm, z.At(i) * kCm}, e.At(i), t.At(i), uint64_t(cell.Long(i))};
               if (h.particle < 0) ++unlinked;
               hits.push_back(h);
            }
            placed[n] = {kItemHit, base, int(hits.size()) - base, kSimulation};
            break;
         }
         case Kind::SimCaloHits: {
            Field x = Leaf(n + ".position.x"), y = Leaf(n + ".position.y"), z = Leaf(n + ".position.z"), e = Leaf(n + ".energy"),
                  cell = Leaf(n + ".cellID"), cBegin = Leaf(n + ".contributions_begin"), cEnd = Leaf(n + ".contributions_end"),
                  links = Leaf("_" + n + "_contributions.index"), linkIds = Leaf("_" + n + "_contributions.collectionID");
            const int collection = collectionIndex(n), base = int(hits.size());
            for (int i = 0; i < x.Size(); ++i) {
               OutHit h{kSimulation, collection, -1, i, {x.At(i) * kCm, y.At(i) * kCm, z.At(i) * kCm}, e.At(i), 0.0, uint64_t(cell.Long(i))};
               // Its time: the first contribution's; its particle: the one that gave the most.
               double earliest = INFINITY, most = -1;
               for (int k = int(cBegin.At(i)); k < int(cEnd.At(i)) && k < links.Size(); ++k) {
                  // The contributions' collection: by its id, or as files before hashed ids named it.
                  auto named = idName.find(linkIds.Long(k));
                  const std::string contributions = named != idName.end() ? named->second : n + "Contributions";
                  Field cTime = Leaf(contributions + ".time"), cEnergy = Leaf(contributions + ".energy");
                  const int at = int(links.Long(k));
                  if (at < 0 || at >= cTime.Size()) continue;
                  earliest = std::min(earliest, cTime.At(at));
                  if (cEnergy.At(at) > most) {
                     most = cEnergy.At(at);
                     const std::string cRelation = relationNamed(contributions, {"particle", "MCParticle"});
                     h.particle = cRelation.empty() ? -1 : particleOf(cRelation, at);
                  }
               }
               h.time = std::isfinite(earliest) ? earliest : 0.0;
               if (h.particle < 0) ++unlinked;
               hits.push_back(h);
            }
            placed[n] = {kItemHit, base, int(hits.size()) - base, kSimulation};
            break;
         }
         case Kind::TrackerHits:
         case Kind::CaloHits: {
            Field x = Leaf(n + ".position.x"), y = Leaf(n + ".position.y"), z = Leaf(n + ".position.z"),
                  e = LeafOf({n + ".edep", n + ".eDep", n + ".EDep", n + ".energy"}), t = Leaf(n + ".time"), cell = Leaf(n + ".cellID");
            const int collection = collectionIndex(n), base = int(hits.size());
            for (int i = 0; i < x.Size(); ++i)
               hits.push_back({kReconstruction, collection, -1, i, {x.At(i) * kCm, y.At(i) * kCm, z.At(i) * kCm}, e.At(i), t.At(i), uint64_t(cell.Long(i))});
            placed[n] = {kItemHit, base, int(hits.size()) - base, kReconstruction};
            break;
         }
         case Kind::Clusters: {
            Field x = Leaf(n + ".position.x"), y = Leaf(n + ".position.y"), z = Leaf(n + ".position.z"), e = Leaf(n + ".energy"),
                  t = Leaf(n + ".time"), size = Leaf(n + ".nhits"), hBegin = Leaf(n + ".hits_begin"), hEnd = Leaf(n + ".hits_end");
            const int collection = collectionIndex(n), base = int(clusters.size());
            for (int i = 0; i < x.Size(); ++i) {
               const int32_t members = size.Exists() ? int32_t(size.At(i)) : int32_t(hEnd.Long(i) - hBegin.Long(i));
               clusters.push_back({kReconstruction, collection, members, i, {x.At(i) * kCm, y.At(i) * kCm, z.At(i) * kCm}, e.At(i), t.At(i)});
            }
            placed[n] = {kItemCluster, base, int(clusters.size()) - base, kReconstruction};
            break;
         }
         case Kind::RecoParticles: {
            Field pdg = LeafOf({n + ".PDG", n + ".type"}), charge = Leaf(n + ".charge"), mass = Leaf(n + ".mass"),
                  px = Leaf(n + ".momentum.x"), py = Leaf(n + ".momentum.y"), pz = Leaf(n + ".momentum.z"),
                  rx = Leaf(n + ".referencePoint.x"), ry = Leaf(n + ".referencePoint.y"), rz = Leaf(n + ".referencePoint.z");
            const int collection = collectionIndex(n), base = int(particles.size());
            for (int i = 0; i < px.Size(); ++i) {
               OutParticle p{};
               p.stage = kReconstruction;
               p.status = kStatusPrimary;
               p.collection = collection;
               p.id = i;
               p.pdg = int32_t(pdg.At(i));
               p.charge = charge.At(i);
               p.mass = mass.At(i);
               p.v[0] = rx.At(i) * kCm; p.v[1] = ry.At(i) * kCm; p.v[2] = rz.At(i) * kCm;
               p.p[0] = px.At(i); p.p[1] = py.At(i); p.p[2] = pz.At(i);
               p.parent = -1;
               particles.push_back(p);
            }
            placed[n] = {kItemParticle, base, int(particles.size()) - base, kReconstruction};
            break;
         }
         case Kind::Tracks: {
            // edm4eic::Track: a position and momentum (at the vertex), a charge. Its one point is where
            // RootView starts following it through the field; its measurements, when the file keeps
            // them, are in collections of their own.
            Field x = Leaf(n + ".position.x"), y = Leaf(n + ".position.y"), z = Leaf(n + ".position.z"),
                  px = Leaf(n + ".momentum.x"), py = Leaf(n + ".momentum.y"), pz = Leaf(n + ".momentum.z"),
                  q = Leaf(n + ".charge"), chi2 = Leaf(n + ".chi2"), ndf = Leaf(n + ".ndf"), t = Leaf(n + ".time");
            const int collection = collectionIndex(n), base = int(tracks.size());
            for (int i = 0; i < x.Size(); ++i) {
               const double pos[3] = {x.At(i) * kCm, y.At(i) * kCm, z.At(i) * kCm}, mom[3] = {px.At(i), py.At(i), pz.At(i)};
               const double p = std::sqrt(mom[0] * mom[0] + mom[1] * mom[1] + mom[2] * mom[2]);
               const double phi = std::atan2(mom[1], mom[0]);
               OutTrack track{kReconstruction, collection, i, p > 0 ? q.At(i) / p : 0.0, p > 0 ? std::acos(std::max(-1.0, std::min(1.0, mom[2] / p))) : 0.0, phi,
                              -pos[0] * std::sin(phi) + pos[1] * std::cos(phi), pos[2], chi2.At(i), int32_t(ndf.At(i)), int32_t(points.size()), 1};
               OutPoint point{kReconstruction, collection, int64_t(i) << 32, {pos[0], pos[1], pos[2]}, {mom[0], mom[1], mom[2]}, p > 0, t.At(i), 0.0, {kItemTrack, int32_t(tracks.size())}};
               points.push_back(point);
               tracks.push_back(track);
            }
            placed[n] = {kItemTrack, base, int(tracks.size()) - base, kReconstruction};
            break;
         }
         case Kind::TrackSegments: {
            // edm4eic::TrackSegment: the points of a track at surfaces it crossed, as the fit put them.
            const std::string member = "_" + n + "_points";
            Field pBegin = Leaf(n + ".points_begin"), pEnd = Leaf(n + ".points_end"),
                  x =Leaf(member + ".position.x"), y = Leaf(member + ".position.y"), z = Leaf(member + ".position.z"),
                  px = Leaf(member + ".momentum.x"), py = Leaf(member + ".momentum.y"), pz = Leaf(member + ".momentum.z"),
                  t = Leaf(member + ".time"), s = Leaf(member + ".pathlength");
            const int collection = collectionIndex(n), base = int(tracks.size());
            for (int i = 0; i < pBegin.Size(); ++i) {
               const int begin = int(pBegin.Long(i)), end = std::min(int(pEnd.Long(i)), x.Size());
               OutTrack track{kReconstruction, collection, i, 0, 0, 0, 0, 0, 0, 0, end > begin ? int32_t(points.size()) : -1, std::max(0, end - begin)};
               for (int k = begin; k < end; ++k)
                  points.push_back({kReconstruction, collection, (int64_t(i) << 32) | uint32_t(k - begin), {x.At(k) * kCm, y.At(k) * kCm, z.At(k) * kCm},
                                    {px.At(k), py.At(k), pz.At(k)}, true, t.At(k), s.At(k) * kCm, {kItemTrack, int32_t(tracks.size())}});
               if (end > begin) {
                  const double mx = px.At(begin), my = py.At(begin), mz = pz.At(begin), p = std::sqrt(mx * mx + my * my + mz * mz);
                  track.theta = p > 0 ? std::acos(mz / p) : 0;
                  track.phi = std::atan2(my, mx);
               }
               tracks.push_back(track);
            }
            placed[n] = {kItemTrack, base, int(tracks.size()) - base, kReconstruction};
            break;
         }
         case Kind::HelixTracks: {
            // edm4hep::Track: helix parameters at a few places (at the IP, the first hit, the last hit, the
            // calorimeter). The path is the exact helix of each state up to where the next state lies; the
            // momentum needs the field along z, which the file does not keep (--bz).
            const std::string member = "_" + n + "_trackStates";
            Field sBegin = Leaf(n + ".trackStates_begin"), sEnd = Leaf(n + ".trackStates_end"), chi2 = Leaf(n + ".chi2"), ndf = Leaf(n + ".ndf"),
                  loc = Leaf(member + ".location"), d0 = Leaf(member + ".D0"), phi0 = Leaf(member + ".phi"), omega = Leaf(member + ".omega"),
                  z0 = Leaf(member + ".Z0"), tanL = Leaf(member + ".tanLambda"), time = Leaf(member + ".time"),
                  rx = Leaf(member + ".referencePoint.x"), ry = Leaf(member + ".referencePoint.y"), rz = Leaf(member + ".referencePoint.z");
            const int collection = collectionIndex(n), base = int(tracks.size());
            // The order along a track: at the vertex, at the IP, first hit, last hit, calorimeter (AtOther last).
            auto rank = [](int location) { switch (location) { case 5: return 0; case 1: return 1; case 2: return 2; case 3: return 3; case 4: return 4; default: return 5; } };
            for (int i = 0; i < sBegin.Size(); ++i) {
               std::vector<int> states;
               for (int k = int(sBegin.Long(i)); k < int(sEnd.Long(i)) && k < d0.Size(); ++k) states.push_back(k);
               std::stable_sort(states.begin(), states.end(), [&](int a, int b) { return rank(int(loc.At(a))) < rank(int(loc.At(b))); });
               OutTrack track{kReconstruction, collection, i, 0, 0, 0, 0, 0, chi2.At(i), int32_t(ndf.At(i)), -1, 0};
               if (states.empty()) { tracks.push_back(track); continue; }
               const int s0 = states[0];
               const double w0 = omega.At(s0), lambda0 = tanL.At(s0);
               track.phi = phi0.At(s0);
               track.theta = std::atan2(1.0, lambda0);
               track.d0 = d0.At(s0) * kCm;
               track.z0 = z0.At(s0) * kCm;
               // Positive omega curves clockwise seen from +z; a positive particle does that in a field along +z.
               const double charge = w0 == 0 ? 0.0 : (w0 > 0 ? 1.0 : -1.0) * (haveBz && bz < 0 ? -1.0 : 1.0);
               const double pt = haveBz && w0 != 0 ? kGevPerTeslaMm * std::fabs(bz) / std::fabs(w0) : 0.0;
               if (pt > 0) track.qop = charge / (pt * std::sqrt(1 + lambda0 * lambda0));
               else ++helixWithoutField;
               track.first = int32_t(points.size());
               const int32_t self = int32_t(tracks.size());
               double travelled = 0;
               auto pca = [&](int k, double *at) {
                  at[0] = rx.At(k) - d0.At(k) * std::sin(phi0.At(k));
                  at[1] = ry.At(k) + d0.At(k) * std::cos(phi0.At(k));
                  at[2] = rz.At(k) + z0.At(k);
               };
               auto add = [&](const double *at, double psi, double lambda, double t, bool momentum) {
                  OutPoint point{kReconstruction, collection, (int64_t(i) << 32) | uint32_t(points.size() - size_t(track.first)),
                                 {at[0] * kCm, at[1] * kCm, at[2] * kCm}, {pt * std::cos(psi), pt * std::sin(psi), pt * lambda}, momentum && pt > 0, t, travelled * kCm, {kItemTrack, self}};
                  points.push_back(point);
               };
               for (size_t m = 0; m < states.size(); ++m) {
                  const int k = states[m];
                  double a[3];
                  pca(k, a);
                  const double phi = phi0.At(k), w = omega.At(k), lambda = tanL.At(k);
                  if (m + 1 == states.size()) {
                     add(a, phi, lambda, time.At(k), true);
                     break;
                  }
                  double b[3];
                  pca(states[m + 1], b);
                  // The transverse arc from this state's point to the next one's, along this state's circle.
                  double arc;
                  if (std::fabs(w) < 1e-12) {
                     arc = (b[0] - a[0]) * std::cos(phi) + (b[1] - a[1]) * std::sin(phi);
                  } else {
                     const double cx = a[0] + std::sin(phi) / w, cy = a[1] - std::cos(phi) / w;
                     const double from = std::atan2(a[1] - cy, a[0] - cx), to = std::atan2(b[1] - cy, b[0] - cx);
                     double turn = w > 0 ? from - to : to - from;
                     while (turn < 0) turn += 2 * M_PI;
                     while (turn >= 2 * M_PI) turn -= 2 * M_PI;
                     arc = turn / std::fabs(w);
                  }
                  if (!(arc > 0)) { add(a, phi, lambda, time.At(k), true); continue; }
                  // A point every 0.02 rad of turning, and at least every 2 cm.
                  const int steps = std::max(2, int(std::ceil(std::max(std::fabs(w) * arc / 0.02, arc / 20.0))));
                  const double length3 = std::sqrt(1 + lambda * lambda);
                  for (int j = 0; j < steps; ++j) {
                     const double s = arc * j / steps, psi = phi - w * s;
                     double at[3];
                     if (std::fabs(w) < 1e-12) { at[0] = a[0] + s * std::cos(phi); at[1] = a[1] + s * std::sin(phi); }
                     else { at[0] = a[0] + (std::sin(phi) - std::sin(psi)) / w; at[1] = a[1] + (std::cos(psi) - std::cos(phi)) / w; }
                     at[2] = a[2] + s * lambda;
                     add(at, psi, lambda, time.At(k), true);
                     travelled += (arc / steps) * length3;
                  }
               }
               track.count = int32_t(points.size()) - track.first;
               tracks.push_back(track);
            }
            placed[n] = {kItemTrack, base, int(tracks.size()) - base, kReconstruction};
            break;
         }
         default:
            break;
         }
      }

      // A track a segment follows is drawn by its segment, not followed again.
      for (const Collection &c : collections) {
         if (c.kind != Kind::TrackSegments) continue;
         const std::string relation = relationNamed(c.name, {"track"});
         auto at = placed.find(c.name);
         if (relation.empty() || at == placed.end()) continue;
         for (int i = 0; i < at->second.count; ++i) {
            ItemRef followed = resolve(relation, i);
            OutTrack &segment = tracks[size_t(at->second.base + i)];
            if (followed.kind != kItemTrack || followed.index < 0) continue;
            OutTrack &track = tracks[size_t(followed.index)];
            segment.qop = track.qop;
            if (segment.count > 1 && track.count == 1) {
               // Its one point stays in the table, owned by nobody that is drawn.
               points[size_t(track.first)].owner = {kItemTrack, -1};
               track.first = -1;
               track.count = 0;
            }
         }
      }

      // ---- links: every association of two items, the truth side first ----
      for (const Collection &c : collections) {
         if (c.kind != Kind::Associations) continue;
         std::vector<std::string> ends;
         for (const std::string &r : source->Relations(c.name))
            if (Leaf(r + ".index").Exists()) ends.push_back(r);
         if (ends.size() != 2) continue;
         Field weight = Leaf(c.name + ".weight");
         const int size = std::max(Leaf(ends[0] + ".index").Size(), weight.Size());
         // A one-to-one relation has one element per association; any other is not a link of two items.
         if (Leaf(ends[0] + ".index").Size() != size || Leaf(ends[1] + ".index").Size() != size) continue;
         const int collection = collectionIndex(c.name);
         for (int i = 0; i < size; ++i) {
            ItemRef a = resolve(ends[0], i), b = resolve(ends[1], i);
            if (a.index < 0 || b.index < 0) { ++unresolvedLinks; continue; }
            auto stageOf = [&](const ItemRef &r) {
               switch (r.kind) {
               case kItemParticle: return particles[size_t(r.index)].stage;
               case kItemHit: return hits[size_t(r.index)].stage;
               default: return kReconstruction;
               }
            };
            if (stageOf(a) == kReconstruction && stageOf(b) != kReconstruction) std::swap(a, b);
            links.push_back({kReconstruction, collection, i, a, b, weight.Exists() ? weight.At(i) : 1.0});
         }
      }

      // ---- the event, in EventIO's layout ----
      Field run = Leaf("EventHeader.runNumber"), number = Leaf("EventHeader.eventNumber"), stamp = Leaf("EventHeader.timeStamp");
      w.I64(run.Long(0));
      w.I64(number.Size() > 0 ? number.Long(0) : entry);
      w.S(sourceName);
      w.I64(entry);
      w.F64(0.0);
      w.S(std::string());
      w.I64(stamp.Long(0));
      w.I32(int32_t(names.size()));
      for (const std::string &name : names) w.S(name);

      w.I32(int32_t(particles.size()));
      for (const OutParticle &p : particles) {
         w.U8(p.stage); w.I32(p.collection); w.I64(p.id);
         w.I32(p.pdg); w.F64(p.charge); w.F64(p.mass); w.U8(p.status);
         w.V(p.v); w.V(p.p); w.F64(p.time);
         w.V(p.e); w.Bool(p.hasEnd); w.I32(p.parent);
      }
      w.I32(int32_t(points.size()));
      for (const OutPoint &p : points) {
         w.U8(p.stage); w.I32(p.collection); w.I64(p.id);
         w.V(p.pos); w.V(p.mom); w.Bool(p.hasMom); w.F64(p.time); w.F64(p.path);
         w.U8(p.owner.kind); w.I32(p.owner.index);
      }
      w.I32(int32_t(hits.size()));
      for (const OutHit &h : hits) {
         w.U8(h.stage); w.I32(h.collection); w.I64(h.id);
         w.V(h.pos); w.F64(h.energy); w.F64(h.time); w.U64(h.cell); w.I32(h.particle);
      }
      w.I32(int32_t(clusters.size()));
      for (const OutCluster &c : clusters) {
         w.U8(c.stage); w.I32(c.collection); w.I64(c.id);
         w.V(c.pos); w.F64(c.energy); w.F64(c.time); w.I32(c.size);
      }
      w.I32(int32_t(tracks.size()));
      for (const OutTrack &t : tracks) {
         w.U8(t.stage); w.I32(t.collection); w.I64(t.id);
         w.F64(t.qop); w.F64(t.theta); w.F64(t.phi); w.F64(t.d0); w.F64(t.z0); w.F64(t.chi2);
         w.I32(t.ndf); w.I32(t.first); w.I32(t.count);
      }
      w.I32(int32_t(links.size()));
      for (const OutLink &l : links) {
         w.U8(l.stage); w.I32(l.collection); w.I64(l.id);
         w.U8(l.from.kind); w.I32(l.from.index); w.U8(l.to.kind); w.I32(l.to.index); w.F64(l.weight);
      }
      totalParticles += long(particles.size());
      totalHits += long(hits.size());
      totalClusters += long(clusters.size());
      totalTracks += long(tracks.size());
      totalLinks += long(links.size());
   }
   const bool good = std::ferror(w.file) == 0;
   std::fclose(w.file);
   if (!good) Fail("podio: writing " + out + " failed");
   Json reply = {{"ok", true}, {"file", path}, {"layout", source->Layout()}, {"out", out}, {"entries", entries}, {"first", first},
                 {"events", (long long)toRead.size()}, {"particles", totalParticles}, {"hits", totalHits}, {"clusters", totalClusters},
                 {"tracks", totalTracks}, {"links", totalLinks}, {"linksUnresolved", unresolvedLinks}, {"tracksWithoutField", helixWithoutField},
                 {"hitsWithoutParticle", unlinked}, {"versions", versions}};
   if (selecting) reply["read"] = toRead;
   Emit(reply);
   return 0;
}

} // namespace rb
