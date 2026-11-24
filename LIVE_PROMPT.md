# Prompt: Picmap Live, a live glitch display in Unity (to give to the coding agent on the laptop)

Paste everything below the line into the session opened in the Picmap Unity
project (the project formerly called Nodelink).

---

You already built Picmap (`Packages/com.meiyasan.picmap/`): it loads collections
and draws their UMAP / PCA / t-SNE maps. Use it as it is. This is the next
piece: **Picmap Live**, a display of gravitational-wave detector data as it
arrives. It shows the strain of each detector, its wavelet picture, and the
glitches found in it, added one by one to the Picmap map of about 40,000
known glitches.

All computing happens on another machine (weber): reading the detectors,
whitening, wavelet transforms, triggering, outlining, the self-supervised
encoder, placement on the map, clustering. It publishes the results on
**Redis Streams**. Unity reads them and displays them. Unity does no signal
processing, no training, and sends no labels: the system learns without
labels.

## The whole system (only the Unity part is yours)

```
H1  L1  V1  K1   (one reader per detector, in parallel; or GWF files / a directory when not streaming)
  -> weber, Python + GPU (written there, not by you):
     whiten (PSD from the past minutes, inverse spectrum truncation)
     -> trigger on excess power (calibrated wavelet significance S >= 20)
     -> outline (class-agnostic segmenter) -> isolate each glitch
     -> 12-channel picture: Morse CWT beta 3 / 30 / 300 (R / G / B) x fixed windows 0.5 / 1 / 2 / 4 s
     -> self-supervised encoder (512 numbers) -> PCA 50 -> map position, cluster, novelty
     -> coincidences between detectors
  -> Redis on weber (port 6391, localhost only) --SSH tunnel--> the laptop
  -> Unity: Picmap Live (you)
```

The weber side exists now (`tools/glitch_live.py`, replaying public data), but **build against a mock
producer first** (below), so the display can be developed without the tunnel.
If the data layout needs a change, write it down precisely in
`Packages/com.meiyasan.picmap.live/PROTOCOL_CHANGES.md` rather than working around it.

## Package layout

- `com.meiyasan.picmap` (yours, for sale) stays server-free and data-agnostic. Add only two generic
  hooks, if it does not already have them:
  - **appending items at run time**: position, field values, an optional thumbnail; appended items
    carry a "live" flag and an age (for colour and fading); the point buffer grows;
  - **an optional full-resolution picture source** per item (an interface: given an item id and a
    view name, return a texture asynchronously). Without one, everything works as before.
- `com.meiyasan.picmap.live` (new, depends on the viewer): the Redis client, the 2 x 2 layout, the panels.
  **Redis client**: write a small RESP2 client over `System.Net.Sockets.TcpClient` (it needs only
  `XREAD BLOCK`, `XRANGE`, `XREVRANGE`, `HGETALL`, `GET`, `XADD`): no dependency, no licence
  question, works under Mono and IL2CPP. Use StackExchange.Redis (MIT) only if it runs cleanly in
  this Unity version.

## Redis layout (version 1)

All binary fields are raw bytes in the stream entry, little-endian. Stream ids are Redis's own.

