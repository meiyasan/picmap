"""Candidate new classes among a collection of detections, against its reference collection (same 50 components).

The recipe:
  1. novelty   each detection's stored `distance_to_reference` (distance to its 10th nearest reference glitch over
               the reference's median; above NOVEL it is far from everything known).
  2. density   HDBSCAN (no labels) on a 10-D UMAP of the reference and the detections together: a cluster is at
               least MIN_SIZE points that stay together while their surroundings are emptier.
  3. candidate a cluster holding at least MIN_SIZE detections that the reference hardly reaches (few reference
               glitches in it) or whose detections are mostly novel.
  4. persistence  its detections counted in the first and the second half of the data's time: a real kind returns.
A person then looks at the candidates' pictures: nothing here names a class.

    python discover_candidates.py DATA_ROOT REFERENCE DETECTIONS [MIN_SIZE]
    python discover_candidates.py PicmapData_v3 gravityspy_mj6 student_t2_v2 30
"""
import json
import os
import sys
from collections import Counter

import numpy as np
import umap
from sklearn.cluster import HDBSCAN

NOVEL = 2.02            # the reference's 99th percentile of the same distance (the collection's own threshold)


def read(folder):
    d = json.load(open(os.path.join(folder, "dataset.json")))
    n = d["n"]
    fields = {f["name"]: f for f in d["fields"]}

    def num(name):
        return np.fromfile(os.path.join(folder, fields[name]["file"]), dtype="<f4", count=n)

    def cat(name):
        return np.fromfile(os.path.join(folder, fields[name]["file"]), dtype="<i4", count=n), fields[name]["categories"]

    pcs = np.fromfile(os.path.join(folder, "pcs.bytes"), dtype="<f4").reshape(n, -1)
    ids = json.load(open(os.path.join(folder, "ids.json")))
    return d, pcs, num, cat, ids


def main():
    root, ref_name, det_name = sys.argv[1:4]
    min_size = int(sys.argv[4]) if len(sys.argv) > 4 else 30
    _, rp, _, rcat, _ = read(os.path.join(root, ref_name))
    d, dp, num, cat, ids = read(os.path.join(root, det_name))
    ids = ids["ids"] if isinstance(ids, dict) else ids
    nr, nd = len(rp), len(dp)
    novelty = num("distance_to_reference")
    near, near_names = cat("nearest_reference_class")
    plane, plane_names = cat("best_plane")
    gps, f_peak, dur, S = num("gps"), num("f_peak"), num("duration"), num("S")
    rcls, rnames = rcat("class")
    print("%d detections, %d reference glitches; novel (distance > %.2f): %d (%.1f %%)"
          % (nd, nr, NOVEL, int((novelty > NOVEL).sum()), 100 * (novelty > NOVEL).mean()))

    x = np.vstack([rp, dp])
    y = umap.UMAP(n_components=10, n_neighbors=30, min_dist=0.0, random_state=1).fit_transform(x)
    lab = HDBSCAN(min_cluster_size=min_size, min_samples=10).fit_predict(y)
    rl, dl = lab[:nr], lab[nr:]
    print("HDBSCAN (min_cluster_size %d, min_samples 10) on a 10-D UMAP of both: %d clusters; detections left as noise: %d"
          % (min_size, lab.max() + 1, int((dl < 0).sum())))

    half = np.median(gps)
    rows = []
    for c in range(lab.max() + 1):
        sel = np.where(dl == c)[0]
        if len(sel) < min_size:
            continue
        n_ref = int((rl == c).sum())
        share_ref = n_ref / (n_ref + len(sel))
        novel = float((novelty[sel] > NOVEL).mean())
        if not (share_ref < 0.2 or novel > 0.5):
            continue
        top, cnt = Counter(near[sel]).most_common(1)[0]
        ref_top = Counter(rcls[rl == c]).most_common(1)[0] if n_ref else None
        rows.append(dict(cluster=c, detections=len(sel), reference=n_ref, novel=novel, novelty=float(np.median(novelty[sel])),
                         nearest="%s %.0f %%" % (near_names[top].replace("_", " "), 100 * cnt / len(sel)),
                         ref_class="%s %.0f %%" % (rnames[ref_top[0]].replace("_", " "), 100 * ref_top[1] / n_ref) if ref_top else "-",
                         first=int((gps[sel] <= half).sum()), second=int((gps[sel] > half).sum()),
                         f_peak=float(np.median(f_peak[sel])), duration=float(np.median(dur[sel])), S=float(np.median(S[sel])),
                         plane=plane_names[Counter(plane[sel]).most_common(1)[0][0]],
                         examples=[ids[i] for i in sel[np.argsort(-novelty[sel])[:5]]]))
    rows.sort(key=lambda r: (-r["novel"], r["reference"] / r["detections"]))
    print("\n%d candidates (at least %d detections; reference share under 20 %% or more than half novel):\n" % (len(rows), min_size))
    print("%4s %5s %5s %7s %8s  %-9s %7s %8s %6s %-7s %s" % ("id", "det.", "ref.", "novel", "novelty", "1st/2nd", "f_peak", "duration", "S", "plane", "nearest Gravity Spy class of its detections | of its reference glitches"))
    for r in rows:
        print("%4d %5d %5d %6.0f%% %8.2f  %4d/%-4d %6.0f %7.2fs %6.0f %-7s %s | %s"
              % (r["cluster"], r["detections"], r["reference"], 100 * r["novel"], r["novelty"], r["first"], r["second"],
                 r["f_peak"], r["duration"], r["S"], r["plane"], r["nearest"], r["ref_class"]))
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "candidates_%s.json" % det_name)
    json.dump(dict(min_size=min_size, novel_from=NOVEL, candidates=rows,
                   cluster_of=dict(zip(ids, [int(v) for v in dl]))), open(out, "w"), indent=1)
    print("\n" + out)


if __name__ == "__main__":
    main()
