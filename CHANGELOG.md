# Changelog

All notable changes per implementation ticket. Format based on Keep a Changelog.

## [Unreleased]

### T-45 follow-up · Repository ready for a remote
- `release.ps1` restores the last release from its version tag if `geoshift-releases` is missing. Before, it would have
  started over without any compatibility check.
- Files are byte-exact in every clone (`.gitattributes`); world backups (`.bak`) are no longer tracked.

**How to use:** `git push --follow-tags`; on another PC follow *On another PC* in `README.md`.

## [0.2.0] - 2026-12-27

### T-45 follow-up · Clean releases and classic asset
- Releases contain no development files any more: no benchmarks and *Development* menu, benchmark and trace recorders,
  tests, ticket demo scenes or developer notes. **Breaking** for projects that used one of them.
- Each release is also a classic asset, `Geoshift-x.y.z.unitypackage`, which installs to `Assets/Geoshift`. The release
  check switches a project from the package to the asset and opens its worlds.

**How to use:** release as before; import the `.unitypackage` from `geoshift-releases`. Updating: see
`Documentation/index.md`.

### X-2 · Script icon and plain new assets
- Scripts and Geoshift assets show an icon for their area: world, materials, zones, foliage, objects, prefabs (object
  sets), map, map markers, brushes, wind and settings; other scripts show a code icon. The icons are not drawn in the Scene view at
  objects with Geoshift components (switched off once per project; the Gizmos menu can switch it on).
- New assets start with one slot instead of premade content: a *Material Palette* with one grey entry, a *Zone Schema*
  with one placeholder property, a *Material Rule Set* with one rule. The same applies to *Create Zone Schema* in the Zones
  window, the new rule set button and *Reset* of a palette. Existing assets do not change.
- Fixed: *Material Rule Set* assets and *World Interest* components had no script file of their own, so Unity could not
  load saved ones again.
- New worlds use palette entry 0 as base material (before: 1), so a one-slot palette covers the ground.
- Materials 0 to 7 that a palette does not have show its first entry instead of grey.

**How to use:** create an asset with *Assets > Create > Geoshift* and add entries as needed.

## [0.1.0] - 2026-12-25

### T-45 · Package and releases
- Geoshift is now a Unity package, `com.fabiankopetzky.geoshift`. The source stays in `Assets/LowPolyWorldbuilder`;
  `release.cmd` (or `./release.ps1`) builds the package from the last commit, checks it and publishes it to the Git
  repository `geoshift-releases/geoshift.git` next to the Unity project.
- A release stops if it would break projects using the previous one: removed assets or changed GUIDs, runtime API,
  serialized fields, enum values, shader names and properties. It also opens and bakes worlds made with the previous
  release, runs the tests against the installed package, and builds and runs a player.
- *Tools > Geoshift > Update Package* (only in the package) installs the newest release.
- Builds with a world set *Project Settings > Graphics > BatchRendererGroup Variants* to *Keep All*, so foliage is
  visible in projects that never changed that setting.
- After a tool update, the next bake rebuilds the whole world once instead of reusing data of the old version.

**How to use:** commit, double-click `release.cmd`, and wait for "Released Geoshift x.y.z". In the other project, choose
*Install package from git URL* in the Package Manager once and enter the printed URL; later, *Tools > Geoshift > Update
Package*. See `Documentation/index.md` for updating and `README.md` for the options of the release script.

### T-28 fix · Foliage transparency in player builds
- Grass and other cutout foliage no longer has a black background in builds: the alpha clip variants of
  `Geoshift/FoliageLit` were stripped because only materials converted at runtime use them. The same fix covers
  instanced objects with cutout materials. **How to use:** nothing to set up; build the player again.

### T-43 · Performance hardening and large-world support
- **Floating origin** (WA-09): `world.Origin.Shift(delta)` moves Unity's origin through the world, so a player who
  travelled far stays near Unity's origin with full precision (no vertex jitter, stable physics). Terrain, collision,
  distant terrain, foliage, objects, elements, registered dynamic objects, point interests and area watches follow;
  streaming does not reload anything. `OnShifted` reports the delta for your own objects; `AutoShiftDistance` shifts by
  itself (off by default). All runtime API positions stay Unity space; `Origin.ToWorld/ToUnity` convert for saving.
- **Damaged or missing chunk data** (NF-Q03): archives carry per-blob checksums. A damaged chunk logs one clear error
  (chunk, layer, reason, archive, "bake the world again"), is skipped and the rest of the world loads; a missing or
  damaged archive fails the load with a clear exception. Older archives still load. *Validate* reports damaged blobs.
- **Reference world and performance report**: *Window > Geoshift > Development > Run Reference World Benchmark (T-43)*
  generates the 4 × 4 km reference world of requirements 6.1 (mountains, cliffs, overhangs, caves, 1.5 million foliage
  instances, 20,000 objects, 40 zones, markers), bakes it, measures the editor, builds and runs a Windows player that
  adds 200 dynamic objects, and writes `Docs/Benchmarks/T-43_ReferenceWorld.md`. `PERFORMANCE.md` lists every NF-P target
  as pass or fail with the measured value.
- **Far terrain drawn merged** (NF-P02): chunks at LOD2 and coarser are drawn through one renderer per group of 4 × 4
  chunks (8 × 8 at LOD3), which cuts terrain draw calls several times over at the default 1,500 m radius. LOD switches and
  cross-fades look as before. `TerrainLayer.MergeFromLod` (above the last LOD turns it off), `MergeGroupChunks`,
  `MergedGroupCount` and `MergedChunkCount` tune and report it.
- **Foliage and objects drawn indirectly** (NF-P02): each visible part and LOD is one indirect draw per pass instead of
  one per 256 instances. `InstanceBatchRenderer.IndirectDraws` switches back where indirect arguments are unsupported.
- **The World Scene opens at once** (NF-P06): the editor loads the terrain field in the background, nearest to the Scene
  view first ("Loading terrain: N tiles left" in the Scene overlay). Tools, raycasts and edits load what they touch
  first; the bake, *Validate*, *Map Capture* and whole-world commands load the rest. Loaded tiles are never unsaved changes.
- Allocation fixes found by the GC audit: collider proxy release, LOD cross-fade property blocks, pooled chunk record
  lists, and freezing dynamic objects no longer allocate.
- **Faster bake after an edit** (BK-09): the bake lists the existing chunk blobs once instead of checking each file, and
  reuses the collected object registry while no object changed (any recorded change, asset import, scene change or
  moved transform collects again). A bake after a small edit of the reference world takes about 4 s instead of 11 s.
- **Smoother streaming**: turning the camera in place no longer rescans every layer, and a rescan after moving runs one
  layer at a time within the frame budget. `ChunkStreamer.IsIdle` and `IsScanPending(layer)` tell when streaming has
  settled. The instanced renderers keep their culling scratch instead of allocating it per pass.
- `WorldInstance.LastTickMilliseconds` (profiler marker `LPW.World.Tick`) and `InstanceBatchRenderer.LastFrameCullMilliseconds`
  give the world's main-thread cost per frame. `WorldInstance.LastTickPhases`, `DynamicsSystem.LastTickPhases` and
  `InstanceBatchRenderer.LastFrameFinishMilliseconds` split it into parts. `Debugging.WorldBenchmarkRecorder` measures a world in any World Scene.
- Opt-in audits on the reference world (`PerformanceAuditPlayModeTests`, Explicit): zero GC per frame with every layer
  active, 50 load/unload cycles without leaks, triangle and draw-call budget at default radii.

**How to use:** for a large world, call `world.Origin.Shift(player.position)` when the player is far from Unity's origin
(for example beyond 2 km), and in `world.Origin.OnShifted += delta => ...` move what the world does not own (your
player if it is not a registered dynamic object, the camera rig, particle systems). Or set
`world.Origin.AutoShiftDistance = 2000` to let the world do it around the streaming transform. Store positions with
`world.Origin.ToWorld(position)` and restore them with `ToUnity`. To check performance, run the reference world benchmark
from the menu (about 15 minutes, needs the Low Poly Nature Pack - Lite) and read `PERFORMANCE.md`; then run the audits with
`./run_tests.ps1 -Platform PlayMode -Filter PerformanceAuditPlayModeTests`. A chunk error in the Console names the
archive: bake the world again to repair it. When a large World Scene opens, you can edit around the Scene view while the
rest of the terrain loads; whole-world commands wait for it.

### World extent tools and foliage/object visibility
- New World window tab **World Extent** with *Add Tiles* and *Remove Tiles*: grow or shrink the world tile by tile in
  the Scene view instead of through code (DECISIONS X-1).
- *Add Tiles* shows translucent ghost tiles with a "+" around the world (sides and corners), at the height of the
  terrain they join. Click one to add it: it starts flat at the base height and blends into its neighbours over the
  *Blend width*. One undo step.
- *Remove Tiles* highlights the tile under the mouse in red. Clicking asks first and lists what goes with it: the tile's
  terrain, foliage, placed objects and zones. One undo step brings everything back; saving deletes the tile's data files.
  The last tile cannot be removed.
- Foliage tab: *Show foliage in the Scene view*. Objects tab: *Show objects in the Scene view*. Both are editor-only
  (Scene visibility); Play Mode, the Game view, bakes and builds are not affected. Also listed in the Debug tab's View
  card, and hidden by the *Interior Only* preset (DECISIONS X-2).

