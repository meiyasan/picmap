"""How well a map of a Picmap collection keeps its classes apart.

For each map (and the 50 principal components it is made from), every test glitch takes the majority class of its
k nearest train and val glitches in that map; the score is how often that is its own Gravity Spy class (overall and
per class), with the purity of its neighbourhood (the share of those k of its class). Test glitches never vote, so a
map fitted with the train and val labels is judged on glitches whose labels it did not see.

    python score_maps.py COLLECTION_FOLDER [extra_map.npy ...]
"""
import json
import os
import sys
from collections import Counter

import numpy as np
from sklearn.neighbors import NearestNeighbors

K = 10


def load(folder):
    d = json.load(open(os.path.join(folder, "dataset.json")))
    n = d["n"]
    fields = {f["name"]: f for f in d["fields"]}
    cls = np.fromfile(os.path.join(folder, fields["class"]["file"]), dtype="<i4", count=n)
    split = np.fromfile(os.path.join(folder, fields["split"]["file"]), dtype="<i4", count=n)
    names = fields["class"]["categories"]
    splits = fields["split"]["categories"]
    pcs = np.fromfile(os.path.join(folder, "pcs.bytes"), dtype="<f4").reshape(n, -1)
    maps = {}
    for m in d["maps"]:
        xyz = np.fromfile(os.path.join(folder, m["file"]), dtype="<f4").reshape(n, 3)
        maps[m["name"]] = xyz[:, : m["dims"]]
    return d, cls, split, names, splits, pcs, maps


def score(x, cls, test, known, names):
    nn = NearestNeighbors(n_neighbors=K).fit(x[known])
    _, idx = nn.kneighbors(x[test])
    votes = cls[known][idx]                      # (n_test, K)
    guess = np.array([Counter(v).most_common(1)[0][0] for v in votes])
    truth = cls[test]
    acc = float((guess == truth).mean())
    purity = float((votes == truth[:, None]).mean())
    per = {}
    for c in np.unique(truth):
        sel = truth == c
        per[names[c]] = (float((guess[sel] == c).mean()), int(sel.sum()))
    confused = Counter((names[t], names[g]) for t, g in zip(truth, guess) if t != g)
    return acc, purity, per, confused


def main():
    folder = sys.argv[1]
    d, cls, split, names, splits, pcs, maps = load(folder)
    test = split == splits.index("test")
    known = ~test
    rows = [("50 principal components", pcs)] + list(maps.items())
    for extra in sys.argv[2:]:
        rows.append((os.path.basename(extra)[:-4], np.load(extra)))
    results = {}
    for name, x in rows:
        acc, purity, per, confused = score(x, cls, test, known, names)
        results[name] = dict(accuracy=acc, purity=purity, per_class=per, confused=confused.most_common(8))
        print("%-28s kNN %5.1f %%   neighbourhood purity %5.1f %%" % (name, 100 * acc, 100 * purity))
    json.dump({k: dict(v, confused=[[a, b, n] for (a, b), n in v["confused"]]) for k, v in results.items()},
              open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "scores.json"), "w"), indent=1)


if __name__ == "__main__":
    main()
