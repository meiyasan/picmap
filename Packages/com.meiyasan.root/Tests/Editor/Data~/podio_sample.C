// A small podio file of EDM4hep classes, written twice — as a TTree and as an RNTuple — the way podio
// lays them out, for RootView's tests (PodioTests). The classes are declared here with EDM4hep's field
// names; the bridge that reads the files has no dictionary for any of them, as with a real file.
//
//   root -l -b -q 'podio_sample.C+("OUTPUT_DIRECTORY")'
//
// Entry 0: a mu+ (generator) and a photon it made (simulation); two tracker hits of the muon; one
// EDM4hep track with three states on an exact helix in Bz = 2 T (pT 1 GeV, tanLambda 0.5); a link
// from the track to the muon, weight 0.75. Entry 1: three particles and nothing else.
#include <ROOT/RNTupleModel.hxx>
#include <ROOT/RNTupleWriter.hxx>
#include <TFile.h>
#include <TTree.h>

#include <cmath>
#include <cstdint>
#include <string>
#include <vector>

namespace podio {
struct ObjectID {
   int32_t index = -1;
   uint32_t collectionID = 0;
};
} // namespace podio

namespace edm4hep {
struct Vector3f { float x = 0, y = 0, z = 0; };
struct Vector3d { double x = 0, y = 0, z = 0; };
struct EventHeaderData { uint64_t eventNumber = 0; uint32_t runNumber = 0; uint64_t timeStamp = 0; double weight = 1; };
struct MCParticleData {
   int32_t PDG = 0, generatorStatus = 0, simulatorStatus = 0;
   float charge = 0, time = 0;
   double mass = 0;
   Vector3d vertex, endpoint, momentum, momentumAtEndpoint;
   uint32_t parents_begin = 0, parents_end = 0, daughters_begin = 0, daughters_end = 0;
};
struct SimTrackerHitData {
   uint64_t cellID = 0;
   float eDep = 0, time = 0, pathLength = 0;
   int32_t quality = 0;
   Vector3d position;
   Vector3f momentum;
};
struct TrackState {
   int32_t location = 0;
   float D0 = 0, phi = 0, omega = 0, Z0 = 0, tanLambda = 0, time = 0;
   Vector3f referencePoint;
};
struct TrackData {
   int32_t type = 0;
   float chi2 = 0;
   int32_t ndf = 0, Nholes = 0;
   uint32_t trackStates_begin = 0, trackStates_end = 0, trackerHits_begin = 0, trackerHits_end = 0;
};
struct TrackMCParticleLinkData { float weight = 1; };
} // namespace edm4hep

// An experiment's own type on top of EDM4hep (the fields of a SimTrackerHit): read only when a types
// file says what it is.
namespace myexp {
struct WireHitData {
   uint64_t cellID = 0;
   float eDep = 0, time = 0;
   edm4hep::Vector3d position;
};
} // namespace myexp

#ifdef __ROOTCLING__
#pragma link C++ class podio::ObjectID+;
#pragma link C++ class std::vector<podio::ObjectID>+;
#pragma link C++ class edm4hep::Vector3f+;
#pragma link C++ class edm4hep::Vector3d+;
#pragma link C++ class edm4hep::EventHeaderData+;
#pragma link C++ class std::vector<edm4hep::EventHeaderData>+;
#pragma link C++ class edm4hep::MCParticleData+;
#pragma link C++ class std::vector<edm4hep::MCParticleData>+;
#pragma link C++ class edm4hep::SimTrackerHitData+;
#pragma link C++ class std::vector<edm4hep::SimTrackerHitData>+;
#pragma link C++ class edm4hep::TrackState+;
#pragma link C++ class std::vector<edm4hep::TrackState>+;
#pragma link C++ class edm4hep::TrackData+;
#pragma link C++ class std::vector<edm4hep::TrackData>+;
#pragma link C++ class edm4hep::TrackMCParticleLinkData+;
#pragma link C++ class std::vector<edm4hep::TrackMCParticleLinkData>+;
#pragma link C++ class myexp::WireHitData+;
#pragma link C++ class std::vector<myexp::WireHitData>+;
#endif

