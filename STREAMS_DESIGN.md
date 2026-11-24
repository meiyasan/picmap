# Picmap streams: design

For Marco, his colleague (the driving scene) and the producer on weber. Proposed 2026-10-19 by the
Picmap session; nothing here is built yet.

## Principle

Picmap knows **streams, events and maps**. It knows nothing of glitches, detectors or drivers:
- what a stream holds, and how it is named and shown, comes from the **source's manifest**;
- what the screen says ("glitches detected", "manoeuvres") comes from the **scene**.

So one set of packages serves:
- the gravitational-wave outreach game;
- your colleague's driving classifier;
- any other set of correlated streams.

## What a source sends: kinds of stream

A source announces its streams in one manifest, `picmap:manifest`: a hash, read on connecting and
again when it changes. Each stream has a **kind**:

| Kind | What it is | GW example | Driving example |
|---|---|---|---|
| `series` | values sampled in time, one or more channels (min/max per bin when dense) | whitened strain, R/G/B bands | speed, steering, brake, IMU axes |
| `tiles` | an RGB picture per second, on a declared y axis (log frequency, or any) | the CWT, R G B = β 3, 30, 300 | the sensors recomposed into R, G, B |
| `reference` | what the eye trusts, in time: still pictures, or a video with its time offset | the Q-transform, ground truth | the MP4 of the driver |
| `flags` | named bits per second, each marked good or bad | the state vector (observing, injection...) | sensor faults, dropouts |
| `events` | detections: time span, class or cluster, confidence, place on the map | glitches (triggers) | manoeuvres |
| `map` | the map's places, refits, and the progress of one being made | UMAP of the glitches | UMAP of the windows |

Two things come from the manifest:
- **Labels** for each stream: its name, units, and the event's noun ("glitch", "manoeuvre").
- **Display hints**: colours, axis range and scale, which stream is the reference.

Picmap renames nothing and hardcodes no stream names.

**Today's keys** (`strain:<IFO>`, `cwt:<IFO>`, `triggers`...) become one GW manifest. Picmap keeps
reading them as now until weber's producer writes a manifest.

## In Unity

### The "Picmap Streams" window: like the MCP window, for data

It is one tab of a single Picmap window: **Viewer | Writer | Streams**.
- **Source:**
  - the **built-in test server** (start/stop, port, which sample);
  - **a Redis at host:port**: DevShare's forward from weber, or any Redis;
  - an **archive** folder;
  - later, a **watched folder**.
  - The window shows its state, the clients connected (built-in server), and a Redis
    `MONITOR`-style log.
- **Streams:** one row per stream: kind, rate, last arrival (green / amber / red) and the `flags`
  state (good/bad), with the manifest's labels.
- **Map:** the version, the new events since the fit, and a refit or a map being made, with its
  progress.
- **Plots belong in the window's other panels and in the scenes, not here.** Scene-view overlays
  stay **settings and controls only**: the player, the legend, settings.

### The built-in test server

