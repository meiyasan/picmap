// g4-bridge: Geant4, run for RootView.
//
//   g4-bridge capabilities
//   g4-bridge run --geometry FILE.gdml --primaries FILE --out FILE.rve
//   g4-bridge serve --geometry FILE.gdml [field, physics, parts as run]   (then requests on stdin; see Serve)
//                 [--map FIELDMAP [--scale S] | --field bx,by,bz]
//                 [--physics NAME] [--seed N] [--min-kinetic MEV]
//                 [--max-particles N] [--max-points N] [--max-time NS] [--parts FILE]
//
// --parts is the file root-bridge writes beside an exported geometry: which volumes lie under which
// part of the detector, so that hits are named after the parts though Geant4 flattens assemblies.
// --max-time ends what is followed and recorded, in ns (0: no end).
//
// The geometry is the GDML file ROOT wrote for the detector as it stands in Unity — with whatever
// was changed there — so what is simulated is what is looked at. The primaries are the particle
// gun's; the field is the same map (r, z, Br, Bz in cm and tesla) or a uniform one. What comes back
// is the simulation stage of RootView's event contract, in the layout its EventIO reads:
//
//   particles    the primaries, and every secondary born with at least --min-kinetic (default
//                10 MeV), each with vertex, momentum, time, end point and parent;
//   track points the steps of those particles, as Geant4 took them — bent by the field, scattered
//                and slowed by the material — and, inside a step through the field, the points
//                of its curve (Geant4's auxiliary points): a step's end alone drew a curling
//                track as straight chords with sharp corners;
//   hits         the energy deposited, added up for each volume touched and each recorded particle
//                (deposits by what is not recorded go to its nearest recorded ancestor), with the
//                time of the first deposit and the energy-weighted place. A hit's collection is the
//                name of the part of the detector — the world's daughter — it lies in.
//
// Units on the way in and out: cm, GeV, ns, tesla. Everything Geant4 prints goes to stderr; the one
// JSON document that answers the command goes to stdout.
//
// --primaries is plain text: a line "event" begins an event, and each following line is one
// particle: pdg  x y z (cm)  px py pz (GeV/c)  t (ns).
#include <G4Event.hh>
#include <G4EventManager.hh>
#include <G4ExceptionSeverity.hh>
#include <G4FieldManager.hh>
#include <G4IdentityTrajectoryFilter.hh>
#include <G4PropagatorInField.hh>
#include <G4GDMLParser.hh>
#include <G4LogicalVolume.hh>
#include <G4MagneticField.hh>
#include <G4NavigationHistory.hh>
#include <G4ParticleDefinition.hh>
#include <G4ParticleTable.hh>
#include <G4PhysListFactory.hh>
#include <G4PrimaryParticle.hh>
#include <G4PrimaryVertex.hh>
#include <G4RunManager.hh>
#include <iostream>
#include <mutex>
#include <thread>
#include <algorithm>
#include <G4RunManagerFactory.hh>
#include <G4StateManager.hh>
#include <G4Step.hh>
#include <G4SystemOfUnits.hh>
#include <G4Track.hh>
#include <G4TransportationManager.hh>
#include <G4UImanager.hh>
#include <G4UserEventAction.hh>
#include <G4UserSteppingAction.hh>
#include <G4UserTrackingAction.hh>
#include <G4VExceptionHandler.hh>
#include <G4VModularPhysicsList.hh>
#include <G4VPhysicalVolume.hh>
#include <G4VUserActionInitialization.hh>
#include <G4VUserDetectorConstruction.hh>
#include <G4VUserPrimaryGeneratorAction.hh>
#include <G4Version.hh>
#include <G4VisExecutive.hh>
#include <G4UIcommandTree.hh>
#include <G4UIcommand.hh>
#include <G4UIparameter.hh>
#include <G4Colour.hh>
#include <G4UIsession.hh>
#include <Randomize.hh>

#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <map>
#include <set>
#include <sstream>
#include <string>
#include <unistd.h>
#include <unordered_map>
#include <vector>

namespace {

// ---- answering ---------------------------------------------------------------------------------

int gAnswerFd = 1; // the real stdout, kept aside while Geant4 writes to what it thinks is stdout

std::string Quote(const std::string &text)
{
   std::string out = "\"";
   for (char c : text) {
      switch (c) {
      case '"': out += "\\\""; break;
      case '\\': out += "\\\\"; break;
      case '\n': out += "\\n"; break;
      case '\r': break;
      case '\t': out += " "; break;
      default: out += (static_cast<unsigned char>(c) < 0x20 ? ' ' : c);
      }
   }
   return out + "\"";
}

void Answer(const std::string &json)
{
   const std::string line = json + "\n";
   size_t done = 0;
   while (done < line.size()) {
      const ssize_t n = ::write(gAnswerFd, line.data() + done, line.size() - done);
      if (n <= 0)
         break;
      done += size_t(n);
   }
}

std::vector<std::string> gWarnings;
std::mutex gWarningsLock; // Geant4's worker threads warn too

void Warn(const std::string &text)
{
   std::lock_guard<std::mutex> hold(gWarningsLock);
   if (gWarnings.size() < 40)
      gWarnings.push_back(text);
}

std::string WarningsJson()
{
   std::string out = "[";
   for (size_t i = 0; i < gWarnings.size(); ++i)
      out += (i ? "," : "") + Quote(gWarnings[i]);
   return out + "]";
}

[[noreturn]] void Fail(const std::string &message, int code = 1)
{
   Answer("{\"ok\":false,\"error\":" + Quote(message) + ",\"warnings\":" + WarningsJson() + "}");
   ::_exit(code);
}

// Geant4 ends the process on a fatal exception; this says why first, in the answer.
class Exceptions : public G4VExceptionHandler {
public:
   G4bool Notify(const char *origin, const char *code, G4ExceptionSeverity severity, const char *description) override
   {
      std::string text = std::string(code) + " in " + origin + ": " + description;
      if (severity == JustWarning) {
         Warn(text);
         return false; // carry on
      }
      Fail("Geant4: " + text, 3);
   }
};

// ---- the command line --------------------------------------------------------------------------

std::string Option(const std::vector<std::string> &args, const std::string &name, const std::string &fallback = "")
{
   for (size_t i = 0; i + 1 < args.size(); ++i)
      if (args[i] == name)
         return args[i + 1];
   return fallback;
}

// The data sets this Geant4 needs, written beside the executable when it was built: set here, so
// that the bridge works when launched from an editor that inherited no environment.
void SetDataEnvironment(const char *self)
{
   std::string path = self;
   const auto slash = path.find_last_of('/');
   const std::string directory = slash == std::string::npos ? "." : path.substr(0, slash);
   std::ifstream file(directory + "/g4-bridge.env");
   std::string line;
   while (std::getline(file, line)) {
      const auto equals = line.find('=');
      if (equals == std::string::npos)
         continue;
      ::setenv(line.substr(0, equals).c_str(), line.substr(equals + 1).c_str(), 0);
   }
}

// ---- the field ---------------------------------------------------------------------------------

// A field symmetric about z on a regular (r, z) grid: the text table field maps are published as.
class MapField : public G4MagneticField {
public:
   double rMin = 0, rStep = 1, zMin = 0, zStep = 1, scale = 1;
   int nr = 0, nz = 0;
   std::vector<double> br, bz; // tesla; index ir * nz + iz

