# Protocol changes between the display and the producer

The Redis layout of `LIVE_PROMPT.md` (version 1), and what was added to it. Status as agreed with
weber in `FROM_WEBER_2026-10-18.md` (weber commits c7f5e2c, c726b2c): **done** = built and tested on
weber; **planned** = agreed, not built; *mock* = `Mock~/mock_server.py` does it, so the display side is
built and checked.

The system discovers classes: the map comes from a self-supervised encoder, clusters are found in it
by HDBSCAN and named afterwards. The display asks for no classifier output: what a glitch "is" is shown
as its 10 nearest known glitches' vote (from `neighbors`), with `novelty` saying when none is close.

## 1. Refit after enough new glitches: planned (*mock*)

Placing a glitch never refits the map. New glitches accumulate; a refit takes them in.

- `live:meta`: `refit_after` (e.g. 1024), `added_since_fit`.
- The display sends `XADD requests kind refit map_version <v> added <n>` once per version when the count
  is reached, or on the user's "Refit now". Weber's `glitch_live.py refit` (its own process) also refits
  by itself at `refit_after`. A refit takes minutes; the display keeps the old version meanwhile.
- Weber refits UMAP and HDBSCAN on the reference glitches plus the live ones kept, in the same 62-D space
  (encoder PCA 50 + 12 SSQ descriptors), then publishes, before the `map` event:
  - `map:<v>:reference`: float32 x, y, z per reference glitch, collection order;
  - `map:<v>:clusters`: int32 per reference glitch, its cluster in the new fit (-1 none);
  - `map:<v>:cluster_map`: hash, new cluster id -> the old id holding the majority (at least half) of
    its reference glitches, "" for a new cluster;
  - `map:<v>:live`: hash, trigger id -> float32 x, y, z, **then int32 its cluster in the new fit**
    (16 bytes). *Asked of weber on 2026-10-18*: cluster numbers change at every refit, so without the
    new number a live glitch keeps an old one that now means another cluster. The display reads 12
    bytes (place only) or 16 (place and cluster).
  - `cluster_names` rewritten for the new numbers, `names_version` bumped, a `names` event listing every
    id, then the `map` event.
- After a refit, local placement (Unity inference, not built) must average the neighbours' positions from
  `map:<v>:reference`, not from `maps/umap3.bytes`.
- A refit including proprietary live glitches makes the new positions depend on them: they stay in
  weber's Redis, never in an export.

## 2. Cluster names on the fly: done (*mock*)

- `cluster_names`: hash, cluster id -> name ("" unnamed), written by the producer only (150 clusters
  today: 133 named, 17 unnamed).
- `live:meta names_version`, and `events {kind: names, names_version, changed}`.
- A rename from the display: `XADD requests kind rename cluster <id> name <name>`; applied by
  `glitch_live.py requests` when the cluster exists and the name is printable, at most 40 characters
  ("" unnames it); refused otherwise, with no event. Renames are not labels and do not feed training.
- Names follow the cluster id, not the name (17 names are each shared by several clusters). Cluster ids
  are not stable across refits (item 1).
- The display: shows a rename at once, "waiting" until the `names` event, back to the producer's name
  after 8 s if refused; checks the 40 characters itself; after a refit, regroups first, then reads names.

## 3. `bands:<IFO>`: planned, defined by weber (*mock*)

One entry per second like `strain:<IFO>` (`t0`, `dt` 0.001, `n` 1000, `minmax` float32 (min, max) x 3
per ms, R, G, B = beta 3 / 30 / 300), with an index like the other streams. Each beta's **significant
part**: the inverse Morse CWT of its coefficients above the noise (S >= 6.9, p = 1e-3, soft weights), in
whitened-strain units, so near zero between glitches (the inverse of a whole plane would be the whole
strain, the same three times). Added once its cost is measured: the stream must stay under 1 s of
computing per second of data (0.68 s today).

## 4. Labels: declined for now

`live:meta labels = 0`, set explicitly; the producer reads no `labels` stream: the system discovers
classes. The display shows no label buttons unless `labels = 1` (mock: `--labels`).

