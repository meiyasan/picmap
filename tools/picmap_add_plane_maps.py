#!/usr/bin/env python3
"""Adds, to a Picmap dataset of colour pictures whose red, green and blue are three things (three
wavelets, three bands), maps made from the pictures alone - no label and no classifier takes any
part in making them; labels are only used afterwards, to print a score.

    python3 tools/picmap_add_plane_maps.py --collection Assets/StreamingAssets/Picmap/glitches

It writes, in the dataset, and nothing else, every combination of planes in 2-D and 3-D, by UMAP
and by t-SNE (28 maps), so that the viewer's plane switches and 2-D / 3-D only change what is shown:
    maps/plane0_umap2.bytes ... plane2_umap3.bytes      one plane each
    maps/planes01_umap2.bytes ... planes12_umap3.bytes  two planes (01, 02, 12)
    maps/planes_umap2.bytes, planes_umap3.bytes         the three planes together
    and the same with tsne (perplexity 30) and pca (the main components) in place of umap
(float32 n x 3) and lists them in dataset.json with "group": "planes" (replacing entries of the
same name). Each one's settings say how it was made and its score: the share of an item's 10 map
neighbours that are of its own class (--by, default the dataset's default colour).

The upright axis is fixed. A picture is a tile cut around its item, so each covers its own band:
the same row is 40 Hz in one tile and 800 Hz in another, and a map made from the tiles as they
are sorts items partly by how they were cut. Where the dataset has picture_axes (see
picmap_add_picture_axes.py), every tile is first laid on one axis from the lowest to the highest
value any picture reaches (logarithmic if the axis is), 96 rows, dark where the tile has nothing.
On the glitches this takes the score of a single plane from 43-48 % to 69-72 %. The level axis is
left as each tile has it. This is always done when the dataset has picture_axes.

A narrow tile ends up a few rows high: detail is lost that the full-size pictures have. For the
exporter: cut every tile on the same frequency range in the first place.

Each map: the pixels, standardised, their 50 main components, then UMAP (15 neighbours, min.
distance 0.1, random_state 0) or t-SNE (perplexity 30, started from PCA, random_state 0). Needs numpy, pillow, scikit-learn, umap-learn.
"""
import argparse
import json
import os
import re

import numpy as np

