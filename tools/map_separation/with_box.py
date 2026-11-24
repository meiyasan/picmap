"""Do the outline box's numbers (f_lo, f_hi, f_peak, duration, S; logs, standardised) help the 50 principal
components keep the classes apart? kNN on the test glitches, as score_maps.py, for the components alone, the box
alone, and the two together at several weights of the box."""
import json
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from score_maps import load, score  # noqa: E402

BOX = ["f_lo", "f_hi", "f_peak", "duration", "S"]


def box(folder, d):
    fields = {f["name"]: f for f in d["fields"]}
    cols = []
    for name in BOX:
        v = np.fromfile(os.path.join(folder, fields[name]["file"]), dtype="<f4", count=d["n"]).astype(np.float64)
        v = np.log10(np.clip(v, 1e-4, None))
        cols.append((v - v.mean()) / v.std())
    return np.stack(cols, axis=1)


def main():
    folder = sys.argv[1]
    d, cls, split, names, splits, pcs, maps = load(folder)
    test = split == splits.index("test")
    b = box(folder, d)
    scale = np.sqrt((pcs ** 2).sum(axis=1).mean() / len(BOX))      # one box column as large as an average component
    rows = [("components", pcs), ("box alone", b)]
    for w in (0.5, 1, 2, 4):
        rows.append(("components + box x%g" % w, np.hstack([pcs, w * scale / np.sqrt(pcs.shape[1]) * b * np.sqrt(len(BOX))])))
    for name, x in rows:
        acc, purity, per, confused = score(x.astype(np.float32), cls, test, ~test, names)
        worst = sorted(per.items(), key=lambda kv: kv[1][0])[:4]
        print("%-26s kNN %5.1f %%  purity %5.1f %%   worst: %s" % (name, 100 * acc, 100 * purity,
              ", ".join("%s %.0f%%" % (k.replace("_", " "), 100 * a) for k, (a, n) in worst)))
    np.save(os.path.join(os.path.dirname(os.path.abspath(__file__)), "box.npy"), b.astype(np.float32))


if __name__ == "__main__":
    main()