## 5. Exact GPS reads: done (*mock*)

`index:strain:<IFO>`, `index:cwt:<IFO>` (and `index:bands:<IFO>` with item 3): sorted sets, score = GPS
of the entry's first second, member = its stream id, trimmed with the stream. The display:
`ZRANGEBYSCORE index:strain:H1 <t0> <t1>`, then `XRANGE <id> <id>` per entry; it falls back to estimating
from the wall-clock ids when there is no index. Triggers carry `gps`; an `index:triggers` can be added.

## 6. A trigger's `map_version`: done (*mock*)

Every `triggers` entry carries `map_version` (int, 1 today): the fit its `xyz` and `cluster` belong to.
On connecting after a refit, the display reads that version's `map:<v>:*` keys.

## 7. A saliency picture per trigger: later

The gradient of the distance to the 10 nearest reference glitches with respect to the 12-channel input.
The four views are centred on the glitch, not on the 1 s `cwt` tile, so its place on the tile grid is
approximate. After items 1 and 3.

## 8. The refit's progress: proposed (*mock*)

While the producer refits the map, it says how far it is, once or twice a second, on `events`:
`{kind: "refit", stage: "<what it does now>", progress: "<0..1>", map_version: <the version being made>}`
(e.g. stages "taking in N new glitches", "UMAP fit", "clustering (HDBSCAN)", "writing the new map").
The display shows it as a progress bar on the map and as one of the editor's background tasks. Without
these events it shows the refit as asked and under way, how far unknown, until the `map` event.

The display also reads every field of `stats` (`seconds`: the work on one second of data, for the
real-time factor; `triggers`: the producer's own count; `lag`), and on connecting reads the last 64
`events` for their `stats` only.

## 9. A manifest, a reference picture and the state vector: proposed (*mock*)

So that the display knows no stream by name, the producer describes its streams in one hash:
`HSET picmap:manifest <stream> <json>` for each.
- **Each stream's JSON:**
  - `kind`: series, tiles, reference, flags or events;
  - `group`: the detector;
  - `label`, `units`, `channels`;
  - `axis`: {label, units, scale, from, to};
  - for flags, `bits`: [{name, good}].
- **The field `_`:** `{noun: "glitch", nouns: "glitches", group: "detector", groups: "detectors"}`.

Two streams are new:
- **`qscan:<IFO>`** (`kind: reference`): per second, `t0`, `t1` and `png`. The Q-transform of that second,
  the ground truth to compare the CWT with.
  - **The whole band, from 1 Hz to fs/2 (Nyquist),** on the same log frequency axis as the CWT. A
    Q-transform library's default range usually stops well short of both ends, so set it explicitly
    (gwpy: `frange=(1, fs/2)`).
  - **The rows the CWT's,** so the two compare row for row: its `rows`, `f_lo` = 1 and `f_hi` = fs/2
    (live:meta `cwt`).
  - **Its manifest axis:** `{scale: "log", from: 1, to: fs/2, units: "Hz"}`. The display draws whatever
    band the axis gives; it no longer assumes 8192 Hz.
  - **Long enough data:** the tiles at 1 Hz span several seconds, so compute over a longer stretch
    (8–32 s, as gwpy pads) and cut out the second.
- **`state:<IFO>`** (`kind: flags`): per second, `t0`, `dt`, `n` and `bits` (one byte per sample). The state
  vector's bits that matter: for each, its name and whether set is good, in bit order.
  - **What the bits mean depends on the source,** so the display knows none of them.
  - A driver's sensor is just valid (1) or not (0).
  - A detector's state vector (gwpy `StateVector`) has data-available as its essential bit; what the
    others mean is the detector's physics.
  - With no bits declared, a sample is good when any bit is set: 0 reads "no data".
  - The mock declares "observing" (good) and "hardware injection" (bad), only as an example.

Today's streams stay as they are; the manifest only describes them. The mock and Picmap's built-in test
stream do all of this already.

## What the display reads

- `live:meta` once per connection and every ~10 s, at once after a `map` event;
- on connecting: `XREVRANGE` of `strain:<IFO>`, `bands:<IFO>` (the minutes kept), `cwt:<IFO>` (32),
  `triggers` (500); then one `XREAD BLOCK 1000` over every stream (socket timeout 15 s);
- `HGETALL cluster_names` on connecting and on `names`; `XADD requests kind rename ...`;
- `GET glitch:<id>:strip`, `GET glitch:<id>:view:<v>` when a trigger is looked at;
- `XADD requests kind view item <key> view <v>`, then `GET item:<key>:view:<v>` every 0.5 s for 10 s;
- `XADD requests kind refit ...`; on `map`: `GET map:<v>:reference`, `GET map:<v>:clusters`,
  `HGETALL map:<v>:live`;
- `ZRANGEBYSCORE index:<stream> ...` and `XRANGE <id> <id>` when browsing before the time kept;
- `events`: `map`, `names`, `coinc`, `stats` (lag, seconds, triggers), `state` (observing), `refit`
  (stage, progress); on connecting the last 64, for their `stats`.

Weber needs both services running for the display: `glitch_live.py run ...` per detector and
`glitch_live.py requests --keys ...` (views and renames).

## Additions of 2026-11-20 (the monitoring screen)

All optional: a producer that sends none of them is shown as before.

- **N channels.** `cwt:<IFO>`: the payload may hold any number of planes a pixel; the display takes
  planes = bytes / (rows x cols). `bands:<IFO>`: any number of channels; channels = floats / (2 x n). Three
  stays what it was. Names come from the manifest's `channels` of each stream; without them (or with a count
  that does not match) the display writes "channel 1", "channel 2"...