   bool Load(const std::string &path)
   {
      std::ifstream file(path);
      if (!file)
         return false;
      std::vector<double> rows;
      std::set<double> rs, zs;
      std::string line;
      while (std::getline(file, line)) {
         std::stringstream stream(line);
         double r, z, a, b;
         if (!(stream >> r >> z >> a >> b))
            continue;
         rows.insert(rows.end(), {r, z, a, b});
         rs.insert(r);
         zs.insert(z);
      }
      if (rs.size() < 2 || zs.size() < 2)
         return false;
      nr = int(rs.size());
      nz = int(zs.size());
      rMin = *rs.begin();
      zMin = *zs.begin();
      rStep = (*rs.rbegin() - rMin) / (nr - 1);
      zStep = (*zs.rbegin() - zMin) / (nz - 1);
      br.assign(size_t(nr) * nz, 0);
      bz.assign(size_t(nr) * nz, 0);
      for (size_t row = 0; row + 3 < rows.size(); row += 4) {
         const long i = std::lround((rows[row] - rMin) / rStep), k = std::lround((rows[row + 1] - zMin) / zStep);
         if (i < 0 || i >= nr || k < 0 || k >= nz)
            continue;
         br[size_t(i) * nz + k] = rows[row + 2];
         bz[size_t(i) * nz + k] = rows[row + 3];
      }
      return true;
   }

   void GetFieldValue(const G4double point[4], G4double *field) const override
   {
      const double x = point[0] / cm, y = point[1] / cm, z = point[2] / cm;
      field[0] = field[1] = field[2] = 0;
      const double r = std::hypot(x, y);
      const double sr = (r - rMin) / rStep, sz = (z - zMin) / zStep;
      if (!(sr >= 0) || sr > nr - 1 || !(sz >= 0) || sz > nz - 1)
         return;
      const int i = std::min(int(sr), nr - 2), k = std::min(int(sz), nz - 2);
      const double fr = sr - i, fz = sz - k;
      auto mix = [&](const std::vector<double> &v) {
         const size_t at = size_t(i) * nz + k;
         return (v[at] * (1 - fr) + v[at + nz] * fr) * (1 - fz) + (v[at + 1] * (1 - fr) + v[at + nz + 1] * fr) * fz;
      };
      const double radial = mix(br) * scale, axial = mix(bz) * scale;
      if (r > 1e-9) {
         field[0] = radial * x / r * tesla;
         field[1] = radial * y / r * tesla;
      }
      field[2] = axial * tesla;
   }
};

class UniformField : public G4MagneticField {
public:
   double b[3] = {0, 0, 0};
   void GetFieldValue(const G4double[4], G4double *field) const override
   {
      for (int i = 0; i < 3; ++i)
         field[i] = b[i] * tesla;
   }
};

// ---- what is recorded --------------------------------------------------------------------------

struct Vec {
   double x = 0, y = 0, z = 0;
};

struct StoredParticle {
   int pdg = 0, parent = -1;
   double charge = 0, mass = 0, time = 0;
   bool primary = false, hasEnd = false;
   Vec vertex, momentum, end;
};

struct StoredPoint {
   Vec position, momentum;
   double time = 0, path = 0;
   int owner = 0;
};

struct StoredHit {
   Vec weighted; // sum of energy * position
   double energy = 0, time = 0;
   uint64_t cell = 0;
   int collection = 0, particle = -1;
};

struct StoredEvent {
   long number = 0;
   std::vector<StoredParticle> particles;
   std::vector<std::vector<StoredPoint>> points; // one run for each particle
   std::vector<StoredHit> hits;
};

struct Recorder {
   double minKinetic = 10 * MeV;
   size_t maxParticles = 20000, maxPoints = 400000;
   double maxTime = 0; // ns after the event begins; beyond it nothing is followed (0: no end)
   double timeOrigin = 0; // ns; when the event begins: its earliest primary vertex
   // Whether a time is past what is followed. Measured from the event's own beginning: a file's event
   // may begin hundreds of nanoseconds into its clock (a bunch crossing's place in a frame).
   bool Past(double timeNs) const { return maxTime > 0 && timeNs - timeOrigin > maxTime; }
   // Which parts each volume name is found under, from the file ROOT wrote beside the geometry.
   std::vector<std::string> partNames;
   std::unordered_map<std::string, std::vector<int>> partsOfVolume;

   bool LoadParts(const std::string &path)
   {
      std::ifstream file(path);
      if (!file)
         return false;
      std::unordered_map<std::string, int> index;
      std::string line;
      while (std::getline(file, line)) {
         const auto tab = line.find('\t');
         if (tab == std::string::npos)
            continue;
         const std::string part = line.substr(0, tab), volume = line.substr(tab + 1);
         auto found = index.find(part);
         if (found == index.end()) {
            found = index.emplace(part, int(partNames.size())).first;
            partNames.push_back(part);
         }
         partsOfVolume[volume].push_back(found->second);
      }
      return !partNames.empty();
   }

   // The part of the detector a touched volume is in. Geant4's own tree says so directly for a
   // part that is a volume; a part that was an assembly has been flattened into the world, and is
   // found from the names of the volumes on the way down: the part they are all found under.
   std::string PartOf(const G4NavigationHistory *history)
   {
      const int depth = int(history->GetDepth());
      if (depth < 1)
         return "Air (world)";
      const std::string placed = history->GetVolume(1)->GetName();
      if (partNames.empty())
         return placed;
      for (const std::string &name : partNames)
         if (name == placed)
            return placed;
      std::vector<int> candidates;
      for (int level = 1; level <= depth; ++level) {
         auto found = partsOfVolume.find(history->GetVolume(level)->GetLogicalVolume()->GetName());
         if (found == partsOfVolume.end())
            continue;
         if (candidates.empty())
            candidates = found->second;
         else {
            std::vector<int> both;
            for (int c : candidates)
               for (int f : found->second)
                  if (c == f)
                     both.push_back(c);
            if (!both.empty())
               candidates = both;
         }
         if (candidates.size() == 1)
            break;
      }
      return candidates.empty() ? placed : partNames[size_t(candidates.front())];
   }
   std::vector<std::string> collections;
   std::unordered_map<std::string, int> collectionIndex;
   std::vector<StoredEvent> events;

