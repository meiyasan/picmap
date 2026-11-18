#!/usr/bin/env python3
"""Gives every picture of a Picmap dataset its own axes: what its left and right edges, and its
bottom and top edges, are (for a glitch: seconds in its window, and hertz).

    python3 tools/picmap_add_picture_axes.py \
        --run labels_auto --collection Assets/StreamingAssets/Picmap/glitches

A glitch's tile is cut by tools/picmap_glitches.py (render, "zoom_plain") around its outline, with a
margin, out of the window's picture: 2 s wide, frequency upwards on a logarithmic scale. Each tile
therefore covers its own stretch of time and its own band; this works both out again from the
outline, exactly as render() cuts.

It writes, in the dataset, and nothing else:
    picture_axes.bytes   float32 n x 4   left, right, bottom, top of each picture
and in dataset.json:
    "picture_axes": {"file": "picture_axes.bytes",
                     "x": {"title": "time in the window", "unit": "s",  "log": false},
                     "y": {"title": "frequency",          "unit": "Hz", "log": true}}

The frequency scale is not written anywhere the tool can read, so it is found from the data: each
glitch's band (f_low, f_high) against the top and bottom of its outline, a straight line in
log-frequency. The fit and its error are printed; the tool stops if the line does not hold.

For the exporter to do this itself: write these two things where it writes the atlas, from the crop
it already computes and tiled.BAND. Needs numpy only.
"""
import argparse
import json
import os
import re
import sys

import numpy as np


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--run", required=True)
    ap.add_argument("--collection", required=True)
    args = ap.parse_args()

    items = json.load(open(os.path.join(args.run, "picmap_glitches", "items.json")))
    ds_path = os.path.join(args.collection, "dataset.json")
    ds = json.load(open(ds_path))
    if items["ids"] != json.load(open(os.path.join(args.collection, "ids.json"))):
        sys.exit("the run and the dataset do not list the same items in the same order")
    source = open(os.path.join(args.run, "code", "tools", "picmap_glitches.py")).read()
    window = float(re.search(r"^WINDOW_S\s*=\s*([0-9.]+)", source, re.M).group(1))
    n = ds["n"]
    aux, F = items["aux"], items["fields"]

    # the window pictures' size: the outlines are written in pixel centres over it
    xs = np.concatenate([np.array(a["polygon"][0::2]) for a in aux[:400]])
    size = next((s for s in (256, 512, 1024, 2048, 4096) if np.abs(xs * s - np.round(xs * s)).max() < 0.02), None)
    if size is None:
        sys.exit("could not tell the size of the window pictures from the outlines")
    W = H = size

    box = np.zeros((n, 4))                               # the outline's own box, in pixels: left, right, top, bottom
    for i, a in enumerate(aux):
        p = np.array(a["polygon"])
        box[i] = (np.floor(p[0::2].min() * W), np.floor(p[0::2].max() * W), np.floor(p[1::2].min() * H), np.floor(p[1::2].max() * H))

    # frequency: ln f = a + b * (row / H), from every glitch's band
    rows = np.r_[box[:, 2], box[:, 3] + 1] / H
    lnf = np.log(np.r_[np.array(F["f_high"]), np.array(F["f_low"])])
    b, a0 = np.polyfit(rows, lnf, 1)
    err = np.abs(np.exp(a0 + b * rows) / np.exp(lnf) - 1)
    print(f"window pictures {W} x {H}, {window} s wide; frequency from {np.exp(a0 + b):.2f} Hz (bottom) to {np.exp(a0):.0f} Hz (top), "
          f"median error {100 * np.median(err):.1f} %, 95 % under {100 * np.percentile(err, 95):.1f} %")
    if np.median(err) > 0.05:
        sys.exit("the bands do not follow one logarithmic scale: not written")

    # the tile, as render() cuts it: 1.2 x the outline's size each side of its middle, at least 110 pixels
    hw = np.maximum(1.2 * (box[:, 1] - box[:, 0]), 110)
    hh = np.maximum(1.2 * (box[:, 3] - box[:, 2]), 110)
    cx, cy = (box[:, 0] + box[:, 1]) / 2, (box[:, 2] + box[:, 3]) / 2
    x0, x1 = np.floor(np.maximum(0, cx - hw)), np.floor(np.minimum(W, cx + hw))
    y0, y1 = np.floor(np.maximum(0, cy - hh)), np.floor(np.minimum(H, cy + hh))
    out = np.c_[x0 / W * window, x1 / W * window, np.exp(a0 + b * y1 / H), np.exp(a0 + b * y0 / H)].astype("<f4")
    out.tofile(os.path.join(args.collection, "picture_axes.bytes"))
    ds["picture_axes"] = dict(file="picture_axes.bytes", x=dict(title="time in the window", unit="s", log=False),
                              y=dict(title="frequency", unit="Hz", log=True))
    json.dump(ds, open(ds_path, "w"), indent=1)
    w, band = out[:, 1] - out[:, 0], out[:, 3] / out[:, 2]
    print(f"{args.collection}: {n} pictures; each {np.median(w):.2f} s wide (from {w.min():.2f} to {w.max():.2f}) "
          f"and a factor {np.median(band):.0f} in frequency (from {band.min():.0f} to {band.max():.0f})")


if __name__ == "__main__":
    main()
