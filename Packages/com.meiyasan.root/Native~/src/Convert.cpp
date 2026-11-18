// root-bridge convert <geometry> --out <bundle> [--sagitta CM | --nseg N] [--crease DEGREES]
//
// Reads a TGeoManager from GDML or a ROOT file and writes the geometry bundle described in
// Bundle.h. The answer document says what was written and how good the meshes are.
#include "Bundle.h"
#include "Commands.h"
#include "Edits.h"
#include "GeoLoad.h"
#include "Mesh.h"
#include "Output.h"

#include <TColor.h>
#include <TGeoManager.h>
#include <TGeoMaterial.h>
#include <TGeoMatrix.h>
#include <TGeoMedium.h>
#include <TGeoNode.h>
#include <TGeoShape.h>
#include <TGeoVolume.h>
#include <TROOT.h>
#include <TSystem.h>

#include <algorithm>
#include <bit>
#include <cerrno>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <map>
#include <tuple>
#include <unordered_map>
#include <vector>

namespace rb {

namespace {

static_assert(std::endian::native == std::endian::little, "the bundle is little-endian and is written by memory copy");

class StringTable {
public:
   uint32_t Intern(const std::string &text)
   {
      auto found = index_.find(text);
      if (found != index_.end())
         return found->second;
      const uint32_t id = uint32_t(offsets_.size());
      offsets_.push_back(uint32_t(blob_.size()));
      blob_.append(text);
      index_.emplace(text, id);
      return id;
   }
   std::vector<uint32_t> Offsets() const
   {
      std::vector<uint32_t> all = offsets_;
      all.push_back(uint32_t(blob_.size()));
      return all;
   }
   const std::string &Blob() const { return blob_; }
   size_t Count() const { return offsets_.size(); }

private:
   std::string blob_;
   std::vector<uint32_t> offsets_;
   std::unordered_map<std::string, uint32_t> index_;
};

// Render vertices from a welded mesh. A vertex shared by faces that meet at less than the crease
// angle gets one averaged normal, so a tube shades as a cylinder; where faces meet more sharply the
// vertex is split, so a box keeps its edges and a tube its rims.
void AppendRenderMesh(const TriMesh &mesh, double toCentimetres, double creaseCosine, std::vector<BundleVertex> &vertices,
                      std::vector<uint32_t> &indices, BundleShape &record)
{
   const size_t nTri = mesh.indices.size() / 3, nVert = mesh.positions.size() / 3;
   record.vertexStart = uint32_t(vertices.size());
   record.indexStart = uint32_t(indices.size());

   // Area-weighted face normals (unnormalised cross products) and their unit versions.
   std::vector<double> weighted(nTri * 3), unit(nTri * 3);
   for (size_t t = 0; t < nTri; ++t) {
      const double *a = &mesh.positions[mesh.indices[t * 3] * 3];
      const double *b = &mesh.positions[mesh.indices[t * 3 + 1] * 3];
      const double *c = &mesh.positions[mesh.indices[t * 3 + 2] * 3];
      const double u[3] = {b[0] - a[0], b[1] - a[1], b[2] - a[2]}, v[3] = {c[0] - a[0], c[1] - a[1], c[2] - a[2]};
      const double n[3] = {u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]};
      const double length = std::sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
      for (int k = 0; k < 3; ++k) {
         weighted[t * 3 + k] = n[k];
         unit[t * 3 + k] = length > 0 ? n[k] / length : 0;
      }
   }

   // Faces around each vertex.
   std::vector<uint32_t> first(nVert + 1, 0), around(nTri * 3);
   for (uint32_t i : mesh.indices)
      ++first[i + 1];
   for (size_t v = 0; v < nVert; ++v)
      first[v + 1] += first[v];
   {
      std::vector<uint32_t> cursor(first.begin(), first.end() - 1);
      for (size_t t = 0; t < nTri; ++t)
         for (int k = 0; k < 3; ++k)
            around[cursor[mesh.indices[t * 3 + k]]++] = uint32_t(t);
   }

   // One render vertex per (mesh vertex, distinct normal). Normals are compared after rounding, so
   // the corners of one smooth patch share a vertex.
   struct Key {
      uint32_t vertex;
      int16_t n[3];
      bool operator<(const Key &o) const
      {
         return std::tie(vertex, n[0], n[1], n[2]) < std::tie(o.vertex, o.n[0], o.n[1], o.n[2]);
      }
   };
   std::map<Key, uint32_t> made;

