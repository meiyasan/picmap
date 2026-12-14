# Picmap Live

Shows a live glitch server's results (protocol v1 of `LIVE_PROMPT.md` in the
project): strain, R / G / B in time, wavelet pictures, triggers on a Picmap
reference map. Works in the editor without Play: everything received stays in
memory, nothing is written anywhere.

## The monitoring screen (Game view)

**Picmap/Live HUD** (a component, on an object of its own) turns the Game view into a monitoring screen, in the
editor without Play as in Play and in a build. Nothing of it is saved with the scene.

- **Left, the whole height:** every detector on one time axis, one lane each. Tabs choose what the lanes show:
  the time series, the wavelet picture (CWT), or the source's reference picture (its Q-transform). Switches
  beside the tabs show or leave out each detector and each channel.
- **Right, from the top:** the detection shown (class, confidence, detector, band); the detections, counted by
  what they are, listed, and by class (a press on a number or a class filters the list and the map); the map.
- **Top right:** the state in a line, and the bar: the previous detection, pause or run, the next one, and the
  panels shown or the map alone.
- **The gaps between the blocks are handles:** drag them to give a block more room.
- **Time:** the wheel stretches or tightens the span about the pointer (32 s at most) and pauses; a press on a
  detection (its mark, its row, its point on the map) pauses on it and draws the span in round it; Play goes
  back to the newest data.