| key | type | content |
|---|---|---|
| `live:meta` | hash | `version` 1, `mode` (`replay` / `live` / `files`), `proprietary` (0/1), `ifos` (JSON list), `cwt` (JSON: `rows` 256, `cols_per_s` 128, `f_lo` 1, `f_hi` 8192, `betas` [3,30,300], `s_floor` 3, `s_sat` 100000), `reference` (JSON: `collection`, `map`, `map_version`) |
| `strain:<IFO>` | stream, last ~10 min | one entry per second: `t0` (GPS), `dt` (0.001), `n` (1000), `minmax` (float32 pairs min, max per `dt`; whitened strain, noise has unit variance) |
| `cwt:<IFO>` | stream, last ~10 min | one entry per second: `t0`, `t1`, `rows`, `cols`, `rgb` (uint8 RGB, row-major, row 0 = highest frequency, log frequency axis 1 Hz -> 8192 Hz) |
| `triggers` | stream, last ~100k | one entry per glitch: `id`, `ifo`, `gps` (peak), `t0`, `t1`, `f_lo`, `f_hi`, `S`, `conf`, `cluster` (int, -1 = none), `name` (the cluster's display name, may be empty), `novelty` (distance to the 10th nearest reference glitch over the reference median: ~1 ordinary, >> 1 unlike anything known), `xyz` (float32 x3, in the frame of the reference map file `maps/umap3.bytes`), `pcs` (float32 x50), `neighbors` (JSON list of reference item ids), `coinc` (JSON list of earlier trigger ids in other detectors within 30 ms), `ssq` (JSON list: the SSQ descriptors, when the map uses them), `strip_url` / `views_url` (the key names below) |
| `glitch:<id>:strip` | string, expires after 1 day | PNG 512 x 128: the four views side by side, shortest first |
| `glitch:<id>:view:<0.5,1,2,4>` | string, expires after 1 day | PNG 512 x 512, full resolution |
| `requests` | stream | the only thing Unity writes: `{kind: "view", item: <reference item id>, view: <0.5,1,2,4>}`; weber answers by setting `item:<id>:view:<v>` (expires after 1 hour); poll with `GET` for a few seconds |
| `events` | stream | `{kind: "map", map_version}` when the reference map was refitted: reload the collection, re-place live points from `triggers`, animate the change; `{kind: "coinc", ids}` (JSON list) when a trigger matches earlier ones in other detectors -- draw the link on both sides; `{kind: "stats", ifo, gps, seconds, triggers, lag}` once per detector per second |

Pixel encoding of `rgb` and the PNGs: a value v means significance S = s_floor · (s_sat / s_floor)^(v / 255),
S = -ln p against Gaussian noise; R = beta 3 (short, sharp), G = beta 30, B = beta 300 (long, narrow in
frequency). The CWT panel shows exactly this; there is no other transform to display.

When Redis is not running (or no connection), read the archive the producer also writes, one folder per
detector: `<IFO>/triggers.jsonl` (same fields; arrays as JSON lists), `<IFO>/png/<id>_strip.png`,
`<IFO>/png/<id>_view_<v>.png`; then only the selected-glitch views are shown (no live strain).

## Screen layout (one scene)

```
+---------------------------------------------------------------+
|  strain: one scrolling trace per detector (H1, L1, V1, K1)    |
|  trigger marks; coincident triggers joined across traces      |
+-------------------------------+-------------------------------+
|  wavelet picture (CWT)        |  Picmap map, 3-D              |
|  live: scrolling, last 32 s   |  ~40k reference glitches +    |
|  selected: its 4 fixed views  |  live points as they arrive   |
|  R / G / B on/off + gains     |                               |
+-------------------------------+-------------------------------+
```

- **Strain**: min/max envelopes; detector on/off; time zoom; pause / follow; marks coloured like
  the map; coincidences drawn as a line between detectors.
- **Wavelet picture**: each of R, G, B on/off with its own gain (to see one beta alone). Live mode
  scrolls the `cwt:<IFO>` tiles. Selected mode shows the glitch's four fixed windows (0.5 / 1 / 2 /
  4 s, always the full band), side by side or one at a time. Axes are fixed: never stretch a
  picture to fit a glitch.
- **Map**: Picmap on the reference collection; live points appended at `xyz`, bright when new and
  fading into ordinary points with age (the map accumulates); colour by cluster, novelty, detector,
  age, coincidence. High novelty stands out: these are the candidate new glitch families.
- **Selection** anywhere selects everywhere: mark, views, point, and a detail overlay (the four
  full-resolution views, the numbers, the nearest known glitches as thumbnails). Reference items
  selected on the map get their full-resolution views through `requests`.
- No label buttons: the user does not label. A cluster's `name` is shown when weber provides one.

## The mock producer (write it first)

`Packages/com.meiyasan.picmap.live/Mock~/mock_producer.py` (Python 3 + `redis` package, against a local
`redis-server`, e.g. from Homebrew): fills every key above at real rates for two to four detectors:
Gaussian envelopes, noise tiles (values mostly below 20) with occasional synthetic glitches (a
bright vertical streak, a low horizontal arch), a trigger every few seconds at `xyz` near random
items of the loaded reference collection, sometimes coincident in two detectors, placeholder PNGs,
answers to `requests`, a `map` event now and then. Develop and verify every panel against it.

## Inference inside Unity (optional; the model is ready)

The collection folder `glitches_ssl` carries the encoder and what placing a glitch needs (read
`encoder.json` first):
- `encoder.onnx`: input `views` float [N, 12, 128, 128] in [0, 1] = a strip PNG (128 x 512) cut into its
  four 128 x 128 squares (0.5, 1, 2, 4 s), each its R, G, B, pixel / 255, view-major; outputs `features`
  [N, 512] and `pcs` [N, 50] (scaler and PCA built in). Checked against PyTorch: 4e-7 relative.
- `features_pcs50.bytes`: float32 [n, 50], every reference glitch's `pcs`, in the collection's order.
- Placement: the 10 reference glitches nearest in `pcs`; position = the mean of their positions on
  `maps/umap3.bytes` (reproduces a reference glitch's own position to 0.008 map units, median);
  cluster = theirs when >= 6 of 10 agree; novelty = distance to the 10th / `d10_median`.
Use Unity's own inference package (Sentis / "Inference Engine"; check this Unity version supports it)
rather than onnxruntime's native plug-ins. It only helps where Unity has strips but no positions (the
archive, a test set): weber's producer already sends `xyz`. Unity cannot make strips from raw strain:
whitening and the calibrated wavelet significance stay on weber.