   for (size_t t = 0; t < nTri; ++t) {
      for (int k = 0; k < 3; ++k) {
         const uint32_t v = mesh.indices[t * 3 + k];
         double n[3] = {0, 0, 0};
         for (uint32_t at = first[v]; at < first[v + 1]; ++at) {
            const uint32_t other = around[at];
            const double dot = unit[t * 3] * unit[other * 3] + unit[t * 3 + 1] * unit[other * 3 + 1] +
                               unit[t * 3 + 2] * unit[other * 3 + 2];
            if (other == t || dot >= creaseCosine)
               for (int c = 0; c < 3; ++c)
                  n[c] += weighted[other * 3 + c];
         }
         double length = std::sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
         if (!(length > 0)) {
            // A degenerate face: borrow its own direction, or any direction, rather than emit NaN.
            n[0] = unit[t * 3]; n[1] = unit[t * 3 + 1]; n[2] = unit[t * 3 + 2];
            length = std::sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
            if (!(length > 0)) { n[2] = 1; length = 1; }
         }
         Key key{v, {int16_t(std::lround(n[0] / length * 16000)), int16_t(std::lround(n[1] / length * 16000)),
                     int16_t(std::lround(n[2] / length * 16000))}};
         auto [it, added] = made.try_emplace(key, uint32_t(vertices.size()) - record.vertexStart);
         if (added) {
            BundleVertex out;
            for (int c = 0; c < 3; ++c) {
               out.position[c] = float(mesh.positions[v * 3 + c] * toCentimetres);
               out.normal[c] = float(n[c] / length);
            }
            vertices.push_back(out);
         }
         indices.push_back(it->second);
      }
   }
   record.vertexCount = uint32_t(vertices.size()) - record.vertexStart;
   record.indexCount = uint32_t(indices.size()) - record.indexStart;

   for (int c = 0; c < 3; ++c) {
      record.boundsMin[c] = 3.4e38f;
      record.boundsMax[c] = -3.4e38f;
   }
   for (uint32_t i = record.vertexStart; i < vertices.size(); ++i)
      for (int c = 0; c < 3; ++c) {
         record.boundsMin[c] = std::min(record.boundsMin[c], vertices[i].position[c]);
         record.boundsMax[c] = std::max(record.boundsMax[c], vertices[i].position[c]);
      }
}

uint32_t PackColour(int rootIndex, int transparencyPercent)
{
   float r = 0.7f, g = 0.7f, b = 0.7f;
   if (const TColor *c = gROOT->GetColor(rootIndex))
      c->GetRGB(r, g, b);
   const float alpha = 1.0f - std::clamp(transparencyPercent, 0, 100) / 100.0f;
   auto byte = [](float x) { return uint32_t(std::lround(std::clamp(x, 0.0f, 1.0f) * 255.0f)); };
   return byte(r) | (byte(g) << 8) | (byte(b) << 16) | (byte(alpha) << 24);
}

// Which ROOT colour a volume is drawn in: ROOT's own rule, as its geometry viewer applies it
// (RGeomDescription::CopyMaterialProperties). Line colour 1 is TAttLine's default, i.e. "not set";
// a volume left so but given a fill colour is drawn in its fill colour. DD4hep leaves most volumes
// without visualisation attributes exactly so, and taking the line colour drew them black.
int DrawnColour(TGeoVolume *volume)
{
   if (volume->GetFillColor() > 1 && volume->GetLineColor() == 1)
      return volume->GetFillColor();
   if (volume->GetLineColor() >= 0)
      return volume->GetLineColor();
   TGeoMedium *medium = volume->GetMedium();
   if (medium && medium != TGeoVolume::DummyMedium() && medium->GetMaterial())
      return medium->GetMaterial()->GetFillColor();
   return -1;
}

// Transparency in percent, by the same rule: the volume's own, or its material's fill style
// 3000-3100 (3000 opaque, 3100 invisible), as ROOT's viewer reads it.
int DrawnTransparency(TGeoVolume *volume)
{
   int percent = volume->GetTransparency();
   TGeoMedium *medium = volume->GetMedium();
   if (percent == 0 && medium && medium != TGeoVolume::DummyMedium() && medium->GetMaterial()) {
      const int style = medium->GetMaterial()->GetFillStyle();
      if (style >= 3000 && style <= 3100)
         percent = style - 3000;
   }
   return percent;
}

// FNV-1a over the file's bytes: enough to tell "the same file" from "an edited file".
std::string HashFile(const std::string &path, uint64_t &size)
{
   std::ifstream in(path, std::ios::binary);
   uint64_t hash = 14695981039346656037ull;
   size = 0;
   char buffer[65536];
   while (in) {
      in.read(buffer, sizeof buffer);
      const std::streamsize got = in.gcount();
      for (std::streamsize i = 0; i < got; ++i) {
         hash ^= uint8_t(buffer[i]);
         hash *= 1099511628211ull;
      }
      size += uint64_t(got);
   }
   char text[17];
   snprintf(text, sizeof text, "%016llx", (unsigned long long)hash);
   return text;
}

struct PendingSection {
   char id[4];
   uint32_t stride;
   const void *data;
   uint64_t bytes;
   uint64_t count;
};

} // namespace

