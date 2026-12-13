# Picmap

Explore, select and label any set of pictures on dimensionality-reduction maps
(PCA, t-SNE, UMAP), in 2-D or 3-D. It is not specific to any kind of data: it
reads plain data folders, needs no server and no network, and runs in the editor
as it does in a build.

Words used here: a **dataset** is one data folder (the digits, the glitches). An
**item** is one picture of it. A **collection** is a named set of items: a class
of the data (the digit 3, the glitch class Whistle) or a selection you named.

## Install

1. Copy `com.meiyasan.picmap` into your project's `Packages/` folder.
2. Copy the contents of a Picmap data folder into `Assets/StreamingAssets/Picmap/`
   so that `Assets/StreamingAssets/Picmap/index.json` exists.
3. In an empty scene: menu **Picmap > Add Viewer to the Scene** (or **GameObject > Picmap Viewer**). The map shows at once;
   Play is not needed.
4. The Scene view's **Picmap toolbar** chooses what the map shows: the dataset (or another data folder),
   the mapping, 2-D or 3-D. Its map icon opens the Picmap window, where every setting is.
5. **The Picmap window** (the toolbar's map icon, Window > Picmap, or Picmap > Map) is Picmap's one window:
   the map on one side and one zone of tabs on the other (beside the map when the window is wide, under it
   when it is tall; drag the line between them, to the edge to hide the map, out again to show it; a double
   click on the line does both). The tabs come in groups: **Map** (Item,
   Legend, Selection, Strip), what other packages add (Picmap Live: Player, Traces, Wavelet...) and
   **Settings** (Display, Viewer, Writer, Picmap Live's Stream). The Inspector shows each Picmap component as one
   line of what it holds and **Open in the Picmap window**, so no setting is in two places.

Unity 2022.3 or later (the editor's overlays). Works with the built-in and the
Universal render pipelines (one unlit shader of
its own, `Runtime/Resources/PicmapPoints.shader`, and both camera callbacks),
with either input system (the interface reads its events itself), on macOS first.

## How it is put together

- **`PicmapViewer`** (one component on one object) holds the data and the state,
  draws the map in the scene, and is what everything else talks to: public calls
  (`OpenDataset`, `ShowMap`, `Compute`, `StartOutreach`, `HighlightCollection`,
  `NewCollection`, `ClearSelection`, `Reload`), what it reads back (`Datasets`,
  `Dataset`, `MapName`, `Selection`, `Picked`, `Collections`, `Presenting`,
  `Computing`), and four events (`onDatasetOpened`, `onMapChanged`,
  `onItemPicked`, `onSelectionChanged`).
- **`PicmapWriter`** (a second component on the same object) writes the
  **mappings** the viewer offers. A mapping is either one of the dataset's own
  maps with its 2-D and 3-D, or a set of maps made from the pictures with one
  method and its options (every combination of planes, in 2-D and 3-D, 14 maps).
  The Writer makes new ones (`method`, `neighbours`, `minDistance`, `perplexity`,
  `title`, `Make()`), and keeps the list: its order, its names, what is removed
  from it. The viewer computes nothing: its Inspector is **Dataset** and
  **Mapping**, then only how the mapping is shown (layout, dimensions, planes,
  colours, labels...). **GameObject > Picmap Viewer** adds the viewer; its
  Inspector's Actions menu has "Add Writer".
- **What the Writer writes**, into the dataset folder beside `dataset.json`: its
  maps in `maps/` (float32 n x 3, like the exporter's), and `mappings.json`:
  `{n, order[], titleKeys[], titles[], hidden[], maps[]}` - the list's order (by
  mapping key), renamed mappings, the dataset's own mappings removed from the
  list (only hidden: their maps are the dataset's), and the entries of the maps
  it made. The file is optional: without it the list is every mapping of the
  dataset, in its order, named from its maps' title and settings. Removing a
  mapping the Writer made deletes its maps.
- **`PicmapCloud`**, **`PicmapAxes`**, **`PicmapCompute`**, **`PicmapSource`**: the
  items' mesh, the frame, the PCA / UMAP worker, the reader of data folders.
  Plain classes, no interface in them.
- **The interface** is drawn in parts: the map with what lies over it, and five
  panels (`DrawPanel("settings" | "legend" | "selection" | "item" | "strip")`).
  In the editor each part is a tab of the Picmap window; in the Game view and a player
  the component's **Interface (HUD)** field chooses how they are put together,
  or `None` to draw only the map and put your own interface over the scene.

The parts are still methods of the viewer (`PicmapViewer.Gui.cs`, IMGUI), not
separate components: an interface of your own in uGUI or UI Toolkit would call
the viewer's public calls and events and leave `PicmapViewer.Gui.cs` out.

## In the editor: one window, the map and its tabs

**The Picmap window** (Window > Picmap; each **Picmap** menu below opens it on its tab):

- **The map**, always shown, at the size of its side of the window: axes, class names, the card of the
  item under the mouse, clicks, lasso, rectangle, wheel.
- **Settings > Display**: dataset, **mapping** (the Writer's list) and how it is shown
  (layout, 2-D / 3-D, plane switches), principal components, view (attract mode,
  names, axes, pictures, size, glow, opacity, fit), the outreach button. Making
  mappings is the Writer's, not the viewer's.
- **Legend**: what colours the items (one line; pressed, it lists the choices), and the
  classes with their counts. The items with no value come first ("no value (grey on the
  map)").
- **Selection and collections**: tools, the collections, labels, thumbnails.
- **Item**: the item under the mouse, large and as its own pixels (a tile is small: the
  panel says how many pixels it has and how much it is enlarged; "its own pixels" off
  smooths it), then its red, green and blue each alone when the dataset says they are
  three things laid over one another (`channels` in `dataset.json` names them), its
  values, its true neighbours; a
  click holds it, "release" lets it follow the mouse again. While the Item tab
  is shown the map draws no card over itself (and **Card Over The
  Map** on the component switches the card off for good).
- **Strip**: the selection in a row, ordered by one of its numbers (time, for a
  chain of events), each with its value and the step from the one before.
The windows Picmap had before (one per part) are gone: one still in a saved layout closes and opens the
Picmap window on its tab. A .picmap dropped anywhere on the window is opened.

The window talks to the viewer only. With several viewers in a scene it shows the selected one.

The Scene view has one Picmap overlay, the **Picmap toolbar** (the dataset, the mapping,
2-D / 3-D, and the icons opening the Picmap window on a tab); with no viewer in the scene it is
the map's icon alone. The item, the legend and the Live player are tabs of the window, not
overlays.

**The Picmap window and the scene are two separate views of the map.** Turning, zooming and
sliding the map in the Picmap window (or the Game view, or a Map panel) moves only that
view: the map in the Scene view stays as the viewer's object places it. The other way round,
the viewer's object turned, moved or scaled in the scene (its Transform) is seen so in the
Scene view only: the window keeps its view.

In a **Scene view** a click anywhere on the map - an item, the ground between
the items, the frame, its texts - selects the viewer's object, as for any object
(the Inspector shows its fields). No window is opened by that: the Picmap window
comes from the menu or the Inspector. A click outside the map lets go of it.
From then on the view **orbits**, as a 3-D event display does: **a drag
turns it about the map, Option (Alt) + drag moves it** - the reverse of the
Scene view's own habit, which comes back as soon as something else is selected.
The Item tab follows the mouse over the items, **a click holds the item**
until another click or "release". **Shift + drag draws a rectangle** (even before
the object is selected) and makes it the selection - or adds to it, or removes from
it, as the Selection panel's mode says; Ctrl / Cmd removes. The Inspector then
shows what the selection is made of: how many, the commonest classes of every class
field (with how many times commoner they are there than in the whole dataset), and
every value's median and middle 80 % beside the whole dataset's. A black ground hides the sky behind the map (**Backdrop**), and Unity's
own grid is hidden in the Scene views so only the map's grid shows (**Hide Unity
Grid**; unticked, or the viewer switched off, it comes back).

## Scenes: one per interface

| Scene | Interface (HUD) | Shows |
|---|---|---|
| `Main` | Classic: every tool, two panels | the digits, flat, fine dots |
| `Projector` | Classic | the digits on the turning 3-D UMAP, translucent dots (projector.tensorflow.org) |
| `Explorer` | Explorer: the map and one side panel with the item under the mouse, large | each digit drawn as itself (grantcuster.github.io/umap-explorer) |
| `Zoo` | Zoo: a shape, the slider that flattens it, the other shapes one press away | fine glowing points (duhaime's umap-zoo) |

These interfaces borrow the references' layout, not yet their finish: they are
drawn with Unity's immediate-mode interface, which has one font and no
animation of its own.

## The look

- **Size** goes down to half a pixel and **Opacity** to 5 %: fine points show a
  cluster's shape where large ones fill it in.
- **Glow**: light adds up where items pile up, so density reads as brightness
  (white-hot cores, faint filaments): the look of the umap-zoo.
- Pictures that have a black ground (spectrograms) are drawn so that of two
  overlapping ones the brighter pixel shows, instead of covering each other.
- **Outreach** (Settings, or the Inspector): any dataset that has a 3-D and a
  flat map goes full view, turning, with one slider between the two. The 3-D map
  is first turned so that it lies as close to the flat one as it can, so the
  cloud flattens instead of crossing through itself.
- Black behind everything: the map, the panels, the Scene view's backdrop.

## Names on the map, and tagging the clusters

Each class is named on a plate of its colour, standing beside its items and not
on them, with a line to their middle; a name is placed where it covers neither
another name nor another group's middle. In the Picmap window, the Game view and a
Scene view ("names" in the view settings).

**Tag the clusters** (Settings, and the Inspector) is for a map whose groups are
not named, or not well: it finds the dense groups of the map shown and names each
after what most of its items are. **Named after** chooses the value that gives
the names: any class value of the dataset, your labels, or what colours the map.
A value that leaves many items without a class (an automatic label that only
keeps the sure ones) gives "no class" tags where the items have none; a value
that names every item (a classifier's suggestion) names every group. A
percentage after a name is how much of its dense group the name stands for; no
percentage means nearly all of it (90 % or more). A group that is at least 60 % one class takes its name. A group that is
not - classes that touch on the map come out as one dense group - is split: each
class holding a real part of it gets its own tag, at the middle of its own items
there. "unnamed" is a group whose items mostly have no class at all: one the
classes do not explain. The tags replace the class names until removed, belong
to the map they were found on, and **keep as collections** turns each into a
collection.

How the groups are found: the map is cut into small cells (72 x 72, or 28 cubed
in 3-D), cells holding at least 30 % of the average are kept, and cells that
touch make one group; groups under 0.4 % of the items are left out. No setting.
Without any class to go by, groups that touch stay one "cluster".

## A picture's axes, and its three colours

Where a dataset says what its pictures' edges are (`picture_axes` in
`dataset.json`, with one small file of four numbers per item), the Item panel
draws the held or hovered picture inside axes, with ticks and values, on a
logarithmic scale where the dataset says so.

Each picture covers its own stretch - a glitch's tile is cut around the glitch,
so one spans 30 to 80 Hz and another 2 Hz to 8 kHz. Filling the frame with each
would make a narrow band and a wide one look alike. So the upright axis is **the
same for every picture** (the whole range the dataset's pictures cover) and each
picture is drawn at its own place on it: a narrow band is a narrow strip. The
tick box under the picture, or **Fixed Picture Range** on the component, goes
back to each picture filling the frame on its own range. The level axis stays the
picture's own. `tools/picmap_add_picture_axes.py` writes the edges for the
glitches, and says what the exporter needs to write them itself.

Under a colour picture: each of its three colours alone, named as the dataset
names them (`channels`), with its concentration, its share of the light and the
leading one (see "Three planes" below). The three are added in the picture, none
drawn over another: where two are strong their colours mix. Then a slider per colour and one for all three
(also in Settings), with "only ..." buttons: the strengths are applied at once
to the map and to every picture in the panels, and change nothing in the data.
"Only ..." is the same as the "shown" switches of the Planes block (below): a plane
switched off is out of every picture's colours, and its map is not drawn.

## Three planes: which one leads, and a map that weighs them

For colour pictures whose red, green and blue are three things (three wavelets,
three bands):

- **Legend > "add: the leading plane, each plane's concentration and light"** adds
  seven values to the items, worked out here from the pictures, and any map - the
  stored ones included - can then be coloured by them. They last until the
  dataset is closed.
  - **Concentration** of a plane: its level above its own background (its median
    over the picture), then the brightness its light sits at on average (sum of
    v squared over sum of v, from 0 to 1). Light gathered in a few bright pixels
    scores high; light spread wide and faint scores low, however much it adds up
    to.
  - **Leading plane**: the one with the highest concentration - the plane that
    draws the item most sharply. On the glitches this follows the physics: lines
    that last (1080 Line, 1400 Ripple, Violin Mode) are led by the long wavelet
    in 75 to 99 % of cases, short bursts (Blip, Tomte, Low Frequency Blip, Chirp)
    by the short one in 68 to 98 %.
  - **Light** in a plane: its share of all the picture's light, background
    included. Kept as a value, but it is not which plane leads: it rewards
    whatever spreads the most, and names the opposite plane for most classes
    (1400 Ripple: the short wavelet in 93 % of cases).
  - Limits: measured on the whole picture, not inside the glitch's outline, and
    on pixels the exporter has brightened and clipped; in about a quarter of the
    glitches the leader is ahead of the next plane by under 5 %.
- **Compute a new map > UMAP** has a weight per plane. Each plane is treated as a
  view of its own (its main components, its exact nearest neighbours, its graph);
  the three graphs are mixed by the weights into one, which is laid out in 2-D or
  3-D. Weights 1 / 0 / 0 give the map of the first plane alone; 1 / 1 / 1 the
  three counted alike. This is how maps "per colour" are combined: at the level
  of who is whose neighbour, where it has a meaning - the coordinates of three
  separate maps cannot be added, each being free to turn and flip.

`tools/picmap_add_plane_maps.py` precomputes maps from the pictures alone - no
label and no classifier takes part in making them: every combination of planes (each
alone, each pair, all three) in 2-D and in 3-D, each by UMAP and by t-SNE - two
configurations of 14 maps, as the Picmap Writer makes them. The
upright axis is fixed first (every tile laid on one frequency axis): on the
glitches that takes a single plane from 43-48 % of neighbours of the same class
to 69-72 %, the three together by UMAP to 72 % (2-D) and 74 % (3-D), and by
t-SNE to 76 % (both).

**A fixed time window** (Writer, *Time Window*, for pictures with their own time axis):
the level axis can be fixed too. A glitch's picture covers its own stretch of time -
0.11 s for the shortest, the whole 2 s window for the longest (median 0.35 s) - on the
same 48 columns, so a blip is stretched 18 times more than a long glitch, and a map
partly sorts glitches by how they were cut. With a window of 0.5, 1, 2 or 4 s, every
picture is laid on that many seconds about its middle before the map is made: a second
is as wide in every picture, a short glitch stays narrow, a long one is cut to the
window, time outside the picture stays dark (each column is the mean of the picture's
columns it covers). The window is kept in the mapping's options (`t0.5`) and its name.
It changes what the map is made from, not the pictures shown.

**Time slices** (*Time Window: Time slices 0.5 + 1 + 2 + 4 s*): every picture is laid on
the four windows at once, each slice with its own R, G and B, and the map is made from
all of them: a blip is seen finely on the 0.5 s slice (31 ms a column), a long glitch
whole on the 4 s one (250 ms a column), in the same map - up to 4 s, what is still a
transient. The values are kept plane by plane (each plane's four slices together), so a
plane alone or a pair is still made; each slice has half the rows and columns of a single
window, so the four are as many values as one (3,072 per glitch). Options `t0.5+1+2+4`.
On pictures that cover at most 2 s, the 4 s slice is half dark; it fills once the
pictures cover 4 s.

**Repulsion** (Writer, UMAP): how hard random other items push each item away -
umap-learn's `repulsion_strength`, 1 when not given (the maps made before). More spreads
the clusters apart; less lets them pack. Kept in the options (`r1.5`) when it is not 1.

**The mapping list** is grouped by where a mapping comes from: the pictures themselves
("Pictures R, G, B (no labels)": their pixels, nothing learnt) or what the dataset's own
maps say they were made from (the part of their settings before the first comma, e.g.
"Classifier features" - a network trained on labels - or "Label-free features").

**The Item panel** (the right panel's "One item", the Picmap Item window, Explorer's side)
shows the item held, else the one under the mouse: first what the map's colour says it
is ("automatic label: Blip"), its picture, then its **Description** - every value by its
name, and with *what they mean* ticked, a line under each saying what it is - and after
it the picture's planes and their strengths.

**The Item panel's large view** turns (arrows, or a click on a small plane picture)
through the picture, each plane alone, and **its place in the latent space**: one cell per
main component of the space the dataset's maps were made from (`pcs.bytes`), blue below
the dataset's middle, orange above (in spreads), with its class's average below it. A
network layer's numbers (512 for a ResNet) have no order and no shape: laid out as a
square they would look like noise; their main components are ordered (the first spreads
the items most). The panel's nearest neighbours are found in the whole space.

**Principal components** (the dataset's PCA mapping): any component on any axis;
back at components 1, 2 (1, 2, 3 in 3-D) it is the stored map again, and choosing a
mapping in the list always brings it back. Leaving outreach gives back the view as
it was before (its map, turn, zoom, place and layout).

**Outreach and Attract Mode**: while the map turns on its own - the outreach shape, or
any map in Attract Mode - the axis it turns about is drawn, dashed, with a ring and an
arrowhead at its top, the way it turns. A click holds an item: the map holds still (the
turning stops, the outreach morph waits), the turning axis goes and the frame comes back
with its values (if Axes is on), and in outreach the item's card - its picture and its
description - stands beside it, marked where it lies. A click on nothing lets it go; the
map turns again after Pause Time.

**Layouts**: a mapping made from the pictures' planes is shown as one map, side by
side, the **RGB cube** ("RGB cube: R, G, B walls + sum inside") - each plane's flat map on its own wall (R on xy, G on yz, B on zx;
always all three) and inside, by default, **the walls summed**: each item at the sum of
its places on the walls of the planes on, per axis the mean of the walls that have it
(x: R and B, y: R and G, z: G and B), joined to them by straight lines when held or
under the mouse. Switching planes (R+G, R+B, G+B, one, all three, or none) changes only the
inside; the box and the view stay. With no plane on, a mapping made from the planes
shows no points (in the cube, the walls stay). "Inside: 3-D map of the planes on" puts the map
computed from those planes together instead. Also: **R + G + B overlaid**
(the other planes' maps turned onto the one shown, each in its colour: where they agree
the colours pile up). The three planes of the glitches carry the same share of a
picture's light (median 33.3 / 33.1 / 33.1 % for beta = 3, 30, 300, measured on 3,510
pictures), and every map is scaled to -1..1: nothing is renormalised before summing. One of the dataset's own mappings: one
map or the RGB space. Its planes switches: three, one per plane, say which planes are on. As one map, the map shown
is the one made from the planes on: all three on is the map of the three together
(one map made from the three pictures at once, not three maps stacked), one on is
that plane's map, two on the map of that pair. A configuration holds every
combination in 2-D and 3-D, so the switches only change what is shown; a map one
lacks (made before, or elsewhere) is offered under "Not made yet". A plane off also
has its colour taken out of the pictures.

**The three planes side by side, joined**:
the map shown stays in the middle, where the mouse acts; the maps of the two other
planes stand left and right. The item under the mouse, the item held and the
selection are joined across the three by lines, so where a group of one map lies
in the two others is seen at once. Choosing another plane's map puts that one in
the middle.

**The three planes as walls of a box (xy, yz, zx)**: the same three maps stand as
three walls meeting in a corner - the map shown at the back (the xy plane), the
two others as the left wall (yz) and the floor (zx) - each with its outline and a
grid in its plane's colour, and the same joining lines, now through the box. The
view turns about it like any 3-D map.

**Superimposed**: each other plane's map is turned, scaled, moved - and mirrored
if that fits better - onto the map shown (the least-squares similarity, a few
multiplications per item), and drawn over it in its plane's colour; the map shown
is drawn in its own plane's colour too. Where the planes agree the colours pile
up; where they do not, one colour lies apart. The block says, per plane, how far
its items still land from where the map shown has them, as a share of the map's
half-width: on the glitches 10-15 %, against 51 % for the same items shuffled -
the three UMAPs, made with one seed, do land near one another. The joining lines
are drawn as in the row. Switch a plane off to see the two others alone.

**R-G-B space**: each item at its concentration in the three planes (0 to 1 along
each axis: how sharply that plane draws it; the values of "add plane values",
worked out here from the pictures if not there yet). The planes are the axes: on
the diagonal the three planes draw the item equally sharply, off it one does
more than the others. On the glitches 94 % of the spread is along the diagonal
(the planes' concentrations correlate at 0.84-0.95): what is off it is what the
view is for. The shares of the light are not used for this: they add up to 1, so
every item would lie on one flat triangle. It is not a map: no neighbourhood is
kept, and two items at one place may look nothing alike. The view turns about it like any 3-D
map, and choosing a map in "Map shown" leaves it.

**Always on a fixed frequency axis.** Where a dataset has `picture_axes`, every
map made from the pictures - PCA or UMAP computed here, and the maps of
`picmap_add_plane_maps.py` - first lays each picture on the one upright range all
the pictures cover. There is no setting to turn this off. The maps and the
principal components that come with the dataset from its exporter are as the
exporter made them.

A map computed here sees only the small picture (16 x 16 per plane): on the
glitches it separates the classes far less well than the stored maps, which come
from a classifier's features. It is for asking what a plane alone tells, not for
replacing them.

## Selecting, collections, keys

| | |
|---|---|
| Drag | turn: the camera orbits the map, flat or 3-D (a flat map tilts like a sheet; "fit" faces it again) |
| Drag, with an item held (or items selected) | the map turns about that item (or the middle of the selection): it stays where it is on the screen (Attract Mode does not turn the map while an item is held; with items selected it first brings their middle to the middle of the view); let go, the map keeps turning about that place until "fit" |
| Option (Alt) + drag, right-drag | move |
| Wheel | zoom, about the mouse (in a Scene view too, once the map is selected: about the item under the mouse) |
| Mouse over an item | the pointing hand: a click acts on it (in the editor's views; over the map itself while the viewer is not selected yet) |
| Click an item | hold it (the Item panel) |
| Double click, on an item or on nothing | the view glides to centre on that place (**Centre On Double Click**). In a Scene view the centre moves sideways and up or down as the camera sees it, never in depth |
| Click on nothing | lets go of the item held; in a Scene view, with none held, deselects the viewer's object |
| Lasso, rectangle | select; **Shift adds, Ctrl (Cmd) removes**, whatever the tool |
| Shift + drag, with "move / turn" | a rectangle that adds |
| Space, or Attract Mode in the Inspector | the map turns slowly on its own, a flat one too (Turn Speed), its turning axis drawn; using it - the mouse moving over the map, a click, a drag, the wheel, a key - pauses the turning, which starts again after Pause Time (10 s); an item held stops it until it is let go |
| Esc | clear the selection |

A selection becomes a **collection** by "new collection": named, kept on this
machine per dataset (`picmap_collections_<dataset>.json` in
`Application.persistentDataPath`, next to `picmap_labels_<dataset>.json`),
highlighted from the drop-down, exported with the labels
(`picmap_export_<dataset>.json`).

## Filters

**Filter** in the viewer's Inspector: **Add** a row per value of the dataset.
- A number keeps a range: a slider (logarithmic for a value spanning decades) and
  its two ends.
- A category leaves classes out: one toggle per class when there are six or fewer,
  else a menu with a tick per class.

Only what passes every row is shown on the map, counted in the legend, named and
selectable. The count beside "Filter" says how many pass. Filters are kept with
the scene, by the value's name. In code: `AddFilter`, `FilterRange`,
`FilterClass`, `RemoveFilter`, `ClearFilters`, `Kept(i)`, `KeptCount`.

## Items added while running

A live source (Picmap Live, or a script of your own) adds items on top of the
dataset without refitting anything:

```csharp
viewer.AddLive("H1-1263082518.413", "umap3", xyz,
    new Dictionary<string, string> { { "catalogue", "Blip" }, { "detector", "H1" } },
    new Dictionary<string, float> { { "confidence", 0.93f } }, novel: false);
```

- `xyz` is in the frame of one of the dataset's maps (`umap3` here). The item shows
  when that map is shown, laid out alone.
- Its values are by field name. It is coloured, filtered and counted in the legend
  like the dataset's own items.
- A new item is white and larger, and fades into an ordinary point over
  **Live Fade** seconds. A novel one stays marked.
- `MoveLive` gives new places after a refit. `RemoveLive` takes one away, and
  `ClearLive` takes them all away.
- Full pictures can also come from a script instead of an address: set
  `viewer.fullPictureFetch` (given an item's name and a view, it hands back the
  picture's bytes on any thread) and `viewer.fullViewsFromSource`. Picmap Live does
  this, asking the producer over Redis.
- Values can change while running: `ItemsWith(field, category)`, `SetCategoryOf(field, items,
  category)` (a new class is added; colours, legend, names and filters follow), `CountsOf(field)`,
  `SelectItems(items)`, `SetMapPositions(map, positions)`. Nothing is written to the data folder.
- A click on an added item, in the Picmap window, Game view or Scene view, holds it
  (`LiveHeld`, drawn large and white, framed) and raises `PicmapViewer.LivePicked`.
  `HoldLive(id)` holds one chosen elsewhere.
- Added items are not written anywhere. They go when the dataset is closed or the
  scripts reload.

## Computing a map here

Maps are precomputed by the exporters, and switching between them is how
method, settings and dimension change. In addition, **Compute a map here** (left
panel, and the Inspector) works a map out on the spot from the pictures
themselves (from the stored principal components when a dataset has none). A
picture that is a glyph gives its 28 x 28 levels at most. A colour picture gives
its red, green and blue planes kept apart, 16 x 16 each at most: three planes
are three measurements (three wavelets, three bands), not one brightness.

- **PCA**, 2-D or 3-D. The axes carry the share of the variance they hold.
- **t-SNE**, 2-D or 3-D, with its perplexity (van der Maaten and Hinton 2008, with
  the Barnes-Hut approximation of van der Maaten 2014): exact nearest neighbours,
  then 750 steps, shown as it forms. Colour pictures: a weight per plane, as for
  UMAP. On the 24,546 glitches: 70 to 85 s, and 76 % (2-D) and 78 % (3-D) of an
  item's ten map neighbours of its own class.
- **UMAP**, 2-D or 3-D, with its two settings (neighbours, minimum distance).
  The pictures are reduced to their 32 main components, each item's exact
  nearest neighbours are found there, and the layout is optimised from the PCA
  positions, as in McInnes, Healy and Melville (2018).

It runs on a background thread and the map is seen forming. On the 20,000
digits, on an Apple M-series laptop: PCA under a second, UMAP 2-D 12-15 s, UMAP
3-D 14-17 s. The result lasts until the collection is closed; nothing is written
to the data folder.

## Data folders

Written by `tools/picmap_export.py` (see its header for the format): `index.json`
(the list of datasets), then per dataset `dataset.json`, `maps/*.bytes`
(+ `.quality.bytes`), `fields/*.bytes`, `pcs.bytes`, `neighbors.bytes`,
`atlas_*.png`. The Picmap Writer adds to a dataset folder, never changing those
files: its maps in `maps/`, the feature spaces it keeps in `features/`, and its list in
`mappings.json`.

A data folder named in the viewer (its Data Root) but not on this machine - a copy of
the project without its data, which is not in the repository - is replaced by itself when
a `.picmap` in `share/` holds the dataset named: it is unpacked into `PicmapOpened/` (once)
and the viewer shows the same dataset from there, with nothing to do (the Console says so).
Otherwise it is said so in the Inspector and on the Picmap window's map, with two ways on: open a `.picmap` (one of the maps and values alone, without
the pictures, is a few MB and is enough: the project shares the Gravity Spy one,
`share/gravityspy.picmap` - the glitches through the MJ6K encoder, `gravityspy_mj6k`, which
`Assets/Scenes/Main.unity` shows - to drop on the Picmap window or the Inspector), or use the
project's own data (`Assets/StreamingAssets/Picmap`). A folder that is there but has no `index.json` is said
so too (one dataset's own folder: name the folder above it).

### A .picmap: maps already made, in one file

**Picmap > Export Dataset as .picmap...** writes the open dataset into one file, to take
to another machine and open there without computing anything again: a zip whose top
is a small data folder - its `index.json` and the dataset's folder (its maps - the UMAP
spaces made from its features, which cannot be made again without them - its values,
ids and neighbours), with the dataset it is placed on (its `reference`) when there is
one. A window first shows what it is to hold, to choose what is shared: the data folder's
datasets (the open one and the one it is placed on ticked, the others not), and in each,
part by part, its maps (those made here too), its values, its feature spaces, its
thumbnails and full pictures, its principal components, its nearest neighbours and its
other files, each with what it weighs; a dataset's items (`dataset.json` and their names)
always go with it. A map, a value or a feature space left out is taken out of the
`dataset.json` written as well (a default map or colouring left out gives way to the first
one kept; components or neighbours left out, it says it has none); with nothing named in it
left out it is written as it is, byte for byte. At first it holds everything but the
pictures (the Gravity Spy glitches: 7 MB, against hundreds with them), shown as points coloured by
their values, with the live detections placed on them; its buttons take the usual ways at
once - **Maps and values** (nothing else), **No pictures**, **With thumbnails**,
**Everything** - and it says when a dataset keeps no map, or is placed on one left out.

Each `.picmap` keeps a note beside its index (`picmap-pack.json`, never opened as data):
the data folder it was written from, by its path in the project, and what it left out.
**Picmap > Update Shared Packs...** writes each `.picmap` of `share/` again from that data
folder (else the one a viewer shows, a folder beside Assets with an `index.json`, or
`StreamingAssets/Picmap`; never `PicmapOpened/`, where the packs themselves are opened), as
the data are now: what it left out is left out again, a map, a value or a feature space
made since is taken, the dataset it is placed on is brought along, and pictures go in only
if it held them. It says, pack by pack, what would be added, changed or taken away, or that
it is up to date, and puts them in place only once asked; a pack whose data are not on this
machine is said so and left as it is.

**Picmap > Open .picmap...** (it starts in the project's `share/` folder, where the
`.picmap` files it shares are kept in the repository), a `.picmap` dropped on the viewer's
Inspector, the Picmap window or the Game view (from the Finder or the Explorer), or one double-clicked in the
Project window, shows the same window first - what the file holds, part by part, all of it
ticked: what is left out stays in the file - then unpacks what is chosen into `PicmapOpened/`
beside Assets (kept out of the repository; its `index.json` lists every dataset opened
so) and shows it. Nothing already opened is touched until the whole file has been read:
a cancel or a damaged file leaves it as it was. The same dataset opened again takes the
pack's files and keeps the others it has there (maps made here, `mappings.json`, and its
pictures while its items are the same ones: a pack of it made again with other items takes
away the thumbnails it does not bring); a dataset it is placed on that is already there is
kept as it is. Only plain folder names are taken from a `.picmap`, and nothing is written
outside them.

**Start from zero** (the viewer's Actions, with a dataset open) keeps the dataset's maps -
the space a live source places its detections in - and hides its points and takes away the
live ones so far: the live detections alone make the map, from the first one that comes.
**Back to the data** shows its points again. The viewer's Start Empty field, under Other, is
the same without taking the live points away: it only hides or shows the dataset's points.

### Adding a dataset, and a classifier (or any model) of your own

Picmap knows nothing of any particular data: a dataset is items, a picture for each
(optional), values for each (classes and numbers), and maps; where a map comes from is
whatever its settings say. Three steps, all from Unity:

1. **The dataset**: Picmap > New Dataset (below), or the Writer's Dataset list,
   last entry: a folder or an archive of pictures, a CSV of their values, a features
   file. Or write the folder yourself in the format below, from any tool.
2. **Maps of the pictures** (no labels): the Picmap Writer, *Made From: The pictures*,
   a method (UMAP, t-SNE, PCA), Make. With three-plane pictures, every combination of
   planes is made, for the R, G, B layouts.
3. **Maps of a model's latent space** (or a classifier's last layer, an embedding...):
   run the model on your items outside Unity and save one row of numbers per item:
   `.npy` (`np.save("latent.npy", Z)`, `Z` of shape n x d, in the dataset's order - the
   order of `ids.json`), a `.csv` whose rows start with the picture's name (any order:
   matched by name - its path in `ids.json`, its file name, with or without extension),
   or float32 `.bytes`. Give it to New Dataset (*Features*), or to the Writer (*Made
   From: A features file*, then **Keep it in the dataset**): it becomes a **feature
   space** of the dataset, kept in its folder, chosen from *Made From* from then on and
   made by Make Everything. Keeping it again under the same name replaces it (the model
   trained further). Each column is standardised; the map itself uses no labels - but
   a classifier's features were learnt from labels, so its map shows the classes it
   was trained on (name it so: "trained on ...").

```python
# a latent space for Picmap, matched by name
import csv, json
ids = json.load(open("Assets/StreamingAssets/Picmap/<dataset>/ids.json"))
with open("latent.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["file"] + [f"z{k}" for k in range(Z.shape[1])])
    for name, z in zip(ids, Z): w.writerow([name, *z])
```

**Finding a new mapping**: a mapping made with the Writer is put first in the list and
shown as soon as its first map is made. The Writer's list says each mapping's group
and marks the one shown (*shown*); *Show* shows any other.

**Make Everything** (Writer): with the usual settings (UMAP 15 neighbours / 0.1, t-SNE
perplexity 30, PCA), whatever is not made yet - the pictures by the three methods, each
plane combination, 2-D and 3-D, and the features file (if one is set) by the same three.
After it every mapping, layout and plane switch shows at once: nothing is computed while
looking. A features file of 10 numbers per item for 24,546 items: 6 maps in 55 s.

**A model inside the RGB cube**: Inside > Another mapping puts any other mapping's 3-D map
(a classifier's UMAP, say) inside the cube whose walls are the pictures' R, G and B maps;
an item held is joined by straight lines to its places on the three walls.

The mapping list groups them by where they come from ("Pictures R, G, B (no labels)",
"Classifier features"...: the first words of their maps' settings, when they name a
source - features, pictures, labels, an embedding, a latent space; maps whose first
words are only a setting, "15 neighbours", are together under "The dataset's maps"); the Writer renames,
reorders and hides them, and renames a group under "Group Names" (kept in
`mappings.json`: `groupFrom` / `groupTo`).

### A dataset of your own

**Picmap > New Dataset** (also: the Picmap Writer's "New Dataset from
pictures..."): any pictures, nothing specific to one kind of data.

- **Pictures**: one .png, .jpg or .tif per item (TIFF: 8, 16 or 32-bit, float too, grey, RGB or a
  palette, uncompressed, LZW, Deflate or PackBits; deeper than 8 bits is stretched over the picture's own
  range; the first page of a multi-page file) - a folder (*Folder*), its subfolders too, or
  an archive (*Archive*: .tgz / .tar.gz, .tar, .zip; unpacked into a temporary folder
  while the dataset is made, then removed). Read in path order. Each picture's name is
  its path inside the folder or archive ("7/img_123.png"; a single folder wrapping
  everything, as archives often have, is left out), kept in `ids.json`.
- **Subfolders Are Classes**: pictures sorted into subfolders (`cat/`, `dog/`... or
  `0/` ... `9/`): the subfolder is a class, the field `folder`.
- **Values (CSV, optional)**: first column the picture's name (its path, or its file
  name with or without its extension), then one column per value, a header row first. A column of
  numbers is a value (coloured on a scale); any other column is a class (coloured
  by class, named on the map) - as is a column of whole numbers taking 30 values or
  fewer (a digit, a class code). An empty cell: no class / the lowest value.
- **Features (optional)**: a model's latent space - one row per item, as in step 3
  above -, kept as the dataset's feature space under *They Are* ("latent"). A file
  that does not fit the pictures (rows missing, names not found) stops the dataset
  before anything is written, saying why.
- **Pictures are**: *Colour*, or *Bright shapes on dark* (digits, glyphs: kept as
  their brightness and tinted by class, as MNIST is).
- **Planes**: only for colour pictures whose red, green and blue are three
  different measurements laid over one another (three filters, three time scales):
  their names. Mappings are then made per plane and per pair of planes, and the
  viewer gets its plane layouts (side by side, RGB box) and switches.

It writes a dataset folder in `Assets/StreamingAssets/Picmap/<name>` - the same
files the exporters write, listed below - with a first map, the pictures' main
components (PCA, 2-D and 3-D), and adds it to `index.json`. The Writer then makes
UMAP and t-SNE mappings of it. Tested: 2,000 MNIST digits as .png + a CSV of their
labels: the dataset in 2 s, a UMAP mapping (2-D and 3-D) in 4 s.

**MNIST** (the demo) was written by the Python exporter from the MNIST files: the
digits as bright shapes on dark, the class `digit` and the value `ink`. The same
dataset can be made here from MNIST as pictures and a CSV `file,digit,ink`.

### The format

A data folder holds `index.json` - `{"datasets": [{folder, name, mode, n, about}]}`,
`mode` "standard" or "outreach" - and one folder per dataset with `dataset.json`:

| key | what |
|---|---|
| `format`, `folder`, `name`, `mode`, `about`, `n` | 1; the folder's name; as in index.json; `n` items |
| `fields` | `[{name, title, about, type, log, categories, min, max, file}]`: `type` "category" (file: int32 per item, the class's index in `categories`, -1 none) or "number" (file: float32 per item, `min`..`max`, `log` for a log scale) |
| `maps` | `[{name, title, method, dims, settings, group, options, set, file, quality}]`: file float32 x, y, z per item (z 0 for 2-D); `group` "" a main map, "settings" a variation, "planes" made from the pictures (`set`: its mapping); `quality` < 0: not measured |
| `atlases` | `[{file, tile, columns, rows, first, count}]`: PNGs of `tile` x `tile` pictures, row by row from the top left, items `first`.. `first+count-1` |
| `glyph` | true: pictures are white on transparent, tinted by class |
| `channels` | 3 names when red, green, blue are three planes; else empty |
| `picture_axes` | optional: `{file, x: {title, unit, log}, y: {...}}`, file float32 left, right, bottom, top per item (what each picture's edges stand for, e.g. time and frequency) |
| `default_map`, `default_color` | the map shown first; the field that colours it |
| `timelines` | optional: `[{name, maps, colors, labels, arrival, until}]`, each played or dragged at the foot of the map: per step a map (fewer maps than steps: the last one stays), a colouring field and a name. `arrival`: a number field, when each item comes onto the map; items with no value (NaN) are there from the start, and with none the map starts empty. `until`: per step, the arrival reached (default: step 0 before the first arrival, then evenly to the last). The first form, `timeline`, `timeline_colors`, `timeline_labels` (three lists), is one more timeline |
| `choices`, `n_choices` | the labels one can give items (the first `n_choices` are classes) |
| `n_pcs`, `pc_variance` | optional: `pcs.bytes`, float32 `n_pcs` main components per item, and their shares of the variance |
| `k_neighbors` | optional: `neighbors.bytes`, int32 `k_neighbors` nearest items per item |
| `features` | optional: `[{name, title, about, dims, file}]`, the items' feature spaces (a model's latent space...): file float32 `dims` numbers per item. The Writer keeps the ones it adds in `mappings.json` (`features`), their files in `features/` |
| `full_image_url`, `full_image_views`, `full_image_titles` | optional: where each item's full-resolution pictures are, e.g. `"http://localhost:8765/item/{id}/view/{view}.png"`. `{id}` is its name in `ids.json`, URL-encoded; `{index}` is its number; `{view}` is each of `full_image_views`, shown as `full_image_titles`. A web address, a path beginning with `/`, or a path relative to the dataset's folder. The Item panel fetches them for the item held, in the editor too, and keeps the last 48 |

Beside it, optionally, `ids.json`: a list of the items' names (the pictures' paths), by
which values and features files are matched to the items.

## Licences

- The package's code, including the PCA, UMAP and t-SNE implementations in
  `PicmapCompute.cs`, is original, written from the published papers, and carries
  no third-party code. It depends on
  Unity modules only (IMGUI, ImageConversion, UnityWebRequest, JsonSerialize).
- The demo data `mnist` is derived from MNIST (LeCun, Cortes, Burges),
  CC BY-SA 3.0: demo use with attribution, shown in the collection's `about`.
- The `shape_*` demo collections are generated point clouds.

## Automatic labels (the glitches dataset)

`tools/picmap_add_auto_labels.py` adds the results of `auto_label.py` to a dataset:
the fields `auto_label`, `how` (seed, propagated, rule, era, suspect),
`cluster`, `unexplained`, `confidence`, `gps_day`, and the two UMAP layouts of its
figures (`auto_umap2`, `auto_free2`). The dataset then opens on the figure
"automatic label"; **Colour by > how** gives "how each label was obtained". Its
header says what the exporter needs to do this itself.

## Status against the feature list

Verified means seen working: the real windows, Game view and Scene view were
opened in Unity 6000.0 (URP, new input system) on a copy of the project, driven
with mouse events, and their pixels saved and looked at; plus edit- and play-mode
tests. "Written" means the code is there and has not been exercised that way.

- Datasets: list with preview, drop-down, Inspector, script: verified.
- Dots or pictures, tinted glyphs, fine points, glow, lighten for pictures on
  black: verified.
- Switch map (drop-down, buttons), animated, 3-D with its box: verified.
  Auto-rotate: verified; **its speed has no control yet**.
- Any principal component on any axis: written.
- Filters (numbers, categories; Inspector, map, legend, names): verified on the
  glitches. 5,812 of 24,546 passed run O3a/O3b, H1, confidence ≥ 0.9 and not
  Blip, the same count as reading the data files directly.
- Items added while running: verified with 400 added items. Each was drawn new and
  then faded, shown only on its own map, and filtered (316 and 27 passed, as
  expected). Picking an added item with a mouse event in the Picmap window, and holding
  one chosen elsewhere: verified. The tag under the mouse and picking in the Scene
  view: written, not exercised.
- Full-resolution pictures: verified against a local test server on the glitches.
  Ids are URL-encoded (`test%2F1080Lines_000028.png%231`), each picture is asked
  for once, a 404 shows in place with "ask again", and views show all side by side
  or one large.
- Colour by any field: verified. By your labels, by map quality: written.
  Legend drawn, verified; its buttons written.
- Class names; axes with ticks, values, names: verified.
- Click (the exact item), rectangle with Shift accumulating, a whole class,
  highlighting a collection: verified. Lasso, "+ nearest neighbours": written.
- Selection contents (bars), thumbnails; the strip ordered by time: verified.
  Average picture: written.
- Collections: made, named, kept across sessions, highlighted: verified.
  Export: written.
- Labelling: buttons drawn, verified; saving written.
- Per-colour strength and overall brightness of the pictures, live; the picture
  on a fixed upright range; each colour's share: verified. **Variations of an
  item's picture: not done.**
- Item panel, card under the mouse, zoom about the mouse: verified.
- Compute PCA / UMAP here: verified by tests (before the change to three colour
  planes for colour pictures; that change is written, not re-measured).
- Outreach: a shape flattening into its map, and a standard dataset going from
  3-D to flat: verified at the slider's two ends and half-way. Dragging the
  slider, play: written.
- The four scenes' interfaces in the Game view: verified. One window per part in
  the editor: Map, Settings, Selection, Strip verified; Legend, Item written (same
  code as the panels seen in the Classic interface).
- Scene view: black backdrop, axes texts, first click selects, the Item overlay
  following the mouse, a click holding the item while the mouse moves on, no
  selection outline: verified. Shift + drag there: written. The Item overlay in
  the Picmap window: verified; the other overlays written (same panels).
- **Histograms of a value for the selection against all items; side-by-side
  comparison of two selections; lines joining items (chains); a time series
  beside the strip: not done.**

Scale (the `glitches` dataset, 24,546 items with 48 x 48 pictures, editor, Apple
M-series laptop, measured before the shader change): opening 1.7 s (blocks the
main thread while the atlases are decoded); a frame where every item moves 3-4 ms
on the CPU; the item under the mouse 1.9 ms per mouse move; recolouring 5 ms.

Known weak points

- Colour alone cannot tell ten or more classes apart (measured: the ten hues fail
  an all-pairs colour-vision check), so classes are always also named. Past 10
  classes the hues repeat lighter, then darker.
- Under URP with linear colour, Unity draws immediate-mode interface lighter in
  the Game view than it is: the buttons and the pictures in the panels look
  paler there than in the editor's windows. The map itself is exact everywhere.
- Opening a dataset decodes its atlases on the main thread.

### Changes the exporters would need

- For "variations" of an item's picture: per collection, a list of variation
  names and one atlas per variation with the same tiling
  (`atlas_<k>_<variation>.png`).
- For the automatic labels: `auto_label.py` saving `kinds` in `arrays.npz`, and
  the exporter writing the fields and maps that `tools/picmap_add_auto_labels.py`
  writes now.
- `ids.json` (one source id per item) is written and not read yet: it belongs on
  the item's card and in the export file.