## Constraints

- **Proprietary data**: when `live:meta.proprietary` is 1 (LIGO / Virgo / KAGRA data not yet
  public), show a visible "LVK proprietary" banner, and write nothing received to disk, to
  StreamingAssets, to a build or to any export. Develop with the mock and public replays.
- Never hard-code class names or detector lists: they come from weber.
- V1 and K1 are shown, but until the encoder has been retrained with them their placement is less
  reliable: mark them "new detector" in the detail overlay.
- Interactive frame rate with 40,000 reference points, a few thousand live points and four
  scrolling detectors.
- Licences as in `PROMPT.md` (the viewer is for sale): state the licence of anything added.

## How to work

1. The two generic hooks in `com.meiyasan.picmap`, verified in Play mode on existing collections.
2. The mock producer.
3. `com.meiyasan.picmap.live`: RESP client + `live:meta`; strain panel; wavelet panel (live, then fixed
   views with R/G/B); live points on the map; selection across panels; detail overlay; file mode.
4. Report after each step what works, what you verified by running it, and what does not yet.

## Authentication

weber's Redis requires a password (the data can be proprietary, and weber has other users). Send
`AUTH <password>` first on every connection. Read the password at run time from a file outside the
project, `~/.config/picmap/redis.pass` on the laptop (the user copies it there, mode 600); never put it in
the project, in StreamingAssets, in a build, in logs or in an error message. No file -> mock / file mode only.

## Connecting to weber (when its producer runs)

On the laptop: `ssh -N -L 6380:localhost:6391 fermi-weber` (weber's Redis listens on 6391; 6380 locally,
in case a local Redis already uses 6379); connect Unity to `localhost:6380`. The reference collection (`glitches_ssl`,
the self-supervised map of the isolated glitches) will be exported in Picmap's format and copied
with `scp`.

---

# Addendum from the laptop (2026-10-17/18): the display Marco asked for

The layout follows a colleague's driver-action viewer (`YOLO_inference.gif`, `3-axis CWT viewer.pdf`
in this folder: 3 accelerometer axes -> CWT as R/G/B -> YOLO -> class per window). Same interface,
different job: here the three axes are one detector's three Morse betas.

```
+---------------------------------------------------------------------+
| player:  < prev  > play  next >   speed   [=======o=========]  t    |
|          detector (one): (o) H1  ( ) L1  ( ) V1  ( ) K1   live|browse|
+---------------------------------------------------------------------+
| timeline: one lane per cluster name, one bar per trigger over       |
|   [t0, t1] (colour = cluster, opacity = conf), the cursor as a      |
|   line, the whole kept range; click a bar -> select it              |
+---------------------------------------------------------------------+
| R / G / B in time: the three beta planes back in the time domain    |
|   (+ the whitened strain), a window around the cursor               |
+----------------------------------+----------------------------------+
| wavelet picture (CWT)            |  3-D map (Picmap)                |
|  boxes "name | conf %"           |  fitted reference volume, fixed; |
|  R / G / B on/off + gains        |  live points added as they come; |
|  selected: its 4 fixed views     |  filters; click -> select        |
+----------------------------------+----------------------------------+
```

- One detector at a time in the player, the traces and the CWT; the map combines detectors.
- The time series are kept for a range of time (default 15 min in memory; older ranges are read from
  the streams, which keep ~10 min) and browsed with a cursor: the scrubber, the timeline, prev / next
  (the previous / next trigger), or play at a chosen speed. *Live* follows the newest data; touching
  the cursor switches to *browse*; "live" goes back.
- Filters on the map (any value of the reference dataset): confidence at least, run, detector,
  cluster / class, age; they apply to reference and live points alike, and dim the timeline's bars.
- The fitted volume is never refitted here: live points are only added, so clusters visibly grow.
- In the editor each panel is a window of its own (Picmap > Live > ...), docked as the user likes.

What this display wants that the producer does not send yet is in
`Packages/com.meiyasan.picmap.live/PROTOCOL_CHANGES.md`.

# Addendum from the laptop (2026-11-20): the monitoring screen

The Game view is now the monitoring screen (`PicmapLiveHud`; described in the package's README). What it
changed in this document's terms:

- Every detector at once, one lane each, not one at a time; a detection common to several is marked in each.
- Any number of channels (the six Q planes of MJ6 as well as the three betas), superimposed, each switched on
  or off; see `PROTOCOL_CHANGES.md` for what the stream may carry.
- The map is the Gravity Spy collection (`gravityspy_mj6`, map `umap3`), fitted on those glitches alone;
  detections are placed on it and it is not refitted from here.
- A detection goes on the map when the cursor reaches it, not when the stream brings it.
- Kinds of detection (a glitch, a gravitational wave) are counted apart, from the trigger's `kind`.
