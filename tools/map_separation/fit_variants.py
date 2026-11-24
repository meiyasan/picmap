"""3-D UMAP variants of a Picmap collection's 50 principal components, each saved as <name>.npy for score_maps.py.

Unsupervised ones (no labels) with other neighbourhoods, spreads, metrics and fewer components; semi-supervised
ones that learn from the train and val labels only (the test glitches' labels are hidden, -1), so their score on
the test glitches is fair. Every one keeps UMAP's fitted transform, so detections can still be placed on it.

    python fit_variants.py COLLECTION_FOLDER OUT_FOLDER [name ...]
"""
import os
import sys
import time

import numpy as np
import umap

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from score_maps import load  # noqa: E402

VARIANTS = {
    # the default map, fitted again here (n_neighbors 30, min_dist 0.15): the reference for the others
    "u_nn30_md015": dict(n_neighbors=30, min_dist=0.15),
    "u_nn15_md0": dict(n_neighbors=15, min_dist=0.0),
    "u_nn30_md0": dict(n_neighbors=30, min_dist=0.0),
    "u_nn60_md005": dict(n_neighbors=60, min_dist=0.05),
    "u_nn30_md0_cos": dict(n_neighbors=30, min_dist=0.0, metric="cosine"),
    "u_nn30_md0_pc20": dict(n_neighbors=30, min_dist=0.0, pcs=20),
    "u_nn30_md0_white": dict(n_neighbors=30, min_dist=0.0, white=True),
    "s_nn30_md01_w03": dict(n_neighbors=30, min_dist=0.1, target_weight=0.3),
    "s_nn30_md01_w05": dict(n_neighbors=30, min_dist=0.1, target_weight=0.5),
    "s_nn30_md01_w08": dict(n_neighbors=30, min_dist=0.1, target_weight=0.8),
}


def main():
    folder, out = sys.argv[1], sys.argv[2]
    names = sys.argv[3:] or list(VARIANTS)
    os.makedirs(out, exist_ok=True)
    d, cls, split, cnames, splits, pcs, maps = load(folder)
    test = split == splits.index("test")
    for name in names:
        v = dict(VARIANTS[name])
        x = pcs[:, : v.pop("pcs", pcs.shape[1])]
        if v.pop("white", False):
            x = x / x.std(axis=0)
        w = v.pop("target_weight", None)
        t0 = time.time()
        m = umap.UMAP(n_components=3, random_state=1, **v)
        if w is None:
            y = m.fit_transform(x)
        else:
            target = cls.copy()
            target[test] = -1                     # hidden: the test glitches are judged, not taught
            m.target_weight = w
            y = m.fit_transform(x, y=target)
        np.save(os.path.join(out, name + ".npy"), y.astype(np.float32))
        print("%-20s %5.0f s" % (name, time.time() - t0), flush=True)


if __name__ == "__main__":
    main()