   // The event being made.
   StoredEvent current;
   std::unordered_map<int, int> stored; // Geant4 track id -> index of the recorded particle it counts for
   std::vector<int> trackOf;            // recorded particle -> its own Geant4 track id
   std::map<std::pair<uint64_t, int>, size_t> hitIndex;
   size_t points = 0, primaries = 0;
   long dropped = 0, pastTime = 0;
   double worldDeposit = 0; // GeV left in the world volume, not recorded

   std::mutex collectionsLock, eventsLock;

   int Collection(const std::string &name)
   {
      std::lock_guard<std::mutex> hold(collectionsLock);
      auto found = collectionIndex.find(name);
      if (found != collectionIndex.end())
         return found->second;
      const int index = int(collections.size());
      collections.push_back(name);
      collectionIndex.emplace(name, index);
      return index;
   }
} gRecorder;

// What an event being recorded needs, one for each thread Geant4 runs events on: the settings are
// the shared recorder's (gRecorder), copied in as each event begins; the parts of the detector,
// the names of collections and the finished events are kept in the shared one.
thread_local Recorder tRecorder;

Recorder &Local()
{
   return tRecorder;
}

Vec Cm(const G4ThreeVector &v) { return {v.x() / cm, v.y() / cm, v.z() / cm}; }
Vec Gev(const G4ThreeVector &v) { return {v.x() / GeV, v.y() / GeV, v.z() / GeV}; }

class TrackingAction : public G4UserTrackingAction {
public:
   void PreUserTrackingAction(const G4Track *track) override
   {
      Recorder &r = Local();
      const bool primary = track->GetParentID() == 0;
      auto parent = r.stored.find(track->GetParentID());
      const int parentIndex = parent != r.stored.end() ? parent->second : -1;
      // Born past the end of what is recorded — from a decay at rest, microseconds on: not followed.
      if (!primary && r.Past(track->GetGlobalTime() / ns)) {
         const_cast<G4Track *>(track)->SetTrackStatus(fStopAndKill);
         r.stored[track->GetTrackID()] = parentIndex;
         ++r.pastTime;
         return;
      }
      if (!primary && (track->GetKineticEnergy() < r.minKinetic || r.current.particles.size() >= r.maxParticles)) {
         // Not recorded: what it deposits counts for its nearest recorded ancestor.
         if (!primary && track->GetKineticEnergy() >= r.minKinetic)
            ++r.dropped;
         r.stored[track->GetTrackID()] = parentIndex;
         return;
      }
      StoredParticle p;
      const G4ParticleDefinition *definition = track->GetDefinition();
      p.pdg = definition->GetPDGEncoding();
      p.charge = definition->GetPDGCharge() / eplus;
      p.mass = definition->GetPDGMass() / GeV;
      p.time = track->GetGlobalTime() / ns;
      p.primary = primary;
      p.parent = parentIndex;
      p.vertex = Cm(track->GetPosition());
      p.momentum = Gev(track->GetMomentum());
      // Primaries keep the order they were given in (Geant4 numbers them so, though it follows the
      // last first): their places were made when the event began. Secondaries follow as they are born.
      int index;
      if (primary && track->GetTrackID() >= 1 && size_t(track->GetTrackID()) <= r.primaries) {
         index = track->GetTrackID() - 1;
         r.current.particles[size_t(index)] = p;
      } else {
         index = int(r.current.particles.size());
         r.current.particles.push_back(p);
         r.current.points.emplace_back();
         r.trackOf.push_back(track->GetTrackID());
      }
      r.stored[track->GetTrackID()] = index;
      StoredPoint first;
      first.position = p.vertex;
      first.momentum = p.momentum;
      first.time = p.time;
      first.owner = index;
      r.current.points[size_t(index)].push_back(first);
      ++r.points;
   }

