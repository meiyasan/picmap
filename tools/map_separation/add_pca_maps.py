"""Adds the feature space itself to collections as maps: `pca2` and `pca3`, the first two and three of the stored
principal components (pcs.bytes), as they are. With them the viewer lists the mapping "PCA", and its x, y and z can
be put on any of the collection's components. The first dataset.json is kept as dataset.json.bak (once).

    python add_pca_maps.py DATA_ROOT COLLECTION [COLLECTION ...]
    python add_pca_maps.py PicmapData_v3 gravityspy_mj6 student_t2_v2
"""
import json
import os
import shutil
import sys

import numpy as np


def main():
    root = sys.argv[1]
    for name in sys.argv[2:]:
        folder = os.path.join(root, name)
        path = os.path.join(folder, "dataset.json")
        d = json.load(open(path))
        n = d["n"]
        pcs = np.fromfile(os.path.join(folder, "pcs.bytes"), dtype="<f4").reshape(n, -1)
        if not os.path.exists(path + ".bak"):
            shutil.copyfile(path, path + ".bak")
        d["maps"] = [m for m in d["maps"] if m["name"] not in ("pca2", "pca3")]
        for dims in (2, 3):
            xyz = np.zeros((n, 3), dtype="<f4")
            xyz[:, :dims] = pcs[:, :dims]
            xyz.tofile(os.path.join(folder, "maps", "pca%d.bytes" % dims))
            var = d.get("pc_variance") or []
            held = " (%.0f %% of the variance)" % (100 * sum(var[:dims])) if len(var) >= dims else ""
            d["maps"].append(dict(name="pca%d" % dims, title="PCA", method="pca", dims=dims,
                                  settings="the encoder's features, first %s principal components%s; no fit, no labels"
                                           % ("two" if dims == 2 else "three", held),
                                  group="", file="maps/pca%d.bytes" % dims, quality=-1.0))
        json.dump(d, open(path, "w"), indent=1, ensure_ascii=False)
        print("%s: pca2, pca3 written (%d items, %d components)" % (name, n, pcs.shape[1]))


if __name__ == "__main__":
    main()