namespace {

// podio's collection id: MurmurHash3_x86_32 of the name, seed 0.
uint32_t Id(const std::string &name)
{
   const auto *d = reinterpret_cast<const uint8_t *>(name.data());
   const int n = int(name.size()), blocks = n / 4;
   auto rotl = [](uint32_t x, int r) { return (x << r) | (x >> (32 - r)); };
   uint32_t h = 0;
   for (int i = 0; i < blocks; ++i) {
      uint32_t k = uint32_t(d[4 * i]) | uint32_t(d[4 * i + 1]) << 8 | uint32_t(d[4 * i + 2]) << 16 | uint32_t(d[4 * i + 3]) << 24;
      k *= 0xcc9e2d51; k = rotl(k, 15); k *= 0x1b873593;
      h ^= k; h = rotl(h, 13); h = h * 5 + 0xe6546b64;
   }
   uint32_t k = 0;
   switch (n & 3) {
   case 3: k ^= uint32_t(d[4 * blocks + 2]) << 16; [[fallthrough]];
   case 2: k ^= uint32_t(d[4 * blocks + 1]) << 8; [[fallthrough]];
   case 1: k ^= d[4 * blocks]; k *= 0xcc9e2d51; k = rotl(k, 15); k *= 0x1b873593; h ^= k;
   }
   h ^= uint32_t(n);
   h ^= h >> 16; h *= 0x85ebca6b; h ^= h >> 13; h *= 0xc2b2ae35; h ^= h >> 16;
   return h;
}

struct Event {
   std::vector<edm4hep::EventHeaderData> header;
   std::vector<edm4hep::MCParticleData> particles;
   std::vector<podio::ObjectID> parents, daughters;
   std::vector<edm4hep::SimTrackerHitData> hits;
   std::vector<podio::ObjectID> hitParticle;
   std::vector<edm4hep::TrackData> tracks;
   std::vector<edm4hep::TrackState> states;
   std::vector<podio::ObjectID> trackHits;
   std::vector<edm4hep::TrackMCParticleLinkData> links;
   std::vector<podio::ObjectID> linkFrom, linkTo;
   std::vector<myexp::WireHitData> wireHits;
   std::vector<podio::ObjectID> wireHitParticle;
};

// The helix the track's states lie on (mm, GeV, T): EDM4hep's convention, omega > 0 turning clockwise seen from +z.
const double kBz = 2.0, kPt = 1.0, kPhi = 0.3, kTanL = 0.5, kD0 = 0.2, kZ0 = 1.0;
const double kOmega = 0.299792458e-3 * kBz / kPt; // a positive particle in +z field
void Along(double s, double &x, double &y, double &z, double &phi)
{
   const double x0 = -kD0 * std::sin(kPhi), y0 = kD0 * std::cos(kPhi);
   phi = kPhi - kOmega * s;
   x = x0 + (std::sin(kPhi) - std::sin(phi)) / kOmega;
   y = y0 + (std::cos(phi) - std::cos(kPhi)) / kOmega;
   z = kZ0 + s * kTanL;
}

std::vector<Event> Make()
{
   std::vector<Event> events(2);
   const uint32_t mc = Id("MCParticles"), siHits = Id("VXDCollection"), siTracks = Id("SiTracks");
   {
      Event &e = events[0];
      e.header.push_back({7, 42, 1700000000, 1.0});
      double x, y, z, phi;
      Along(800, x, y, z, phi);
      edm4hep::MCParticleData mu;
      mu.PDG = -13; mu.generatorStatus = 1; mu.charge = 1; mu.mass = 0.1056583755;
      mu.momentum = {kPt * std::cos(kPhi), kPt * std::sin(kPhi), kPt * kTanL};
      mu.endpoint = {x, y, z};
      mu.daughters_begin = 0; mu.daughters_end = 1;
      edm4hep::MCParticleData gamma;
      gamma.PDG = 22; gamma.generatorStatus = 0; gamma.time = 1.5;
      gamma.vertex = {x, y, z}; gamma.momentum = {0, 0.01, 0.02}; gamma.endpoint = {x, y + 100, z + 200};
      gamma.parents_begin = 0; gamma.parents_end = 1;
      e.particles = {mu, gamma};
      e.daughters.push_back({1, mc});
      e.parents.push_back({0, mc});
      for (double s : {300.0, 800.0}) {
         Along(s, x, y, z, phi);
         edm4hep::SimTrackerHitData h;
         h.cellID = uint64_t(s); h.eDep = 1e-4f; h.time = float(s / 299.792458); h.position = {x, y, z};
         e.hits.push_back(h);
         e.hitParticle.push_back({0, mc});
      }
      edm4hep::TrackData t;
      t.chi2 = 3.5f; t.ndf = 4; t.trackStates_begin = 0; t.trackStates_end = 3; t.trackerHits_begin = 0; t.trackerHits_end = 2;
      e.tracks.push_back(t);
      // At the IP (location 1) with the impact parameters; at the first (2) and last (3) hit, each about itself.
      edm4hep::TrackState ip;
      ip.location = 1; ip.D0 = float(kD0); ip.phi = float(kPhi); ip.omega = float(kOmega); ip.Z0 = float(kZ0); ip.tanLambda = float(kTanL);
      e.states.push_back(ip);
      int location = 2;
      for (double s : {300.0, 800.0}) {
         Along(s, x, y, z, phi);
         edm4hep::TrackState st;
         st.location = location++; st.phi = float(phi); st.omega = float(kOmega); st.tanLambda = float(kTanL);
         st.referencePoint = {float(x), float(y), float(z)};
         e.states.push_back(st);
      }
      e.trackHits = {{0, siHits}, {1, siHits}};
      // The experiment's own hit, by the photon.
      myexp::WireHitData wire;
      wire.cellID = 99; wire.eDep = 2e-4f; wire.time = 4.5f; wire.position = {x, y + 50, z + 100};
      e.wireHits.push_back(wire);
      e.wireHitParticle.push_back({1, mc});
      e.links.push_back({0.75f});
      e.linkFrom.push_back({0, siTracks});
      e.linkTo.push_back({0, mc});
   }
   {
      Event &e = events[1];
      e.header.push_back({8, 42, 1700000001, 1.0});
      for (int pdg : {211, -211, 2212}) {
         edm4hep::MCParticleData p;
         p.PDG = pdg; p.generatorStatus = 1; p.charge = pdg == -211 ? -1 : 1; p.momentum = {0.5, 0.0, 1.0};
         e.particles.push_back(p);
      }
   }
   return events;
}

} // namespace

