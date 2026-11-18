#!/usr/bin/env python3
"""Real glitch strips for the mock: a few reference glitches of each cluster, their 128-pixel strips copied
from weber (public O1-O3 data: the same files the encoder was trained on). The mock then shows real
glitches in its wavelet pictures instead of drawn stand-ins.

    python3 fetch_strips.py                       # 3 per cluster, into <project>/MockData/strips_128
    python3 fetch_strips.py --per-cluster 6 --host fermi-weber

Needs ssh access to weber. Writes `index.json` (collection row -> strip file) beside the strips.
"""
import argparse
import collections
import csv
import io
import json
import os
import random
import struct
import subprocess
import sys
import tarfile

here = os.path.dirname(os.path.abspath(__file__))
project = os.path.normpath(os.path.join(here, "../../.."))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--data", default=os.path.join(project, "Assets/StreamingAssets/Picmap"), help="the Picmap data folder")
    ap.add_argument("--dataset", default="glitches_ssl")
    ap.add_argument("--out", default=os.path.join(project, "MockData/strips_128"))
    ap.add_argument("--per-cluster", type=int, default=3)
    ap.add_argument("--host", default="fermi-weber")
    ap.add_argument("--keys", default="/maxwell/data/gravwave/gsdb/ssl_v1/features/keys.csv", help="on weber: collection row -> strip")
    ap.add_argument("--slices", default="/maxwell/data/gravwave/gsdb/isolated_v13g/slices_128", help="on weber: the 128-pixel strips")
    args = ap.parse_args()

    folder = os.path.join(args.data, args.dataset)
    d = json.load(open(os.path.join(folder, "dataset.json")))
    fields = {f["name"]: f for f in d["fields"]}
    raw = open(os.path.join(folder, fields["cluster"]["file"]), "rb").read()
    codes = struct.unpack("<%di" % (len(raw) // 4), raw)
    by = collections.defaultdict(list)
    for i, c in enumerate(codes):
        by[c].append(i)
    rnd = random.Random(1)
    rows = sorted(i for c, items in by.items() for i in rnd.sample(items, min(args.per_cluster, len(items))))
    print("%d clusters, %d glitches to fetch" % (len(by), len(rows)), flush=True)

    keys = subprocess.run(["ssh", args.host, "cat", args.keys], capture_output=True, check=True).stdout.decode()
    table = list(csv.DictReader(io.StringIO(keys)))
    ids = json.load(open(os.path.join(folder, "ids.json")))
    if len(table) != len(ids) or any(r["key"] != k for r, k in zip(table, ids)):
        sys.exit("keys.csv is not in the collection's order: not fetched")
    paths = {i: "%s/%s" % (table[i]["split"], table[i]["file"]) for i in rows}
    tar = subprocess.run(["ssh", args.host, "cd %s && tar -cf - %s" % (args.slices, " ".join(sorted(set(paths.values()))))],
                         capture_output=True, check=True).stdout
    os.makedirs(args.out, exist_ok=True)
    with tarfile.open(fileobj=io.BytesIO(tar)) as t:
        t.extractall(args.out)
    index = {str(i): p for i, p in paths.items() if os.path.exists(os.path.join(args.out, p))}
    json.dump(dict(dataset=args.dataset, strips=index), open(os.path.join(args.out, "index.json"), "w"), indent=0)
    print("%d strips in %s" % (len(index), args.out), flush=True)


if __name__ == "__main__":
    main()
