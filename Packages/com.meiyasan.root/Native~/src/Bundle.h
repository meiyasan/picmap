// The geometry bundle: what the bridge hands to Unity.
//
// A bundle is ROOT-free. It holds a detector the way TGeo does — as a DAG, not a tree: each unique
// solid once, each unique volume once with the list of its daughter placements. A calorimeter with
// a million placed cells is a few thousand records here; expanding it is the consumer's choice,
// made per view, never baked in.
//
// LAYOUT. Little-endian throughout.
//
//   Header        magic "RVB0", schema, section count
//   SectionEntry  x count: four-character id, record stride, byte offset, byte length, record count
//   sections      each a flat array of fixed-size records (or raw bytes for META and STRB)
//
// Every section is an array of plain records with no pointers and no padding, so a reader maps a
// section onto an array of structs in one step. A reader ignores section ids it does not know, and
// a writer may add sections without breaking old readers; changing a record's layout bumps the
// schema.
//
//   META  UTF-8 JSON: producer, ROOT version, source file and its hash, units, tessellation
//         settings, index of the top volume, counts. Everything a reader needs to decide whether
//         the bundle is current.
//   STRB / STRO  all names: one UTF-8 blob and the offset of each string in it (count + 1 offsets)
//   VERT  render vertices: position and normal, float32, in the solid's own frame, centimetres
//   INDX  uint32 triangle indices into VERT, relative to the shape's first vertex,
//         counter-clockwise seen from outside in the detector's right-handed frame
//   SHPS  solids: where their vertices and indices are, bounds, and what the mesher found
//   MATS  materials
//   VOLS  volumes: solid, material, colour, visibility, and the range of their daughters in NODE
//   NODE  daughter placements: which volume, copy number, and a 3x4 double matrix
//         (rotation and scale, then translation, mapping daughter coordinates to mother's)
#pragma once

#include <cstdint>

namespace rb {

constexpr char kBundleMagic[4] = {'R', 'V', 'B', '0'};

#pragma pack(push, 1)

struct BundleHeader {
   char magic[4];
   uint32_t schema;
   uint32_t sectionCount;
   uint32_t reserved;
};

struct BundleSection {
   char id[4];
   uint32_t stride;   // bytes per record; 1 for raw byte sections
   uint64_t offset;   // from the start of the file
   uint64_t bytes;
   uint64_t count;    // records
};

struct BundleVertex {
   float position[3];
   float normal[3];
};

enum : uint32_t {
   kShapeClosed = 1,    // watertight (every edge used an even number of times): safe to cap when cut
   kShapeOriented = 2,  // and consistently wound
   kShapeBoolean = 4,   // came from a TGeoCompositeShape
};

struct BundleShape {
   uint32_t name;
   uint32_t className;  // "TGeoTube", ... as this ROOT calls it
   uint32_t vertexStart;
   uint32_t vertexCount;
   uint32_t indexStart;
   uint32_t indexCount;
   uint32_t flags;
   uint32_t reserved;
   float boundsMin[3];
   float boundsMax[3];
};

struct BundleMaterial {
   uint32_t name;
   float density;          // g/cm3
   float z;
   float a;
   float radiationLength;  // cm
   float interactionLength;
};

enum : uint32_t {
   kVolumeVisible = 1,
   kVolumeVisibleDaughters = 2,
   kVolumeAssembly = 4,  // a grouping with no solid of its own
};

struct BundleVolume {
   uint32_t name;
   int32_t shape;       // index into SHPS, or -1 (assembly, or a solid that could not be meshed)
   int32_t material;    // index into MATS, or -1
   uint32_t rgba;       // 0xAABBGGRR: colour as ROOT resolved it, alpha from the volume's transparency
   uint32_t flags;
   uint32_t firstNode;  // this volume's daughters are NODE[firstNode .. firstNode + nodeCount)
   uint32_t nodeCount;
   int32_t rootColor;   // ROOT's colour index, kept for reference
};

enum : uint32_t {
   kNodeReflection = 1,  // the placement mirrors its daughter: triangle winding is reversed
};

struct BundleNode {
   uint32_t name;
   uint32_t volume;
   int32_t copyNumber;
   uint32_t flags;
   double matrix[12];  // rows: [r00 r01 r02 tx] [r10 r11 r12 ty] [r20 r21 r22 tz]
};

#pragma pack(pop)

static_assert(sizeof(BundleHeader) == 16, "bundle layout");
static_assert(sizeof(BundleSection) == 32, "bundle layout");
static_assert(sizeof(BundleVertex) == 24, "bundle layout");
static_assert(sizeof(BundleShape) == 56, "bundle layout");
static_assert(sizeof(BundleMaterial) == 24, "bundle layout");
static_assert(sizeof(BundleVolume) == 32, "bundle layout");
static_assert(sizeof(BundleNode) == 112, "bundle layout");

} // namespace rb