void podio_sample(const char *directory)
{
   const std::vector<Event> events = Make();
   const std::string dir = directory;
   {
      TFile file((dir + "/podio_sample.ttree.root").c_str(), "RECREATE");
      TTree tree("events", "events");
      Event e;
      tree.Branch("EventHeader", &e.header, 32000, 99);
      tree.Branch("MCParticles", &e.particles, 32000, 99);
      tree.Branch("_MCParticles_parents", &e.parents, 32000, 99);
      tree.Branch("_MCParticles_daughters", &e.daughters, 32000, 99);
      tree.Branch("VXDCollection", &e.hits, 32000, 99);
      tree.Branch("_VXDCollection_particle", &e.hitParticle, 32000, 99);
      tree.Branch("SiTracks", &e.tracks, 32000, 99);
      tree.Branch("_SiTracks_trackStates", &e.states, 32000, 99);
      tree.Branch("_SiTracks_trackerHits", &e.trackHits, 32000, 99);
      tree.Branch("SiTracksMCTruthLink", &e.links, 32000, 99);
      tree.Branch("_SiTracksMCTruthLink_from", &e.linkFrom, 32000, 99);
      tree.Branch("_SiTracksMCTruthLink_to", &e.linkTo, 32000, 99);
      tree.Branch("WireHits", &e.wireHits, 32000, 99);
      tree.Branch("_WireHits_particle", &e.wireHitParticle, 32000, 99);
      for (const Event &one : events) {
         e = one;
         tree.Fill();
      }
      tree.Write();
   }
   {
      auto model = ROOT::RNTupleModel::Create();
      auto header = model->MakeField<std::vector<edm4hep::EventHeaderData>>("EventHeader");
      auto particles = model->MakeField<std::vector<edm4hep::MCParticleData>>("MCParticles");
      auto parents = model->MakeField<std::vector<podio::ObjectID>>("_MCParticles_parents");
      auto daughters = model->MakeField<std::vector<podio::ObjectID>>("_MCParticles_daughters");
      auto hits = model->MakeField<std::vector<edm4hep::SimTrackerHitData>>("VXDCollection");
      auto hitParticle = model->MakeField<std::vector<podio::ObjectID>>("_VXDCollection_particle");
      auto tracks = model->MakeField<std::vector<edm4hep::TrackData>>("SiTracks");
      auto states = model->MakeField<std::vector<edm4hep::TrackState>>("_SiTracks_trackStates");
      auto trackHits = model->MakeField<std::vector<podio::ObjectID>>("_SiTracks_trackerHits");
      auto links = model->MakeField<std::vector<edm4hep::TrackMCParticleLinkData>>("SiTracksMCTruthLink");
      auto linkFrom = model->MakeField<std::vector<podio::ObjectID>>("_SiTracksMCTruthLink_from");
      auto linkTo = model->MakeField<std::vector<podio::ObjectID>>("_SiTracksMCTruthLink_to");
      auto wireHits = model->MakeField<std::vector<myexp::WireHitData>>("WireHits");
      auto wireHitParticle = model->MakeField<std::vector<podio::ObjectID>>("_WireHits_particle");
      auto writer = ROOT::RNTupleWriter::Recreate(std::move(model), "events", dir + "/podio_sample.rntuple.root");
      for (const Event &one : events) {
         *header = one.header; *particles = one.particles; *parents = one.parents; *daughters = one.daughters;
         *hits = one.hits; *hitParticle = one.hitParticle; *tracks = one.tracks; *states = one.states; *trackHits = one.trackHits;
         *links = one.links; *linkFrom = one.linkFrom; *linkTo = one.linkTo; *wireHits = one.wireHits; *wireHitParticle = one.wireHitParticle;
         writer->Fill();
      }
   }
}