**How to use:** open *Tools > Geoshift > World* and pick the **World Extent** tab (the square-with-plus icon). Click
*Add Tiles*, then click any ghost tile in the Scene view; set *Blend width* in the tool settings first if the new tile
should join more softly or sharply. To shrink, click *Remove Tiles*, hover a tile (it turns red) and click; confirm the
dialog. Ctrl+Z undoes either. Save (Ctrl+S or the World window's Save) writes the tile list and the data together.
The tools are also in *Tools > Geoshift > World Extent*. To declutter while sculpting, untick *Show foliage in the Scene
view* (Foliage tab) or *Show objects in the Scene view* (Objects tab).
### Rocky shading style
- New world shading style **Rocky**: stylised low-poly rock. The surface breaks into larger flat faces that meet at
  clean edges with a thin chamfer, and some faces are chipped into groups of smaller facets. Unlike the other styles
  this changes the mesh (vertices move onto facet planes, at most 2.5 m), not only the shading; the bake, colliders,
  LODs and the far terrain use the same mesh, so what the editor shows is what ships.
- Four settings on the world asset, used only in the Rocky style: *Rock Facet Size* (mean size of the large faces,
  2–16 m, default 8), *Rock Relief* (how strongly faces tilt against each other), *Rock Detail* (how much is chipped
  into smaller facets) and *Rock Bevel* (crisp to wide chamfers).
- Rocky meshes without vertex jitter (the facets already break up the grid).
- Changing the style or a rock setting remeshes the editor view at once; the next bake rebakes the terrain (worlds that
  stay in another style keep their bake).

**How to use:** select the world asset, set *Shading Style* to *Rocky* and tune *Rock Facet Size*, *Rock Relief*,
*Rock Detail* and *Rock Bevel* while watching the Scene view. Larger facets and lower relief give calm, blocky slopes;
smaller facets and more detail give rough scree. Field picking (brush cursor, foliage and object placement) still uses
the unchiseled surface, so things may sit up to a few decimetres off the visible facets.

### Rename · Geoshift
- The tool is now called **Geoshift** wherever you see it: menus (Tools > Geoshift, Window > Geoshift), Create and Add
  Component menus (Geoshift/…), Project Settings and Preferences pages, shortcuts (Geoshift/…), window and overlay titles,
  console messages ([Geoshift]) and the shader names Geoshift/Terrain and Geoshift/FoliageLit.
- Nothing serialized changes: class names, namespaces, assemblies, folders and file IDs stay, so scenes, worlds and
  materials keep working. Custom key bindings of Geoshift shortcuts need to be set again (their ids changed).

**How to use:** everything is where it was, under *Geoshift* instead of *Low Poly Worldbuilder*.

### T-42 follow-up · Editor feedback
- Shift + mouse wheel changes the brush size; while placing single objects it scales the object.
- Tool-specific settings (Erode, Cave, …) come first and the World window scrolls them into view.
- Region tool buttons work (its panel moves into the World window while that is open).
- World tools are gone from the Scene view Tools overlay; use the World window.
- The material swatches show for sculpt tools only with *Sculpt with active material* on.
- Smoother, more natural material borders: per-vertex material from all surface voxels, perceptual colour mixing and
  noise-shaped borders (palette *Border Noise* and *Border Noise Size*, also in World window > Materials > Blending).
- Zones: show or hide every zone, or single zones with the eye in the Zone window list.
- Where three materials meet, every one keeps its share (no more triangle-shaped seams). The first bake after the
  update rebakes everything once (new terrain blob format).

**How to use:** hold Shift and scroll in the Scene view to size the brush (or scale the next object in Place Objects,
Click mode). Tune material borders in World window > Materials > Blending (0 = old linear blend). Hide zones with
*Show zones* (Zone window toolbar or World window > Zones) or the eye per zone.

### T-42 · Editor workflow polish
- **World window** (Tools > Low Poly Worldbuilder > World, also Window > Low Poly Worldbuilder > World): all tools and
  world settings in one dockable window. Icon tabs on the left (Overview, Terrain, Materials, Foliage, Objects, Zones,
  Map, Bake, Debug); in each tool tab the tools sit as icon tiles in groups (Terrain: Sculpt, Shape, Detail, Select &
  measure; Materials: Paint, Fill & rules, View; Foliage: Brushes, Edit). The header shows the world, a status chip
  (Saved / unsaved tile counts / Working…) and Save; the card under it always names the active tool. The active tile and
  its tab are highlighted in the accent colour. While the window is open the tool overlays in the Scene view hide.
- **Symmetry** for every brush tool: mirror X, Z, both, a vertical plane at an angle, or radial N copies around a centre.
- **Pen pressure** to size and/or strength.
- **Stroke journal and crash recovery**: completed strokes are journalled to `Library/LPW/Recovery`; after a crash the
  next load offers to recover them.
- **Save workflow**: a world with unsaved edits marks its scene dirty, so Ctrl+S saves scene and world data together;
  unsaved tiles are outlined in the Scene view and the world root shows an *unsaved* badge in the Hierarchy.
- **Tidy hierarchy**; **Esc** leaves a world tool; **UiText** string table for UI text.
- Gate (tests): mirrored strokes give a mirror-symmetric terrain; a dropped (crashed) session recovers its journalled
  terrain and foliage strokes exactly; entering Play Mode with unsaved edits loses nothing.

**How to use:**
- Open Tools > Low Poly Worldbuilder > World and dock it next to the Inspector. Pick a tab on the left, click a tool
  tile; its settings appear under the tiles. Click the tile again, the ✕ on the active tool card or press Esc in the
  Scene view to leave the tool. Hover a tile for a description.
- Symmetry: in the tool settings open *Symmetry & pen pressure*, choose a mode, then *Centre at view pivot* (frame a
  point with F first). Blue dotted lines show the planes, blue rings the mirrored brushes.
- Pen: switch on *Pressure → size* or *Pressure → strength*; *At lightest pressure* sets the minimum.
- Save with Ctrl+S or the window's Save button. Orange (terrain) and green (foliage) outlines show unsaved tiles; turn
  them off in Overview > View. After a crash, Unity asks on the next load whether to recover the journalled strokes.
- Overview > Workflow > *Tidy hierarchy* sorts placed objects and markers under the World root.

### T-41 · World validator, bake report and chunk cost heatmap
- **World validator** (`Editor.Windows.WorldValidator`, Tools > Low Poly Worldbuilder > Validate World): runs every
  `IValidationCheck` (built in, plus any project class found through the type cache). Built-in checks: missing prefabs
  (missing prefab assets, missing scripts, foliage variants without prefab, foliage instances of a missing type), objects
  far outside the world, floating or buried objects, foliage hot spots (instances per 16 m cell), chunks over the triangle
  or instance budget (from the bake report), non-readable foliage meshes, foliage materials without instancing or Custom
  wind without the LPW wind code, and schema errors (palette, base material, tiles, missing or duplicate object GUIDs).
  Click an issue to frame and select it; *Fix* where available (snap to ground, thin hot spot, delete, enable Read/Write,
  enable instancing, remove missing scripts, new GUID), each one undoable; *Fix all*.
- **Bake report**: `BakeReport.json` next to the archive after every bake: chunk and blob counts, triangles, foliage and
  object instances, estimated draw calls and memory, budget warnings and the ten most expensive chunks. The bake manifest
  now keeps sections, triangles and instances per blob (manifest version 3: the first bake after updating rebakes all).
- **Chunk cost heatmap** in the Scene view, coloured by triangles, instances, draw calls, memory or estimated cost (blue
  cheap to red expensive), with the ten most expensive chunks labelled.
- Gate (tests): a missing prefab, a buried rock, a floating rock, a lost rock and 50,000 instances in one cell are all
  detected; snapping, thinning (one undo step) and deleting fix them. After a bake the report lists the dense chunk first
  with a budget warning, and the heatmap's hottest chunk is that chunk for instances, cost and draw calls.

**How to use:**
- Tools > Low Poly Worldbuilder > Validate World (from T-42 also in the World window's Overview tab): press *Run checks*.
  Errors come first. Click a row to see it in the Scene view; press its fix button or *Fix all*. Ctrl+Z undoes a fix.
- Bake the world (Tools > Low Poly Worldbuilder > Bake, from T-42 the World window's Bake tab). Under *Bake report* switch
  on *Cost heatmap*, pick the metric and opacity; use *Focus* on one of the most expensive chunks.

### T-40 · Rule-based material painting
- **Material rules** (`MaterialRule`, `MaterialRuleSet`, Create > Low Poly Worldbuilder): conditions on slope, altitude,
  curvature, enclosure (cave detection), a noise mask and a box, sphere or cylinder world mask, each with a soft edge; the
  output is a material and a blend strength. Rules apply top to bottom like layers. *New* creates a mountain preset (grass,
  rock on steep slopes, snow above the snow line, cave interiors).
- `RulePaintRunner` (runtime): Burst job over surface bricks in batches; curvature from the distance Laplacian; enclosure from
  16 rays over the normal hemisphere with early exit and per-cell sharing. `MaterialDeltaLog` keeps compact undo data.
- `RulePaintTask` (editor) applies a set to the whole world or the Region selection asynchronously with progress and cancel,
  as one undo step (`FieldUndoStack.RegisterBulk`, additive). **Rule Paint** brush tool paints the set with the brush.
- Preview: the region around the Scene view pivot is shown coloured by palette material while Rule Paint is active.
- Gate (tests and benchmark): a mountain is auto-painted by slope and height (100 % of scored voxels); the enclosure rule
  agrees with a hand-labelled cave world on 99.9 % of surface voxels; whole 4 × 4 km world in 3.9 s (slope and height) and
  8.2 s (with enclosure), undo exact (Docs/Benchmarks/T-40_RulePaint.md).

**How to use:**
- Tools > Low Poly Worldbuilder > Paint > Material Rules… (from T-42 also the World window's Materials tab): press *New*
  to create a rule set with the mountain preset, or pick one. Edit the rules (each condition has Enabled, Min, Max and
  Softness).
- *Apply to World* paints everything (progress bar in the window and the status bar, Ctrl+Z undoes it). *Apply to
  Selection* uses the Region tool's box. *Rule Brush* selects the Rule Paint tool: brush strength scales the rules, and
  the coloured preview around the view pivot shows what the set does (toggle *Preview in Scene view*).

### T-39 · Region operations, resample, protection and measurement
- **Region** tool: box or sphere selection with handles; duplicate, move (offset, rotation, scale), mirror X/Z, delete, fill, copy and
  paste at the cursor. Foliage, placed objects and zones inside travel along (toggles); objects get new GUIDs. `RegionCommands`
  and `RegionTransfer` (Editor), `RegionPasteOp`, `RegionFillOp`, `RegionClipboard` (runtime, trilinear resampling for rotation).
- **Protection volumes** (box, sphere, convex prism via API) in `TerrainField.Protection`, saved as `protection.lpwv`. Every
  `FieldOpJob`, the paint jobs and the final `PackJob` honour them, so no tool can change protected terrain.
- **Resample** (`FieldResampler`, window Tools > Low Poly Worldbuilder > Resample World): estimates bricks and memory, warns when
  going coarser (lossy), keeps a backup folder and offers *Restore backup*.
- **Measure** tool: height and slope under the cursor, pinned distance with rise and grade, optional height grid (`TerrainMeasure`).
- Gate (tests): duplicate and mirror of a mountain carry foliage, objects and zones and undo as one step; every writer (raise,
  level, terrace, erode, roughen, naturalize, stamp, ramp, delete, fill, paint) leaves the field hash unchanged inside a protection
  volume; resampling 2 m to 1 m to 2 m keeps the shape within one coarse voxel; measurements match analytic values.

**How to use:**
- Tools > Low Poly Worldbuilder > Region: click the terrain to place the selection, size it with the handles, set the toggles and
  use the panel buttons. *Protect selection* turns it into a protection volume.
- Tools > Low Poly Worldbuilder > Protection Volumes: list, switch on/off, rename, delete, add at the Scene view pivot.
- Tools > Low Poly Worldbuilder > Measure: hover for height and slope, click to pin a point, Shift+click clears it.
- Tools > Low Poly Worldbuilder > Resample World: enter the new voxel size, read the estimate, press Resample. Restore backup undoes it.

### T-38 · Advanced terraforming tools
- Six new tools in **Tools > Low Poly Worldbuilder**: **Terrace**, **Erode**, **Naturalize**, **Roughen**, **Path Ramp** and **Stamp**.
  Ops in `Terrain.Fields.Ops` (`TerraceOp`, `ErodeOp`, `RoughenOp` (also Naturalize), `RampOp`, `StampOp`), tools in `Editor.Tools`,
  settings in `BrushSession.Terraform` (`TerraformSettings`), one overlay section per tool.
- Terrace: stepped shelves at a height interval, shelf offset and riser share. Erode: thermal (talus angle) and hydraulic
  approximation, per dab or over a whole disc with progress and cancel. Naturalize: fractal detail, at most half a voxel.
  Roughen: Perlin, ridged or Voronoi noise, raise, lower or both. Path Ramp: road bed along a curve with cut and fill embankments.
  Stamp: sphere, box, capsule or cone, add, subtract or smooth union, with move, rotate and scale handles.
- Gate (tests): a 20° slope becomes shelves (most columns on a shelf, steeper risers); 30 erosion iterations cut the
  roughness of a rough sculpt to under 60 %; Naturalize changes the surface by at most 0.5 m plus tolerance and adds detail; a
  road between 8 m and 16 m follows its grade within 0.6 m, is flat across its width, cuts through a bump and fills a hollow, banks
  rise at the set angle and meet the terrain without steps; stamp volumes match the shapes; every tool is one undo step and
  keeps the mesh watertight.

**How to use:**
- Open a scene with a world, pick a tool from Tools > Low Poly Worldbuilder; the Brush overlay shows its settings.
- Terrace, Naturalize, Roughen: paint over the terrain (Shift smooths, Ctrl swaps raise and lower in Roughen). Terrace: set
  *Interval*; small *Risers* gives flat shelves with steep steps.
- Erode: paint for one iteration per dab, or tick *Region*, set radius and iterations and click once: the run shows
  progress in the overlay, Esc cancels and restores the terrain, and it is one undo step.
- Path Ramp: click nodes on the terrain (the node height is the road height), drag a node's radius handle for the width and
  move nodes up or down for the grade; Enter commits, Esc cancels.
- Stamp: click to place, W / E / R (or the overlay buttons) switch the move, rotate and scale handle; Enter commits, Esc cancels.

### T-37 · Map markers, runtime API and UI
- `Maps.MapMarkerType` assets (Assets > Create > Low Poly Worldbuilder > Map Marker Type): icon, colour, label style, category,
  min and max zoom, scale with zoom, clamp to edge, rotate with owner. List them on the map asset (`MapAsset.MarkerTypes`).
- `MapMarker` component (Add Component > Low Poly Worldbuilder > Map Marker) for markers and text labels in the World Scene,
  saved to `markers.lpwm` and baked into the archive.
- `world.Map`: `AddMarker`, `Remove`, `Move`, `Follow`, `SetVisible`, `SetDiscovered`, `SetText`, `WorldToMap`, `MapToWorld`,
  `GetMarkersInRect`, events. `WorldAsset.Map` is the captured map.
- UI Toolkit `MapView` and `MinimapView` (square or round, north-up or rotating), uGUI `MapViewUGUI`: pan, zoom, rotate,
  follow, click to world, markers, zone overlay with names.
- Gate: a marker added at runtime lands at the position the view maths gives, follows its transform and hides outside its zoom
  range; the UI Toolkit and uGUI controls put every marker at the same pixel; a 200-follower update and a view refresh allocate
  0 bytes per frame (tested).

**How to use:**
- Capture a map (T-36), create marker types, assign the map asset to the world asset (*Map*) and list the types on the map asset.
- Place `MapMarker` objects in the scene and save the world; or in code: `world.Map.AddMarker(type, player.transform, "You")`.
- UI Toolkit: `var map = new MapView { }; map.Map = world.Map; map.Fit(); root.Add(map);` for a minimap use
  `new MinimapView { Circular = true, Rotating = true, FollowTarget = player }`.
- uGUI: add *Map View (uGUI)* to a UI object, call `SetMap(world.Map)` and `Fit()`; set `FollowTarget`/`Circular` for a minimap.
- Click: subscribe to `MapClicked` (world x, z).

### T-36 · Map capture and Map asset
- Window > Low Poly Worldbuilder > **Map Capture**: pick the whole world or a rectangle, pixels per metre, tile size, one or
  more styles (Shaded, Material colours, Flat, Custom material), optional contour lines and light direction; the result is a
  folder of tiled PNGs (with mips) and a `MapAsset` (`Maps.MapAsset`) holding the layers and the world-to-map transform.
- `MapCapture.Render` / `CaptureToAssets` for scripts. `MapAsset.WorldToMap`, `MapToWorld`, `WorldToPixel`, `PixelToWorld`.
- Gate: a 4 × 4 km world at 1 px/m in 16 tiles: 4.6 s (8.2 s with PNG export and import). Pillars at known positions land
  within one pixel (tested at 1 and 2 px/m); tiles stitch exactly; styles differ; the custom material sees the palette colours.

**How to use:**
- Open a scene with a loaded world, choose Window > Low Poly Worldbuilder > Map Capture.
- Leave *Whole world* on (or enter a rectangle), set Pixels per metre (1 is a good start), tick the styles you need and press
  Capture. The map asset appears in the folder (default `Assets/_WorldData/Maps`).
- For your own look, tick *Custom material* and assign a material whose shader reads `_LPW_Color` (palette colours) and
  `_LPW_Data` (normal and height).

### T-35 · Zone hooks: tracker, volume blender and ambience
- `ZoneTracker` (Add Component > Low Poly Worldbuilder > Zone Tracker): `OnZoneEntered`, `OnZoneExited`,
  `OnZoneChanged` as C# events and UnityEvents (zone names), throttled (0.1 s) and with a hysteresis band (1 m).
- `ZoneVolumeBlender`: sets the weights of URP Volumes (optionally assigning a profile) from the zones' shares in the
  priority stack, with feather and a short fade.
- `ZoneAmbience`: crossfades looping ambient clips chosen by a zone property ("Ambient Audio"), no clicks.
- *Scatter by Rules* accepts a zone as its region. `ZoneIndex.MapEntries` gives zone outlines and labels for the
  map overlay (T-37). `ZoneIndex.GetStackWeights`, `GetZonesNear` and `GetZoneStackAt` for your own hooks.
- Gate: a tracked target walking back and forth across a border (four crossings, 0.3 m jitter on every step) raises
  exactly the enter and exit events of those crossings; ±0.6 m of jitter on a border raises nothing (and chatters with the
  band off); volume weights change continuously across the feather and sum to 1; a crossfade moves at most
  1/120 per frame at 60 Hz and always sums to 1; a zone scatters only inside its shapes (rotated box included).

**How to use:**
- Add *Zone Tracker* to the player: subscribe in code (`tracker.OnZoneEntered += ...`) or wire the UnityEvents in the
  inspector. `tracker.Current` is the highest-priority zone the player is in.
- Add *Zone Volume Blender* to any object, add one entry per look: the zone's name and a Volume (a global Volume with a
  profile and weight 0). Give the zone a feather (Zones window) so the look fades in over that distance.
- Add *Zone Ambience*, list the property values you use ("forest", "cave") with a looping clip each, and set the
  "Ambient Audio" property on those zones in the Zones window.
- Tools > Low Poly Worldbuilder > Foliage > Scatter by Rules: choose Region > Zone and a zone.
- Game code: `world.Zones.MapEntries` for outlines and labels.

### T-34 · Zones: data, authoring and runtime queries
- `ZoneSchema` asset (Assets > Create > Low Poly Worldbuilder > Zone Schema; starter template Temperature, Humidity,
  Danger Level, Ambient Audio) with float, int, bool, string, colour and enum properties, defaults, ranges and units.
  Custom types through `IZonePropertyType` and `ZoneTypeRegistry`. `WorldAsset.ZoneSchema` assigns it.
- `ZoneSet` / `ZoneDefinition` / `ZoneShape`: GUID, name, colour, priority, tags, parent, feather, several shapes per
  zone (polygon with a Y range, box, sphere, convex hull). Stored in `zones.lpwz`, saved with the scene.
- Bake: `ZoneBakeStep` copies the zones into the archive as one always-resident section (`BakeLayers.Zones`).
- Runtime: `world.Zones` (`ZoneIndex`): `GetZoneAt`, `GetZonesAt`, `GetZoneStackAt`, `GetProperty<T>`,
  `GetZoneById`, `GetZoneByName`; allocation-free, 64 m grid.
- Editor: Zone tool (draw and edit with handles), overlay with labels (View layer "Zones"), Zones window (filter,
  isolate, multi-select, duplicate, delete, frame, schema-driven properties), full undo.
- Gate: nested zones and a 3D cave zone under a mountain answer correctly (cave inside, mountain above); a feathered
  temperature changes smoothly and monotonically across a border; 200 zones answer in about 3.5 µs with no allocation;
  adding a schema property keeps existing values; the archive section round-trips and rebakes only on change.

**How to use:**
- Tools > Low Poly Worldbuilder > Zones > Zone Tool (or Window > Low Poly Worldbuilder > Zones for the list).
- Pick **Polygon**, click the border points on the terrain, press **Enter**: a zone appears with the next free colour.
  **Box**, **Sphere** and **Hull** work the same way (Box and Sphere place one shape per click; air placement from the
  brush overlay lets you place in the air). **Shift+Enter** adds the drawn shape to the selected zone.
- **Edit** mode: click a zone on the terrain to select it, drag its handles (yellow dots, "+" inserts, Delete removes; the
  cyan sliders move the Y range). The Zones window sets name, colour, priority, feather, parent, tags and properties.
  "Create Zone Schema" in the window gives a world the starter template.
- Ctrl+Z undoes every change as one step. In game code: `world.Zones.GetProperty<float>(position, "Temperature")`.

### T-33 · Queries, state deltas and snapshots
- Coarse lookup (RT-50): a new bake step writes a 4 m grid of top-surface heights and dominant materials per chunk
  (`BakeLayers.Coarse`), loaded with the world (about 1.4 KiB per chunk).
- `world.Terrain`: `GetApproximateHeight`, `GetApproximateSurface` (anywhere, loaded or not), `TryGetGroundPosition`,
  `TryRaycast` (physics where loaded, coarse elsewhere; `WorldRaycastHit.IsPrecise`), `IsPositionLoaded`,
  `GetChunkAt`, `ChunkToWorld`, `GetChunkRect`.
- `world.Objects` (RT-51, RT-61): an always-resident object index; `FindObjectsInRadius` and `TryGetObject` answer for
  unloaded chunks too; `SetEnabled(guid, bool)` hides Merged objects (triangles cut from the merged mesh), Instanced
  objects, GameObject-mode objects and spawn records, with their colliders; `GetInstance(guid)`.
- `world.Foliage` (FO-36): `QueryFoliage` (loaded foliage only), `TryGetInstance(collider)`, `Remove(instanceId)` and
  `Restore` (only that chunk is rebuilt, in the background).
- `world.State` (RT-60, DY-08): `Capture()` and `Restore()` of a `WorldStateSnapshot` (JSON and binary) with object
  states, removed foliage (re-matched by position after a re-bake) and dynamic objects' persistence data;
  `WorldLoadOptions.State` restores a save before anything streams in.
- `world.Events` (RT-52): chunk loaded/unloaded, layer chunk changes, area ready, settings changed, object enabled,
  foliage changed, state restored, dynamic object events, unloading. `WorldManager.OnWorldLoading`, `OnWorldLoaded`
  and `OnWorldUnloaded` (static).
- Object blob v3 (merge ranges): every object chunk re-bakes once.
- Gate: a chopped Merged tree and a removed foliage tree stay chopped across chunk unload and reload and across a
  snapshot restored in a new world session (254 B JSON, 97 B binary), and both regrow; approximate height within
  0.005 m of the true surface over 2,000 samples (1 m voxels); `FindObjectsInRadius` finds the tree in an unloaded
  chunk; events fire in the documented order (36 chunk loads, area ready, loaded; unloading, 36 unloads, unloaded).

**How to use:**
1. Re-bake once (*Tools > Low Poly Worldbuilder > Bake*, or enter Play Mode); the coarse lookup is a new bake step.
2. Query from code: `world.Terrain.GetApproximateHeight(x, z)` to place a far-away marker or spawn point,
   `world.Terrain.TryRaycast(ray, 500f, out WorldRaycastHit hit)` for line of sight beyond the collision radius,
   `world.Objects.FindObjectsInRadius(pos, 30f, list)` for quest targets in unloaded areas.
3. Change the world: `world.Objects.SetEnabled(guid, false)` for an opened gate or a chopped tree placed as an object;
   for foliage, `world.Foliage.TryGetInstance(hit.collider, out var id)` then `world.Foliage.Remove(id)`.
4. Save: `string json = world.State.Capture().ToJson();` (or `ToBytes()`). Load: pass
   `WorldStateSnapshot.FromJson(json)` as `WorldLoadOptions.State`, or call `world.State.Restore(snapshot)` later.
5. Events: subscribe in `WorldManager.OnWorldLoading` to `world.Events` to see every chunk from the first.

### T-32 · Dynamic objects, interest sources and collision guard
- `Dynamics.WorldDynamic` component and `world.Dynamics.Register(gameObject, mode, policy)` (DY-01, DY-02): modes Spawned,
  Tracked and Independent; unload policies Keep Chunk Loaded (pins the chunk, collision or full detail), Freeze (generic
  freeze plus `IWorldFreezable` callbacks to pause your own logic), Despawn (pool or deactivate, state kept, respawn at
  home) and Custom (`IWorldDynamicHandler`). Defaults in a `DynamicProfile` asset (Freeze for Tracked, Despawn for
  Spawned), set in `WorldLoadOptions.DynamicProfile`.
- Spawned objects (DY-02): World Dynamic objects with mode Spawned in a World Scene are baked as spawn records (prefab,
  home, GUID, parameters) and spawned by `DynamicSpawnLayer` when their home chunk loads.
- `ChunkMembershipTracker` (DY-04): updates every 0.2 s or after 2 m, capped per frame, 2 m hysteresis at borders;
  `Dynamics.OnEnterChunk` / `OnLeaveChunk`.
- Collision guard (DY-05): objects with *Needs Terrain Collision* are held kinematic until the collision under them is
  loaded, after spawn, resume and teleport (`Dynamics.Teleport` holds at once). For the player: `Dynamics.Guard.Hold`.
- `WorldInterest` component (DY-06, DY-07): extra interest sources with their own radii and velocity look-ahead.
- `IWorldPersistent` (DY-08) and `IWorldObjectPool` (DY-09, default: the world's prefab pool).
- Streamer: `Pin(chunk, layerMask)` / `Unpin` (additive contract change).
- Gate: 250 spawns and 750 teleports (182 into unloaded areas, 175 held until collision was ready): no rigidbody sank
  (worst 0.32 m, within the collider's voxel accuracy). A patrol across 11 borders under Keep Chunk Loaded: never
  frozen or despawned, collision under it at every step; under Freeze: frozen beyond the radius, resumed with its
  velocity (2 freezes, 2 resumes). A platform keeps its chunk loaded at all 180 steps across three borders. A Spawned
  crate spawns with its parameters (7), despawns holding 42 and respawns at home with 42.

**How to use:**
1. Add *World Dynamic* (Add Component > Low Poly Worldbuilder) to an enemy, vehicle or prop, or call
   `world.Dynamics.Register(go, DynamicMode.Tracked, UnloadPolicy.Freeze)` from code.
2. Pick the policy: *Keep Chunk Loaded* for things that must keep running far away (a moving platform, an escort),
   *Freeze* for enemies that should pause, *Despawn* for ambient props. Implement `IWorldFreezable` to pause your own
   AI or pathfinding, `IWorldPersistent` to keep state across despawns.
3. For level-placed enemies, set *Mode* to *Spawned* in the World Scene: they appear when their chunk loads.
4. Teleport with `world.Dynamics.Teleport(dynamic, position, rotation)`; the object waits until the ground is ready.
5. Add *World Interest* to a cutscene camera or a vehicle to load around it, with *Look Ahead Seconds* for fast travel.

### T-31 · Object placement tool
- *Tools > Low Poly Worldbuilder > Objects > Place Objects* (PO-01, PO-04): Click mode shows a ghost of the next object
  on the terrain or on other placed objects and places it on click; Brush mode scatters with a density and a minimum
  spacing while you drag. Random yaw, tilt, scale, align to normal and sink depth use the foliage controls
  (`TransformVariation`). Snapping: surface, grid, vertex. Each click or stroke is one undo step.
- `Objects.ObjectSet` asset (*Create > Low Poly Worldbuilder > Object Set*): weighted prefabs and their randomness. The
  *Objects* palette overlay picks a set or a single prefab, edits weights, and takes prefabs dropped onto it.
- Grounded flag (PO-08): objects placed with the tool on the terrain are grounded. When a terrain stroke leaves one
  floating or buried, a notice appears and *Tools > Low Poly Worldbuilder > Objects > Grounding* lists it with *Snap*,
  *Ignore* and *Snap all*. Nothing moves on its own. *Snap Selection to Ground* (Ctrl+Shift+G) works on any selection.
- Clear foliage under (FO-15): a World Object toggle (on for tool-placed objects). The object's footprint removes the
  foliage under it when placed or moved (same undo step) and keeps painting and scatter out.
- Gate: one stroke places 51 rocks: weights 3 : 1 gave 37 : 14, scale 0.50 to 1.96 (range 0.5 to 2), tilt ≤ 10°, 50
  distinct yaws, spacing ≥ 1.5 m, one undo removes all. Lowering the ground under a grounded rock lists it as floating
  (2.69 m) while it stays put; Snap fixes it; raising lists it as buried and Snap to ground lifts it. A 4 × 4 m hut
  clears the grass under it, the rest stays, and its footprint blocks painting.

**How to use:**
1. *Create > Low Poly Worldbuilder > Object Set*, or pick a single prefab in the *Objects* palette. Drag prefabs onto the
   palette's drop area and set their weights and the randomness (yaw, tilt, scale, align to normal, vertical offset).
2. Open a World Scene, select *Tools > Low Poly Worldbuilder > Objects > Place Objects*. In *Click* mode, move over the
   terrain to see the ghost and click to place. Switch *Mode* to *Brush* and drag to scatter (brush size as usual,
   *Density* and *Min spacing* in the palette).
3. Sculpt under grounded objects: the *Grounding* window lists those now floating or buried; press *Snap* or *Snap all*.
   Select objects and press Ctrl+Shift+G to snap them to the ground.
4. On a World Object, *Clear Foliage Under* keeps grass away from it, also after you move it.

### T-30 · GameObject-mode objects, asset provider and world elements
- Asset provider (D-4): the bake writes `<data folder>/Prefabs.asset` (`WorldPrefabRegistry`): the prefabs of
  GameObject-mode objects and elements, their tags, and the placements loaded by distance or always. The runtime reads it
  only through `IWorldAssetProvider` (default `RegistryAssetProvider`); set `WorldLoadOptions.AssetProvider` to load
  prefabs from Addressables or bundles instead.
- GameObject mode (PO-05, PO-09, PO-10): prefab instances stream as their prefab with transform, active state, layer and
  tag. Instances with content overrides get a generated prefab variant under `<data folder>/Prefabs`, shared by every
  copy with the same changes; one-off GameObjects get a generated prefab. Moving, rotating, scaling, renaming or
  retagging never creates a variant. `ObjectGameObjectLayer` places them from a per-prefab pool when their chunk loads.
- World elements (WE-01 to WE-08): `Elements.WorldElement` with the load rule With chunk, By distance or Always,
  light priority, particle prewarm and effect distance. Lights, particle systems, VFX, volumes, audio sources, reverb
  zones, probes and decals dropped into a World Scene get it automatically and move under `World/Objects`; global
  volumes load Always, looping audio By distance. `ElementLayer` handles By distance and Always placements, pauses far
  particle systems and runs the light budget (`World Settings > Max realtime lights` 32, `Max shadow-casting lights` 4).
- Play Mode hides and builds strip the authoring copies of streamed GameObject-mode objects too. Elements stay real
  objects in the editor.
- Chunk blob v2 (object revision 2): existing bakes rebake once.
- Gate: a light, particle system, local volume and audio source appear and disappear with their chunks; a By distance
  light loads 122 m away with its chunk outside the radius; 4 of 10 lights keep shadows (priority first); pooled
  streaming creates 4 instances and allocates 0 bytes over 60 ticks; overrides become 2 shared variants.

**How to use:** Drop a point light, particle system, audio source or local Volume into a World Scene: it moves under
*World/Objects* and gets a *World Element* component. In its inspector pick *Load Rule* (*With Chunk*, *By Distance*
with a *Load Distance*, or *Always*), a light *Priority*, *Prewarm* and the particle *Effect Distance*. Prefab instances
keep streaming as their prefab; change a material or a child and the next bake generates a variant in
`<data folder>/Prefabs`. Press Play: elements load with the player. Tune the light budget in *World Settings* (*Max
realtime lights*, *Max shadow-casting lights*) or at runtime through `WorldRuntimeSettings.Elements`.

### T-29 · Placed objects: records, batching and instanced rendering
- `Objects.WorldObject` (PO-02): stable GUID, batch mode (Auto, Merged, Instanced, GameObject), cull distance and the
  grounded flag. Dropping a GameObject with renderers anywhere in a World Scene adds it and moves the object under
  `World/Objects`, with a notice in the Scene view and the Console (undoable). Duplicates get a new GUID.
- Bake (PO-05, CH-05): `ObjectCollector` turns every active World Object into an `ObjectRecord`; objects with the same
  content share an `ObjectPrototype` (meshes, LODs, colliders). The registry is written to `<data folder>/Objects.asset`
  and referenced by the world asset. `ObjectBakeStep` writes one blob per chunk (archive layer 3): each object goes to
  every chunk it overlaps, Merged objects are combined per material in a Burst job. Auto picks Instanced for repeated
  prototypes, LOD groups and cull distances, Merged for unique pieces, and GameObject for anything with scripts.
- Runtime (PO-06, PO-07): `ObjectLayer` streams Instanced objects through the batch renderer (one batch per prototype
  and LOD, cull distances honoured) and merged meshes through pooled renderers; an object spanning chunks is drawn once
  (`ObjectInstanceTable`). `ObjectCollisionLayer` creates pooled collider proxies (Box, Sphere, Capsule, Mesh) only
  within the collision radius. GameObject-mode objects are baked and stream from T-30.
- Foliage colliders (FO-12): Foliage Types with *Collision* Capsule, Box or Mesh get pooled proxies near the player
  (`FoliageCollisionLayer`); grass never collides.
- Play Mode hides the authoring copies of baked objects while the baked ones stream; builds strip them.
- Shared: `Streaming.Colliders.ColliderTemplate`, `ColliderProxyPool`; `Streaming.Instancing.InstanceAssetCache`
  (material conversion and mesh baking, now also used by foliage).
- Gate:
  - A dropped rock is stored in chunk (1, 0), shows when that chunk loads, unloads with it and comes back with the
    pooled renderer reused; its collider follows the chunk.
  - 200 copies of a two-LOD rock: 1 prototype, 1 draw group with 2 LODs, all 200 drawn with 1 draw command.
  - A wall across a chunk edge is stored in both chunks and drawn exactly once whether one, the other or both are
    loaded (reference count = loaded chunks), with one collider; it stays when the other chunk unloads.
  - 64 rocks with colliders, collision radius 70 m: colliders exist only for chunks inside the radius (9 at the end)
    while all 64 are drawn; streaming objects and colliders allocates 0 bytes over 90 ticks.
  - Collidable trees: 145 capsules within 60 m, none for grass; all released when the chunks unload.

**How to use:**
1. Open a World Scene and drag a prefab (for example a rock) from the Project window onto the terrain. It moves under
   *World > Objects* and gets a *World Object* component (a notice says so).
2. Optional: in the *World Object* inspector pick a *Batch Mode* (Auto is right for most objects) or a *Cull Distance*.
3. Press Play. The bake before Play Mode includes the objects; they appear and disappear with their chunks, and their
   colliders exist only near the camera. Copies of one prefab draw as one instanced batch per LOD.
4. For trees that should block the player, set *Collision* (Capsule, Box or Mesh) on the Foliage Type and bake.

### T-28 · Foliage scatter rules, exclusion zones and ground colour
- Scatter by rules (FO-14): *Tools > Low Poly Worldbuilder > Foliage > Scatter by Rules* fills the whole world, a box
  or a polygon with a Foliage Type or Set. Rules: seed, density scale, slope, altitude and material filters (combined
  with each type's own), clumping and clump size. Running it again replaces the target's instances in the region; the
  same seed gives the same result. One undo step. `FoliagePainter.ScatterRegion` runs in parallel 32 m blocks.
- `FoliageExclusion` component (FO-15): a box or polygon prism where painting and scatter place nothing. *Clear Foliage
  Inside* in its inspector removes what is already there (one undo step). Handles edit the box and the corners.
- Ground colour blending (FO-35): Foliage Types get *Ground Blend* and *Ground Blend Height*. The base of each plant
  takes the palette colour of the ground it stands on (with the average of a textured entry). Repainting the ground
  re-tints the plants after the stroke. New grass types start at 0.6.
- Fix (T-24): foliage source materials with URP Surface Type *Transparent* (the pack grass) were drawn as opaque cards
  with a dark background. They are now drawn alpha-clipped at 0.5.
- `Foliage.FoliageVolumeShape`, `FoliageVolume`, `FoliageVolumeBuffer` (box and polygon volumes for jobs);
  `FoliageScatterRules`, `FoliageRegionScatterJob`, `FoliageLineSolver` (the shared surface search),
  `FoliageVolumeSelectJob`; `Editor.Painting.FoliageScatterCommands`, `FoliageScatterWindow`, `FoliageExclusionEditor`.
- Gate:
  - The *Forest Floor* set (pack grass and three plants, 4 : 1 : 1 : 1) over a 1 km² hilly region with clumping:
    2,109,404 instances in 3.4 s. The rerun replaces them in 3.1 s with an identical hash (30DEAF16877B1D89), and a
    fresh grid and a second test run give the same hash. Seed 8 gives a different layout of the same density
    (2,104,974).
  - A rotated box and a polygon exclusion keep 0 instances inside (6,743 in a ring around the box). Painting over a
    volume leaves it empty; *Clear Inside* removes both types inside it.
  - Grass on red soil renders red at the base (mean chroma r 0.57, b 0.13). After the ground is repainted blue, the
    stroke-end refresh re-tints it (r 0.19, b 0.52) (Logs/LPW/Screens/T-28_Ground_*.png). Scatter, re-scatter and
    clear undo and redo exactly.

**How to use:**
1. Open a World Scene. Open *Tools > Low Poly Worldbuilder > Foliage > Scatter by Rules*.
2. Choose a *Foliage Set* (for example a Forest Floor set made with *Create > Low Poly Worldbuilder > Foliage Set*) or a
   single *Foliage Type*.
3. Pick the region: *Whole World*, *Box* (drag the green box handles in the Scene view, or *Centre on Scene View*) or
   *Polygon* (drag the corners; Shift+click on the terrain adds a corner).
4. Set the rules: seed, density scale, slope, altitude, allowed materials, clumping (0 even, 1 patchy) and clump size.
   Press *Scatter*. Press it again with another seed for a new layout; Ctrl+Z undoes it.
5. Keep foliage off roads and buildings: *Add Component > Low Poly Worldbuilder > Foliage Exclusion* on any
   GameObject, choose Box or Polygon and size it with the handles. Painting and scatter skip it. *Clear Foliage Inside*
   removes plants already there.
6. Ground colour: on a Foliage Type, raise *Ground Blend* (0.4 to 0.8 suits grass) and set how far up it reaches with
   *Ground Blend Height*. Paint the terrain under the grass and watch the base colour follow after the stroke.

### T-27 · Wind system
- `Wind.WindSystem` (WI-01, WI-02): global wind (direction, strength, gust speed, turbulence, gusts, gust frequency,
  gust size) plus up to 16 zones, written as global shader data. Time and global wind go up every frame; the zone array
  only when a zone changed. Gusts come from a generated tileable noise texture (`_LPW_WindNoise`, from `Core.Noise`).
  No work per instance, no allocations.
- `WorldWindZone` component: box, sphere or global override, blowing along its forward axis, with strength, speed,
  turbulence, gust, falloff, priority and Additive or Override blending. Gizmos show the volume, falloff and direction.
- `Shaders/Include/LPWWind.hlsl` with the modes Grass, Bush and Tree, and the *LPW Wind* Shader Graph subgraph for
  custom shaders (WI-04). Vertex mask convention: colour R = flexibility, G = phase.
- `LPWFoliageLit` moves vertices in every pass (shadows included) when its *Wind Mode* is not None. Foliage types gain
  *Wind Mask* (height above pivot by default, or painted vertex colours) and *Wind Response*. Each type's materials
  carry its wind settings. *Custom* keeps the prefab's own DOTS-capable material.
- CPU sampler `world.Wind.Sample(position)` (WI-06): the same formula and noise texels as the shaders.
- Wind settings (WI-07) under *Wind* in the world settings: quality Off / Low / Medium / High, direction, strength,
  gusts, detail distance (simplified wind beyond it) and zone limit. Also in the runtime World Settings Panel.
- Editor (WI-08): *Tools > Low Poly Worldbuilder > Wind > Preview Wind in Scene View* animates the Scene view.
- Fix: a settings change refreshed all loaded foliage even when no draw distance changed.
- Gate:
  - Player, 1920 × 1080, 560,884 wind-animated grass instances: wind High vs. Off changes the main-thread CPU time
    by +0.05 ms (median; mean +0.06 ms; gate ±0.1 ms; Docs/Benchmarks/T-27_Wind.md).
  - A rock (Wind Mode None) and a tree in one strong zone, rendered calm and windy: 2,423 tree pixels change, 0 rock
    pixels (Logs/LPW/Screens/T-27_Wind_*.png).
  - Crossing a zone border: the wind changes by less than 0.007 per centimetre (smoothstep over a 5 m falloff, no
    jump). The CPU sampler returns the global wind outside zones and the zone's wind inside, blends by mode and
    priority, and drops the lowest priority above the limit (unit tests).

**How to use:**
1. Foliage moves in the wind by itself: each Foliage Type has a *Wind Mode* (Grass, Bush, Tree, None for rocks).
   Change it on the type asset. *Wind Mask* switches to painted vertex colours, *Wind Response* scales the motion.
2. Global wind: *Project Settings > Low Poly Worldbuilder* (or the world's settings asset), section *Wind*: quality,
   direction, strength, gusts. In Play Mode the World Settings Panel has quality, strength and direction.
3. Local wind: *GameObject > Create Empty*, *Add Component > Low Poly Worldbuilder > World Wind Zone*. Rotate it so the
   cyan arrow points where the wind should blow. Set shape, size, falloff and strength. Use Override to calm a valley,
   Additive for a gusty pass.
4. Scene view preview: *Tools > Low Poly Worldbuilder > Wind > Preview Wind in Scene View* (off by default).
5. Scripts: `world.Wind.Sample(position)` returns the wind vector for particles, cloth or gameplay.
6. Custom shaders: add the *LPW Wind* subgraph (Shaders/Include) before the Vertex Position block, or include
   `LPWWind.hlsl` and call `LPW_ApplyWind`.

### T-26 · Foliage terrain following
- `Foliage.FoliageConformer` (FO-13) moves foliage back onto the surface after a terrain edit, in a Burst job. An
  instance still on the surface is kept. One that is off it is searched along its stored normal (2 m), then the nearest
  suitable surface within 4 m. If neither finds a surface, it is removed. Moved instances turn with the surface as far
  as their type aligns to it. The ground material refreshes everywhere, including after material painting, which
  never removes foliage.
- Every terrain stroke runs it at the end (sculpt, caves, cliffs, fills, material painting). One undo restores terrain
  and foliage together (`FieldUndoStack.StrokeRecorded`, `FoliageUndoStack.EndRecording(name, true)`).
- Per-type settings: *Follow Terrain*, *Snap Distance* and *Search Radius*. A session switch *Update Foliage on Sculpt*.
  `FoliageTile.SetRange` updates instances in place.
- Gate:
  - 200 random sculpt and cave operations on 50,000 instances leave every instance within 0.05 m of the surface
    (limit 0.25 m), with 31,712 moves and 168 removals.
  - A cave carved through a grass hillside leaves no floating or buried grass, and one undo or redo restores terrain
    and foliage.
  - 10,000 affected instances conform in 7.9 ms (limit 20 ms).

**How to use:**
1. Paint foliage, then sculpt, dig a cave or move a cliff through it. When you release the mouse, the foliage in the
   edited area sits on the new surface. Plants with no surface within reach are removed.
2. Ctrl+Z restores the terrain and the foliage in one step.
3. To leave foliage where it is, untick *Update foliage on sculpt* in the Foliage overlay or under *Tools > Low Poly
   Worldbuilder > Foliage*. To exclude one type, untick *Follow Terrain* on its Foliage Type asset. *Snap Distance* and
   *Search Radius* there set how far an instance may move.
4. Material painting keeps foliage and only updates the ground material stored with each instance.

### T-25 · Foliage painting tools
- Six Scene view tools (FO-10, FO-11) on the shared brush (size, strength, falloff, shape):
  - **Paint Foliage** tops the selected types up to their density. Repeated passes add nothing, and the result does not
    depend on mouse speed. It honours slope, altitude, allowed materials and minimum spacing, and works on floors,
    walls, overhangs and cave ceilings. Ctrl held erases.
  - **Erase Foliage**: the selected types, or every enabled type.
  - **Replace Foliage**: turns instances into another type and keeps position, normal and seed.
  - **Modify Foliage**: scales or turns instances inside the brush; Ctrl reverses.
  - **Re-randomise Foliage**: draws variant, rotation and scale again; positions stay.
  - **Select Foliage**: click or brush-drag selection, then move and rotate handles, snap to surface, Delete, Esc.
- Foliage palette overlay (FO-04): every type of the world, with thumbnail, search, multi-select, an enable check box
  (off locks the type) and per-type brush overrides (density, align to surface, scale range). The tools' options sit
  below the list.
- `Foliage.FoliageScatterJob` and companions (Burst): even density per surface area in 3D, deterministic seeds,
  occupancy check (DECISIONS T25-1 to T25-5).
- `Editor.Core.FoliageUndoStack`: every foliage edit is one Unity undo step (proxy pattern, tile snapshots; T25-7).
- `FoliageTile.AddRange` and `RemoveRange` (Burst). `InstanceBatchRenderer.Resize` and page-diff uploads, so editing a
  tile re-uploads only the changed pages (T25-8).
- Gate:
  - The same stroke at two speeds with three passes gives 352 instances each, against a target of 360 (−2 %).
  - A sphere gets 2,513 instances for a target of 2,513.
  - 110 grass instances hang from a cave ceiling with *Align to surface* at 100 %.
  - Erase only touches the selected types, and every tool undoes and redoes.
  - A 20 m dab on 105k instances takes at most 34.4 ms, including the upload and the undo capture (gate 50 ms).

- Fixed: unsaved terrain and foliage edits were lost after Play Mode when domain reload is disabled. Entering Play Mode
  now saves the worlds (DECISIONS T25-10).
- Fixed: Erase and Replace repeated the same choice on every pass, so most plants stayed. Each dab now takes about
  strength × weight of what is left. Weak Modify dabs no longer round away, and Modify shows a notice at its 15×
  scale limit (DECISIONS T25-11).

**How to use:**
1. Open a World Scene and choose *Tools > Low Poly Worldbuilder > Foliage > Paint Foliage*. The other tools are in the
   same menu and in the Scene view tool bar.
2. The **Foliage** overlay lists the world's types. To add one, drop a foliage type (*Assets > Create > Low Poly
   Worldbuilder > Foliage Type from Prefab*) into *Add type*.
3. Click a type to select it; Shift- or Ctrl-click adds more. The check box enables or locks a type. Double-click
   selects the asset. Overrides for the first selected type appear below the list.
4. Paint with the left mouse button. Brush size, strength and falloff work as for sculpting: strength is the share of
   the target density. Hold Ctrl to erase.
5. Erase, Replace, Modify and Re-randomise work the same way. Their options (*Only selected types*, *Replace with*,
   *Modify: Scale/Rotate*) are in the overlay.
6. Select Foliage:
   - Click picks the nearest instance; Shift adds to the selection.
   - Drag selects with the brush; Ctrl held deselects.
   - *Rotate handle* in the overlay switches between the move and rotation handles. *Snap to surface* drops moved
     instances onto the terrain.
   - Delete removes the selection; Esc clears it.
7. Ctrl+Z and Ctrl+Y undo and redo every stroke. Save the world to keep the foliage.

### T-24 · Foliage rendering
- `Streaming.Instancing.InstanceBatchRenderer` (FO-31): a `BatchRendererGroup` wrapper for foliage and, later, objects.
  - One raw `GraphicsBuffer` and one batch. Instances are allocated in 512-instance pages, and the buffer doubles when full.
  - A parallel Burst job culls every view: page bounds, per-instance frustum and draw distance, LOD by distance or
    LODGroup screen height, and deterministic density thinning by hash.
  - Shadow views have their own distance and draw only casters.
  - Draw commands scale with groups × LODs, not with chunks or instances.
- `LPWFoliageLit` shader (DOTS instancing, URP Lit conventions): base map and colour, alpha clip, double-sided, per-instance
  tint, shadows and depth/normal passes. Pack materials are converted to it in memory.
- `Foliage.FoliageLayer` streams baked foliage. A chunk loads only the types whose draw distance reaches it and reloads
  in the background when that changes. No GC after warm-up.
- `Editor.Core.EditorFoliageView` draws the world's in-memory foliage in the Scene view with the same renderer.
- Settings (FO-34, RT-40): `WorldSettingsValues.Foliage`:
  - density 0–1
  - global and per-class (grass, bush, tree, other) draw distance multipliers
  - foliage shadow distance
  - `Radii.Foliage`, the load radius
  All of these change live. `FoliageLayer.SetTypeDistanceScale` sets a single type's multiplier.
- Stats (UX-04): the Scene view overlay shows foliage totals, loaded, drawn and draw count. The runtime debug overlay and
  `WorldDebugStats` show drawn, loaded, draw commands, shadow casters and GPU memory.
- Gate (Docs/Benchmarks/T-24_Foliage.md):
  - Windows player at 1920 × 1080: **571k visible mixed instances (grass, bushes, three-LOD trees) at 103 FPS on
    average, 67 FPS at the 1% low**.
  - 9 draw commands and 0 GC collections over a full turn. 3.3 M instances in the world.
- Benchmark tools: `FoliageRenderBenchmark` (menu *Window > Low Poly Worldbuilder > Development > Run Foliage Render
  Benchmark (T-24)*) and `FoliagePackAssets`, which builds a three-LOD tree from the nature pack.

**How to use:**
1. Foliage you paint (T-25) or generate into `AuthoringContext.Foliage` shows in the Scene view right away. It is hidden
   while the Streaming Preview runs.
2. The scene overlay shows how many instances exist, are loaded and are drawn, and the number of draws.
3. Press Play: baked foliage streams in with the terrain. Toggle the debug overlay to see the foliage counts.
4. Tune it in *Project Settings > Low Poly Worldbuilder* (or the World Settings panel in Play Mode):
   - *Foliage > Density* thins instances evenly.
   - The *Distance Scale* fields shorten or lengthen draw distances per class.
   - *Shadow Distance* limits foliage shadows.
   - *Radii > Foliage* limits how far chunks load.
5. Projects that build players need *Project Settings > Graphics > BatchRendererGroup Variants = Keep All*. This project
   has it set.

### T-23 · Foliage data model, storage and bake
- Foliage types (FO-01 to FO-03, WI-03):
  - `Foliage.FoliageType` (ScriptableObject) holds every FO-02 setting: density and spacing, a `Core.TransformVariation`
    (scale, yaw, tilt, surface alignment, jitter, vertical offset), slope, altitude and material filters, shadows, layer,
    draw and LOD distances, cross-fade, tint variation, wind mode and collision mode.
  - Each `FoliageVariant` has a prefab, a weight and optional scale, rotation and tint overrides.
  - `FoliageSet` groups types with ratios.
- `FoliageMeshExtractor` reads a prefab's renderers into a `FoliageMeshSet`: meshes, submeshes, materials, transforms and
  the LODGroup chain. Colliders and scripts are ignored.
- `FoliageInstance` (24 bytes, FO-30): quantised position, packed rotation, normal and scale, type and variant, seed
  (stable ID) and ground material. No GameObjects at any stage.
- `FoliageGrid` holds a world's foliage in memory, one `FoliageTile` per storage tile.
  - An 8 m cell index answers sphere and box queries: 0.05 ms among 1 M instances.
  - Seeds stay unique per tile, and the height window moves exactly.
  - `AuthoringContext.Foliage` loads it with the world; `Save()` writes changed tiles to `foliage/tile_x_z.lpwf`, with the
    terrain tiles' checksums and backups.
- Bake: `FoliageBakeStep` writes one `FoliageBlob` per chunk under `BakeLayers.Foliage`. Instances are assigned by
  position (CH-05) and sorted into per-type runs. The bake is incremental, and bake processors see these chunks too.
- `WorldAsset.FoliageTypes` is the world's append-only type registry; baked type IDs index it.
- Gate on 1,000,000 instances:
  - Generate 0.5 s, save 1.5 s (22.9 MB), reload 0.4 s, bit-identical.
  - Bake 2.4 to 3.7 s into 1,024 blobs at 23.29 B per instance compressed (24.21 raw).
- Test utility: `Tests/EditMode/Foliage/FoliageTestData.Generate` (1,000,000 instances in a Burst job).

**How to use:**
1. Select one or more prefabs in the Project window.
2. Choose *Assets > Create > Low Poly Worldbuilder > Foliage Type from Prefab*. A `<Prefab> Foliage` asset appears next
   to each prefab, with defaults by size: grass, bush, or tree for tall prefabs and those with a LODGroup.
3. In its inspector, check *Variants > Element 0 > Meshes*: one entry per LOD, with the parts it draws.
4. Add more prefabs to *Variants* and set their weights. Group types with *Create > Low Poly Worldbuilder > Foliage Set*.

Painting comes in T-25 and rendering in T-24. Until then foliage is only data: a world's `foliage/` folder and the bake
report's "foliage instances" count.

### T-22 · Play Mode flow, build pipeline and streaming preview
- Play Mode (BK-05, RT-18): `WorldPlayModeBridge` bakes the changed chunks of every world in the open scenes before
  Play Mode starts. A progress bar is shown; *Cancel* stays in Edit Mode. An unchanged world is recognised from its
  source files, settings and archive in about 0.1 s (`SourceFingerprint`). An open world without a fingerprint checks
  its 16,448 chunks in 1.7 s. In Play Mode, a World Scene without a World Bootstrap gets one ("LPW Play Mode
  Streaming"), so the baked world streams around the main camera exactly as in a player. The authoring view steps
  aside.
- Builds (BK-06, RT-05): `WorldBuildProcessor` bakes the worlds the build's scenes use, checks each archive and adds it
  to the build's `StreamingAssets/LowPolyWorldbuilder/<guid>.lpwa`. Nothing is copied into the project. While scenes are
  built, World Authoring components are removed and a World Scene gets a World Bootstrap. If a world was never baked and
  *Bake on build* is off, the build fails with a clear message.
- Command-line bake for CI: `-executeMethod LowPolyWorldbuilder.Editor.Baking.BakeCommand.Run`.
  - Options: `-lpwWorld <asset path, GUID or name>` (repeatable; all worlds without it), `-lpwClean`,
    `-lpwOut <folder>` (copies the archives as `<guid>.lpwa`).
  - Every archive is validated: the index, and every blob decompresses to its size.
  - Exit codes: 0 ok, 1 failed or invalid, 2 no world found.
- Bake processors (BK-08): implement `IWorldBakeProcessor` in any editor assembly.
  - `IsActive`, `OnBakeStarted`, `OnChunkBaked` (chunk, step, statistics and the blob), `OnBakeFinished`.
  - Processors are found automatically; an exception in one is logged and does not stop the bake.
  - Sample: `Samples/BakeProcessors/Editor/ChunkStatisticsBakeProcessor.cs` logs per-chunk statistics and the heaviest
    chunks.
- Streaming Preview (UX-05): in Edit Mode, streams a world's bake through the runtime path (same streamer, LODs,
  collision and distant terrain as a player) around the Scene camera or a transform.
  - Nothing it creates is saved, and the authoring view of that world is hidden meanwhile.
  - It stops before Play Mode, script reloads and closing the scene.
- Debug view (RT-53, CH-06):
  - `Debugging.WorldDebugStats` gathers loaded, ready, loading, queued and leaving chunks per layer, triangles per LOD,
    renderers, far groups, mesh and native memory, colliders and tick time.
  - `ChunkStateMap` draws the chunks around a point coloured by state (queued yellow, loading orange, ready blue,
    active green darker per LOD, leaving red).
  - `WorldDebugOverlay` (*Low Poly Worldbuilder > World Debug Overlay*, F3) shows both in Play Mode and players, with
    the frame's draw calls.
  - The Streaming Preview overlay shows them in the editor.
- `Debugging.StreamingTraceRecorder` writes what streaming settles on at fixed checkpoints, so a player and the editor
  can be compared (`-lpwTrace <file>`).
- Project Settings > Low Poly Worldbuilder has a new *Play Mode, builds and preview* section with these options: *Bake
  before Play Mode*, *Stream World Scenes*, *Bake on build* and *Preview view distance*. They are stored in
  `ProjectSettings/LowPolyWorldbuilderEditor.asset`.
- Fixes found by the first player build:
  - Burst's AOT compiler crashed (stack overflow) on the brick hash job. It now hashes with one-shot xxHash3 per block
    (T22-9). Brick hashes change, so the **first bake after this update rebakes every chunk**.
  - Headless players (`-nographics`) failed to load a world because material texture arrays cannot be created without
    a graphics device. Those arrays are now skipped there.
- Tests:
  - Command-line bake and validation (including a corrupted blob).
  - Fingerprint skip and invalidation, and the unchanged Play Mode check (< 3 s).
  - Bake processors see every rebaked chunk.
  - Build scene processing and missing archives.
  - Streaming Preview in Edit Mode (streams, moves, saves nothing, cleans up).
  - World Scenes stream in Play Mode (and the authoring view with the option off).
  - Overlay: 127k map pixels match the streamer while flying.
  - Player parity: a Windows player and Editor Play Mode settle on byte-identical traces at 7 checkpoints.
- How to use: press Play in a World Scene. Changed chunks bake first (progress bar), then the baked world streams
  around the main camera. To look at streaming without Play Mode, open *Window > Low Poly Worldbuilder > Streaming
  Preview* (a Scene view overlay), pick the world and press *Start Preview*, then fly the Scene camera. The map shows
  chunk states and the text below shows the counts; *View distance* scales the radii. Build the player as usual
  (*File > Build Profiles*): the archives are added automatically. For CI, run Unity with
  `-batchmode -executeMethod LowPolyWorldbuilder.Editor.Baking.BakeCommand.Run -lpwWorld MyWorld`. In Play Mode or a
  player, add *Low Poly Worldbuilder > World Debug Overlay* to any object and press F3. The options are under *Edit >
  Project Settings > Low Poly Worldbuilder*.

### T-21 · Settings, presets and Project Settings page
- Runtime settings (RT-40): `Settings.WorldSettingsValues` holds what can change while a world is loaded: view distance
  scale, far distance, layer radii, streaming (frame budget, concurrent loads, unload margin, view weight) and the LOD
  policy (ring distances, hysteresis, bias, cross-fade). Every field is marked `[RuntimeAdjustable]`;
  `Settings.SettingsTable` finds them once by reflection and drives the inspectors, presets and the panel.
- `world.Settings` (`WorldRuntimeSettings`): a copy per loaded world. Changes through its properties, `ApplyPreset` or
  `NotifyChanged` raise `OnSettingsChanged` and reach the streamer, the LOD layer and the distant terrain on the spot
  (no reload, no allocation). `world.AddInterest(transform)` adds a source whose radii follow the settings.
- Defaults: `WorldSettings` asset. One project-wide asset (*Project Settings > Low Poly Worldbuilder*, saved at
  `Assets/_WorldData/Resources/LowPolyWorldbuilderSettings.asset`); a World asset or World Bootstrap may reference its
  own to override it. Without any asset, built-in defaults apply.
- Quality presets (RT-41): `QualityPreset` assets Low, Medium, High (= defaults), Ultra, plus any custom preset. A
  preset sets only the settings ticked in its inspector; the built-ins set view radius, far distance, LOD bias and
  hysteresis, frame budget and concurrent loads, never the collision radius. `ViewDistanceScale` (0.25 to 2) scales
  view radius, LOD distances and far distance for options menus. `ActivePreset` reports the preset in effect or
  "Custom".
- JSON (RT-42): `ToJson()` / `FromJson()` (missing settings keep their value); `WorldSettingsPrefs` saves and loads
  through PlayerPrefs. `WorldLoadOptions.PlayerPrefsKey` and the bootstrap's *Player Prefs Key* restore saved settings
  at load.
- **Breaking:** `WorldLoadOptions.Radii`, `Streaming`, `Lod` and `FarDistance` moved into `WorldLoadOptions.Settings`
  (a `WorldSettingsValues`, null = the asset's); the World Bootstrap lost its radii, streaming, LOD and far distance
  fields (now in the settings asset). `LodPolicy` moved from `Terrain.Lod` to `Settings`. A far distance of 0 now keeps
  the proxy layer (hidden) so it can be raised at runtime.
- Streaming: chunks that leave the radius are hidden over several frames within the frame budget (at least 4 per
  frame) instead of all in the scan; the 5 km flight's worst warm-up tick drops from about 3.9 to 2.7 ms (T21-8).
- Tool presets (UX-06): *Preferences > Low Poly Worldbuilder* saves the current brush, sculpt and paint settings under a
  name and applies or deletes them (stored per user with the brush session).
- `Debugging.WorldSettingsPanel`: drop-in IMGUI panel with preset buttons, sliders, Save/Load/Reset (F2 toggles).
- Tests: table completeness and inspector paths, JSON round trip of every value, preset values, PlayerPrefs, settings
  assets and start preset, inspectors, tool presets; PlayMode: radius shrink, Low preset and view scale each reach the
  streamer within 0.015 s (gate: 1 s).
- How to use: open *Edit > Project Settings > Low Poly Worldbuilder* (or *Window > Low Poly Worldbuilder > Project
  Settings*) and press *Create Settings*. Edit the defaults there; edit a preset by selecting it in the *Presets* list;
  pick a *Start preset*. For a test UI at runtime, add *Low Poly Worldbuilder > World Settings Panel* to any object in
  a scene with a World Bootstrap, enter Play Mode and click Low or Ultra or drag the sliders: chunks load or unload
  within a frame or two. In code: `world.Settings.ApplyPreset("Medium")`, `world.Settings.ViewDistanceScale = 0.8f`,
  `WorldSettingsPrefs.Save(world.Settings)`. Tool presets: *Edit > Preferences > Low Poly Worldbuilder*, type a name,
  *Save Current*.

### T-20 · Distant terrain proxy
- Review fix: coarse LODs put flat ground at slightly different heights (up to 12.5 cm at LOD3). The LOD rings then
  showed as square shapes with dotted lines around the camera. Every level now snaps on the LOD0 grid with the same edge
  margin (DECISIONS T20-5). Bake revision 5: bake again.
- Bake (TC-13): one merged ultra-coarse mesh per far tile, 8 × 8 chunks by default, at cells of 16 voxels (about 1/240
  of LOD0's triangles; error ±0.2 m on gentle hills).
  - `WorldAsset.FarTileChunks` (*Distant terrain* in the Bake window: Off, 4 × 4, 8 × 8, 16 × 16).
  - Archive layer `BakeLayers.FarTerrain(tileChunks)`; incremental (one edited brick rebakes its chunk and its tile).
- Runtime: `Streaming.Layers.FarTerrainLayer` (on `WorldInstance.FarLayer`).
  - Every tile within `WorldLoadOptions.FarDistance` (default 3 km) loads with the world and stays resident.
  - Tiles are merged 2 × 2 into one renderer each: at most 18 draw calls toward the horizon.
  - A chunk mask clips the proxy wherever chunks are shown, so there is no z-fighting, and it is lowered slightly near
    the loaded area, so no gap opens at the border.
  - Statistics: `DrawnGroupCount`, `DrawnTriangleCount`, `LoadedTileCount`, `LastTickMilliseconds`.
- Coarse LODs (chunks LOD1+ and the proxy) take their vertex material from the surface instead of a deep cell corner,
  so grass stays grass in the distance. Bake revision 4: every chunk rebakes once.
- Tests:
  - The proxy follows the surface. The pipeline writes and rebakes far tiles.
  - Horizon views at 3 km match a fully loaded reference within 2 px, with no gaps (also from far above and along the
    border).
  - The proxy never draws over loaded terrain (with a control).
  - The 5 km flight runs with the proxy, without GC per frame (the check now compares the median frame with the
    control, DECISIONS T20-4).
- How to use: in *Tools > Low Poly Worldbuilder > Bake*, keep *Distant terrain* at 8 × 8 chunks and bake. In Play
  Mode the proxy shows the world beyond the streamed area up to *Far Distance* on the World Bootstrap (default 3000 m;
  0 turns it off). Set your camera's far clip plane at least that far. Small worlds that stream in completely never
  show it. In code: `options.FarDistance = 5000f;`, `world.FarLayer.Drop` to tune the border step.

### T-19 · Terrain LOD chain and seam handling
- LOD chain per chunk (TC-10): LOD0 at the authored resolution, each next level at double the cell size.
  `WorldAsset.LodLevels` sets the count (default 4, up to 6), with a *LOD levels* slider in the Bake window. The mesher
  samples coarse cells on the fine field (crossings and normals from the fine voxels), and one bake step per level
  writes archive layer `BakeLayers.TerrainLod(L)`.
- Seams (TC-11): flared skirts. Every open border edge gets a skirt 2 cells deep that reaches 1 cell across the border;
  the skirts of neighbouring chunks cross, so no view, straight down or along the border, sees through
  (spike and measurements in DECISIONS T19-1). Terrain blob v3 stores the skirt triangles after the surface; collision
  ignores them.
- Runtime selection and cross-fade (TC-12):
  - `Terrain.Lod.LodPolicy` sets the distance rings (default LOD1 from 150 m, LOD2 350 m, LOD3 750 m), hysteresis
    (16 m), bias and cross-fade time (0.3 s).
  - `TerrainVisualLayer` loads and uploads the new level next to the old one, dithers the two into each other
    (`_LPW_LodFade`, every pass including shadows), then pools the old renderers. It never re-meshes at runtime.
  - Statistics: `GetTriangleCount(lod)`, `GetChunkCount(lod)`, `SwitchesInFlight`.
- Coarser collision optional: `WorldLoadOptions.CollisionLod` / *Collision Lod* on the World Bootstrap (default 0).
- Mesher: quads take the other diagonal instead of dropping a collinear triangle, which avoids T-junctions.
- Tests:
  - LOD meshes follow the surface (worst 1.15 m at LOD3) with about a quarter of the triangles per level.
  - All 24 borders of a 4 × 4 chunk block at every neighbouring LOD pair, 2.69 M rays: no see-through, gaps within the
    skirt depth. Controls without skirts and with straight skirts do leak.
  - 44 rendered views along the borders show no background below the terrain.
  - Chunks show their ring's level and cross-fade while the viewer moves.
  - Triangle estimate for the default rings within 1.5 km: 1.03 M (NF-P02 1.5 M).
  - The 5 km flight runs on a 4-level world.
- How to use: open *Tools > Low Poly Worldbuilder > Bake*, set *LOD levels* (4 is a good default) and bake again (the
  format changed, so every chunk rebakes once). In Play Mode, distant chunks switch to coarser levels and fade over
  0.3 s. Tune the rings on the World Bootstrap under *Lod*: raise *Bias* above 1 to keep detail further out, set
  *Cross Fade Seconds* to 0 to switch instantly, and use *Collision Lod* 1 for cheaper colliders. In code:
  `world.TerrainLayer.Policy = myPolicy;` and `world.TerrainLayer.GetTriangleCount(lod)` per ring (the debug overlay
  arrives with T-22).

### T-18 · Terrain collision and readiness API
- `Streaming.Layers.TerrainCollisionLayer`: streams MeshColliders per section within the collision radius
  (`LayerRadii.TerrainCollision`, default 150 m) from the same baked blobs; cooks with `Physics.BakeMesh` in jobs and
  assigns colliders within the frame budget. Pooled `Terrain.Collision.TerrainSectionCollider`s.
- Readiness API (RT-12): `ReadyFlags`, `world.IsAreaReady(position, radius, flags)`, `GetAreaProgress`,
  `WaitUntilReadyAsync`, and `world.WatchArea(...)` with the `AreaWatch.OnAreaReady` event. `LoadAsync` waits for
  visuals and collision by default (`WorldLoadOptions.ReadyFlags`).
- Surface lookup (TC-32): `SurfaceLookup.GetMaterial(RaycastHit)` / `TryGetSurface` return the palette index, entry
  and surface tag of the hit triangle. Terrain blob v2 stores the dominant material per triangle; v1 archives still load.
- Collision layer and tag per world: `WorldLoadOptions.CollisionLayer` / `CollisionTag`, and dropdowns on the World
  Bootstrap (`Core.LayerFieldAttribute`, `Core.TagFieldAttribute`).
- Tests: 6,828 downward rays over the collision radius all hit terrain (worst 0.01 m from the analytic height), cave
  floor and ceiling rays hit in a carved tunnel; a ball held until `IsAreaReady(..., Collision)` (false before, true
  after, one `OnAreaReady`) lands on the terrain; a painted sand patch returns Sand and its tag; collision activation
  stays under 0.5 ms per frame; the 5 km flight and 50 load/unload cycles include collision.
- How to use: bake the world again (the format changed; *Tools > Low Poly Worldbuilder > Bake*). With a World Bootstrap,
  terrain collision streams within 150 m of the interest (*Radii > Terrain Collision*); set *Collision Layer* and
  *Collision Tag* on the component. In code, wait before spawning: `await world.WaitUntilReadyAsync(spawn, 5f,
  ReadyFlags.Collision)`, or `var watch = world.WatchArea(spawn, 5f, ReadyFlags.Collision); watch.OnAreaReady += w => ...`.
  For footsteps: `if (Physics.Raycast(foot, Vector3.down, out var hit, 2f) && SurfaceLookup.TryGetSurface(hit, out var s))
  PlayStep(s.Tag);` (tags come from the palette entries' *Surface Tag*).

### T-17 · Runtime load, unload and terrain streaming
- `WorldManager.LoadAsync(asset, WorldLoadOptions, CancellationToken)` returns a `WorldInstance` once every terrain
  chunk within `ReadyRadius` (default 128 m) is active, reporting progress (fraction of those chunks active);
  `WorldManager.Unload` / `UnloadAsync` tear down in reverse order (layers, streamer, source, pools, container scene,
  registry). `WorldInstance`: `Grid`, `Interests`, `Source`, `Streamer`, `TerrainLayer`, `Root`, `PauseStreaming`,
  `ResumeStreaming`, `ForceRefresh`, `IsAreaReady`, `GetAreaProgress`.
- `Streaming.ChunkStreamer`: per-layer state machine (Unloaded, Queued, Loading, Ready, Active, Unloading), priority
  heap by distance and view direction, cancellation of obsolete loads, unload hysteresis, concurrent-load cap and a
  main-thread `FrameBudget`. `IInterestSource`, `PointInterestSource`, `TransformInterestSource`, `InterestSet`.
- `Streaming.BakedChunkSource`: async file reads (`AsyncReadManager`) with LZ4 decompression in a Burst job;
  `Streaming.Layers.TerrainVisualLayer` decodes in a Burst job and uploads sections with `SetVertexBufferData` within
  the budget, using pooled renderers (`SectionRendererPool`) and pooled load buffers; prewarmed during the load.
- `Streaming.RuntimeContainer`: each world gets its own additive scene (or a root in the active scene).
- `WorldBootstrap` component (*Add Component > Low Poly Worldbuilder > World Bootstrap*) for zero-code loading.
- `Settings.LayerRadii` and `Settings.StreamingSettings` (O-1, O-2 resolved, DECISIONS T17-1, T17-2).
- In Play Mode the authoring view steps aside for a `WorldBootstrap` of the same world (DECISIONS T17-6).
- Tests: load completes only when the ready area is active, with progress; moving source with hysteresis, pause and
  refresh; 50 load/unload cycles keep managed and native memory within 1% and leave no meshes or objects; a 5 km
  flight at 2 ms budget has no tick above 4 ms and no GC allocation from streaming.
- How to use: bake the world first (*Tools > Low Poly Worldbuilder > Bake*, see T-16). In the world's scene add an
  empty GameObject with **World Bootstrap**, set *World* to the world asset and *Interest* to your camera or player
  (empty uses the main camera). Enter Play Mode: the terrain streams around the interest (1.5 km visual radius by
  default; *Radii* and *Streaming* on the component tune it). In the product owner's test scene
  (`Assets/_WorldData/TestWorld.unity`) the Main Camera has a **Free Fly Camera**: hold the right mouse button to look,
  WASD to fly, Q/E (or Ctrl/Space) for down/up, Shift to fly faster, the mouse wheel changes the speed. Play Mode shows
  the last bake: after editing, bake again. From code: `var world = await WorldManager.LoadAsync(asset,
  new WorldLoadOptions { InterestTransform = player })` and `await WorldManager.UnloadAsync(world)`.

### T-16 · Chunk grid and terrain bake pipeline
- `Core.ChunkGrid` (chunk size in whole bricks, 16–512 m, default 64 m; position, brick and section conversions,
  bounds, radius queries, chunks affected by a brick). `WorldAsset.CreateChunkGrid()`, `WorldAsset.MeshSeed`.
- `Baking.TerrainChunkBaker`: Burst jobs hash and mesh each chunk's sections (cubes of the chunk size) with the
  editor's jitter and seed, 16-bit quantised positions (border vertices identical across chunks), LZ4 compressed
  (`Core.Lz4`). `Baking.TerrainBlob` (format v1) and `Baking.ChunkArchive` (header, CRC-checked index, blobs in
  Morton order; atomic write). `Baking.ArchivePaths` (Library cache in the editor, StreamingAssets in players).
- `Editor.Baking.WorldBaker` with `IBakeStep` (`TerrainBakeStep`): per-chunk content hash against a manifest, per-chunk
  blob cache in `Library/LowPolyWorldbuilder/<worldGuid>/`, incremental archive assembly, cancel keeps finished work.
  `BakeService` runs it in the background with a progress bar and cancel; `last_bake.txt` holds the last report.
- Bake window: chunk size, Bake, Cancel, Clean, progress, last bake statistics, archive size, *Show archive in Explorer*.
- Benchmark (`Docs/Benchmarks/T-16_Bake.md`): full bake of the 4 × 4 km reference world 29.5 s (BK-09 gate
  10 minutes), one-brick edit rebakes 1 chunk in 2.85 s, nothing changed 0.47 s; source files and archives
  byte-identical after 64 → 128 → 64 m.
- Tests: chunk grid conversions; LZ4 round trip; blob round trip; watertight across chunk borders with the same
  triangle count as one whole-field mesh; archive round trip and damage detection; incremental bake (interior brick 1
  chunk, corner 4, revert byte-identical, fresh cache identical); chunk size 64 → 128 → 64 m with byte-identical
  sources; cancel and continue equals a fresh bake.
- How to use: open *Tools > Low Poly Worldbuilder > Bake*, pick the world (the open world scene's world is selected),
  and click **Bake**. A progress bar appears in the window and in Unity's status bar (cancel there or with **Cancel**).
  The window shows what was rebaked (chunks changed, empty, removed), triangles, time and the archive size; bake again
  after edits and only the changed chunks are rebuilt. The *Chunk size* slider changes the runtime grid (64 m default;
  the next bake rebuilds everything, source data stays untouched). **Clean** deletes the cache and archive.
  *Show archive in Explorer* opens the cache folder.

### T-15 · Cave painting workflow
- Cutaway (MP-20): `Editor.Painting.SectionViewController` (section plane or box with yaw, flip), *Edit Cutaway* tool
  with handles, outline in the scene view. Terrain shader clips through `LPW_EDITOR_CLIP` and the globals
  `_LPW_ClipPlane`, `_LPW_ClipBox`, `_LPW_ClipParams`; `ClipVariantStripper` removes the keyword's variants from builds.
- X-ray (MP-21): editor-only dithered terrain material (front and back faces); switching it on sets the paint filter to
  all surfaces. `FieldMeshView.Material` / `Visible` and `AuthoringContext.MaterialOverride` swap or hide without remeshing.
- Isolation toggles (MP-22): `IEditorLayerToggle`, `EditorLayerRegistry` (Terrain and Terrain Tint register), presets
  *Interior Only* and *Show All*; global `_LPW_HideTint`.
- Surface Classes (MP-23): `PaintMode.SurfaceClasses` (`PaintOp.CreateSurfaceClasses`, `ClassWeights`) and the
  *Surface Classes* tool: floor, wall and ceiling materials by normal angle in a box, with a blend band, one undo step.
- *LPW View* overlay: cutaway mode, Flip, Edit, Frame, X-ray, layer toggles, presets. Brush overlay: Surface Classes
  materials, angles, transition, Apply, Use Cutaway Box.
- Tests: class weights; one command dresses a 30 m cave (every floor, wall and ceiling sample correct, ground outside
  untouched); tint kept; one undo step; clip globals and keyword; terrain shader declares the keyword, x-ray shader is
  editor-only, stripper removes clip variants; x-ray switches the paint filter; layer registry and presets; PlayMode
  renders of section box, flipped box, plane, x-ray and hidden terrain with the image restored exactly and nothing
  remeshed (captures `T-15_*.png`).
- How to use: open a world scene with a cave. In the **LPW View** overlay set **Cutaway** to *Box* (or click
  *Interior Only*), click **Edit** and drag the box so its top lies below the ground above the cave: the cave shows
  from above. **Flip** (or F while editing) removes the inside instead; *Plane* cuts everything above a plane. Tick
  **X-ray** to see through the terrain (paint then reaches hidden surfaces). To dress the cave, pick
  *Tools > Low Poly Worldbuilder > Paint > Surface Classes*: the box starts from the cutaway box (or click a surface to
  centre it), choose floor, wall and ceiling materials and angles in the brush overlay, and press Enter or **Apply**.
  Ctrl+Z undoes it. **Show All** returns to the normal view. The cutaway and x-ray never appear in Play mode or builds.

### T-14 · Material paint tools
- `Terrain.Fields.Ops.PaintOp` (modes Paint, Erase, Replace, Smooth, Tint; surface filters camera-facing with
  occlusion, all surfaces, by normal) and `MaterialMix` (two strongest materials kept, transfer, relaxation, tint
  blending). Distances never change.
- `PaintRunner`: applies paint dabs to surface bricks only in parallel Burst jobs (100 m dab about 14 ms on a
  4 × 4 km world) and runs Fill as a cancelable background job (`FillOperation`, `FillSettings`: max angle, same
  material, max distance). Whole 4 × 4 km world filled in 6.1 s (`Docs/Benchmarks/T-14_Paint.md`).
- Tools: *Paint Material*, *Erase Material*, *Replace Material*, *Smooth Materials*, *Tint Paint*, *Fill*,
  *Eyedropper*. Brush overlay: palette swatches, active material, "Sculpt with active material" (ST-17), surface
  filter, Replace source, tint hue and brightness, fill thresholds and status.
- `WorldAsset.BaseMaterial` (what Erase paints and new terrain starts with); `AuthoringContext.IsBusy` while a fill runs.
- Tests: material mixing, camera-facing vs. all-surfaces painting on an overhang, ceiling-only by-normal filter, paint
  through the generic runner, fill angle/material/distance thresholds, no-seed and cancel, undo of strokes and fills,
  eyedropper, 100 m dab speed.
- How to use: open a world scene and pick *Tools > Low Poly Worldbuilder > Paint > Paint Material* (or the tool in the
  Tools overlay). Click a swatch in the brush overlay to choose the material (or use the *Eyedropper* and click the
  terrain), then drag over the terrain; strength is opacity, falloff is hardness. Hold Ctrl to erase back to the
  world's base material, Shift to soften blends. *Surface filter* "All Surfaces" also reaches hidden surfaces (behind
  overhangs, inside caves); "By Normal" with direction Down paints only ceilings. *Replace* turns the "From" material
  into the active one; *Tint Paint* shifts hue and brightness. *Fill* paints all connected surface from the clicked
  point within the angle, material and distance limits; it runs in the background with a progress bar you can cancel.
  Every stroke and fill is one undo step (fills over 60 000 bricks ask first and cannot be undone).

### T-13 · Material palette and triplanar terrain shader
- `Terrain.Materials.MaterialPalette` (asset, *Create > Low Poly Worldbuilder > Material Palette*): up to 32 entries
  with name, solid or textured type, surface tag, tint, albedo, normal and mask maps, triplanar scale and sharpness,
  normal strength, and optional separate top surface with blend angle and softness. Texture size per palette (256,
  512, 1024). Default entries keep the tool indices (1 grass, 2 rock, ...). UI Toolkit inspector with validation.
- `PaletteBinder` rewritten: parameter lookup texture plus albedo, normal and mask `Texture2DArray`s as globals; any
  texture size or format is resampled; rebuilds only what changed. `MaterialBlendMode` (Blended, Hard-Edged) as the
  global `_LPW_BlendMode`. `TintCode`: tint byte encoding (hue and brightness nibbles, 0 neutral).
- `WorldAsset.Palette` and `WorldAsset.MaterialBlendMode`; `AuthoringContext` follows changes every frame (also
  shading style changes) and exposes `Palette` and `TerrainMaterial`.
- Terrain shader: triplanar texturing from the arrays (weights from the shading normal, so no stretching on cliffs or
  cave ceilings), top/side variants, normal and mask maps, two materials per triangle with instant Blended/Hard-Edged
  switch, decoded tint. Still one `UnityPerMaterial` buffer and no keywords (SRP Batcher).
- Mesher: `VertexMaterials`; triangles whose corners differ in material get their own vertices so material indices are
  constant per triangle (DECISIONS T13-1). Watertight test helpers weld by position.
- Tests: tint round trip and multiplier, palette limits and validation, binder globals, mixed solid and textured
  entries with format conversion, selective rebuilds, blend mode switch without rebuild or keywords, canonical and
  merged vertex materials, seam triangles constant and watertight, single-material meshes unsplit; PlayMode renders of
  a checker-textured wall and ceiling (no stretching) and the blend switch without remesh (captures `T-13_*.png`).
- How to use: create a palette (*Assets > Create > Low Poly Worldbuilder > Material Palette*; it starts with the
  default colours) and drag it into the **Palette** field of your World asset (empty = built-in default). Expand an
  entry to change its colour, or set **Type** to Textured and assign an albedo (optionally normal and mask) texture;
  **Scale** is metres per repeat. Tick **Separate Top Surface** for e.g. grass on top and rock on slopes, tuned with
  the blend angle. The terrain in the scene view updates as you edit. Switch **Material Blend Mode** on the World asset
  between Blended and Hard-Edged; the change is instant. Check the SRP Batcher in *Window > Analysis > Frame Debugger*
  (terrain draws are grouped under "SRP Batch").

### T-12 · Cliff tool
- `Terrain.Fields.Ops.CliffOp`: lifts one side of a curve (up to 32 nodes, smoothed with Catmull-Rom) into a cliff:
  face angle, horizontal ledges at world heights (strata), plateau, smooth fall back to the old terrain, concave talus
  apron, ridged roughness and erosion noise, end taper, optional face material. `CliffShapeSettings`, `CliffOpMode`
  (lift; added volume for previews). `FitToTerrain` fits the vertical range of the op to the terrain under it.
- *Cliff* tool: click nodes along the foot of the cliff, per-node height on a post handle, arrows towards the high
  side, Flip side (F), preview of the added rock, Enter or Commit builds it as one undo step, Esc cancels. Cliff
  section in the brush overlay with a status line (length, height, preview time).
- `PathEditor.RadiusIsHeight` (a node's radius drawn and edited as a height). `FieldPreviewLayer` meshes in parallel
  chunks, takes op settings (previews skip re-normalisation) and reports copy, op and mesh times.
- `TestFields.AssertWatertight` asserts only on failure (about 50 s to under 1 s on a 68k-triangle mesh).
- Tests: 104 m cliff on 3° terrain with default settings (untouched in front and behind, plateau at +20 m, steep face,
  ledges, talus apron, tapered ends), flip side, preview speed and isolation, commit undo, seed determinism, curve
  smoothing and node validation, tool defaults equal op defaults, 40 fuzzed cliffs (finite, watertight).
- Demo scenes `Samples/Tickets/T-12/T-12_GentleHills.unity` (world for the editor tool) and `T-12_Scripted<View>.unity`
  (overview, face, plateau), with screenshots in `Samples/Tickets/T-12/Screenshots~/`.
- How to use: open a world scene, pick *Tools > Low Poly Worldbuilder > Cliff* (or the scene view tool bar). Click the
  terrain along the foot of the cliff to add nodes; the arrows point to the high side (F flips it). Select a node to
  move it or drag its post to change its height; a "+" between nodes inserts one, Delete removes. Shape settings are in
  the brush overlay's Cliff section; the orange preview shows the rock that will be added. Enter commits (one undo
  step), Esc cancels.

### T-11 · Path editor and Cave tool
- `Terrain.Fields.Ops`: `CapsuleSweepOp` (tunnel along up to 32 nodes: round cones, wobble, radius noise, flat walkable
  floor), `EllipsoidOp` (chamber), `CaveShapeSettings`, `CaveOpMode` (subtract, add, intersect for previews).
- `Editor.Tools.PathEditor`: self-contained 3D path editor (add, select, move, insert at segment midpoints, delete,
  per-node radius, slope colouring). `FieldPreviewLayer`: previews an op on a copy of the affected bricks, meshed and
  drawn as an overlay (`PreviewOverlay.shader`).
- *Cave* tool with Tunnel and Chamber (preview, Enter or Commit, Esc cancels; one undo step), Entrance (drag along the
  view direction) and Freehand (noisy carve brush, Ctrl adds). Cave section in the brush overlay with a status line
  (length, steepest slope, preview time).
- Air placement (BR-07): `BrushState.AirPlacement` and `AirDistance`, `WorldTool.AirHit`, `CursorInAir`; overlay toggle.
- `SculptTool.ApplyAsUndoStep` for ops committed outside a stroke.
- Tests: 60 m tunnel under a test mountain (open, rock above, floor at the expected height, flat across, slope below
  35°), preview speed and isolation, commit undo, chamber, seed determinism, node list validation, path editor, air
  placement, 120 fuzzed cave ops (finite, watertight).
- Demo scenes `Samples/Tickets/T-11/T-11_CaveMountain.unity` (world for the editor tool) and `T-11_Scripted<View>.unity`
  (outside, inside the tunnel, inside the chamber), with screenshots in `Samples/Tickets/T-11/Screenshots~/`.

### T-10 · Flatten, Level, Extrude and Undercut
- `Terrain.Fields.Ops`: `PlaneOp` (Flatten), `HeightOp` (Level with optional max cut and max fill), `SweptOp` (sphere
  swept along a path with a falloff-shaped radius profile and an optional lip; `Extrude` and `Undercut` factories),
  `PlaneMode` (both, cut only, fill only), `SweptOpMode`.
- `TopologyGuard`: a new `FieldOpRunner` step that removes checkerboard voxel faces so meshes stay manifold
  (`FieldOpResult.TopologyFlips`).
- `FieldUndoStack.RevertRecording`; `EndRecording` skips bricks that ended unchanged.
- `FieldOpSettings.FallbackMaterial` and `FieldOpSettings.AtSurface`: new terrain far from other solid voxels takes the
  material of the surface it was pulled from (tools pass the click or dab point).
- `Editor.Tools`: *Flatten* (persistent plane with handles, PageUp/PageDown, Esc), *Level* (target height, eyedropper,
  range limits), *Extrude* (normal, view or axis; drag sets the length; Ctrl pushes in) and *Undercut* (drag sets the
  depth, back size, lip). `SweepTool` base for drag tools; `WorldTool.UsesDabs`, `StrokeDrag` and `ToolGUI` hooks;
  `SculptTool.ApplyOp`. Overlay sections per tool; new settings in `SculptSettings`.
- Tests: ledge, overhang with and without lip, Flatten within one voxel (flat and tilted), cut-only Flatten, Level fill
  and cut, Level limits, one undo step per stroke, reverted drags equal one application, drag back to zero, drag
  length, 300 fuzzed ops (finite, watertight).
- Demo scenes `Samples/Tickets/T-10/T-10_CliffWall.unity` (cliff-wall world for the editor tools) and
  `T-10_Scripted<View>.unity` (overview, ledge, overhang, flattened mound, levelled platform), with screenshots in
  `Samples/Tickets/T-10/Screenshots~/` (a folder Unity does not import).

### T-09 · Field operations, undo and first sculpt tools
- `Terrain.Fields.Ops`: `IFieldOp` (prepare plus per-voxel apply on a read-only `FieldRegion`), `FieldOpRunner`
  (Burst pipeline: region copy, op, material inheritance, re-normalisation, changed bricks only, extent clipping),
  `FieldRenormalizer`, `SdfCombine` (smooth union, difference, intersection), `BrushOp` (Raise, Lower, Smooth; averaged
  normal or world up; blend; volume preservation), `IFieldEditRecorder`.
- `Editor.Core.FieldUndoStack` and `WorldUndoProxy`: one Unity undo step per stroke, compressed brick deltas,
  100 steps or 512 MB.
- `Editor.Tools.SculptTool` with *Raise / Lower* and *Smooth* (Shift held smooths with any sculpt tool), sculpt settings
  and dab timing in the brush overlay, `WorldTool.AfterDabs` and `WorldTool.Scope`.
- `AuthoringContext.GetOrCreateService` / `GetService`: per-world editor state that is disposed with the world.
- Tests: raise, lower and crater, walls pushed sideways by the averaged normal but not by world up, smoothing with and
  without volume preservation, material inheritance and override, extent clipping, re-normalised distances, 1,000
  fuzzed ops (finite, watertight), 200 strokes undone and redone bit-exactly, redo branch, history limits, dab latency.
- Demo scenes `Samples/Tickets/T-09/T-09_ScriptedSculpt.unity` (runtime API) and `T-09_SculptSandbox.unity` (a world
  for the editor tools).

### T-08 · Brush engine and field picking
- `Terrain.Fields.FieldRaycast` and `FieldRaycaster`: ray versus field without colliders (skips constant bricks,
  sphere-traces dense ones, bisection refinement, optional tile extent). `FieldHit` (position, normal, distance).
- `Terrain.Fields.BrushShape` and `BrushMath.BrushWeight`: blittable, Burst-compatible brush stamp (sphere, cylinder,
  box, image; 256-entry falloff, noise, rotation).
- `Editor.Brushes`: `BrushDefinition` (brush preset asset), `BrushState` and `BrushSession` (shared settings, saved in
  preferences), `BrushStrokeSampler` (fixed-spacing dabs, independent of mouse speed), `BrushLibrary` with the default
  brushes Soft Round, Hard Round, Rocky, Ridge, Crater, Plateau, Cliff Chisel and Smooth Blob.
- `Editor.Tools.WorldTool` (stroke lifecycle `StrokeBegin`/`Dab`/`StrokeEnd`, field picking, cursor with footprint,
  falloff ring and volume wireframe, visible from inside caves), `BrushSettingsOverlay` (UI Toolkit) and
  `BrushShortcuts` (`[`/`]` size, Shift+`[`/`]` strength, Toggle Invert; Ctrl/Shift held invert/smooth).
- Benchmark `Editor/Benchmarks/RaycastBenchmark` and report `Docs/Benchmarks/T-08_Raycast.md` (0.013 ms mean on the
  4 × 4 km world).
- Tests: analytic sphere at three voxel sizes, cave walls and ceiling, overhang underside, extent clipping, misses,
  Burst versus managed, raycast cost, brush weights per shape, image masks, noise, Burst brush evaluation, stroke
  sampling at different speeds, jitter determinism, alignment, default library, shortcuts, tool picking.
- Demo scene `Samples/Tickets/T-08/T-08_FieldPicking.unity` (mesa with a tunnel cave and an overhang) and the sample
  editor tool *LPW Test Brush*. `TicketDemoSceneBuilder.Build` takes an optional configure callback.

### T-07 · World scene, editor world view and setup wizard
- `WorldAuthoring` (scene root `World`, references the asset only), `AuthoringContext` (field, storage, store,
  tile extent, mesh view, `AddTile`, `Save`).
- `Editor.Core.EditorWorldHost`: loads worlds in Edit Mode and Play Mode with hidden, non-saved renderers, saves on
  scene save and before domain reloads.
- `Editor.Core.WorldCreator` and the setup wizard (*Tools > Low Poly Worldbuilder > New World...*): name, folder,
  resolution preset or custom, chunk size, tile size, tile count, Empty or Flat at a height.
- Scene view overlay "Low Poly World": bricks, sections, triangles, chunk grid and bounds toggles, Save terrain.
- Terrain: `TileExtent`, extent clipping with open edges in `SurfaceNetsMesher`, `HeightfieldSource`, `TileOperations`
  (flat tiles, blended tile expansion, surface height query).
- Tests: clipping, blended expansion (including a base height below the ground level), wizard creation, scene size
  and contents, scene reopen reloads, adding a tile saves it, Play Mode keeps the terrain.
- Demo scene `Samples/Tickets/T-07/T-07_WorldExtent.unity`.

### T-06 · World asset and data store
- `WorldAsset` (*Assets > Create > Low Poly Worldbuilder > World*): GUID, voxel size, chunk size, shading defaults
  (`ShadingStyle`, hybrid angle, jitter), data folder name, ground level, and the tile extent (tile size 64/128/256 m,
  tile list, base height, tile geometry helpers).
- `Data`: `Crc32`, `AtomicFile` (temp, replace, `.bak`), `TileData`/`TileFile` (versioned, checksummed,
  per-brick Deflate, single-brick read), `IFormatMigrator` with `FormatRegistry`, and `WorldDataStore` (data folder,
  tile read/write, backup fallback, dirty tiles).
- `Terrain.Fields.FieldTileSerializer` (field and tile conversion) and `TerrainField.WriteEncodedBrick`.
- `WorldStorage`: create, load, save all and save dirty for a world's field.
- Tests: CRC reference value, tile round trip and corruption, save/reload hash across a real domain reload, dirty
  tiles, simulated crash, backup fallback, migrator chain, missing migrator, tile geometry.
- Demo scene `Samples/Tickets/T-06/T-06_WorldDataStore.unity`.

### T-05 · Terrain shader v1 (URP)
- `Shaders/Terrain/LPWTerrain.shader` (`LowPolyWorldbuilder/Terrain`): ForwardLit, ShadowCaster, DepthOnly and
  DepthNormals passes; Faceted, Smooth and Hybrid shading as a material property; palette colours from the vertex
  colour (MatA, MatB, Blend, provisional Tint); fog, main and additional lights, Forward+, shadows; SRP Batcher
  compatible constant buffer.
- `Shaders/Include/LPWCommon.hlsl`: material decode, palette lookup, shading normals (shared with later shaders).
- `Terrain.Materials.PaletteBinder`: 32 × 1 palette texture bound globally as `_LPW_PaletteTex`, with a test palette.
- `WorldResources.TerrainShader` references the shader.
- Tests: shader compiles without errors, the four URP passes and light modes, style switching adds no keywords,
  palette binding.
- Demo scene `Samples/Tickets/T-05/T-05_TerrainShader.unity`: the same field three times in Faceted, Smooth and
  Hybrid style, buttons to switch all instantly, hybrid angle slider.

### T-04 · Field mesh view and incremental remeshing
- `Terrain.Meshing.FieldMeshView`: renders a `TerrainField` in any scene with pooled `TerrainSectionRenderer`s;
  own dirty channel, affected-section marking across borders, nearest-first parallel remeshing with a per-frame cap,
  upload frame budget, `OnSectionMeshed` and `SectionRemoved` events, host-supplied `HideFlags`, statistics.
- `FieldMeshViewSettings` (section size, mesher settings, budgets, material, layer, shadows).
- Mesher: edge crossings are kept strictly inside edges, so zero-distance voxels cannot create zero-area triangles.
- Tests: watertight across sections after the initial build and while a carve crosses section borders, exactly the
  affected sections remesh, nearest first, empty sections return to the pool, hide flags, disposal; PlayMode frame
  time of the demo (6.5 ms average).
- Demo scene `Samples/Tickets/T-04/T-04_IncrementalRemesh.unity`: a sphere carves a trench every frame, with counters.

### T-03 · Surface Nets mesher
- `Terrain.Meshing`: `SurfaceNetsMesher` and the Burst job `SurfaceNetsJob` (one vertex per surface cell at the mass
  point of edge crossings, quads split along the shorter diagonal, gradient normals, degenerate triangle removal,
  seamless region borders), `MeshSettings` (seeded smooth jitter 0 to 1, LOD placeholder), `MeshBuildResult`,
  `TerrainVertex` (20 bytes), `MeshUploader` (`SetVertexBufferData`/`SetIndexBufferData`, 16-bit indices when possible).
- `Terrain.Fields.TorusFieldSource` for tests and demos.
- Tests: watertight sphere and torus (with and without jitter, Euler characteristic), outward winding, normals,
  no zero-area triangles, brick-by-brick meshing equals whole-region meshing, empty and solid regions, flat ground on
  the implicit ground (no underside or walls), jitter determinism, Unity mesh upload, timing (0.11 ms per dense brick).
- Demo scene `Samples/Tickets/T-03/T-03_SurfaceNets.unity`: noise terrain with caves, sphere and torus, jitter slider.

### T-02 revision · 1 m target resolution
- Brick size 8³ (was 16³), chosen by the benchmark at 1 m voxels: `Docs/Benchmarks/T-02_BrickSize_1m.md`.
- Bricks store distance and material as separate channels: distances 2 bytes per voxel, materials uniform, as a
  16-entry palette with 4-bit indices, or raw (`MaterialEncoding`). `Voxel` is unchanged as the API value type.
- Optional implicit ground: absent bricks below a ground level read as solid (`TerrainField` constructor,
  `FieldSnapshot.DefaultValue`); `SyntheticTerrainSource.SolidGround`.
- The 4 × 4 km synthetic world at 1 m needs 719 MB (was 1,721 MB at 8³ and 2,789 MB at 16³).
- `TerrainField.DenseBrickBytes` became `DecodedBrickBytes`; new block counters and `DenseDataBytes`.
- Default voxel size of `TerrainField` is 1 m.
- Tests: implicit ground, material encoding transitions (uniform, palette, raw and back), palette compaction,
  budget extrapolation at 1 m.

### T-02 · Sparse terrain field
- `Terrain.Fields`: `FieldConstants` (16³ bricks, ±2 voxel band), 6-byte `Voxel`, `BrickRecord`, `TerrainField`
  (sparse brick table, uniform/dense bricks, automatic collapse and expansion, unbounded writes, bounds, content hash,
  memory estimate), `FieldSnapshot` (job view), `FieldSampler` (cached point, trilinear and gradient sampling),
  `DirtyTracker` with independent `DirtyChannel`s.
- `FieldGenerator` and `IFieldSource` (Burst brick classification and fill), `SphereFieldSource`,
  `SyntheticTerrainSource` (benchmark world).
- `NativeScope` can track container memory (`TrackContainer`).
- Benchmark harness `Editor/Benchmarks/FieldBenchmark` and report `Docs/Benchmarks/T-02_BrickSize.md`:
  16³ chosen, 633 MB for the 4 × 4 km synthetic world (TR-02 met).
- Tests: get/set across brick borders in all octants, collapse and expansion, analytic sphere distance and gradient,
  Burst snapshot reads, content hash, dirty channels, determinism, memory extrapolation, leak checks.
- PlayMode smoke test for all ticket demo scenes, with screenshots.
- Demo scene `Samples/Tickets/T-02/T-02_SparseField.unity`: brick visualiser with switchable brick size.

### T-01 · Core primitives
- `CoordMath` (negative-safe `FloorDiv`/`FloorMod`, power-of-two variants, world/voxel/brick/local conversions),
  `Morton` (2D/3D, signed), `Aabb`, `IntAabb`, `ChunkCoord`.
- `Rng` (PCG32), `Hash` (xxHash32/lowbias32), `Noise` (Perlin, Fbm, Ridged, Voronoi, domain warp). All Burst
  compatible and deterministic.
- `ObjectPool<T>`, `MinHeap<T>`, `FrameBudget`, `NativeScope` (tagged native allocation tracking with leak assertion).
- Tests: coordinate math in all octants, Morton round trips, PCG reference sequence, hash and noise golden values,
  noise ranges and continuity, Burst-versus-managed equality, allocation-free pool and heap, leak detection.
- Demo scene `Samples/Tickets/T-01/T-01_NoisePreview.unity`: live Burst noise preview.

### T-00 Â· Project skeleton and conventions
- Folder layout from Implementation Tickets 2.1 with a namespace marker (`NamespaceDoc`) for every namespace in 2.3.
- Four assembly definitions: `LowPolyWorldbuilder.Runtime` (unsafe code on), `LowPolyWorldbuilder.Editor`,
  `LowPolyWorldbuilder.Tests.EditMode`, `LowPolyWorldbuilder.Tests.PlayMode`.
- `Core.WorldLog` (leveled, prefixed logging), `Core.PackagePaths` (tool root resolution for folder or package),
  `Core.WorldResources` asset at `Resources/LowPolyWorldbuilder/WorldResources.asset`.
- `WorldManager` instance registry and a minimal `WorldInstance`.
- `ArchitectureTests`: asmdef whitelist, dependency direction (source and compiled IL), namespace/folder match,
  editor-code guards, static mutable state.
- `run_tests.ps1` / `run_tests.sh` for both test suites, failing on compiler warnings in the tool.
- Demo scene `Samples/Tickets/T-00/T-00_Foundation.unity`, generated by `TicketDemoSceneBuilder`.