   void PostUserTrackingAction(const G4Track *track) override
   {
      Recorder &r = Local();
      auto found = r.stored.find(track->GetTrackID());
      if (found == r.stored.end() || found->second < 0)
         return;
      // Only for the particle itself, not for unrecorded descendants that count for it.
      if (r.trackOf[size_t(found->second)] != track->GetTrackID())
         return;
      StoredParticle &p = r.current.particles[size_t(found->second)];
      // Where it was last recorded, if it was stopped for running past the time that is followed.
      const std::vector<StoredPoint> &run = r.current.points[size_t(found->second)];
      p.end = r.Past(track->GetGlobalTime() / ns) && !run.empty() ? run.back().position : Cm(track->GetPosition());
      p.hasEnd = true;
   }
};

class SteppingAction : public G4UserSteppingAction {
public:
   void UserSteppingAction(const G4Step *step) override
   {
      Recorder &r = Local();
      G4Track *track = step->GetTrack();
      // Past the end of what is recorded: a neutron wandering for microseconds stretches an event's
      // clock a thousandfold for the sake of a few late hits.
      if (r.Past(step->GetPostStepPoint()->GetGlobalTime() / ns)) {
         track->SetTrackStatus(fStopAndKill);
         ++r.pastTime;
         return;
      }
      auto found = r.stored.find(track->GetTrackID());
      const int index = found != r.stored.end() ? found->second : -1;

      // The particle's own steps, if it is one that is recorded.
      if (index >= 0 && r.points < r.maxPoints) {
         std::vector<StoredPoint> &run = r.current.points[size_t(index)];
         // (An unrecorded descendant shares the index but is not the particle: its steps are not its ancestor's path.)
         if (r.trackOf[size_t(index)] == track->GetTrackID()) {
            // The curve inside the step, through the field: its points before the step's end, with
            // time and path shared out along the arc and the momentum turned along the curve.
            const G4StepPoint *pre = step->GetPreStepPoint();
            const std::vector<G4ThreeVector> *curve = step->GetPointerToVectorOfAuxiliaryPoints();
            if (curve && !curve->empty()) {
               const G4ThreeVector from = pre->GetPosition(), to = step->GetPostStepPoint()->GetPosition();
               double arc = 0;
               G4ThreeVector last = from;
               for (const G4ThreeVector &p : *curve) { arc += (p - last).mag(); last = p; }
               arc += (to - last).mag();
               const double startTime = pre->GetGlobalTime() / ns, endTime = step->GetPostStepPoint()->GetGlobalTime() / ns;
               const double startPath = (track->GetTrackLength() - step->GetStepLength()) / cm;
               const double momentum = pre->GetMomentum().mag();
               double along = 0;
               last = from;
               for (size_t k = 0; k < curve->size() && r.points < r.maxPoints; ++k) {
                  const G4ThreeVector &p = (*curve)[k];
                  along += (p - last).mag();
                  const G4ThreeVector next = k + 1 < curve->size() ? (*curve)[k + 1] : to;
                  const G4ThreeVector tangent = (next - last).unit();
                  last = p;
                  const double f = arc > 0 ? along / arc : 0;
                  StoredPoint inside;
                  inside.position = Cm(p);
                  inside.momentum = Gev(momentum * tangent);
                  inside.time = startTime + f * (endTime - startTime);
                  inside.path = startPath + f * step->GetStepLength() / cm;
                  inside.owner = index;
                  if (run.empty() || inside.path - run.back().path >= 0.01) {
                     run.push_back(inside);
                     ++r.points;
                  }
               }
            }
            StoredPoint point;
            point.position = Cm(step->GetPostStepPoint()->GetPosition());
            point.momentum = Gev(step->GetPostStepPoint()->GetMomentum());
            point.time = step->GetPostStepPoint()->GetGlobalTime() / ns;
            point.path = track->GetTrackLength() / cm;
            point.owner = index;
            // Steps shorter than a tenth of a millimetre add nothing to a drawn line.
            if (run.empty() || point.path - run.back().path >= 0.01 || track->GetTrackStatus() != fAlive) {
               run.push_back(point);
               ++r.points;
            }
         }
      }

      // What was deposited, for the volume it was deposited in.
      const double deposit = step->GetTotalEnergyDeposit();
      if (deposit <= 0)
         return;
      const G4TouchableHandle &touchable = step->GetPreStepPoint()->GetTouchableHandle();
      const G4NavigationHistory *history = touchable->GetHistory();
      const int depth = int(history->GetDepth());
      // A deposit in the world itself — the air round and between the parts — is no detector's:
      // recorded under its own name ("Air (world)", a collection in no part, which the display
      // greys and can hide) and summed for the report. They are real: ionisation and scattering
      // in air by what escapes the detector, tens of metres out within the time followed.
      if (depth < 1)
         r.worldDeposit += deposit / GeV;
      // The volume touched, as one number: every placement on the way down to it.
      uint64_t cell = 1469598103934665603ULL;
      for (int level = 0; level <= depth; ++level) {
         cell ^= reinterpret_cast<uintptr_t>(history->GetVolume(level));
         cell *= 1099511628211ULL;
         cell ^= uint64_t(history->GetReplicaNo(level)) + 0x9e3779b97f4a7c15ULL;
         cell *= 1099511628211ULL;
      }
      auto key = std::make_pair(cell, index);
      auto existing = r.hitIndex.find(key);
      const G4ThreeVector middle = 0.5 * (step->GetPreStepPoint()->GetPosition() + step->GetPostStepPoint()->GetPosition());
      const double time = step->GetPreStepPoint()->GetGlobalTime() / ns;
      if (existing == r.hitIndex.end()) {
         StoredHit hit;
         hit.cell = cell;
         hit.particle = index;
         hit.time = time;
         // The part of the detector it is in: the world's daughter on the way down.
         hit.collection = gRecorder.Collection(gRecorder.PartOf(history));
         existing = r.hitIndex.emplace(key, r.current.hits.size()).first;
         r.current.hits.push_back(hit);
      }
      StoredHit &hit = r.current.hits[existing->second];
      const double energy = deposit / GeV;
      hit.energy += energy;
      hit.weighted.x += energy * middle.x() / cm;
      hit.weighted.y += energy * middle.y() / cm;
      hit.weighted.z += energy * middle.z() / cm;
      if (time < hit.time)
         hit.time = time;
   }

};

class EventAction : public G4UserEventAction {
public:
   void BeginOfEventAction(const G4Event *event) override
   {
      Recorder &r = Local();
      r.minKinetic = gRecorder.minKinetic;
      r.maxTime = gRecorder.maxTime;
      r.maxParticles = gRecorder.maxParticles;
      r.maxPoints = gRecorder.maxPoints;
      r.dropped = 0;
      r.pastTime = 0;
      r.worldDeposit = 0;
      r.current = StoredEvent();
      r.current.number = event->GetEventID();
      r.stored.clear();
      r.hitIndex.clear();
      r.trackOf.clear();
      r.points = 0;
      // A place for each primary, in the order given: Geant4's track ids 1, 2, ... are theirs.
      r.primaries = 0;
      r.timeOrigin = 0;
      for (int v = 0; v < event->GetNumberOfPrimaryVertex(); ++v) {
         const G4PrimaryVertex *vertex = event->GetPrimaryVertex(v);
         r.primaries += size_t(vertex->GetNumberOfParticle());
         const double t0 = vertex->GetT0() / ns;
         if (v == 0 || t0 < r.timeOrigin)
            r.timeOrigin = t0;
      }
      r.current.particles.assign(r.primaries, StoredParticle());
      r.current.points.assign(r.primaries, std::vector<StoredPoint>());
      for (size_t k = 0; k < r.primaries; ++k)
         r.trackOf.push_back(int(k) + 1);
   }

