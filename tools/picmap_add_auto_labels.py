#!/usr/bin/env python3
"""Adds the automatic labels of tools/auto_label.py to a Picmap collection, so the viewer shows
what its figures show: every item coloured by its automatic label, by how that label was
obtained, by its cluster, on the very UMAP layouts of the figures.

    python3 tools/picmap_add_auto_labels.py \
        --run labels_auto --collection Assets/StreamingAssets/Picmap/glitches

--run is a folder holding the run's results (arrays.npz, umap.npz, report.json; in it or in its
results/ sub-folder), the built collection (picmap_glitches/items.json), the proposals
(labels_gs2/proposals_*.jsonl) and the code (code/modules/signal/gravityspy/taxonomy.py).

It writes, in the collection, and nothing else:
    fields/auto_label.bytes   int32   the class (taxonomy.CLASSES order), -1: none
    fields/how.bytes          int32   seed, propagated, rule, era, suspect; -1: none
    fields/cluster.bytes      int32   the HDBSCAN cluster of the label-free space, -1: none
    fields/unexplained.bytes  int32   0: in a cluster with almost no seed (the figure's third panel), -1: not
    fields/confidence.bytes   float32 the label's confidence (0 where there is none)
    fields/gps_day.bytes      float32 the glitch's time, in days since the earliest one (from the proposals)
    maps/auto_umap2.bytes     float32 n x 3   the figure "classifier features"
    maps/auto_free2.bytes     float32 n x 3   the figure "label-free features"
and lists them in dataset.json (replacing entries of the same name), with the first map and
the automatic label as what the collection opens on. Running it twice changes nothing more.

For the exporter (tools/picmap_glitches.py) to do this itself, auto_label.py only needs to save
`kinds` in arrays.npz; here it is worked out again from the same rules and checked against
report.json. Needs numpy only.
"""
import argparse
import glob
import importlib.util
import json
import os
import sys

import numpy as np

KINDS = ["seed", "propagated", "rule", "era", "suspect"]


def find(run, name):
    for p in (os.path.join(run, name), os.path.join(run, "results", name)):
        if os.path.exists(p):
            return p
    sys.exit(f"{name} not found in {run} or {run}/results")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--run", required=True)
    ap.add_argument("--collection", required=True)
    ap.add_argument("--seed-p", type=float, default=None, help="default: the run's own setting")
    args = ap.parse_args()

    arrays, layouts = np.load(find(args.run, "arrays.npz")), np.load(find(args.run, "umap.npz"))
    report = json.load(open(find(args.run, "report.json")))
    items = json.load(open(os.path.join(args.run, "picmap_glitches", "items.json")))
    spec = importlib.util.spec_from_file_location("taxonomy", os.path.join(args.run, "code", "modules", "signal", "gravityspy", "taxonomy.py"))
    tax = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tax)
    classes = list(tax.CLASSES)

    ds_path = os.path.join(args.collection, "dataset.json")
    ds = json.load(open(ds_path))
    n = ds["n"]
    ids = json.load(open(os.path.join(args.collection, "ids.json")))
    if items["ids"] != ids or len(arrays["y"]) != n:
        sys.exit("the run and the collection do not list the same items in the same order")

    y, how, conf, cluster, suspect, first = (arrays[k] for k in ("y", "how", "conf", "cluster", "suspect", "first"))
    F, aux = items["fields"], items["aux"]

    # how each label was obtained, as auto_label.py names it
    seed_p = args.seed_p if args.seed_p is not None else report["settings"]["seed_p"]
    gps = {}
    for f in sorted(glob.glob(os.path.join(args.run, "labels_gs2", "proposals_*.jsonl"))):
        for line in open(f):
            q = json.loads(line)
            gps[q["key"]] = q["gps"]
    ruled = np.array([tax.rule(F["f_low"][i], F["f_high"][i], F["duration"][i], aux[i]["ifo"], gps.get(ids[i])) is not None for i in range(n)])
    seed = first & (np.array(F["agree"]) == "same") & (np.array(F["p"]) >= seed_p)
    era = seed & ~ruled & ~np.array([tax.era_ok(F["suggested"][i], aux[i]["ifo"], aux[i]["run"]) for i in range(n)])
    kind = np.where(era, "era", np.where(suspect, "suspect", np.where(how == 0, "seed", np.where(how == 99, "rule", np.where(how > 0, "propagated", "none")))))
    counts = {k: int((kind == k).sum()) for k in KINDS + ["none"]}
    if counts != {k: int(report["kinds"].get(k, 0)) for k in counts}:
        sys.exit(f"the kinds worked out here {counts} are not the run's {report['kinds']}")

    low = {c["cluster"] for c in report["clusters"] if c["labelled"] < 0.2 * c["n"]}
    fields = [
        ("auto_label", "category", classes, y.astype("<i4")),
        ("how", "category", KINDS, np.array([KINDS.index(k) if k in KINDS else -1 for k in kind], "<i4")),
        ("cluster", "category", [f"cluster {c}" for c in range(int(cluster.max()) + 1)], cluster.astype("<i4")),
        ("unexplained", "category", ["cluster with almost no seed"], np.where(np.isin(cluster, list(low)), 0, -1).astype("<i4")),
        ("confidence", "number", [], conf.astype("<f4")),
    ]
    t = np.array([gps.get(i, np.nan) for i in ids], np.float64)
    if np.isfinite(t).all():
        fields.append(("gps_day", "number", [], ((t - t.min()) / 86400.0).astype("<f4")))
    else:
        print(f"no time for {int((~np.isfinite(t)).sum())} items: gps_day not written")
    os.makedirs(os.path.join(args.collection, "fields"), exist_ok=True)
    for name, kind_of, cats, values in fields:
        values.tofile(os.path.join(args.collection, "fields", name + ".bytes"))
        entry = dict(name=name, type=kind_of, log=False, categories=cats, file=f"fields/{name}.bytes",
                     min=float(values.min()) if kind_of == "number" else 0.0, max=float(values.max()) if kind_of == "number" else 0.0)
        # what the viewer calls it and says of it, kept from the entry it replaces
        for old in ds["fields"]:
            if old["name"] == name:
                for key in ("title", "about"):
                    if key in old:
                        entry[key] = old[key]
        ds["fields"] = [f for f in ds["fields"] if f["name"] != name] + [entry]

    maps = [("auto_umap2", "classifier", "classifier features, as in the automatic-label figure"),
            ("auto_free2", "free", "label-free features, as in the automatic-label figure")]
    for name, key, settings in maps:
        p = layouts[key].astype(np.float64)
        p -= p.mean(0)
        p /= np.abs(p).max()                               # as the stored maps: centred, the furthest item at 1
        np.c_[p, np.zeros(n)].astype("<f4").tofile(os.path.join(args.collection, "maps", name + ".bytes"))
        entry = dict(name=name, title="UMAP", method="umap", dims=2, settings=settings, group="settings", file=f"maps/{name}.bytes", quality=-1.0)
        ds["maps"] = [m for m in ds["maps"] if m["name"] != name] + [entry]
    ds["default_map"], ds["default_color"] = "auto_umap2", "auto_label"
    json.dump(ds, open(ds_path, "w"), indent=1)
    print(f"{args.collection}: {int((y >= 0).sum())} of {n} labelled; {counts}; {len(low)} clusters with almost no seed; "
          f"{len(fields)} fields and {len(maps)} maps written")


if __name__ == "__main__":
    main()