The mock's mini-Redis and its producer, rewritten in C#, running inside Unity:
- one button starts it with the project; no Python, no outside binary;
- it works in the editor and in builds, on every platform;
- it comes with **sample sets** (a GW sample from `glitches_ssl`, and a driving sample once the
  colleague's data is in), written as manifests like any other source.

Picmap stays a plain Redis client, so the same window connects to a real stream. The Python mock
stays for weber and for development.

### Scenes: samples, not packages

**"Glitch hunt"**, the outreach game. A 2 × 2 Canvas:

| | |
|---|---|
| the UMAP being made, events arriving on it | the time series and the CWT (R G B), with the player controlling the flow |
| the **reference**: the Q-transform at the cursor | the **stats table**: events found, by class, novel, coincident, the real-time factor, with a **Reset** button |

The state vector shades the time axes where the data is bad. The words "glitches", "LIGO" and
"Q-transform" live in this scene, not in the packages.

**"Driving"** is the same layout and code:
- the series are the correlated sensor streams, recomposed into RGB for the tiles;
- the UMAP is built from the windows;
- the **reference** panel plays the driver's MP4, kept in step with the stream's time;
- the stats count manoeuvres.

It doubles as a guided example for the colleague learning Unity: a README walks through it.

## Packages

| Package | Holds |
|---|---|
| `com.meiyasan.picmap` | the map (viewer), its writer, the plots' renderer (`PicmapDraw`) |
| `com.meiyasan.picmap.live` → streams | the source, the manifest, the built-in server, the views (series, tiles, reference, flags, events, stats, player), the Streams window |
| samples | the two scenes and their sample data |

**RootView** stays the ROOT Unity project's own: it shows ROOT in Unity. Picmap neither copies it
nor depends on it, and contains no ROOT, so Picmap can be sold on its own.

## What the producer adds (weber)

1. **`picmap:manifest`**: describes today's streams, nothing more to compute.
2. **`reference`**: a Q-transform picture per second (or per event) for the detector shown, from the
   whitened strain it already has.
3. **`flags`**: the state vector per second, its bits named and each marked good or bad. One word a
   sample, of `bytes` bytes (1, 2 or 4, low byte first), so up to 32 bits; each bit may give its place (`bit`).
   The display can name the bits itself (Picmap Live, State Vector), choose which are drawn as rows under the
   time series, and name the one that means observation mode.
4. **`scalar`**: one number over time for a group, such as a detector's range in Mpc. An entry holds `t0`, `dt`, `n`
   and `values` (float32, low byte first). Drawn as a line over that group's time series, from 0 at the lane's
   foot, on one scale for every group; its value at the cursor is said at the lane's right.
5. **`spectrum`**: a spectrum for a group, such as a detector's PSD. An entry holds `t0`, `n` and `values`
   (float32, or float64 with `bytes` 8: a strain PSD in 1/Hz is below what a float32 holds) spaced evenly along the stream's `axis` (log or linear, `from` - `to`); it stands until the next one.
   Drawn for every group on one log-log plot in the map's place (the PSD button).
6. **`map`**: refit progress (already proposed as `refit` events), and the map's points.
7. **Stages** (planned on weber, 2026-11-24; the display and the mock take them now):
   - **A trigger's `stage`**: `preliminary` (found on a little future data: the student's class, no `xyz` yet), then the
     same `id` again with `final` (place, class, neighbours), or `retracted` (gone: off the list, the map and the
     counts). None: each trigger is sent once, final. A trigger sent again replaces the one kept, and counts once
     towards the next refit. Preliminary ones are dashed in the time series and the timeline, "(preliminary)" in the list.
   - **A `coinc` event**: `ids` (its triggers so far), `id` (the coincidence's own, the same each time it is sent
     again), `stage` (`preliminary` while it may grow or shrink, `final`), `gps`. Triggers it no longer holds are
     unjoined. Without `id` it is named from its triggers, as before.
   - **`stats`**: `final_to` (the GPS up to which a detector's triggers are final) and `latency` (the whole delay,
     shown as that detector's "s behind" in place of `lag`). A preliminary coincidence is pending while some
     detector's `final_to` is before its GPS: matched on GPS only, closed on `final_to`, never on a timeout. The
     list names the detectors it waits for ("H1?"); the count reads "306 (12 pending)".
   - **`live:meta shift:<IFO>`**: seconds a replay was moved by; non-zero, the detector reads "time-shifted" and its
     coincidences are counted as not physical (software injections excepted).
   - **The mock**: `--stages SECONDS` sends each trigger as preliminary, then final after SECONDS of data (one in
     twenty retracted), coincidences growing, `final_to` and `latency`; `--shift IFO=SECONDS` announces a shift.

## Order of work (proposed)

1. **Streams window and built-in C# test server,** on today's GW keys.
   **Status (2026-10-19):** built.
   - **Test server:** `Runtime/TestServer/`; checked end to end in batch mode with Picmap Live's own
     client (data, real strips, triggers, coincidences, stats, a refit to v2, a rename, MONITOR).
   - **Window:** the Picmap window with its Item, Viewer, Writer and Live tabs, opened from the Scene view's
     Picmap toolbar (map, pen, wave and mast icons; also Window > Picmap); it compiles, and has not
     been seen on screen yet.
2. **The manifest, with the `reference` and `flags` views,** on the mock first, then weber.
   **Status (2026-10-20):** built and checked on the built-in test stream.
   - In batch mode: the manifest was read, 95 of 95 reference pictures received and decoded, and an
     outage found in the flags.
   - On screen: the shaded outage on the traces and the reference window.
   - The Python mock publishes the same.
   - weber's producer: proposed in `PROTOCOL_CHANGES.md` (item 9).
3. **"Glitch hunt" scene:** the 2 × 2 Canvas, the stats table and Reset.
   **Status (2026-10-20):** built.
   - `Assets/Scenes/Glitch Hunt.unity`, made from Main, which is left as it is.
   - The score is `LiveScoreView`, with its panel and window.
   - The layout, in columns after Marco's review: **Picmap > Live > Outreach Scene, Columns**.
     The time panels are stacked on one axis on the left; the map and the score are on the right.
   - The band: the CWT and the reference axes now follow the manifest (1 Hz to fs/2), no longer a fixed
     8192 Hz.
4. **"Driving" scene,** once the colleague's sample data is here: sensor files, the MP4, any labels.

## Open questions

- **The colleague's data:** what format are the sensors (CSV, rate, channels)? Is the video one MP4
  per ride, with which time origin? Are there labels from the YOLO model?
- **Q-transform frames:** computed on weber (gwpy), or computed by Unity from the strain it
  receives? weber is simpler and keeps the ground truth exact.
- **The state vector:** which bits, and which of them mean "bad"? *Answered by Marco: it depends on
  the context.* A driver's stream is 0/1. For a detector, data-available is the essential bit and the rest
  is physics. So the bits stay in the manifest, never in Picmap; with none declared, 0 is "no data".
