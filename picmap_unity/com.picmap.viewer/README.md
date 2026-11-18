# Picmap Viewer

Explore, select and label any collection of pictures on PCA / t-SNE / UMAP maps,
in 2-D or 3-D. Two modes:

- **Standard**: every item is a point (or its own picture) on a map. Switch map,
  method, settings and dimension with an animated transition; put any principal
  component on any axis; colour by any value; select by click, lasso, category
  or nearest neighbours; save contours; label the selection.
- **Outreach**: a 3-D shape and a slider that flattens it into its UMAP map.

It reads plain data folders. No server, no extra packages, no scene set-up.

## Install

1. Copy the folder `com.picmap.viewer` into your project's `Packages/` folder.
2. Copy the *contents* of `PicmapData` into `Assets/StreamingAssets/Picmap/`
   (so that `Assets/StreamingAssets/Picmap/index.json` exists).
3. In an empty scene: menu **GameObject > Picmap Viewer**. Press Play.

To read data from somewhere else, set **Data Root** on the Picmap Viewer
component to a folder path or a web address.

## Use

| | |
|---|---|
| Drag | turn (3-D map) or move (flat map); right-drag always moves |
| Wheel | zoom |
| Space | auto-rotate on / off |
| Esc | clear the selection |
| Click a point | show that item ("One item" tab) |
| Lasso tool | drag around a group; works in 3-D too (selects through the depth) |
| "+ nearest neighbours" | grow the selection by each item's true neighbours |
| Legend "select" | select a whole category |

Labels are saved at once to `Application.persistentDataPath/picmap_labels_<collection>.json`.
"export labels and contours" writes `picmap_export_<collection>.json` next to it.

## Data folders

Written by `tools/picmap_export.py` (see its header for the format): `index.json`,
then per collection `dataset.json`, `maps/*.bytes`, `fields/*.bytes`, `pcs.bytes`,
`neighbors.bytes`, `atlas_*.png`.

## Status

Version 0.1.0. The code compiles against the Unity 2021.3 reference assemblies;
it has not yet been run inside the Unity editor.