ROWS = 96


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--collection", required=True)
    ap.add_argument("--only", default=None, help="make only the maps whose name matches this regular expression (e.g. tsne, or '^plane[0-9]_tsne')")
    ap.add_argument("--by", default=None, help="the class value the maps are scored against (not used to make them)")
    args = ap.parse_args()
    import umap
    from PIL import Image
    from sklearn.decomposition import PCA
    from sklearn.neighbors import NearestNeighbors
    Image.MAX_IMAGE_PIXELS = None

    ds_path = os.path.join(args.collection, "dataset.json")
    ds = json.load(open(ds_path))
    n = ds["n"]
    if ds.get("glyph") or not ds.get("atlases"):
        raise SystemExit("this dataset has no colour pictures")
    t = ds["atlases"][0]["tile"]
    tiles = np.zeros((n, t, t, 3), np.float32)
    for a in ds["atlases"]:
        im = np.asarray(Image.open(os.path.join(args.collection, a["file"])).convert("RGB"))
        for k in range(a["count"]):
            r, c = divmod(k, a["columns"])
            tiles[a["first"] + k] = im[r * t:(r + 1) * t, c * t:(c + 1) * t]

    how = "each picture on its own range"
    pa = ds.get("picture_axes")
    if pa:
        ax = np.fromfile(os.path.join(args.collection, pa["file"]), "<f4").reshape(n, 4)
        lo_all, hi_all = float(ax[:, 2].min()), float(ax[:, 3].max())
        log = bool(pa["y"].get("log")) and lo_all > 0
        place = (lambda v: np.log(v / lo_all) / np.log(hi_all / lo_all)) if log else (lambda v: (v - lo_all) / (hi_all - lo_all))
        lo, hi = place(ax[:, 2]), place(ax[:, 3])
        centres = (np.arange(ROWS) + 0.5) / ROWS                      # bottom to top
        fixed = np.zeros((n, ROWS, t, 3), np.float32)
        for i in range(n):
            inside = (centres >= lo[i]) & (centres <= hi[i])
            if not inside.any():
                inside[np.argmin(np.abs(centres - (lo[i] + hi[i]) / 2))] = True
            src = ((centres[inside] - lo[i]) / max(hi[i] - lo[i], 1e-9) * t).clip(0, t - 1).astype(int)
            fixed[i, ROWS - 1 - np.flatnonzero(inside)] = tiles[i, t - 1 - src]
        tiles = fixed
        unit = pa["y"].get("unit") or ""
        how = f"{pa['y'].get('title') or 'upright axis'} fixed, {lo_all:.3g} to {hi_all:.3g} {unit}".strip()

    names = ds.get("channels") or ["red", "green", "blue"]
    by = args.by or ds.get("default_color")
    field = next((f for f in ds["fields"] if f["name"] == by and f["type"] == "category"), None)
    codes = np.fromfile(os.path.join(args.collection, field["file"]), "<i4") if field else None

    def make(X, dims, method="umap"):
        X = X.reshape(n, -1)
        X = (X - X.mean(0)) / (X.std(0) + 1e-6)
        X = PCA(50, random_state=0).fit_transform(X)
        if method == "pca":
            Y = X[:, :dims].astype(np.float64)                       # the main components themselves
        elif method == "tsne":
            from sklearn.manifold import TSNE
            Y = TSNE(n_components=dims, perplexity=30, init="pca", random_state=0).fit_transform(X).astype(np.float64)
        else:
            Y = umap.UMAP(n_components=dims, n_neighbors=15, min_dist=0.1, random_state=0).fit_transform(X).astype(np.float64)
        Y -= Y.mean(0)
        return Y / np.abs(Y).max()

    def score(Y):
        if codes is None:
            return ""
        m = codes >= 0
        nb = NearestNeighbors(n_neighbors=11).fit(Y).kneighbors(Y[m], return_distance=False)[:, 1:]
        return f"; {round(100 * float((codes[nb] == codes[m][:, None]).mean()))} % of neighbours of the same {field.get('title') or by}"

    # every combination of planes: all three first, then each alone, then each pair; 2-D then 3-D; UMAP then t-SNE
    combos = [((0, 1, 2), "planes", "the three planes together")]
    combos += [((c,), f"plane{c}", f"{names[c]} alone") for c in range(3)]
    combos += [((a, b), f"planes{a}{b}", f"{names[a]} + {names[b]}") for a, b in ((0, 1), (0, 2), (1, 2))]
    jobs = [(f"{prefix}_{method}{dims}", tiles[..., list(planes)], dims, what, method)
            for method in ("umap", "tsne", "pca") for dims in (2, 3) for planes, prefix, what in combos]
    for name, X, dims, what, method in jobs:
        if args.only and not re.search(args.only, name):
            continue
        Y = make(X, dims, method)
        out = np.c_[Y, np.zeros(n)] if dims == 2 else Y
        out.astype("<f4").tofile(os.path.join(args.collection, "maps", name + ".bytes"))
        entry = dict(name=name, title={"tsne": "t-SNE", "pca": "PCA"}.get(method, "UMAP"), method=method, dims=dims, settings=f"{what}, from the pictures, no labels; {how}{score(Y)}",
                     group="planes", file=f"maps/{name}.bytes", quality=-1.0)
        ds["maps"] = [m for m in ds["maps"] if m["name"] != name] + [entry]
        print(name, "-", entry["settings"], flush=True)
    json.dump(ds, open(ds_path, "w"), indent=1)


if __name__ == "__main__":
    main()
