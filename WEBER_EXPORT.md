# Picmap export from weber — 2026-10-17

Extract at the Unity project root (`/Users/marcomeyer/Games/Glitch Art Publisher/Picmap`):

```
tar -xzf picmap_bundle_2026-10-17.tar.gz -C "/Users/marcomeyer/Games/Glitch Art Publisher/Picmap"
```

## What is where

| Path | What | Size |
|---|---|---|
| `Assets/StreamingAssets/Picmap/glitches_ssl/` | the label-free glitch collection: 24,185 isolated glitches (LIGO O1–O3, public), 7 maps (UMAP 2-D/3-D, PCA, settings variants), 19 colour fields, 6 picture atlases (64 px tiles: the four fixed views 0.5 / 1 / 2 / 4 s as a 2 x 2 grid, R/G/B = Morse beta 3/30/300) | 87 MB |
| `.../glitches_ssl/encoder.onnx` | the self-supervised encoder: `views` [N, 12, 128, 128] in [0, 1] -> `features` [N, 512], `pcs` [N, 50] | 49 MB |
| `.../glitches_ssl/encoder.json` | input layout and the placement recipe (read first) | 1 kB |
| `.../glitches_ssl/features_pcs50.bytes` | float32 [24185, 50]: the reference glitches' `pcs`, collection order | 4.8 MB |
| `Assets/StreamingAssets/Picmap/index_weber.json` | weber's collection list: merge its `glitches_ssl` entry into your `index.json` | 2 kB |
| `TestData/o4c_1437300084_188s/` | **LVK-proprietary** O4c low-latency strain, H1 L1 V1 K1, GPS 1437300084 + 188 s (all observing; first 128 s warm up the whitening, last 60 s analysed): per detector a GWF (strain + state) and a plain HDF5, the expected glitches, README.json. Outside `Assets/`: never imported, never in a build | 159 MB |

Expected glitches in the analysed 60 s (GPS 1437300212–1437300272): H1 1 (95–134 Hz, S 20.5, at the threshold), L1 1 (68–95 Hz), V1 7 (mostly 1–15 Hz), K1 5 (two placed in the Violin_Mode_Harmonic cluster).

## Performance (measured)

| | Result |
|---|---|
| Live producer, per detector, per 1 s of data | 0.67–0.68 s median, 0.73–0.75 s at the 95th percentile (one GPU shared with other users' jobs); H1, L1, V1, K1 each tested; results lag the data by 2 s (whitening filter) + that |
| Steps with several new glitches | up to 3.7 s once (first map placement); the 16 s buffer absorbs it |
| Glitches found (6 h continuous L1 O3a vs the Gravity Spy / Omicron catalogue) | 95.5 % at S >= 20, plus 68 per hour fainter than the catalogue; no false trigger in 20 min of Gaussian noise |
| Two detectors at once (GW150914 replay) | one trigger in each, linked as a coincidence; H1's lands in a cluster whose official labels include 40 Chirps |
| Glitch removal, GW170817 L1 | 1.5 s; glitch estimate matches BayesWave's at 0.9988; leaves less glitch (max S 19 vs BayesWave 346, gate 1546); joint mode with the trigger's template: 4.7 s, chirp SNR lost 0.16 of 26.3 (gate 1.29) |
| Self-supervised encoder (no labels in training) | linear probe 90.7 % (balanced 87.0 %), vs 88.9 % for the supervised classifier and 82.7 % for ImageNet features; 150 clusters at 87 % purity |
| ONNX model | matches PyTorch to 4e-7 relative; neighbour placement reproduces a glitch's map position to 0.008 map units (median; map radius ~1) |

## Live connection (when weber's producer runs)

```
mkdir -p ~/.config/picmap && scp fermi-weber:.config/starformer/redis.pass ~/.config/picmap/redis.pass && chmod 600 ~/.config/picmap/redis.pass
ssh -N -L 6380:localhost:6390 fermi-weber        # Unity connects to localhost:6380, AUTH with that password
```

Stream layout and display design: `tools/picmap_unity/LIVE_PROMPT.md` in starformer (also the brief for the Unity agent).

## Known limits

- The map and encoder were trained on H1/L1 O1–O3; V1, K1 and O4 glitches are placed but less reliably (many get no cluster).
- The ONNX encoder needs the four calibrated wavelet views made on weber; Unity cannot make them from raw strain.
- The test set is proprietary: keep it on your machine, out of `Assets/` and out of any build or share.
