"""A 3-D supervised UMAP of a reference collection (its class labels, all of them), added to it and to the
collections that share its frame as the map `umap3_supervised`, in the 'settings' group.

Fitted as `umap2_supervised` (n_neighbors 30, min_dist 0.15, target = the class, target_weight 0.5) on the
reference's 50 principal components; the other collections' items are placed with the fitted transform. The
layout is centred on the reference's box and scaled to the size of its `umap3`. Each dataset.json is kept as
dataset.json.bak before it is changed; run again, the map is fitted and written anew.

    python fit_supervised3.py [--hide-test] DATA_ROOT REFERENCE [OTHER ...]
    python fit_supervised3.py --hide-test PicmapData_v3 gravityspy_mj6 student_t2_v2

--hide-test: the test split's labels are hidden (given as -1, unlabelled, to UMAP), so the map is taught only the
train and val labels and can be scored honestly on the test glitches (score_maps.py). Without it every label is used
and the test score is inflated (94.6 % on gravityspy_mj6, against about 80 % hidden).
"""
import json
import os
import shutil
import sys
import time

import numpy as np
import umap

NAME = "umap3_supervised"
SETTINGS = dict(n_neighbors=30, min_dist=0.15, target_weight=0.5)


def pcs_of(folder, d):
    return np.fromfile(os.path.join(folder, "pcs.bytes"), dtype="<f4").reshape(d["n"], -1)


def add_map(folder, d, xyz, settings):
    os.makedirs(os.path.join(folder, "maps"), exist_ok=True)
    xyz.astype("<f4").tofile(os.path.join(folder, "maps", NAME + ".bytes"))
    shutil.copyfile(os.path.join(folder, "dataset.json"), os.path.join(folder, "dataset.json.bak"))
    d["maps"] = [m for m in d["maps"] if m["name"] != NAME]
    d["maps"].append(dict(name=NAME, title="UMAP 3-D supervised (uses the Gravity Spy class)", method="umap", dims=3,
                          settings=settings, group="settings", file="maps/%s.bytes" % NAME, quality=-1.0))
    json.dump(d, open(os.path.join(folder, "dataset.json"), "w"), indent=1, ensure_ascii=False)


def main():
    args = sys.argv[1:]
    hide = "--hide-test" in args
    args = [a for a in args if a != "--hide-test"]
    root, ref = args[0], args[1]
    others = args[2:]
    rf = os.path.join(root, ref)
    d = json.load(open(os.path.join(rf, "dataset.json")))
    field = {f["name"]: f for f in d["fields"]}["class"]
    cls = np.fromfile(os.path.join(rf, field["file"]), dtype="<i4", count=d["n"])
    taught = cls.copy()
    if hide:
        fields = {f["name"]: f for f in d["fields"]}
        split = np.fromfile(os.path.join(rf, fields["split"]["file"]), dtype="<i4", count=d["n"])
        taught[split == fields["split"]["categories"].index("test")] = -1
    x = pcs_of(rf, d)
    t0 = time.time()
    m = umap.UMAP(n_components=3, n_neighbors=SETTINGS["n_neighbors"], min_dist=SETTINGS["min_dist"],
                  target_weight=SETTINGS["target_weight"], random_state=1)
    y = m.fit_transform(x, y=taught)
    print("fitted on %d items in %.0f s" % (len(x), time.time() - t0), flush=True)
    # the frame: centred on the reference's box, as large as its umap3
    u3 = np.fromfile(os.path.join(rf, "maps", "umap3.bytes"), dtype="<f4").reshape(-1, 3)
    lo, hi = y.min(axis=0), y.max(axis=0)
    centre = (lo + hi) / 2
    scale = (u3.max(axis=0) - u3.min(axis=0)).max() / (hi - lo).max()
    frame = lambda p: (p - centre) * scale
    used = ("the train and val labels, %d; the test labels hidden" % int((taught >= 0).sum())) if hide else "all %d labels" % len(x)
    settings = ("n_neighbors 30, min_dist 0.15, target = Gravity Spy class (%s), target_weight 0.5; "
                "detections placed with the fitted transform. Uses labels.; same frame in both collections" % used)
    add_map(rf, d, frame(y), settings)
    print("%s: %s written" % (ref, NAME), flush=True)
    for other in others:
        of = os.path.join(root, other)
        od = json.load(open(os.path.join(of, "dataset.json")))
        placed = m.transform(pcs_of(of, od))
        add_map(of, od, frame(placed), settings)
        print("%s: %d items placed, %s written" % (other, od["n"], NAME), flush=True)


if __name__ == "__main__":
    main()
