# Prompt: build Picmap in Unity (to give to a coding agent on the laptop)

Paste everything below the line into a new session opened in the Unity project
folder (`~/Games/Glitch Art Publisher/Nodelink/`).

---

You are working in my Unity project at `~/Games/Glitch Art Publisher/Nodelink/`.
Unity is installed on this machine. Build **Picmap**: a standalone Unity
application, which I intend to sell as a Unity package, for exploring, selecting
and labelling any collection of pictures on dimensionality-reduction maps. It
must not be specific to any one kind of data.

## What already exists (start from it, do not rewrite from scratch)

- `Packages/com.picmap.viewer/`: a first version of the package. Runtime:
  `PicmapData.cs` (reads the data folder), `PicmapCloud.cs` (draws the items),
  `PicmapViewer.cs` (logic), `PicmapViewer.Gui.cs` (interface); Editor:
  `PicmapMenu.cs` (menu GameObject > Picmap Viewer). Read its `README.md`.
- `Assets/StreamingAssets/Picmap/`: demo data. `index.json` lists the
  collections: `mnist` (20,000 handwritten digits, standard mode), five
  `shape_*` 3-D point clouds (outreach mode), and possibly `glitches`.
- **This code compiles against the Unity 2021.3 reference assemblies but has
  never been run in the Unity editor.** Your first job is to open the project,
  add the viewer to an empty scene (GameObject > Picmap Viewer), press Play,
  read the Console, and fix whatever fails, until every feature below works.
  Verify by running, not by reading.

## Data format (plain files, no server; keep it)

A data root holds `index.json` = `{datasets: [{folder, name, mode, n, about}]}`
and one folder per collection:

- `dataset.json`: `name`, `n`, `mode` (`standard` | `outreach`), `about`,
  `fields` (`{name, type: category|number, log, categories, min, max, file}`),
  `choices` + `n_choices` (label choices, then extra decisions), `maps`
  (`{name, title, method: umap|tsne|pca|shape, dims, settings, group, file,
  quality}`), `atlases` (`{file, tile, columns, rows, first, count}`), `glyph`
  (tiles are white on transparent and must be tinted), `default_map`,
  `default_color`, `n_pcs`, `pc_variance`, `k_neighbors`.
- `maps/<name>.bytes`: float32 little-endian, n x 3, centred, scaled to about 1
  (z = 0 for 2-D maps). `maps/<name>.quality.bytes`: float32 n, the share of an
  item's true neighbours still next to it on that map.
- `fields/<name>.bytes`: int32 category codes or float32 values.
- `pcs.bytes`: float32 n x n_pcs principal components. `neighbors.bytes`: int32
  n x k true nearest neighbours.
- `atlas_<k>.png`: every item's picture as a tile, row by row.

The app must run with no server and no network: data comes from
StreamingAssets, a folder on disk, or any static web address. Maps are
precomputed; switching between them is how method, settings and dimension
change "on the fly". Principal components are combined live in the app.

## References to match

- Outreach mode: https://duhaime.s3.amazonaws.com/apps/umap-zoo/index.html
  (a 3-D shape morphing into its UMAP projection, with parameter controls).
- Standard mode: https://projector.tensorflow.org (PCA / t-SNE / UMAP panels,
  3-D, search, neighbours, labels) and
  https://grantcuster.github.io/umap-explorer/ (each point drawn as its own
  picture, e.g. the digit itself with no background).
- The polish of the best Claude artifacts: smooth animated transitions, a dark
  clean interface, immediate response.

## Required features

Collections
- Several collections; a browser with search, a list and a live preview before
  opening one.

Standard mode
- Points as dots, or as their own pictures (tinted glyphs when `glyph`).
- Switch map: method (PCA, t-SNE, UMAP), settings, 2-D / 3-D, with an animated
  transition. Auto-rotate in 3-D (toggle, speed).
- Any principal component on any axis, live.
- Colour by any field, by my labels, or by map quality ("where the map can be
  believed"). Legend with counts, show / hide, select a category.
- Class names drawn on the map.
- Selection: click, lasso (in 2-D and in 3-D), a whole category, and "grow to
  nearest neighbours" using the true neighbours, so a group can be selected
  almost automatically. Add / remove modes.
- For a selection: what it is made of, its average picture, its items as
  thumbnails with add / remove.
- Contours: keep a lasso, or the outline of the current selection; name them;
  export them with the labels to a file.
- Labelling / retagging: one click labels the whole selection. Saved at once,
  locally. Export.
- Pictures: per-channel contrast (R, G, B gains), brightness, and several
  "variations" of an item's picture where a collection provides them.
- One-item view: large picture, its values, its true nearest neighbours.
- Anything else that makes scientific interpretation fast (for example
  histograms of a value for the selection against all items, side-by-side
  comparison of two selections).

Outreach mode
- Full-screen shape, auto-rotating; a slider (and play / pause) morphing the
  3-D shape into its flat map; buttons for the map's settings; large, plain
  explanatory text. For a public audience.

## Constraints

- A package I can sell: no dependency whose licence forbids resale, and state
  the licence of anything you add. MNIST is CC BY-SA 3.0: demo data only, with
  attribution.
- Must work in both the built-in and URP render pipelines and with either
  input system, on macOS first.
- The current interface uses IMGUI and a CPU-billboarded quad mesh because that
  was the safest thing to write blind. Once it runs, you may replace the
  interface with UI Toolkit or uGUI and the renderer with a proper shader, to
  reach the polish above -- but keep every feature working at each step.
- In-app UMAP / t-SNE is optional and only with a library whose licence allows
  resale; precomputed maps are the baseline.
- Scale: at least 25,000 items with pictures at interactive frame rates.

## How to work

1. Get the existing package running; list what you fixed.
2. Go through the feature list above, feature by feature, in Play mode; fix or
   finish each.
3. Then improve the look and feel.
4. Report after each step what works, what does not yet, and what you verified
   by running it.

## Where the data comes from

The Python exporters live on another machine (`weber:~/starformer/tools/`:
`picmap_export.py` writes MNIST and the shapes, `picmap_glitches.py` writes my
research collection of about 24,500 LIGO glitch pictures). If you need a change
to the data format, write down exactly what should change so the exporters can
be updated; do not invent files the exporters do not write.
