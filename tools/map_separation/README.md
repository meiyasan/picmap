# How well a map keeps the classes apart

Scripts that measure how well a collection's maps, and the features they are made from, separate its classes.
The score: each test glitch takes the majority class of its 10 nearest train and val glitches; how often that is its
own class. Test glitches never vote, so maps fitted with labels are judged on glitches whose labels they did not see.

Environment: a conda-forge one with umap-learn, scikit-learn and numpy (on the laptop, `picmap-maps`):

    conda create -n picmap-maps -c conda-forge --override-channels python=3.12 umap-learn scikit-learn numpy matplotlib-base

| script | what it does |
|---|---|
| `score_maps.py COLLECTION [extra.npy ...]` | scores the collection's maps, its 50 principal components and any extra layouts; writes `scores.json` (per class, most confused pairs) |
| `fit_variants.py COLLECTION OUT [name ...]` | fits 3-D UMAP variants of the components (label-free: neighbours, spread, metric, fewer or whitened components; semi-supervised with the test labels hidden) into `OUT/<name>.npy` |
| `with_box.py COLLECTION` | the outline box's numbers (f_lo, f_hi, f_peak, duration, S) alone and added to the components; writes `box.npy` |
| `fit_supervised3.py [--hide-test] DATA_ROOT REFERENCE [OTHER ...]` | fits a 3-D supervised UMAP on the reference's labels (`--hide-test`: the test split's hidden, for an honest score) and adds it to the collections as the map `umap3_supervised` (group 'settings'); each `dataset.json` kept as `dataset.json.bak` |
| `add_pca_maps.py DATA_ROOT COLLECTION [...]` | adds the feature space itself as the maps `pca2` and `pca3` (the first stored principal components, as they are), so the viewer lists the mapping "PCA" and its axes can be put on any component |
| `render_maps.py COLLECTION OUT.png MAP [MAP ...]` | draws 3-D maps side by side, coloured by class (needs matplotlib-base) |
| `holdout_discovery.py COLLECTION [CLASS ...]` | fits the label-taught map with one class's labels hidden, and says whether that class still forms a cluster of its own (together) or is absorbed by a known island (swallowed), against the label-free map |
| `compare_components.py COLLECTION [--no-umap]` | scores the first 10 to 50 stored components and the label-free 3-D UMAP fitted on 30 and on 50 of them (components are nested: the first 30 of 50 are a 30-component PCA) |
| `classifiers.py COLLECTION` | linear, MLP and gradient-boosting classifiers on the components (and the box), trained on train + val, scored on test |

`COLLECTION` is a collection folder, e.g. `PicmapData_v3/gravityspy_mj6`.

Results on `gravityspy_mj6` (2026-11-24): the components 81.0 %, `umap3` 78.0 %, label-free variants 77.5 to
78.9 %, semi-supervised 79.2 to 79.7 %, the box alone 77.6 %, the best classifier 82.0 %. `umap2_supervised`'s
93.7 % comes from having been taught the test glitches' labels too. `umap3_supervised` refitted with `--hide-test`
(2026-11-26): 79.6 %. The PCA maps: `pca3` 49.7 %, `pca2` 31.1 %. The features, not the map's settings, are the
limit; see starformer `tools/picmap_unity/FROM_LAPTOP_2026-11-24.md`.

Discovery (2026-11-24): a class left unlabelled stays as much together on the label-taught map as on the label-free
one (Whistle 84 % against 83 %, Koi Fish 71 / 71, Scattered Light 76 / 75, Tomte 77 / 76, 1080 Line 89 / 90; Helix is
lost on both, 15 / 11), so `umap3_supervised` is the live map of `Assets/Scenes/Main.unity`.

Components (2026-11-29, `gravityspy_mj6`): the first 10, 20, 30, 40 and 50 components score 80.5, 80.4, 80.8, 80.8
and 81.0 %; the 3-D UMAP fitted on 30 or on 50 scores 78.0 and 78.2 %. How many components does not matter; the
encoder does (MJ6K, neighbours kept: 88.1 %).