   void EndOfEventAction(const G4Event *) override
   {
      Recorder &r = Local();
      std::lock_guard<std::mutex> hold(gRecorder.eventsLock);
      gRecorder.dropped += r.dropped;
      gRecorder.pastTime += r.pastTime;
      gRecorder.worldDeposit += r.worldDeposit;
      gRecorder.events.push_back(std::move(r.current));
   }
};

// ---- the primaries -----------------------------------------------------------------------------

struct Primary {
   int pdg = 0;
   double x = 0, y = 0, z = 0, px = 0, py = 0, pz = 0, t = 0;
};

std::vector<std::vector<Primary>> gPrimaries;

bool LoadPrimaries(const std::string &path)
{
   std::ifstream file(path);
   if (!file)
      return false;
   std::string line;
   while (std::getline(file, line)) {
      if (line.rfind("event", 0) == 0) {
         gPrimaries.emplace_back();
         continue;
      }
      std::stringstream stream(line);
      Primary p;
      if (!(stream >> p.pdg >> p.x >> p.y >> p.z >> p.px >> p.py >> p.pz >> p.t))
         continue;
      if (gPrimaries.empty())
         gPrimaries.emplace_back();
      gPrimaries.back().push_back(p);
   }
   return !gPrimaries.empty();
}

class Generator : public G4VUserPrimaryGeneratorAction {
public:
   void GeneratePrimaries(G4Event *event) override
   {
      const size_t which = size_t(event->GetEventID());
      if (which >= gPrimaries.size())
         return;
      for (const Primary &p : gPrimaries[which]) {
         G4ParticleDefinition *definition = G4ParticleTable::GetParticleTable()->FindParticle(p.pdg);
         if (!definition) {
            Warn("Geant4 knows no particle with PDG code " + std::to_string(p.pdg) + "; it was left out");
            continue;
         }
         auto *vertex = new G4PrimaryVertex(p.x * cm, p.y * cm, p.z * cm, p.t * ns);
         vertex->SetPrimary(new G4PrimaryParticle(definition, p.px * GeV, p.py * GeV, p.pz * GeV));
         event->AddPrimaryVertex(vertex);
      }
   }
};

class Actions : public G4VUserActionInitialization {
public:
   void Build() const override
   {
      // Each thread has its own state manager: the handler that answers instead of aborting goes on each.
      G4StateManager::GetStateManager()->SetExceptionHandler(new Exceptions());
      SetUserAction(new Generator());
      SetUserAction(new EventAction());
      SetUserAction(new TrackingAction());
      SetUserAction(new SteppingAction());
   }
};

G4MagneticField *gField = nullptr; // read only once set up, so one for every thread

class Detector : public G4VUserDetectorConstruction {
public:
   explicit Detector(G4VPhysicalVolume *world) : fWorld(world) {}
   G4VPhysicalVolume *Construct() override { return fWorld; }