int CmdConvert(const Args &args)
{
   const std::string input = Positional(args);
   std::string output = OptionValue(args, "--out");
   if (output.empty())
      Fail("convert needs --out <bundle file>");
   // --nseg N divides every circle into N, as ROOT does; otherwise segment counts follow each
   // solid's size so that facets stay within --sagitta centimetres of the true surface.
   const int nseg = std::atoi(OptionValue(args, "--nseg", "0").c_str());
   const double sagittaCm = std::atof(OptionValue(args, "--sagitta", "0.05").c_str());
   const double creaseDegrees = std::atof(OptionValue(args, "--crease", "40").c_str());

   // The output path is resolved before loading, because loading moves to the input's directory.
   {
      TString absolute = output.c_str();
      gSystem->ExpandPathName(absolute);
      if (!gSystem->IsAbsoluteFileName(absolute))
         absolute = gSystem->ConcatFileName(gSystem->WorkingDirectory(), absolute);
      output = absolute.Data();
   }

   const auto started = std::chrono::steady_clock::now();
   LoadedGeometry geo = LoadGeometry(input, OptionValue(args, "--unit"));
   TGeoManager *manager = geo.manager;
   const Json editsDone = ApplyEdits(manager, OptionValue(args, "--edits"), geo.toCentimetres);
   TessellationPolicy policy;
   policy.fixedSegments = nseg >= 3 ? nseg : 0;
   policy.sagitta = (sagittaCm > 0 ? sagittaCm : 0.05) / geo.toCentimetres;

   StringTable strings;
   std::vector<BundleVertex> vertices;
   std::vector<uint32_t> indices;
   std::vector<BundleShape> shapes;
   std::vector<BundleMaterial> materials;
   std::vector<BundleVolume> volumes;
   std::vector<BundleNode> nodes;

   std::unordered_map<TGeoShape *, int32_t> shapeIndex;
   std::unordered_map<TGeoMaterial *, int32_t> materialIndex;
   std::unordered_map<TGeoVolume *, uint32_t> volumeIndex;
   std::map<std::string, uint64_t> unmeshed;
   uint64_t closed = 0, open = 0;

   const double creaseCosine = std::cos(creaseDegrees * M_PI / 180.0);
   TriMesh mesh;

   auto shapeOf = [&](TGeoShape *shape) -> int32_t {
      if (!shape)
         return -1;
      auto found = shapeIndex.find(shape);
      if (found != shapeIndex.end())
         return found->second;
      int32_t index = -1;
      MeshStats stats = Tessellate(shape, mesh, policy);
      if (stats.ok) {
         BundleShape record{};
         record.name = strings.Intern(shape->GetName());
         record.className = strings.Intern(shape->ClassName());
         record.flags = (stats.closed ? kShapeClosed : 0) | (stats.oriented ? kShapeOriented : 0) |
                        (stats.route == "csg" ? kShapeBoolean : 0);
         AppendRenderMesh(mesh, geo.toCentimetres, creaseCosine, vertices, indices, record);
         index = int32_t(shapes.size());
         shapes.push_back(record);
         ++(stats.closed ? closed : open);
      } else {
         ++unmeshed[stats.reason];
      }
      shapeIndex.emplace(shape, index);
      return index;
   };

   auto materialOf = [&](TGeoVolume *volume) -> int32_t {
      TGeoMaterial *material = volume->GetMedium() ? volume->GetMedium()->GetMaterial() : nullptr;
      if (!material)
         return -1;
      auto found = materialIndex.find(material);
      if (found != materialIndex.end())
         return found->second;
      // Material lengths follow the geometry's unit; densities are g/cm3 in both unit systems.
      BundleMaterial record{strings.Intern(material->GetName()), float(material->GetDensity()), float(material->GetZ()),
                            float(material->GetA()), float(material->GetRadLen() * geo.toCentimetres),
                            float(material->GetIntLen() * geo.toCentimetres)};
      const int32_t index = int32_t(materials.size());
      materials.push_back(record);
      materialIndex.emplace(material, index);
      return index;
   };

   // Volumes in breadth-first order from the top: the top volume is record 0, and each volume's
   // daughters are written as one contiguous run of nodes.
   std::vector<TGeoVolume *> order{manager->GetTopVolume()};
   volumeIndex.emplace(order[0], 0);
   for (size_t at = 0; at < order.size(); ++at) {
      TGeoVolume *volume = order[at];
      for (int i = 0; i < volume->GetNdaughters(); ++i) {
         TGeoVolume *daughter = volume->GetNode(i)->GetVolume();
         if (volumeIndex.emplace(daughter, uint32_t(order.size())).second)
            order.push_back(daughter);
      }
   }

   volumes.reserve(order.size());
   for (TGeoVolume *volume : order) {
      BundleVolume record{};
      record.name = strings.Intern(volume->GetName());
      const bool assembly = volume->IsAssembly();
      record.shape = assembly ? -1 : shapeOf(volume->GetShape());
      record.material = materialOf(volume);
      record.rootColor = DrawnColour(volume);
      record.rgba = PackColour(record.rootColor, DrawnTransparency(volume));
      record.flags = (volume->IsVisible() ? kVolumeVisible : 0) | (volume->IsVisibleDaughters() ? kVolumeVisibleDaughters : 0) |
                     (assembly ? kVolumeAssembly : 0);
      record.firstNode = uint32_t(nodes.size());
      record.nodeCount = uint32_t(volume->GetNdaughters());
      for (int i = 0; i < volume->GetNdaughters(); ++i) {
         TGeoNode *node = volume->GetNode(i);
         BundleNode placed{};
         placed.name = strings.Intern(node->GetName());
         placed.volume = volumeIndex.at(node->GetVolume());
         placed.copyNumber = node->GetNumber();
         // Read at once: division nodes share one matrix object that is rewritten per node.
         const TGeoMatrix *matrix = node->GetMatrix();
         const double *rotation = matrix->GetRotationMatrix(), *scale = matrix->GetScale(),
                      *translation = matrix->GetTranslation();
         for (int row = 0; row < 3; ++row) {
            for (int column = 0; column < 3; ++column)
               placed.matrix[row * 4 + column] = rotation[row * 3 + column] * scale[column];
            placed.matrix[row * 4 + 3] = translation[row] * geo.toCentimetres;
         }
         placed.flags = matrix->IsReflection() ? kNodeReflection : 0;
         nodes.push_back(placed);
      }
      volumes.push_back(record);
   }

   uint64_t sourceBytes = 0;
   const std::string sourceHash = HashFile(geo.path, sourceBytes);

   Json meta;
   meta["producer"] = std::string("root-bridge ") + RB_VERSION;
   meta["schema"] = RB_BUNDLE_SCHEMA;
   meta["rootVersion"] = gROOT->GetVersion();
   meta["source"] = geo.path;
   meta["sourceFormat"] = geo.format;
   meta["sourceBytes"] = sourceBytes;
   meta["sourceHash"] = sourceHash;
   meta["lengthUnit"] = "cm";                 // what the bundle's numbers are in
   meta["sourceLengthUnit"] = geo.lengthUnit; // what ROOT's were in
   meta["handedness"] = "right";
   meta["nsegments"] = policy.fixedSegments; // 0: segment counts follow size
   meta["sagittaCm"] = policy.fixedSegments > 0 ? 0.0 : policy.sagitta * geo.toCentimetres;
   meta["segmentRange"] = Json::array({policy.minSegments, policy.maxSegments});
   meta["creaseAngleDegrees"] = creaseDegrees;
   meta["topVolume"] = 0;
   meta["manager"] = manager->GetName();
   Json reasons = Json::object();
   for (auto &[reason, count] : unmeshed)
      reasons[reason] = count;
   meta["counts"] = Json{{"volumes", volumes.size()}, {"nodes", nodes.size()}, {"shapes", shapes.size()},
                         {"materials", materials.size()}, {"vertices", vertices.size()}, {"triangles", indices.size() / 3},
                         {"closedShapes", closed}, {"openShapes", open}, {"unmeshedByReason", reasons}};
   const std::string metaText = meta.dump();

   const std::vector<uint32_t> stringOffsets = strings.Offsets();
   const std::string &stringBlob = strings.Blob();

   const PendingSection sections[] = {
      {{'M', 'E', 'T', 'A'}, 1, metaText.data(), metaText.size(), metaText.size()},
      {{'S', 'T', 'R', 'B'}, 1, stringBlob.data(), stringBlob.size(), stringBlob.size()},
      {{'S', 'T', 'R', 'O'}, 4, stringOffsets.data(), stringOffsets.size() * 4, stringOffsets.size()},
      {{'V', 'E', 'R', 'T'}, sizeof(BundleVertex), vertices.data(), vertices.size() * sizeof(BundleVertex), vertices.size()},
      {{'I', 'N', 'D', 'X'}, 4, indices.data(), indices.size() * 4, indices.size()},
      {{'S', 'H', 'P', 'S'}, sizeof(BundleShape), shapes.data(), shapes.size() * sizeof(BundleShape), shapes.size()},
      {{'M', 'A', 'T', 'S'}, sizeof(BundleMaterial), materials.data(), materials.size() * sizeof(BundleMaterial), materials.size()},
      {{'V', 'O', 'L', 'S'}, sizeof(BundleVolume), volumes.data(), volumes.size() * sizeof(BundleVolume), volumes.size()},
      {{'N', 'O', 'D', 'E'}, sizeof(BundleNode), nodes.data(), nodes.size() * sizeof(BundleNode), nodes.size()},
   };
   const uint32_t sectionCount = uint32_t(std::size(sections));

   // Written to a temporary name and renamed, so a reader never sees half a bundle.
   const std::string partial = output + ".partial";
   FILE *file = fopen(partial.c_str(), "wb");
   if (!file)
      Fail("cannot write " + partial + ": " + std::strerror(errno));

   BundleHeader header{};
   std::memcpy(header.magic, kBundleMagic, 4);
   header.schema = RB_BUNDLE_SCHEMA;
   header.sectionCount = sectionCount;
   bool written = fwrite(&header, sizeof header, 1, file) == 1;

   uint64_t offset = sizeof header + sectionCount * sizeof(BundleSection);
   for (const PendingSection &s : sections) {
      offset = (offset + 7) & ~uint64_t(7); // sections start on 8-byte boundaries
      BundleSection entry{};
      std::memcpy(entry.id, s.id, 4);
      entry.stride = s.stride;
      entry.offset = offset;
      entry.bytes = s.bytes;
      entry.count = s.count;
      written = written && fwrite(&entry, sizeof entry, 1, file) == 1;
      offset += s.bytes;
   }
   uint64_t at = sizeof header + sectionCount * sizeof(BundleSection);
   for (const PendingSection &s : sections) {
      static const char zeros[8] = {};
      const uint64_t aligned = (at + 7) & ~uint64_t(7);
      if (aligned > at)
         written = written && fwrite(zeros, 1, aligned - at, file) == aligned - at;
      if (s.bytes)
         written = written && fwrite(s.data, 1, s.bytes, file) == s.bytes;
      at = aligned + s.bytes;
   }
   written = fclose(file) == 0 && written;
   if (!written) {
      std::remove(partial.c_str());
      Fail("writing " + output + " failed (disk full?)");
   }
   if (std::rename(partial.c_str(), output.c_str()) != 0) {
      std::remove(partial.c_str());
      Fail("cannot move the bundle into place at " + output + ": " + std::strerror(errno));
   }

   Json out;
   out["ok"] = true;
   out["bundle"] = output;
   out["bytes"] = at;
   out["seconds"] = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
   out["meta"] = meta;
   Emit(out);
   return 0;
}

} // namespace rb