- **Map:** the viewer's own mouse (drag turns, Option or another button slides, the wheel zooms, a click holds
  a point, Shift + drag selects a rectangle), with Move / Lasso / Box, 2D / 3D, Tags and Fit on its corner.
  **Reference** (the cloud of points) shows or hides the reference glitches, the dataset's own points: the
  live detections stay, and the map keeps its fit. **The bin** deletes the live detections and their traces
  once its question is answered (Delete / Keep): the map keeps its reference glitches, the stream goes on,
  and nothing from before the deletion comes back (a range asked again, a reconnection's catch-up).
- **The cursor is "now":** a detection the stream brings ahead of the cursor is put on the map when the cursor
  reaches it, with a ring where it lands.

What the screen takes from the stream beyond protocol version 1 (all optional; see `PROTOCOL_CHANGES.md`):
any number of channels in `bands` and of planes in `cwt`, named by the manifest's `channels`; a trigger's
`kind`; the `reference` stream read back when the cursor is put in the past.

Its bar, switches and handles are the plugin's own HUD kit, in `Runtime/Hud`.

## In the editor

**Picmap > Live > Add to the Viewer** puts the Picmap Live component on the
scene's Picmap Viewer. It reads the producer's Redis at **host** and **port** (`localhost:6380`:
the mock, or weber through the tunnel below).

**A fake stream at once:** `Assets/Scenes/Main.unity` reads the built-in test stream (port 6380), and Play
starts it when it is stopped: H1, L1, V1, K1 and G1 by default. On a copy without the data folder, open
`share/gravityspy.picmap` first (the viewer's Inspector has a button for it): the detections are placed on
its maps. For weber's producer, choose Redis on the Live > Source page and give the tunnel below.

**The Picmap toolbar** in the Scene view (Overlays > Picmap) holds, left to right:
- **map:** the Picmap window, its Viewer tab (every setting);
- **the dataset ▾:** the datasets of the data folder (its `index.json`); **Data folder…** points the viewer
  at another folder holding one;
- **the mapping ▾:** UMAP, PCA, t-SNE... as the dataset and the writer have them;
- **3-D:** the mapping in 3-D, off in 2-D; greyed when it has only one of the two;
- **pen:** the writer;
- **wave:** Streams;
- **mast:** the built-in test stream, lit while it runs (a click starts or stops it).

A choice there is the viewer's own setting: undone with Undo, saved with the scene. The map, pen and wave
icons open the **Picmap window** on that tab (also Window > Picmap). Its **Live > Source** page, the Live
group's first, has these sections:
- **Source:** three choices, each said in a line under them, and the chosen one's settings:
  - **Built-in:** made-up detector data made in this editor; nothing to install or run (Start, or Play).
  - **Redis:** a producer's Redis. On this computer: Host and Port. On another: its ssh name in **SSH Host**
    (`fermi-weber`) and **Redis Port There** (6391); the editor opens the tunnel itself from **Local Port**.
    **Password File** is read, never shown. **Recent** lists the connections that opened on this machine,
    one pick away; Built-in and Redis keep each its own settings when switching between them.
  - **Archive:** a folder a producer wrote, read from disk.
  - **Kafka** is not read: Picmap Live reads Redis streams; a Kafka topic needs a bridge writing it into a
    Redis in the producer's layout (`LIVE_PROMPT.md`).
- **Built-in Test Stream:** under Built-in only: start / stop, its options and its log.
- **Streams:** each detector's streams and when each last came.
- **Map:** the version, new events towards the next refit, a refit under way, and **Refit now**.
- Picmap Live's own settings: Player, Detectors, Betas, Zoom and scales, State vector, Placing, Encoder.
  **Detectors** and **Betas** are the switches over the time series, a row each, saved with the scene: a
  detector's name, the stream group it shows, shown or not, its place; a channel's (a beta's) name, the channel
  of the series and the pictures it stands for, its colour, shown or not. Nothing set there: the source's own,
  every detector it announces and every channel it sends; one it announces later gets a row of its own, and a
  row whose stream is no longer sent says so. A name or a colour not changed there (an empty name, or one the
  same as the source's) stays the source's own: it follows the source, and the row when it is bound to another
  stream or channel. A detector left out there is left out everywhere: its lanes, its switch, its detections in
  the lists, the counts, the Score and on the map. **Reset** goes back to the source's own.
  The channels' own names are the manifest's. A source that names none but gives its wavelet betas in
  `live:meta` (`cwt.betas`, one per plane) has its planes and series named after them (β=4, β=40, β=400), where
  they used to read β=3, β=30, β=300 whatever its betas; with no betas, or not one per plane, they read as before.
The time series and the player are the Picmap window's **Live > Traces** tab (**Picmap > Live > Traces**, also the Player section's Traces button).

**What a source's streams are** comes from its manifest, the Redis hash `picmap:manifest`: one field per
stream, a JSON object giving
- its `kind`: series, tiles, reference, flags or events;
- its `group` (a detector or sensor), `label`, `units`, `channels` and `axis`;
- for flags, `bits`: which bit set is good, which is bad.

Its field `_` gives the words for what is found and for the groups ("glitch / glitches",
"detector / detectors"). Without a manifest, Picmap reads the producer layout as before, and calls what
it finds "events".
- **Reference** streams: a picture per second, such as a Q-transform. Shown by **Picmap > Live > Reference**
  and by the Canvas panel `PicmapLiveReferencePanel`, on the manifest's axis. It shows the traces' span with
  their margins, so under them it lines up: the seconds' pictures, end to end, pass behind the cursor.
- **The cursor while live** stands where Picmap Live's `cursorAt` puts it: 0 the left edge, 1 the right
  (0.2 by default).
  - Short of the right edge, the play-head runs that much of the window behind the newest data: what is
    coming shows ahead of the cursor and passes through it.
  - Browsing, it stands in the middle.
- **Flags** streams (the state vector): one byte per sample, its bits named by the manifest, since what they
  mean depends on the source. With none named, 0 is "no data" and anything else good. Where they say the data are bad, the traces
  are shaded red, with why at the foot ("not observing"). The streams table's state column shows the
  newest sample.

**The built-in test stream** is the mock's small Redis and producer, written in C# and running inside the
editor. It needs no Python and nothing installed, and gives real glitch strips when `MockData/strips_128`
is there.
- It comes back after a script reload if it was running.
- **Channels:** six Q planes named as `gravityspy_mj6` names them (Q 1, Q 3.16, Q 10, Q 31.6, Q 100,
  Q 316) by default, or the three Morse betas (3, 30, 300) - its Channels setting.
- Like the Python mock, it sends each detector's range (`range:<IFO>`) and noise spectrum (`psd:<IFO>`,
  for the PSD panel): its own shape, mains, violin modes and lines, the microseism and scattered light
  coming and going, the glitches as excess power, much higher while it is not locked.
- **Picmap > Live Test Stream** (a component) starts one in Play mode and in a build.
- It and the Python mock both publish a manifest, a made-up Q-transform per second (`qscan:<IFO>`) and a
  state vector (`state:<IFO>`):
  - "observing" (set is good), with an outage of 4–8 s every one to two minutes;
  - "hardware injection" (set is bad), for 2 s every few minutes.
- Any Redis client can connect to it, `redis-cli` and `MONITOR` included.

- **Picmap > Live > Player**: the connection in one line, the **Detector** shown (one
  at a time), the player's buttons and the time kept as a slider.
  - The buttons, the same in the Player, Traces, Timeline and Wavelet tabs: **|◀** the previous trigger, **▶ / ❚❚** play and
    pause, **▶|** the next trigger, **live** back to the newest data, and the speed.
  - Keys, in any Live tab: **Space** pauses (the cursor stays where it is) and runs again: live
    when the cursor is at the newest data, otherwise playing on from it at the speed chosen;
    **←** and **→** go to the previous or next trigger of the detector and select it.
  - Dragging the slider browses; **live** follows the newest data again.
- **Picmap > Live > Traces**: the screen's left block in a window, with the editor's own controls: tabs for
  **Time series**, **CWT** and **Q-transform**; a switch per detector (every detector in lanes; one stays); a
  switch per channel, a line of its colour under it; the player. The views are the screen's own
  (`LiveTracesView`, its lanes as wavelet pictures, `LiveReferenceView`).
  - Live, the plots glide: a play-head runs with the clock about 1.2 s behind the newest data (which
    comes a second at a time) and eases back in step at each second. Measured with Unity in front: each
    frame's step equals the time between frames to 0.9 ms (median), no jump. An editor in the background
    is held at 10 frames per second by macOS, and then moves in steps of 0.1 s.
  - Every trace has a value axis in units of the noise, σ (strain ±10, bands ±6, never fitted to the
    window); the picture a log frequency axis in octaves, 1 Hz to 8192 Hz: a dashed line at every power
    of two, labelled as often as the height allows, and 1 Hz the bottom edge, drawn solid.
  - The time axis counts from the cursor (`−2.0 s`, `0 s`, `+1.0 s`), with the GPS of both ends.
  - The cursor is a yellow line with its tag: "now · GPS ..." while live (the right edge), "cursor · GPS
    ... · −4.0 s" while browsing (in the middle); it slides from one place to the other.
  - Under the mouse: the GPS and the time from the cursor, the trace's value there, or in the picture
    the frequency and each plane's significance S.
  - Click: paused, and the cursor glides to the time clicked (a mark: its trigger, selected), which
    comes to the middle, with no jump. Press and hold: paused, then after 0.3 s the traces run back
    (pressed left of the cursor) or forth (right of it), the faster the further from it; let go to stop.
    Drag: the traces follow the hand. Each lane can be switched off.
  - **Map: these only** (in the Traces tab's bar; **Map: Traces Only** in the settings): the map shows the
    glitches of the traces alone - the detections within the span they show, moving with the cursor - and
    not the dataset's own points, which are neither drawn, named nor picked. The map keeps its fit (its
    frame and zoom are the whole dataset's), so the detections stand where they always do, and whatever is
    clicked in the traces is on the map. Checked with the test stream: the map held exactly the detections
    of the 8 s shown (1 to 7 at a time), its zoom unchanged. Beside it, **Reference** and **Delete...** do
    what the HUD's cloud and bin do (Delete asks first).
- **Triggers on the map**: each trigger is added to the viewer's reference map
  (**Show the reference map** in the Inspector) at the place the server gives.
  - Its class goes in **Class Goes In** (`catalogue`) and its confidence in
    **Confidence Goes In** (`p`). The legend counts it and the filters apply to it.
  - Detectors not in **Trained On** are marked "untrained".
  - A trigger whose novelty reaches **Novel From** stays marked.
- **Trains of blips**: one detection cannot tell a Blip from a Repeating Blips (a Repeating Blips
  glitch's box is one blip; both last 0.05 s, median, in Gravity Spy), so both are one blip-like kind,
  and the repetition is found from the times.
  - In each detector, a blip-like detection within **Blip Train Gap** seconds (2 by default) of the one
    before joins its train; other detections between them do not break it.
  - A train of two or more is one Repeating Blips: counted once by class, listed once at its newest blip
    as "Repeating Blips (5, every 0.42 s)", drawn in the Repeating Blips colour. A blip alone reads Blip,
    whatever class it was sent with. A label given by hand wins.
  - **Blip Train Gap** 0: no trains. It is best set from the source's own gaps between blips.

- **Picmap > Live > Timeline**: the whole time kept, one lane per class (plus
  "novel" and "untrained detector"), one bar per trigger of the detector shown.
  - A bar is in its class's colour, stronger the more confident.
  - Triggers the map's filters leave out are dimmed.
  - The cursor and the traces' span are drawn on the timeline.
  - Click a bar to select that trigger; click or drag elsewhere to move the cursor.
  - **every class** shows the empty lanes too.
- **Picmap > Live > Wavelet**: the wavelet picture alone, larger, over the same span with the same
  cursor, time axis and readout; R, G and B each on or off, with a gain.
  - **boxes**: each detection, dashed, labelled "class | p %"; click a box to select it.
  - **overlay**: the producer's picture over the selected trigger's second (a heat map, a contour:
    `overlay_url`, or weber's `cam_url`), with an opacity slider.
  - **selected**: the selected trigger's four fixed views (0.5, 1, 2, 4 s, the whole band).
- **Picmap > Live > Trigger**: the selected trigger's details.
  - Its time, band, significance, novelty and cluster, and its strip.
  - Every class probability, most likely first, and its nearest known glitches.
  - Label buttons: the server's classes, "No glitch", or a new class. The label goes to the server only.
- Each is a tab of the Picmap window's **Live** group (beside the map, always shown); each menu opens it
  there, and a Live window still in a saved layout gives its place to it.

- **What a trigger is** (Trigger window): its 10 nearest known glitches' names, counted, most
  common first, with their own pictures (click one to hold it on the map). The producer gives a
  cluster when 6 of 10 agree; a high novelty means none of them is close: a possible new class.
- **Cluster names on the fly** (Picmap > Live > Clusters, and the Trigger window's "Name it /
  Rename"): every cluster with its name, known and live counts, and "select" (its glitches on the
  map); "unnamed only" lists the new families a refit made. A rename follows the cluster number,
  not the name, and shows at once on its glitches, live triggers, legend, names and timeline. It is
  sent to the producer (`requests kind rename`), marked "waiting" until its `names` event, and reverts
  after 8 s if refused. Tested against the mock: 145 glitches of cluster 23 renamed while the 569
  other "1400_Ripple" glitches kept theirs; a refused rename back in 8 s; a refit's new cluster (120
  glitches, unnamed) named.
- **Suggested new classes** (top of Picmap > Live > Clusters, and a "new families to name" count in
  the Detections block): the families a refit found among the live glitches no class holds, each
  shown with its size and band. Type a name to make it a class (a rename); "dismiss" says it is no
  class (`requests kind dismiss cluster <id>`: its glitches go back to no cluster at once, and the
  source does not propose it again, confirmed by a `dismissed` event); "show" selects its newest
  glitch; "Refit now" asks the source to cluster again at once. The count, pressed, shows their
  detections alone on the list and the map. A glitch far from every known one reads "Unlike any
  known class" until a refit puts it in a family ("New family"), and that family's name once named.
- **Refit after enough new glitches**: placing never refits the map. The display counts the
  glitches placed since the last fit against **Refit After** (1024; the producer's `refit_after`
  wins) and asks the producer once when it is reached; **Refit now** in the Inspector asks at
  once. On the `map` event it glides the reference glitches and the live points to their new places
  (`map:<v>:reference`, `map:<v>:live`), and counts again from zero. See `PROTOCOL_CHANGES.md`.
- **On the map**: a live point under the mouse is drawn larger, with a small tag.
  - Click it (Picmap window, Game view or Scene view) to select that trigger in every
    panel. Its detector becomes the one shown and the cursor goes to it.
  - A trigger selected in any panel is held on the map: drawn large and white, framed.
  - The map holds one thing at a time: a live point or a known glitch.

## In the Game view and the Scene view

**`Assets/Scenes/Glitch Hunt.unity`** is the outreach game, ready to play. It is made from Main (left as
it is) and holds:
- the viewer on the `glitches_ssl` map, with Picmap Live;
- the Canvas in columns (below), its words set in the scene ("Glitches found");
- the built-in test stream (`PicmapLiveTestStream`), started in Play mode and in a build. In edit mode,
  start it from the Live > Source page.

Its Live points at 127.0.0.1:6380; point it at a real stream instead, and the panels follow.

**Smoothness.** In the editor the panels move at the editor's own pace:
- Measured on this scene, with the editor in front and one Scene view: 27 repaints a second, the cursor
  advancing 37 ms of data each time (the longest gap 88 ms).
- Each open Scene view draws the map again: with many open, everything moves in steps.
- An editor that isn't in front is slowed by macOS to about 5 updates a second, even in Play mode with
  Run In Background.
- For a screen left running (outreach), use a build with Run In Background.

Each panel (`LiveTracesView`, `LiveWaveletView`, `LiveSummaryView`, `LivePlayerView`, `LiveReferenceView`,
`LiveScoreView`) lists what it
draws: pictures, rectangles, lines, text, buttons. Each place it is shown draws that list in its own
way, so it looks and behaves the same everywhere. The recommended set-up:

- **The map's scene holds the map only**: the viewer and Picmap Live, no Canvas.
- **For working on it** (edit mode), **Picmap > Live > Workspace**:
  - the Picmap window on its Live group's Traces tab (the others beside it: Wavelet, Summary, Trigger,
    Clusters, Timeline, Player);
  - in the Scene view, the Picmap toolbar only: the player, the legend and the plots are in the Picmap
    window.
  - A refit is also one of the editor's background tasks (the progress bar at its bottom right), as
    other editor tools show theirs.
- **For outreach and a build**, **Picmap > Live > Outreach Scene**: a scene of its own, saved beside
  the map's (`<map> Outreach.unity`) and opened with it, holding a Screen Space Canvas:
  - **top**: the traces, strain and R, G, B overlaid, the wavelet picture (RGB) under them;
  - **under them**: the player (`PicmapLivePlayerPanel`): previous, play / pause, next, live, the
    speed, the detector, and the time kept as a track to press or drag, the triggers marked on it;
  - **bottom left**: the summary (`PicmapLiveSummaryPanel`): the data coming in, each stream of each
    detector (strain, bands, wavelet: when it last came, green / amber / red) and the detector's
    state (`state` events); the glitches found, every one in a list, newest first, that scrolls (the
    wheel) and selects (a press); by cluster beside it when there is room; how well it goes
    (real-time factor, lag, share with a confident class); the new glitches towards the next refit;
  - **bottom right**: the map (`PicmapMapPanel`, from the viewer package: the viewer's camera
    drawn into it, with the groups' names), and on it a progress bar while the producer refits the
    map in the background (its `refit` events: stage and how far; else "under way").
    - Each glitch found arrives on it as a point that stands out, then fades into an ordinary one
      (the viewer's `liveFade`, 20 s). It shows on the map it was placed in, and on that mapping's 2-D or
      3-D map.
    - In Play mode and in a build, a drag turns the map, a right or middle drag moves it, the wheel
      zooms. A row in its corner chooses the mapping (PCA, UMAP...) and 2-D or 3-D (`controls`).
  - a background camera in the map's colour, and an EventSystem (the Input System's, when the
    project has it).
  - While it is loaded the viewer stays out of the Game view (`PicmapLiveOutreach`): its
    full-screen map and interface would be drawn over the Canvas. Close or unload the scene and the
    viewer comes back; its own **Game View** setting is never changed.
  - In Play mode and in a build it opens the map's scene beside it when that is not open: list both
    scenes in the Build Profiles, the outreach one first.
  - **Picmap > Live > Outreach Scene, Columns** lays it out in two columns instead:
    - left, on one time axis: the traces (series, then the wavelet picture), the reference under them
      (`PicmapLiveReferencePanel`: a Q-transform...), lined up with them, and the player at the foot;
    - right: the map being made, large;
    - under the map, the score (`PicmapLiveScorePanel`, also **Picmap > Live > Score**): how many were found
      since the last **Reset**, how fast, how many novel or in several detectors, by class, and the
      real-time factor. Each is counted once and stays counted when the store lets it go. Its words are
      its `title` and `reset`, else the source's nouns.
  - **Picmap > Live > Canvas Panels** makes the same Canvas in the scene open now instead.
  - The wavelet panel alone is in **Add Component > Picmap > Live Wavelet**.
  - Every part is an ordinary UI object: move, resize, regroup or remove it, or set the Canvas to
    World Space to stand it in the scene, seen by the Scene and Game views both.
  - Each panel's options are in the Inspector (`live`, `sharpness`, `background`, `rate`, and the
    panel's own: lanes, overlaid or separate, boxes, overlay...).
  - In Play mode and in a build they take presses and drags through the EventSystem: the RGB
    switch, a mark (its trigger), a drag (back or forth in time).
  - **Player Keys** (Picmap Live's Inspector, on by default): in Play mode and in a build, Space
    pauses and runs, ← and → go to the previous and next trigger. Space then no longer turns the
    map's Attract Mode on and off.
- **RGB / R | G | B**, the switch in the corner of every wavelet picture, is one setting on Picmap
  Live (`cwtSplit`): every window, overlay and Canvas panel shows the same.

## The producer's Redis

The producer (weber's `tools/glitch_live.py`) writes Redis streams: `live:meta`, `strain:<IFO>`,
`cwt:<IFO>`, `triggers`, `events`, pictures as keys, and reads `requests`. The layout is in
`LIVE_PROMPT.md` (version 1); what the display would like added is in `PROTOCOL_CHANGES.md`.
The client is a small RESP2 one over a socket (`Runtime/LiveRedis.cs`): nothing to install.

To weber, two ways. The password stays in `~/.config/picmap/redis.pass` (mode 600, never in the
project) and AUTH is sent either way:

- **An SSH tunnel:** in the Picmap window, Live > Source, choose Redis, set SSH Host `fermi-weber` and Redis Port There 6391 (Local Port 6380 here): the editor opens `ssh -N -L 6380:localhost:6391 fermi-weber` itself while the source is followed, closes it with the source, and shows ssh's error when it fails (weber's Redis listens on 6391; 6390 is another user's). Choosing Redis stops the built-in test stream, which listens on 6380 too, and Play does not start it while a tunnel is set.
- **What is happening:** under the source, one sentence says what it is doing and what to do when nothing comes (nothing listening: the mock's command for this scene, to copy; connected but silent: the producer is not sending). Restart lets go of everything received, starts the test stream or the tunnel again and reads from the beginning; Stop stops reading.
- **Through DevShare**, with no tunnel of one's own; see `../../DEVSHARE_PLAN.md`.
  - **On weber:** `devshare share --keep FILE --duration none` shares the Redis under a name, for
    example `redis.weber.test`, port 6391. The Redis is declared by hand in its `devshare.toml`:
    `{ host = "redis.weber.test", port = 6391, target = "127.0.0.1:6391" }`.
  - **On the Mac:** join it once, with `devshare join` or the DevShare app. In Picmap Live, set
    host `redis.weber.test`, port 6391.
  - **After a lost link:** DevShare rejoins by itself, and Picmap Live reconnects within seconds.
  - **When the name does not resolve,** Picmap Live says "no computer named redis.weber.test: not
    joined to the DevShare session, or it has ended?".
  - **Invitations:** use the invitation **link** (from the host's log, or the `link=` line of the
    `--keep` file). Typed codes need DevShare's join server, which is not deployed yet.
  - **For restricted data:** share with `--direct-only`, so services are refused unless the two
    computers have a direct path, and run a relay of our own.
- **DevShare's SSH route** (Mac app only, no session, no relay; the simplest on your own Mac):
  1. **On weber:** put a `devshare.toml` in a folder, for example `~/picmap`:
     `[environments.picmap]`, `kind = "service"`,
     `services = [{ host = "redis.weber.local", port = 6391, target = "127.0.0.1:6391" }]`.
  2. **In the DevShare app:** + → **Watch a server folder…** → `fermi-weber:~/picmap`. It goes
     through your ssh config, so through the jump host too, and forwards weber's Redis to the Mac.
  3. **In Picmap Live:** host `127.0.0.1`, port 6391. The port must be free on the Mac, and the app
     must be running.
- **With the producer stopped,** the data kept in Redis still loads: the last kept minutes of every
  stream, the triggers, the browsing. The Summary shows each stream's age in red, as nothing new
  arrives, and views come only for glitches whose pictures have not expired.

- **Coincidences**: a trigger seen in two detectors within 30 ms (`coinc`) is joined to its twin by a
  line on the map, white when one of them is held, and listed in the Trigger window.

## How fast

Measured in the editor on Marco's MacBook (Unity 6000.0.78, Unity in front: an unfocused editor is held
at 10 frames per second by macOS), with the mock streaming four detectors and the map turning so that
everything is drawn again every frame:

| | per frame, median | 95th percentile |
|---|---|---|
| the map alone, `glitches_ssl` (24,185 points) | 17.8 ms (53 fps) | 20.6 ms |
| + 3,072 live points, 14 coincidence links, player, traces, timeline and wavelet windows | 25.7 ms (39 fps) | 33.1 ms |

Adding items to the map no longer recounts the legend for each one (once per frame instead): 3,000
live points are added in 14 ms (7.7 s before), so the 500 triggers read back on connecting no longer
freeze the editor.

## Placing glitches here (the encoder)

The reference collection carries its encoder (`glitches_ssl/encoder.onnx`, `encoder.json`). Unity's
inference package (`com.unity.ai.inference`, Apache 2.0) reads ONNX only through its importer, so
**Encoder > Prepare the encoder** in the Inspector makes `encoder.sentis` beside it, once (1 s); it then
runs in the editor and in a build. With it, a strip (512 x 128 PNG: the four views 0.5, 1, 2, 4 s) is
placed without the producer, as `encoder.json` says: its 50 components, its 10 nearest reference
glitches in them, the mean of their places on the map as shown now (after a refit too), their cluster
when 6 of 10 agree, novelty = the 10th one's distance over `d10_median`.

- An archive's triggers that come without a place are placed this way ("placed here by the encoder").
- **Place strips...** puts a folder of strips of one's own on the map as live points.
- The producer places its own triggers otherwise (UMAP transform in 62-D), so they differ slightly
  from this by design: they are never placed again here.

Checked on 32 reference glitches of `glitches_ssl` (their own 128-pixel strips from weber, spread over
the collection), against what weber computed:

| | here | weber's figure |
|---|---|---|
| components vs `features_pcs50.bytes`, relative | median 1.8e-4, max 4.3e-4 | ONNX vs PyTorch 4e-7 |
| its own row its nearest reference glitch | 32 of 32 | |
| placement with itself left out vs its `umap3` position | median 0.0074, p90 0.029 map units | 0.008, 0.041 |
| a cluster (6 of 10) given / the glitch's own | 19 / 15 | |
| time per strip | CPU 14 ms; GPU (Metal) 7 ms after a 24 s first call | |

The components differ from weber's by 1.8e-4 on the CPU and on the GPU alike, so not from the
backend's arithmetic; most likely `features_pcs50.bytes` was computed from the float pictures and Unity
reads the 8-bit PNG (not confirmed). It does not change the placement.

## An archive instead of the producer

**Source: Archive** in the Inspector reads a folder the producer wrote (`<IFO>/triggers.jsonl` and
`<IFO>/png/<id>_strip.png`, `<id>_view_<v>.png`), or `*.jsonl` files beside it (a test set's
`<IFO>_expected.jsonl` have the same records). It is read where it is, never copied; its `README.json`
says whether it is proprietary (banner). Every trigger goes on the reference map (**Reference**,
**Its Map**: `glitches_ssl`, `umap3`); the player, timeline, wavelet boxes, trigger panel and neighbour
vote work; there is no strain, so the traces and the wavelet picture stay empty, and no renames.
Checked on `TestData/o4c_1437300084_188s`: 14 triggers (H1 1, L1 1, V1 7, K1 5, as weber's summary
says), all placed, the 12 V1 / K1 ones marked "new detector", 2 K1 ones in Violin_Mode_Harmonic as
weber found.

## The mock

`Mock~/mock_server.py`: Python 3, standard library only. The producer and a small Redis in one
process, so the display is built and checked without weber and without installing Redis:

```
cd Packages/com.meiyasan.picmap.live/Mock~
python3 mock_server.py                                   # glitches_ssl / umap3, H1 and L1, port 6380
python3 mock_server.py --ifos H1,L1,V1,K1 --rate 20 --password secret --proprietary --map-every 120
python3 mock_server.py --plain                           # only what weber has built: no bands, no refits
python3 mock_server.py --seed 7 --seconds 24             # the same data every run, then still: for comparing screenshots
python3 mock_server.py --refit-seconds 30                # a refit takes 30 s (its progress sent as `refit` events)
python3 mock_server.py --new-kind 0.15 --refit-seconds 6 # 15 % of a kind the reference lacks: a refit proposes it as a new family
python3 mock_server.py --blip-trains 2                   # two trains of 3 to 7 blips a minute per detector, 0.25 to 1.2 s apart
python3 mock_server.py --bind 0.0.0.0                    # listened on from other machines, or inside a container shared by DevShare
```

To watch what a client asks, use Redis's own `MONITOR`, on the mock or on the real Redis: `redis-cli -p 6391 MONITOR`.
Each command arrives with its time and the client's address. A password shows as `(redacted)`, and
bytes outside printable text as `\xHH`. For a reply, send the same command in `redis-cli`.

It follows weber's producer as agreed in `FROM_WEBER_2026-10-18.md` (see `PROTOCOL_CHANGES.md`):

- **Real glitches**: `fetch_strips.py` copies a few reference glitches of each cluster from weber (their
  128-pixel strips: public O1-O3 data) into `<project>/MockData/strips_128` (10 MB, outside the
  package). The mock then pastes each trigger's real 1 s view into the wavelet tiles (edges faded),
  derives the strain bump and R, G, B from it, gives the trigger that glitch's duration, band, S and
  components, and serves its real strip. Without them, drawn stand-ins (a streak, a line, an arch).
- Every second, per detector: `strain` (min/max envelopes), `cwt` (256 x 128 RGB) and `bands` (each
  beta's part above the noise: zero between glitches), each with its `index:<stream>` sorted set
  (score GPS, member the stream id).
- Now and then a trigger, placed next to a reference glitch of its cluster (`xyz`, `pcs`, 10
  `neighbors`, `map_version`), 1 in 20 novel; sometimes the same glitch in a second detector (`coinc`,
  a `coinc` event); its strip and four views as PNG keys.
- `cluster_names` (150 clusters, 17 unnamed), `names_version`; `requests kind rename` applied when the
  cluster exists and the name is printable and at most 40 characters, with a `names` event; refused
  otherwise.
- `events`: `stats` per detector per second, `coinc`, `names`, and `map` every `--map-every` seconds.
- Answers `requests kind view` (a reference item's view, 0.3 s later) and `requests kind refit` (2 s
  later): the map turned 10 degrees, a new cluster of 120 glitches, every cluster numbered anew as
  HDBSCAN does, published as `map:<v>:reference`, `:clusters`, `:cluster_map`, `:live` (place and
  cluster), the names rewritten, a `names` event, then `map`. `--refit-after N` sets `refit_after`;
  `--auto-refit` refits by itself at N.
- `labels = 0` as on weber; `--labels` sets 1 and prints what comes on `labels`.
- Speaks AUTH, PING, HGETALL, HSET, HGET, GET, SET EX, XADD MAXLEN, XLEN, XRANGE (with exclusive
  `(id`), XREVRANGE, XREAD BLOCK, ZADD, ZRANGEBYSCORE, ZCARD: redis-cli works against it.

Checked with a standard-library RESP client: a wrong password is refused and every command
before AUTH gets NOAUTH; `live:meta` has every field; the streams hold the stated fields and
sizes (8000 B strain, 98304 B tile); XREAD BLOCK returns within a second; a trigger's `xyz` is 3
float32 and its `pcs` 50; the strip is 512 x 128 and a view 512 x 512; a view request is answered
in 0.6 s; a label is printed.
