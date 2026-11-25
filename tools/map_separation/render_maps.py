"""Two or more 3-D maps of a collection side by side, coloured by class, each class named at its middle.

    python render_maps.py COLLECTION OUT.png MAP [MAP ...]
    python render_maps.py PicmapData_v3/gravityspy_mj6 maps.png umap3 umap3_supervised
    python render_maps.py PicmapData_v3/gravityspy_mj6 maps.png "umap3=Label-free: 78.0 %" "umap3_supervised=Taught the classes"

A map may be given as NAME=TITLE (the dataset's own title otherwise). Titles are written above each map, outside the
3-D axes, so they are never cut.
"""
import json
import os
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402
import numpy as np  # noqa: E402


def main():
    folder, out = sys.argv[1], sys.argv[2]
    names = [a.split("=", 1)[0] for a in sys.argv[3:]]
    titles = {a.split("=", 1)[0]: a.split("=", 1)[1] for a in sys.argv[3:] if "=" in a}
    d = json.load(open(os.path.join(folder, "dataset.json")))
    n = d["n"]
    field = {f["name"]: f for f in d["fields"]}["class"]
    cls = np.fromfile(os.path.join(folder, field["file"]), dtype="<i4", count=n)
    cats = [c.replace("_", " ") for c in field["categories"]]
    maps = {m["name"]: m for m in d["maps"]}
    cmap = plt.get_cmap("tab20")
    colours = [cmap(k % 20) if k < 20 else plt.get_cmap("Set1")(k - 20) for k in range(len(cats))]
    fig = plt.figure(figsize=(9 * len(names), 9), facecolor="#0b0d12")
    for i, name in enumerate(names):
        xyz = np.fromfile(os.path.join(folder, maps[name]["file"]), dtype="<f4").reshape(n, 3)
        ax = fig.add_subplot(1, len(names), i + 1, projection="3d", facecolor="#0b0d12")
        ax.scatter(xyz[:, 0], xyz[:, 1], xyz[:, 2], c=[colours[c] for c in cls], s=1.2, alpha=0.6, linewidths=0)
        for k, cat in enumerate(cats):
            p = np.median(xyz[cls == k], axis=0)
            ax.text(p[0], p[1], p[2], cat, color="white", fontsize=8, ha="center",
                    bbox=dict(facecolor=colours[k], alpha=0.75, edgecolor="none", pad=1.5))
        fig.text((i + 0.5) / len(names), 0.965, titles.get(name, maps[name]["title"]), color="white", fontsize=14,
                 ha="center", va="top", wrap=True)
        ax.set_axis_off()
        ax.view_init(elev=18, azim=-60)
    fig.subplots_adjust(left=0, right=1, bottom=0, top=0.9, wspace=0)
    fig.savefig(out, dpi=110, facecolor=fig.get_facecolor())
    print(out)


if __name__ == "__main__":
    main()