   // Called on every thread: Geant4 keeps a field manager for each, so the field goes on each.
   void ConstructSDandField() override
   {
      if (!gField)
         return;
      G4TransportationManager *transport = G4TransportationManager::GetTransportationManager();
      G4FieldManager *manager = transport->GetFieldManager();
      manager->SetDetectorField(gField);
      manager->CreateChordFinder(gField);
      // Keep the points of each curved step (as Geant4's smooth trajectories do): handed to the
      // stepping action with the step, so that a track is drawn along its curve, not its chords.
      transport->GetPropagatorInField()->SetTrajectoryFilter(new G4IdentityTrajectoryFilter);
   }

private:
   G4VPhysicalVolume *fWorld;
};

// ---- writing events as RootView's EventIO reads them ---------------------------------------------

struct Writer {
   std::FILE *file = nullptr;
   void Bytes(const void *data, size_t size) { std::fwrite(data, 1, size, file); }
   void U8(uint8_t v) { Bytes(&v, 1); }
   void I32(int32_t v) { Bytes(&v, 4); }
   void U32(uint32_t v) { Bytes(&v, 4); }
   void I64(int64_t v) { Bytes(&v, 8); }
   void U64(uint64_t v) { Bytes(&v, 8); }
   void F64(double v) { Bytes(&v, 8); }
   void V(const Vec &v)
   {
      F64(v.x);
      F64(v.y);
      F64(v.z);
   }
   // A string as .NET's BinaryWriter writes one: its length in bytes, seven bits at a time, then UTF-8.
   void Text(const std::string &text)
   {
      size_t length = text.size();
      do {
         uint8_t byte = length & 0x7F;
         length >>= 7;
         if (length)
            byte |= 0x80;
         U8(byte);
      } while (length);
      Bytes(text.data(), text.size());
   }
};

const uint8_t kSimulation = 1, kParticleKind = 0, kPrimary = 1, kSecondary = 2;

bool WriteEvents(const std::string &path, const std::string &source, long &particles, long &points, long &hits)
{
   Writer w;
   w.file = std::fopen(path.c_str(), "wb");
   if (!w.file)
      return false;
   const Recorder &r = gRecorder;
   w.U32(0x56455652); // "RVEV"
   w.I32(1);          // the layout's version
   w.I32(int32_t(r.events.size()));
   // One list of collection names for every event: the particles' first, then the parts of the detector.
   std::vector<std::string> names{"Geant4"};
   names.insert(names.end(), r.collections.begin(), r.collections.end());
   for (const StoredEvent &event : r.events) {
      w.I64(0);            // run
      w.I64(event.number); // number
      w.Text(source);
      w.I64(event.number); // entry
      w.F64(0);            // time origin
      w.I32(int32_t(names.size()));
      for (const std::string &name : names)
         w.Text(name);

      w.I32(int32_t(event.particles.size()));
      for (size_t i = 0; i < event.particles.size(); ++i) {
         const StoredParticle &p = event.particles[i];
         w.U8(kSimulation);
         w.I32(0);
         w.I64(int64_t(i));
         w.I32(p.pdg);
         w.F64(p.charge);
         w.F64(p.mass);
         w.U8(p.primary ? kPrimary : kSecondary);
         w.V(p.vertex);
         w.V(p.momentum);
         w.F64(p.time);
         w.V(p.end);
         w.U8(p.hasEnd ? 1 : 0);
         w.I32(p.parent);
      }
      particles += long(event.particles.size());

      size_t count = 0;
      for (const auto &run : event.points)
         count += run.size();
      w.I32(int32_t(count));
      for (size_t i = 0; i < event.points.size(); ++i)
         for (size_t k = 0; k < event.points[i].size(); ++k) {
            const StoredPoint &point = event.points[i][k];
            w.U8(kSimulation);
            w.I32(0);
            w.I64((int64_t(i) << 32) | int64_t(k));
            w.V(point.position);
            w.V(point.momentum);
            w.U8(1);
            w.F64(point.time);
            w.F64(point.path);
            w.U8(kParticleKind);
            w.I32(int32_t(i));
         }
      points += long(count);

      w.I32(int32_t(event.hits.size()));
      for (size_t i = 0; i < event.hits.size(); ++i) {
         const StoredHit &hit = event.hits[i];
         w.U8(kSimulation);
         w.I32(hit.collection + 1);
         w.I64(int64_t(i));
         Vec at;
         if (hit.energy > 0)
            at = {hit.weighted.x / hit.energy, hit.weighted.y / hit.energy, hit.weighted.z / hit.energy};
         w.V(at);
         w.F64(hit.energy);
         w.F64(hit.time);
         w.U64(hit.cell);
         w.I32(hit.particle);
      }
      hits += long(event.hits.size());

      w.I32(0); // clusters
      w.I32(0); // tracks
      w.I32(0); // links
   }
   const bool good = std::ferror(w.file) == 0;
   std::fclose(w.file);
   return good;
}

double Seconds(std::chrono::steady_clock::time_point from)
{
   return std::chrono::duration<double>(std::chrono::steady_clock::now() - from).count();
}

int Capabilities()
{
   // The physics lists come from the factory itself, not from a list typed in here.
   G4PhysListFactory factory;
   std::string lists = "[";
   const std::vector<G4String> &available = factory.AvailablePhysLists();
   for (size_t i = 0; i < available.size(); ++i)
      lists += (i ? "," : "") + Quote(available[i]);
   lists += "]";
   Answer(std::string("{\"ok\":true,\"bridge\":") + Quote(G4B_VERSION) + ",\"protocol\":" + std::to_string(G4B_PROTOCOL_VERSION) +
          ",\"geant4\":" + Quote(G4Version) + ",\"geant4Number\":" + std::to_string(G4VERSION_NUMBER) +
          ",\"features\":{\"gdml\":true,\"fieldMap\":true,\"run\":true,\"serve\":true,\"vis\":true},\"physicsLists\":" + lists + ",\"defaultPhysicsList\":\"FTFP_BERT\"}");
   return 0;
}

// What a set-up session holds: the geometry, field and physics are made once.
struct Session {
   std::string physicsName = "FTFP_BERT", fieldSaid = "none";
   double geometrySeconds = 0, initSeconds = 0, warmSeconds = 0;
   int parts = 0, threads = 1;
   G4RunManager *runManager = nullptr;
};

Session gSession;

// The geometry, the field and the physics, read and initialised once (what takes the time: on a
// collider detector of some thousands of volumes most of a first event is Geant4 reading and
// optimising the geometry).
void SetUp(const std::vector<std::string> &args)
{
   const std::string geometry = Option(args, "--geometry");
   if (geometry.empty())
      Fail("needs --geometry FILE.gdml");
   gSession.physicsName = Option(args, "--physics", "FTFP_BERT");
   gRecorder.maxParticles = size_t(std::atol(Option(args, "--max-particles", "20000").c_str()));
   gRecorder.maxPoints = size_t(std::atol(Option(args, "--max-points", "400000").c_str()));
   if (const std::string parts = Option(args, "--parts"); !parts.empty() && !gRecorder.LoadParts(parts))
      Fail("the parts file could not be read: " + parts);
   G4StateManager::GetStateManager()->SetExceptionHandler(new Exceptions());

   // ---- the geometry ----
   auto started = std::chrono::steady_clock::now();
   G4GDMLParser parser;
   parser.SetOverlapCheck(false);
   parser.Read(geometry, false);
   G4VPhysicalVolume *world = parser.GetWorldVolume();
   if (!world)
      Fail("Geant4 found no world volume in " + geometry);
   gSession.geometrySeconds = Seconds(started);
   gSession.parts = int(world->GetLogicalVolume()->GetNoDaughters());

   // ---- the field ----
   G4MagneticField *field = nullptr;
   if (const std::string map = Option(args, "--map"); !map.empty()) {
      auto *mapField = new MapField();
      if (!mapField->Load(map))
         Fail("the field map is not a table of r, z, Br, Bz on a grid: " + map);
      mapField->scale = std::atof(Option(args, "--scale", "1").c_str());
      field = mapField;
      gSession.fieldSaid = "map " + std::to_string(mapField->nr) + " x " + std::to_string(mapField->nz);
   } else if (const std::string uniform = Option(args, "--field"); !uniform.empty()) {
      auto *uniformField = new UniformField();
      if (std::sscanf(uniform.c_str(), "%lf,%lf,%lf", &uniformField->b[0], &uniformField->b[1], &uniformField->b[2]) != 3)
         Fail("--field needs bx,by,bz in tesla");
      field = uniformField;
      gSession.fieldSaid = "uniform";
   }

   // ---- the run manager ----
   started = std::chrono::steady_clock::now();
   // Events run on several threads when asked (--threads N): the geometry, physics tables and field
   // are shared, each thread follows its own events. One thread: Geant4's serial run manager.
   const int threads = std::max(1, std::atoi(Option(args, "--threads", "1").c_str()));
   gSession.threads = threads;
   G4RunManager *runManager = threads > 1 ? G4RunManagerFactory::CreateRunManager(G4RunManagerType::Tasking, threads)
                                          : G4RunManagerFactory::CreateRunManager(G4RunManagerType::SerialOnly);
   runManager->SetVerboseLevel(0);
   runManager->SetUserInitialization(new Detector(world));
   G4PhysListFactory factory;
   if (!factory.IsReferencePhysList(gSession.physicsName))
      Fail("Geant4 has no physics list called " + gSession.physicsName);
   G4VModularPhysicsList *physics = factory.GetReferencePhysList(gSession.physicsName);
   physics->SetVerboseLevel(0);
   runManager->SetUserInitialization(physics);
   runManager->SetUserInitialization(new Actions());
   gField = field; // put on each thread's field manager by Detector::ConstructSDandField
   runManager->Initialize();
   gSession.initSeconds = Seconds(started);
   gSession.runManager = runManager;
}

// One request: these primaries, simulated with what is set up, written to that file. Answers the
// JSON line; a request that cannot be done answers ok:false and leaves the session as it is.
std::string RunOnce(const std::vector<std::string> &args, bool first)
{
   const std::string primaries = Option(args, "--primaries"), output = Option(args, "--out");
   if (primaries.empty() || output.empty())
      return "{\"ok\":false,\"error\":\"a run needs --primaries FILE and --out FILE\"}";
   gPrimaries.clear();
   gWarnings.clear();
   if (!LoadPrimaries(primaries))
      return "{\"ok\":false,\"error\":" + Quote("the primaries file holds no event: " + primaries) + "}";
   gRecorder.minKinetic = std::atof(Option(args, "--min-kinetic", "10").c_str()) * MeV;
   gRecorder.maxTime = std::atof(Option(args, "--max-time", "0").c_str());
   gRecorder.events.clear();
   gRecorder.dropped = 0;
   gRecorder.pastTime = 0;
   // (the engine refuses a seed of 0: without one, or with 0 or less, the clock gives it)
   long seed = std::atol(Option(args, "--seed", "1").c_str());
   if (seed <= 0)
      seed = 1 + static_cast<long>(std::chrono::steady_clock::now().time_since_epoch().count() % 2147483646LL);
   G4Random::setTheSeed(seed);

   auto started = std::chrono::steady_clock::now();
   gSession.runManager->BeamOn(int(gPrimaries.size()));
   const double runSeconds = Seconds(started);
   // Threads finish events in any order: back in the order they were given.
   std::sort(gRecorder.events.begin(), gRecorder.events.end(), [](const StoredEvent &a, const StoredEvent &b) { return a.number < b.number; });

   long particles = 0, points = 0, hits = 0;
   const std::string source = std::string("Geant4 ") + std::to_string(G4VERSION_NUMBER / 100) + "." + std::to_string(G4VERSION_NUMBER / 10 % 10) + "." +
                              std::to_string(G4VERSION_NUMBER % 10) + " " + gSession.physicsName;
   if (!WriteEvents(output, source, particles, points, hits))
      return "{\"ok\":false,\"error\":" + Quote("the events could not be written to " + output) + "}";
   double deposited = 0;
   for (const StoredEvent &event : gRecorder.events)
      for (const StoredHit &hit : event.hits)
         deposited += hit.energy;

   std::ostringstream out;
   out.precision(9);
   out << "{\"ok\":true,\"out\":" << Quote(output) << ",\"source\":" << Quote(source) << ",\"geant4\":" << Quote(G4Version)
       << ",\"physics\":" << Quote(gSession.physicsName) << ",\"field\":" << Quote(gSession.fieldSaid) << ",\"seed\":" << seed
       << ",\"events\":" << gRecorder.events.size() << ",\"particles\":" << particles << ",\"points\":" << points << ",\"hits\":" << hits
       << ",\"collections\":" << gRecorder.collections.size() << ",\"depositedGeV\":" << deposited << ",\"worldGeV\":" << gRecorder.worldDeposit << ",\"notRecorded\":" << gRecorder.dropped << ",\"stoppedPastTime\":" << gRecorder.pastTime << ",\"maxTimeNs\":" << gRecorder.maxTime
       << ",\"minKineticMeV\":" << gRecorder.minKinetic / MeV << ",\"parts\":" << gSession.parts << ",\"threads\":" << gSession.threads << ",\"reused\":" << (first ? "false" : "true")
       << ",\"seconds\":{\"geometry\":" << (first ? gSession.geometrySeconds : 0.0) << ",\"initialise\":" << (first ? gSession.initSeconds : 0.0) << ",\"run\":" << runSeconds << "}"
       << ",\"warnings\":" << WarningsJson() << "}";
   return out.str();
}

int Run(const std::vector<std::string> &args)
{
   SetUp(args);
   const std::string answer = RunOnce(args, true);
   Answer(answer);
   // Geant4's own teardown of a detector this size takes longer than everything above and has nothing left to do.
   std::fflush(nullptr);
   ::_exit(answer.rfind("{\"ok\":true", 0) == 0 ? 0 : 1);
}

// serve: set up once (as run, without primaries) and simulate one throwaway event so that Geant4
// has read its data, answer {"ok":true,"ready":true,...}, then read
// requests from stdin, one a line, its words separated by tabs (paths may hold spaces):
//   run<TAB>--primaries<TAB>FILE<TAB>--out<TAB>FILE[<TAB>--min-kinetic<TAB>MEV][<TAB>--max-time<TAB>NS][<TAB>--seed<TAB>N]
//   quit
// Each run answers one JSON line as run does. The geometry, field and physics stay as set up:
// for another, the session is ended and another started. Ends at quit or when stdin closes.
int Serve(const std::vector<std::string> &args)
{
   SetUp(args);
   // A throwaway event first: Geant4 reads most of its data the first time a kind of particle
   // interacts (hadronic cross-sections and models), not when a run starts — on such a detector
   // a run of no events took 4 s and the first real event still 24 s. One event of the usual particles, a few
   // GeV each in several directions, is simulated and forgotten before the session says it is
   // ready, so every event asked for costs only its own physics. Each request sets its own seed,
   // so this changes no result.
   auto warming = std::chrono::steady_clock::now();
   {
      const int kinds[] = {211, -211, 321, -321, 2212, -2212, 2112, 11, -11, 22, 13, -13};
      gPrimaries.assign(1, std::vector<Primary>());
      int k = 0;
      for (int pdg : kinds) {
         const double theta = 0.3 + 2.5 * (k % 6) / 5.0, phi = 0.9 * k;
         Primary primary;
         primary.pdg = pdg;
         primary.px = 3.0 * std::sin(theta) * std::cos(phi);
         primary.py = 3.0 * std::sin(theta) * std::sin(phi);
         primary.pz = 3.0 * std::cos(theta);
         gPrimaries[0].push_back(primary);
         ++k;
      }
      gRecorder.minKinetic = 10 * MeV;
      gRecorder.maxTime = 200;
      gRecorder.events.clear();
      gSession.runManager->BeamOn(1);
      gRecorder.events.clear();
      gPrimaries.clear();
      gWarnings.clear();
   }
   gSession.warmSeconds = Seconds(warming);
   std::ostringstream ready;
   ready.precision(9);
   ready << "{\"ok\":true,\"ready\":true,\"geant4\":" << Quote(G4Version) << ",\"physics\":" << Quote(gSession.physicsName)
         << ",\"field\":" << Quote(gSession.fieldSaid) << ",\"parts\":" << gSession.parts
         << ",\"seconds\":{\"geometry\":" << gSession.geometrySeconds << ",\"initialise\":" << gSession.initSeconds << ",\"warm\":" << gSession.warmSeconds << "}}";
   Answer(ready.str());
   std::string line;
   bool first = true;
   while (std::getline(std::cin, line)) {
      if (!line.empty() && line.back() == '\r')
         line.pop_back();
      std::vector<std::string> words;
      size_t from = 0;
      while (from <= line.size()) {
         const size_t tab = line.find('\t', from);
         words.push_back(line.substr(from, tab == std::string::npos ? std::string::npos : tab - from));
         if (tab == std::string::npos)
            break;
         from = tab + 1;
      }
      if (words.empty() || words[0].empty())
         continue;
      if (words[0] == "quit")
         break;
      if (words[0] != "run") {
         Answer("{\"ok\":false,\"error\":" + Quote("serve knows no request '" + words[0] + "'") + "}");
         continue;
      }
      Answer(RunOnce(words, first));
      first = false;
   }
   std::fflush(nullptr);
   ::_exit(0);
}

// ---- vis: Geant4's own vocabulary for drawing trajectories -------------------------------------
//
// What a vis.mac may say, asked of this Geant4 rather than typed in: every command under
// /vis/modeling/ and /vis/filtering/ with its parameters — after making one trajectory model and
// one filter of every kind this Geant4 offers, so that their own commands exist — the colours it
// knows by name, and its particles by name with their PDG codes (macros name particles as Geant4
// does: "kaon+", "anti_proton"). RootView reads vis.mac files against this.

void CommandsUnder(G4UIcommandTree *tree, std::string &out, bool &first)
{
   if (tree == nullptr)
      return;
   for (G4int i = 1; i <= tree->GetCommandEntry(); ++i) {
      G4UIcommand *command = tree->GetCommand(i);
      if (command == nullptr)
         continue;
      out += first ? "" : ",";
      first = false;
      out += "{\"path\":" + Quote(command->GetCommandPath()) + ",\"guidance\":" +
             Quote(command->GetGuidanceEntries() > 0 ? std::string(command->GetGuidanceLine(0)) : std::string()) + ",\"parameters\":[";
      for (std::size_t p = 0; p < command->GetParameterEntries(); ++p) {
         G4UIparameter *parameter = command->GetParameter(G4int(p));
         out += (p ? "," : "") + std::string("{\"name\":") + Quote(parameter->GetParameterName()) + ",\"type\":" +
                Quote(std::string(1, parameter->GetParameterType())) + ",\"default\":" + Quote(parameter->GetDefaultValue()) +
                ",\"candidates\":" + Quote(parameter->GetParameterCandidates()) + ",\"omittable\":" +
                (parameter->IsOmittable() ? "true" : "false") + "}";
      }
      out += "]}";
   }
   for (G4int i = 1; i <= tree->GetTreeEntry(); ++i)
      CommandsUnder(tree->GetTree(i), out, first);
}

// The names under a "create" directory: the kinds of model, or of filter, this Geant4 can make.
std::vector<std::string> Kinds(G4UIcommandTree *root, const char *createPath)
{
   std::vector<std::string> kinds;
   G4UIcommandTree *create = root->FindCommandTree(createPath);
   if (create == nullptr)
      return kinds;
   for (G4int i = 1; i <= create->GetCommandEntry(); ++i) {
      std::string path = create->GetCommand(i)->GetCommandPath();
      kinds.push_back(path.substr(path.find_last_of('/') + 1));
   }
   return kinds;
}

// What Geant4 prints, kept: the models' own account of their settings, defaults included.
class Capture : public G4UIsession {
 public:
   std::string text;
   G4int ReceiveG4cout(const G4String &message) override
   {
      text += message;
      return 0;
   }
   G4int ReceiveG4cerr(const G4String &message) override { return 0; }
};

int Vis()
{
   // The particles: made by a physics list, as a run would make them.
   G4PhysListFactory factory;
   G4VModularPhysicsList *physics = factory.GetReferencePhysList("FTFP_BERT");
   if (physics == nullptr)
      Fail("this Geant4 cannot make the FTFP_BERT physics list");
   physics->ConstructParticle();

   auto *vis = new G4VisExecutive("quiet");
   vis->Initialise();
   G4UImanager *ui = G4UImanager::GetUIpointer();
   G4UIcommandTree *root = ui->GetTree();

   std::string out = "{\"ok\":true,\"geant4\":" + Quote(G4Version) + ",\"geant4Number\":" + std::to_string(G4VERSION_NUMBER);
   for (const char *what : {"models", "filters"}) {
      const bool models = std::string(what) == "models";
      const char *create = models ? "/vis/modeling/trajectories/create/" : "/vis/filtering/trajectories/create/";
      out += std::string(",\"") + what + "\":[";
      bool first = true;
      for (const std::string &kind : Kinds(root, create)) {
         const std::string name = "probe_" + kind;
         ui->ApplyCommand(std::string(create) + kind + " " + name);
         out += (first ? "" : ",") + std::string("{\"kind\":") + Quote(kind) + ",\"name\":" + Quote(name) + "}";
         first = false;
      }
      out += "]";
   }
   // Each model's settings as Geant4 lists them — its default colours among them, which no command
   // reports and which are therefore read here rather than typed into RootView.
   Capture listing;
   ui->SetCoutDestination(&listing);
   ui->ApplyCommand("/vis/modeling/trajectories/list");
   ui->ApplyCommand("/vis/filtering/trajectories/list");
   ui->SetCoutDestination(nullptr);
   out += ",\"listing\":" + Quote(listing.text);
   out += ",\"commands\":[";
   bool first = true;
   CommandsUnder(root->FindCommandTree("/vis/modeling/"), out, first);
   CommandsUnder(root->FindCommandTree("/vis/filtering/"), out, first);
   out += "],\"colours\":{";
   G4Colour::InitialiseColourMap();
   first = true;
   for (const auto &[name, colour] : G4Colour::GetMap()) {
      std::ostringstream rgba;
      rgba << "[" << colour.GetRed() << "," << colour.GetGreen() << "," << colour.GetBlue() << "," << colour.GetAlpha() << "]";
      out += (first ? "" : ",") + Quote(name) + ":" + rgba.str();
      first = false;
   }
   out += "},\"particles\":{";
   first = true;
   G4ParticleTable::G4PTblDicIterator *particles = G4ParticleTable::GetParticleTable()->GetIterator();
   particles->reset();
   while ((*particles)()) {
      const G4ParticleDefinition *particle = particles->value();
      if (particle == nullptr)
         continue; // a particle with no PDG code (geantino, GenericIon, phonons) is listed with 0
      out += (first ? "" : ",") + Quote(particle->GetParticleName()) + ":[" + std::to_string(particle->GetPDGEncoding()) + "," +
             std::to_string(particle->GetPDGCharge() / eplus) + "]";
      first = false;
   }
   out += "}}";
   Answer(out);
   return 0;
}

} // namespace

int main(int argc, char **argv)
{
   // Everything Geant4 prints goes to stderr; the answer goes to the real stdout, kept aside here.
   gAnswerFd = ::dup(1);
   ::dup2(2, 1);
   SetDataEnvironment(argv[0]);

   std::vector<std::string> args(argv + 1, argv + argc);
   if (args.empty())
      Fail("g4-bridge needs a command: capabilities, run, serve, vis", 2);
   if (args[0] == "capabilities")
      return Capabilities();
   if (args[0] == "run")
      return Run(args);
   if (args[0] == "serve")
      return Serve(args);
   if (args[0] == "vis")
      return Vis();
   Fail("g4-bridge knows no command '" + args[0] + "'", 2);
}
