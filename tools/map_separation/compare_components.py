"""How many principal components a map should be made from: the first 10, 20, 30, 40 and 50 of a collection's
stored components, each scored as score_maps.py does (every test glitch takes the majority class of its 10 nearest
train and val glitches), and the label-free 3-D UMAP (n_neighbors 30, min_dist 0.15, as `umap3`) fitted on 30 and on
50 of them, scored the same way. Principal components are nested: the first 30 of a 50-component PCA are what a
30-component PCA keeps, so one stored PCA answers both.

    python compare_components.py COLLECTION_FOLDER [--no-umap]
    python compare_components.py PicmapData_v3/gravityspy_mj6
"""
import sys
import time

import numpy as np

from score_maps import load, score

UMAP = dict(n_components=3, n_neighbors=30, min_dist=0.15, random_state=1)


def main():
    folder = sys.argv[1]
    d, cls, split, names, splits, pcs, maps = load(folder)
    test = split == splits.index("test")
    known = ~test
    var = d.get("pc_variance") or []
    print("%d items, %d components stored" % (len(pcs), pcs.shape[1]))
    for k in (10, 20, 30, 40, 50):
        if k > pcs.shape[1]:
            break
        acc, purity, _, _ = score(pcs[:, :k], cls, test, known, names)
        held = " (%.0f %% of the variance)" % (100 * sum(var[:k])) if len(var) >= k else ""
        print("first %2d components%-26s kNN %5.1f %%   purity %5.1f %%" % (k, held, 100 * acc, 100 * purity), flush=True)
    if "--no-umap" in sys.argv:
        return
    import umap
    for k in (30, 50):
        if k > pcs.shape[1]:
            break
        t0 = time.time()
        y = umap.UMAP(**UMAP).fit_transform(pcs[:, :k])
        acc, purity, _, _ = score(y, cls, test, known, names)
        print("UMAP 3-D on %2d components                kNN %5.1f %%   purity %5.1f %%   (%.0f s)"
              % (k, 100 * acc, 100 * purity, time.time() - t0), flush=True)


if __name__ == "__main__":
    main()
