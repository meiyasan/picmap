"""Would a class nobody has named yet still show as a cluster of its own on a map taught the other classes?

For each held-out class: a 3-D UMAP is fitted with every label but that class's (its items given -1, unlabelled, as
detections of an unknown kind would be). Then, for the held-out class's items:
  together   the share of their 10 nearest neighbours on the map that are also of that class (1: a cluster of its own)
  swallowed  the share of them whose neighbourhood is mostly one single other class (absorbed by a known island)
The same two numbers on the label-free map (no labels at all) are the reference: what discovery has today.

    python holdout_discovery.py COLLECTION [CLASS ...]
"""
import os
import sys
import time
from collections import Counter

import numpy as np
import umap
from sklearn.neighbors import NearestNeighbors

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from score_maps import load  # noqa: E402

K = 10
DEFAULT = ["Whistle", "Koi_Fish", "Scattered_Light", "Tomte", "1080_Line", "Helix"]


def held(y, cls, c):
    sel = np.where(cls == c)[0]
    nn = NearestNeighbors(n_neighbors=K + 1).fit(y)
    _, idx = nn.kneighbors(y[sel])
    votes = cls[idx[:, 1:]]
    together = float((votes == c).mean())
    swallowed = 0
    for v in votes:
        top, n = Counter(v).most_common(1)[0]
        if top != c and n > K // 2:
            swallowed += 1
    return together, swallowed / len(sel), len(sel)


def main():
    folder = sys.argv[1]
    d, cls, split, names, splits, pcs, maps = load(folder)
    wanted = sys.argv[2:] or DEFAULT
    free = maps["umap3"]
    print("%-18s %5s   %-24s %-24s" % ("held-out class", "n", "label-free map", "taught the other classes"))
    print("%-18s %5s   %-24s %-24s" % ("", "", "together / swallowed", "together / swallowed"))
    for name in wanted:
        c = names.index(name)
        target = cls.copy()
        target[cls == c] = -1
        t0 = time.time()
        y = umap.UMAP(n_components=3, n_neighbors=30, min_dist=0.15, target_weight=0.5, random_state=1).fit_transform(pcs, y=target)
        a = held(free, cls, c)
        b = held(y, cls, c)
        print("%-18s %5d   %5.0f %% / %3.0f %%            %5.0f %% / %3.0f %%      (%.0f s)"
              % (name.replace("_", " "), a[2], 100 * a[0], 100 * a[1], 100 * b[0], 100 * b[1], time.time() - t0), flush=True)


if __name__ == "__main__":
    main()