- **`kind` on a trigger.** Text: what the thing is when it is not the source's usual one ("gravitational
  wave"). Empty or absent: the usual one. The display counts detections per kind and knows none by name.
- **The `reference` stream is read back.** With the cursor in the past the display asks `index:<stream>` and
  `XRANGE` for each group's reference stream, as it does for strain, bands and cwt, for every detector.
- **No refit asked by the monitoring scene.** Its map is fitted once on the reference collection (`askRefit`
  off); a producer that refits by itself is still followed (`map` event).
- **A collection without clusters.** When the reference collection has no `cluster` value, its classes stand
  for them: `cluster` is the class's index and `cluster_names` names each.

The mock does all of this (`--channels`, `--wave-every`, `--dataset`, `--field`); Picmap's built-in test
stream does not yet.

## New families: named or dismissed (2026-11-24): planned (*mock*)

A suggested new class is a new family: a cluster a refit found among the live glitches (`cluster_map`
"" for it), with no name in `cluster_names`. Nothing new is needed to propose one; the display counts
them and offers to name or dismiss each.

- Finding them, on the producer (the recipe of `tools/map_separation/discover_candidates.py`): the live
  glitches no known cluster holds (novelty above the reference's 99th percentile, or no cluster), grouped
  by HDBSCAN (`min_cluster_size` about 10 to 30, `min_samples` 10) on the UMAP 10-D with the reference;
  a group the reference hardly reaches becomes a cluster with no name. Best kept only when it comes back
  in both halves of the time kept (a real kind returns). New glitches later placed in it carry its id.
- Naming: as any cluster, `XADD requests kind rename cluster <id> name <name>`.
- **Dismissing** (new): `XADD requests kind dismiss cluster <id>`, for an unnamed new family only. The
  producer puts its glitches back to no cluster (-1, also in `map:<v>:live` at the next refit), removes
  the id from `cluster_names`, remembers where it was so the next refits do not propose it again, bumps
  `names_version` and sends `events {kind: dismissed, cluster: <id>, names_version}`. The display has
  already done the same on its side; the event tells the other displays.
- "Refit now" is the existing `requests kind refit`.

The mock does it with `--new-kind P` (a share P of glitches of a kind the reference lacks, all in one
place of the map) and `--family-min` (8): a density grouping of the unclustered live glitches at each
refit, in the map's space; families numbered from 1000.

