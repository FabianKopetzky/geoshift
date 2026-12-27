# Progress

Status per ticket. "Done" means the agent's review gate passed; "Approved" means the product owner reviewed it.

| Ticket | Title | Status | Notes |
|---|---|---|---|
| T-00 | Project skeleton and conventions | Approved | EditMode 15/15, PlayMode 2/2, 0 warnings |
| T-01 | Core primitives | Approved | EditMode 56/56, PlayMode 2/2, 0 warnings |
| T-02 | Sparse terrain field | Approved | Revised for 1 m: 8³ bricks, split channels, implicit ground, 719 MB for 4 × 4 km |
| T-03 | Surface Nets mesher | Approved | EditMode 82/82, PlayMode 6/6, 0 warnings, 0.11 ms per dense 8³ brick |
| T-04 | Field mesh view and incremental remeshing | Approved | EditMode 89/89, PlayMode 8/8, 0 warnings, carve demo 6.5 ms/frame |
| T-05 | Terrain shader v1 (URP) | Approved | EditMode 93/93, PlayMode 9/9, 0 warnings. Manual: Frame Debugger (SRP Batcher), Forward and Forward+ renderers, shadows |
| T-06 | World asset and data store | Approved | EditMode 104/104, PlayMode 10/10, 0 warnings. Gate: hash identical across a real domain reload, crash keeps the old file, the dummy migrator runs |
| T-07 | World scene, editor world view and setup wizard | Approved | EditMode 109/109, PlayMode 11/11, 0 warnings. Manual: run the wizard, toggle grid/bounds overlay, enter Play Mode |
| T-08 | Brush engine and field picking | Approved | EditMode 133/133, PlayMode 12/12, 0 warnings. Raycast 0.013 ms mean on 4 × 4 km. Manual: LPW Test Brush cursor in the T-08 scene (cave, overhang), overlay, shortcuts |
| T-09 | Field operations, undo and first sculpt tools | Approved | EditMode 148/148, PlayMode 14/14, 0 warnings. 16-voxel dab visible in 11.5 ms; 200 strokes undo/redo bit-exact; 1,000 fuzzed ops watertight. Manual: Raise / Lower, Smooth, Ctrl, Shift and Ctrl+Z in T-09_SculptSandbox |
| T-10 | Flatten, Level, Extrude and Undercut | Approved | EditMode 163/163, PlayMode 20/20, 0 warnings. Ledge, overhang (with lip), Flatten within one voxel, Level to target; one undo step per stroke. Topology guard keeps meshes manifold. Screenshots in `Samples/Tickets/T-10/Screenshots~/`. Manual: tools in T-10_CliffWall |
| T-11 | Path editor and Cave tool | Approved | EditMode 172/172, PlayMode 24/24, 0 warnings. 60 m tunnel under the test mountain: open, rock above, flat floor below 35°. Preview 16.7 ms per drag. Commit is one undo step. Manual: Cave tool in T-11_CaveMountain |
| T-12 | Cliff tool | Approved | EditMode 180/180, PlayMode 28/28, 0 warnings. 104 m cliff on 3° terrain with defaults: steep face 35/35 columns, ledges 31/35, talus 35/35, plateau +20 m; preview 75 ms worst per drag (gate 100); commit one undo step. Screenshots in `Samples/Tickets/T-12/Screenshots~/`. Manual: Cliff tool in T-12_GentleHills |
| T-13 | Material palette and triplanar terrain shader | Approved | EditMode 192/192, PlayMode 30/30, 0 warnings. O-3 resolved: 2 materials per triangle, exact Hard-Edged (DECISIONS T13-1). Checker-textured wall and ceiling render without stretching; blend switch without remesh or rebuild (captures `Logs/LPW/Screens/T-13_*.png`). Manual: edit a palette and watch the scene view; SRP Batcher in the Frame Debugger |
| T-14 | Material paint tools | Approved | EditMode 202/202, PlayMode 30/30, 0 warnings. Overhang: camera-facing paints front face and open ground only, All Surfaces reaches underside and hidden ground; fill thresholds and undo tested. 100 m dab 13.7 ms median on 4 × 4 km; whole-world fill 6.1 s (gate 10 s, `Docs/Benchmarks/T-14_Paint.md`). Manual: paint, fill and eyedropper in a world scene |
| T-15 | Cave painting workflow | Approved | EditMode 212/212, PlayMode 31/31, 0 warnings. 30 m cave: floor, walls and ceiling dressed by one Surface Classes command (all samples correct). Cutaway box, flipped box, plane and x-ray render as expected and restore the image exactly, nothing remeshed (captures `Logs/LPW/Screens/T-15_*.png`). Clip variants stripped from builds by `ClipVariantStripper`. Manual: LPW View overlay and Surface Classes in a cave world; a player build to confirm no `LPW_EDITOR_CLIP` variants (build report) |
| T-16 | Chunk grid and terrain bake pipeline | Approved | EditMode 220/220, PlayMode 35/35 (with T-17), 0 warnings. 4 × 4 km reference world: full bake 29.5 s (BK-09 gate 10 min), one brick → 1 chunk rebaked in 2.85 s, no change 0.47 s; 64 → 128 → 64 m leaves source files byte-identical and the archive byte-identical to the first bake; two bakes byte-identical (`Docs/Benchmarks/T-16_Bake.md`). Chunks are watertight across borders. Manual: Bake window (bake, cancel, clean, chunk size) on a world |
| T-17 | Runtime load, unload and terrain streaming | Approved | EditMode 220/220, PlayMode 35/35, 0 warnings. LoadAsync completes only when the ready area is active, with progress. 50 load/unload cycles: managed and native memory within 1%, no meshes or objects left. 5 km flight, 2 ms budget: worst tick 2.4 ms in warm-up, 1.8 ms after (gate 4 ms); GC in the measured pass equals the control pass without streaming. Product owner's TestWorld streams all 64 chunks (929k triangles) through a WorldBootstrap. Manual: fly the TestWorld in Play Mode with the Free Fly Camera |
| T-18 | Terrain collision and readiness API | Approved | EditMode 220/220, PlayMode 38/38, 0 warnings. 6,828 downward rays over the collision radius all hit (worst 0.01 m off the analytic surface); cave floor and ceiling hit along a carved tunnel. Ball held until collision ready (false before, true after, one OnAreaReady) lands at ground + radius. Painted sand patch returns Sand/"Sand". Collision activation worst 0.42 ms per frame (budget 2 ms); 5 km flight with collision: worst tick 2.3 ms, GC equal to the control pass. Manual: walk or drop objects in the TestWorld after rebaking |
| T-19 | Terrain LOD chain and seam handling | Approved | EditMode 226/226, PlayMode 40/40, 0 warnings. Spike: stitching needs 16 variants per chunk and LOD; skirts chosen, flared 1 cell across the border (straight skirts left slots: 7 to 391 of 44,800 rays and 10 of 44 rendered views leaked). All 24 borders of a 4 × 4 chunk block × every neighbouring LOD pair: 2.69 M rays, 0 see-through, worst gap 3.96 m (within the skirt depth); 44 rendered views, 8.55 M terrain pixels, 0 background below the terrain. LOD error at LOD3 1.15 m with ~¼ triangles per level. Rings consistent before and after moving 256 m; up to 33 cross-fading switches at once. Default rings within 1.5 km: ~1.03 M triangles (NF-P02 1.5 M); counts per ring via `GetTriangleCount(lod)` until the T-22 overlay (T19-3). 5 km flight on a 4-level world: worst tick 2.44 ms after warm-up, GC equal to the control pass |
| T-20 | Distant terrain proxy | Approved | EditMode 230/230, PlayMode 42/42, 0 warnings. Proxy per 8 × 8-chunk far tile at 16-voxel cells: ±0.17 m on gentle hills, −2.04/+1.73 m on steep ones, 1/237 of LOD0's triangles. Horizon at 3 km (6.4 km test world): silhouette within 2 px of a reference with every chunk loaded (mean 0.17 px), 0 background pixels below terrain in 8 horizon, 4 overview and 18 border views; at most 18 draw calls (tiles merged 2 × 2, T20-3; 49 unmerged); loaded terrain changed by the proxy in 75 pixels over 18 views (control without mask: 21,925 in 3). 5 km flight with the proxy: far tick < 1 ms, median GC per frame equal to the control (criterion T20-4). Coarse LOD materials now come from the surface (T20-2, Revision 4) |
| T-21 | Settings, presets and Project Settings page | Approved | EditMode 240/240, PlayMode 43/43, 0 warnings. 16 settings found by the reflection table; JSON round trip exact for every value; Low/Medium/High/Ultra as agreed (collision untouched). Live changes reach the streamer within 0.015 s (gate 1 s): radius 300 → 150 m releases 88 → 36 chunks, Low preset grows to 484, view scale 0.4 back to 112. Budgeted chunk releases: 5 km flight worst warm-up tick 2.7 ms (was 3.9, T21-8). Manual: Project Settings > Low Poly Worldbuilder (Create Settings, edit presets), World Settings Panel in Play Mode, Preferences > Low Poly Worldbuilder tool presets |
| T-22 | Play Mode flow, build pipeline and streaming preview | Approved | EditMode 246/246, PlayMode 45/45, 0 warnings. **Windows player and Editor Play Mode stream identically**: byte-identical traces at 7 checkpoints (active chunks with LOD, collision, triangles, far tiles) of a World Scene without bootstrap, built and run headless (`PlayerStreamingCheck`, Docs/Benchmarks/T-22_PlayerCheck.md). Command-line bake headless: exit 0, 784 chunks, every blob validated (corrupted blob detected in tests). Overlay: 127k map pixels and all counts match the streamer while flying (queued, loading, ready, LOD0 to LOD2 seen). Unchanged world before Play Mode: 0.08 s with fingerprint, 1.7 s open without (LargeWorld, 16,448 chunks; gate 3 s). Fixed on the way: Burst AOT crash in the brick hash job (T22-9, one full rebake), headless texture arrays (T22-10). Build uses `BuildPlayerProcessor` (T22-3). Manual: press Play in a World Scene; Window > Low Poly Worldbuilder > Streaming Preview |
| T-23 | Foliage data model, storage and bake | Done | EditMode 256/256, PlayMode 45/45 (full suite), 0 warnings. Types from Grass_01, Plant_01 and a test-built LODGroup tree (LP_Tree_01 / _NL): 2 LODs with screen heights, tree wind. 1,000,000 instances: save 1.5 s (22.9 MB), reload bit-identical, bake 1,024 blobs at 23.29 B/instance compressed (24.21 raw), worst re-quantisation error 0.1 mm. Sphere and box queries equal a brute-force search; a 10 m query among 1 M takes 0.05 ms. No GameObjects created. Incremental: 1 changed instance rebakes 1 chunk. Decisions T23-1 to T23-8 (tile size, chunk grid, per-tile height base answered by the product owner). Manual: Assets > Create > Low Poly Worldbuilder > Foliage Type from Prefab on pack prefabs |
| T-24 | Foliage rendering | Done | EditMode FoliageRenderTests 6/6 and the explicit PlayMode reference, filtered; 0 warnings. **Player 1920 × 1080: 571k visible mixed instances at 103 FPS avg, 67 FPS 1% low** (RTX 4070 Laptop, gate 500k at 60 FPS), 9 draw commands constant over a full turn, 0 GC collections (Docs/Benchmarks/T-24_Foliage.md). Editor Play Mode reference 23 FPS (BACKLOG). Draw commands equal groups × LODs with 4 or 64 chunks. Streamed foliage equals a brute-force draw-distance check at 3 positions; density 0.5 draws half, thinning is nested and deterministic; shadow view uses its own distance. Pack grass, bush and a three-LOD tree render through BRG (Logs/LPW/Screens/T-24_Foliage.png). Streaming allocates 0 bytes after warm-up. Decisions T24-1 to T24-9 (one shared buffer, Keep All, material conversion answered by the product owner). Manual: Scene view foliage + overlay; Play Mode debug overlay; Project Settings > Foliage |
| T-25 | Foliage painting tools | Done | EditMode Foliage, Architecture, Brush, Settings, Undo and Instancing tests 69/69, filtered; 0 warnings. **Same stroke at two speeds × three passes: 352 / 352 (target 360, −2 %)**, passes 2 and 3 add 0. Sphere 2,513 / 2,513 with even caps and band (any orientation). 110 grass instances hang from a cave ceiling at 100 % alignment. Slope, altitude and material filters hold. Erase touches only selected types; Replace, Modify, Re-randomise, Select/Move/Snap and Delete all undo and redo. **20 m dab on 105k instances: worst 34.4 ms incl. upload and undo capture** (gate 50 ms). Decisions T25-1 to T25-9 (3-axis grid-line scatter, seed + distance occupancy, tile-snapshot undo, page-diff uploads). Manual: Tools > Low Poly Worldbuilder > Foliage > Paint Foliage + Foliage overlay |
| T-26 | Foliage terrain following | Done | EditMode FoliageConformTests 5/5, WorldSceneTests (editor wiring), Foliage, Architecture, Undo, filtered; full EditMode suite at the end; 0 warnings. **200 random sculpt and cave ops on 50,000 instances: worst 0.05 m off the surface** (limit 0.25 m; 31,712 moves, 168 removals). Cave through a grass hillside: no floating or buried grass; one undo and redo restore terrain and foliage together. **10,000 affected instances in 7.9 ms** (gate 20 ms). Repainted ground refreshes the material and keeps instances (product owner); Follow Terrain off leaves a type alone; session switch works. Decisions T26-1 to T26-7 (stroke event inside the undo group, edge scan instead of gradient descent). Manual: sculpt through foliage; Foliage overlay or Tools > Low Poly Worldbuilder > Foliage > Update Foliage on Sculpt |
| T-27 | Wind system | Done | EditMode WindTests 8/8, Settings, Foliage, Architecture, filtered; full suite at the session end; 0 warnings. **Player 1920 × 1080: 560,884 wind-animated grass instances, wind High vs. Off: +0.050 ms main-thread CPU median, +0.060 ms mean** (gate ±0.1 ms; interleaved 1 s segments, Docs/Benchmarks/T-27_Wind.md). Rock (Wind Mode None) and tree in one strong zone rendered calm and windy: 0 rock pixels change, 2,423 tree pixels (Logs/LPW/Screens/T-27_Wind_*.png). Zone border: no jump (< 0.007 per cm over a 5 m falloff). CPU sampler inside, outside, falloff, rotated box, additive, override, priority and zone limit as expected; Tick, Upload and Sample allocate 0 bytes; zones upload only when changed. Decisions T27-1 to T27-10 (mask derived in the shader, uniform branch instead of keywords, zones as a global vector array, first world drives the globals). Manual: Tools > Low Poly Worldbuilder > Wind > Preview Wind in Scene View; Add Component > World Wind Zone; Project Settings > Wind |
| T-28 | Foliage scatter rules, exclusion zones and ground colour | Done | EditMode FoliageScatterTests 5/5, Foliage, Wind, Architecture, WorldScene, filtered; full suite at the session end; 0 warnings. **Forest Floor set over 1 km² of hills: 2,109,404 instances in 3.4 s; rerun (replace) and a fresh grid give the identical hash 30DEAF16877B1D89, also in a second test run**; another seed gives another layout of the same density. Rotated box and polygon exclusions keep 0 instances inside; painting skips them; Clear Inside removes both types. Grass on red soil renders red at the base, blue after the ground is repainted (Logs/LPW/Screens/T-28_Ground_*.png). Scatter, rescatter and clear undo and redo. Fix: transparent pack grass was drawn as opaque cards (T28-9). Decisions T28-1 to T28-9 (replace in region, painting grid in 32 m blocks, exclusions on demand, ground index in the tint alpha; tree colliders moved to T-29 by the product owner). Manual: Tools > Low Poly Worldbuilder > Foliage > Scatter by Rules; Add Component > Foliage Exclusion; Ground Blend on a Foliage Type |
| T-29 | Placed objects: records, batching and instanced rendering | Done | EditMode ObjectPlacementTests 7/7 and 299 affected EditMode tests (Foliage, Wind, Bake, Build, Play Mode bridge, World, Streaming, Architecture, Documentation), filtered; full suite at the session end; 0 warnings. **A dropped rock is baked into chunk (1, 0) and loads and unloads with it** (renderer reused, collider follows). **200 copies of a two-LOD rock: 1 prototype, 1 group × 2 LODs, 200 drawn with 1 draw command.** A wall across a chunk edge is stored in both chunks and drawn exactly once in every load combination (reference count = loaded chunks), one collider, and stays while either chunk is loaded. 64 rocks, collision radius 70 m: proxies only for chunks inside the radius (9 at the end) while all 64 draw; 0 bytes GC over 90 streaming ticks. Collidable trees: 145 capsules within 60 m, grass none. The gate ran through collector, bake and streamer in EditMode; Play Mode in a real World Scene uses the same path (bake before Play, bootstrap) but was not driven by a test. Decisions T29-1 to T29-11 (prototypes by content, bake-generated registry asset, merged only where it can honour LODs, cull distance and CH-05, objects with the terrain view radius, shared collider pool, foliage colliders by the product owner). Manual: drag a prefab into a World Scene, press Play; World Object inspector; Foliage Type > Collision |
| T-30 | GameObject-mode objects, asset provider and world elements | Done | EditMode WorldElementTests 4/4; full suite EditMode 303/303, PlayMode 45/45 (1 benchmark skipped); 0 warnings. **A point light, particle system, local volume and audio source appear with their chunks and disappear when the player leaves (pool back to 0).** **A By distance light (150 m) loads 122 m from its bounds while its chunk is outside the 50 m radius, unloads far away, hysteresis 10 m.** **Light budget: 4 of 10 shadowed lights keep shadows (a priority-5 light first although farthest, then the nearest); realtime cap 6 disables the rest; removed lights are restored.** **Pooled streaming: 4 instances created, 0 bytes GC over 60 ticks after warm-up.** Overrides: moved/rotated/scaled/renamed instance uses the base prefab; two identical colour overrides share one variant, an intensity override gets another. Gate ran in EditMode through collector, bake, streamer and element layer; a real World Scene in Play Mode was not driven by a test. Decisions T30-0 (product owner) to T30-10. Manual: drop a light into a World Scene, World Element inspector, World Settings light budget |
| T-31 | Object placement tool | Done | EditMode ObjectPlacementToolTests 3/3 plus ObjectPlacement, WorldScene, FoliageScatter, Architecture (31/31), filtered; 0 warnings. **One stroke places 51 rocks with weights 3 : 1 (37 : 14), scale 0.50 to 1.96 within 0.5 to 2, tilt ≤ 10°, 50 distinct yaws, spacing ≥ 1.5 m; one undo removes the stroke.** **Lowering the ground under a grounded rock lists it as floating (2.69 m) without moving it; Snap puts it back on the ground; raising lists it as buried and Snap to ground lifts it.** Clear foliage under: a 4 × 4 m hut clears the grass in its footprint, the rest stays, its footprint is an exclusion for painting and scatter. The ghost preview, palette overlay and move watcher were not driven by tests (manual check). Decisions T31-0 (product owner) to T31-5. Manual: Tools > Low Poly Worldbuilder > Objects > Place Objects; Grounding window; Ctrl+Shift+G |
| T-32 | Dynamic objects, interest sources and collision guard | Done | PlayMode DynamicsPlayModeTests 3/3; full suite EditMode 306/306 (after a fix: the default profile used Destroy in edit mode), PlayMode 48/48 + 1 skipped; 0 warnings. **1,000 spawns and teleports (250 + 750, 182 into unloaded areas, 175 held): no rigidbody fell through, worst depth 0.32 m (collider voxel accuracy).** **Patrol across 11 borders: Keep Chunk Loaded never frozen or despawned, collision under it at every step; Freeze frozen beyond the radius and resumed with velocity and callbacks (2/2).** **Platform: chunk loaded (visual and collision) at all 180 steps across three borders.** **Spawned crate: spawned with parameters 7, despawned holding 42, respawned at home with 42.** No dedicated EditMode tests for the tracker or pins (covered by the PlayMode gate). Decisions T32-0 (product owner) to T32-8. Manual: Add Component > World Dynamic / World Interest; Create > Dynamic Profile |
| T-33 | Queries, state deltas and snapshots | Done | EditMode WorldStateTests 3/3, PlayMode WorldEventsPlayModeTests 1/1; full suite EditMode 309/309 (after updating bake slot counts in BakeTests, FarTerrainTests and fixing empty coarse chunk statistics), PlayMode 49/49 + 1 skipped; 0 warnings. **A chopped Merged tree and a removed foliage tree stay chopped (not drawn, no colliders) across chunk unload/reload and across a snapshot (254 B JSON, 97 B binary) restored in a new world session; both regrow.** **Approximate height: worst 0.005 m over 2,000 samples (1 m voxels).** **`FindObjectsInRadius` finds the tree in an unloaded chunk.** **Events in order: loading, 36 chunk loads (area ready at #17), loaded; unloading, 36 unloads, unloaded** (order documented in WorldEventsPlayModeTests and WorldEvents). Decisions T33-0 (product owner) to T33-8. Manual: code API only (`world.Terrain`, `world.Objects`, `world.Foliage`, `world.State`, `world.Events`) |
| T-34 | Zones: data, authoring and runtime queries | Done | EditMode ZoneTests 9/9, ZoneEditingTests 6/6, Architecture, Documentation, Bake, WorldState, WorldScene, filtered; 0 warnings. **A cave zone (box) under a mountain zone: the query returns the cave inside it and the mountain on the surface above; Forest nested in Northlands wins at equal priority.** **Feathered temperature along a straight line: monotonic in 0.25 m steps across the border, never a step above the feather slope, exactly halfway half a feather inside.** **200 zones: about 3.5 µs per query (gate 5 µs), 0 GC collections over 400,000 queries.** Adding a schema property keeps existing values; `zones.lpwz` and the archive section round-trip bit-exact and rebake only on change. Every edit is one undo step (a handle drag too). Decisions T34-0 (product owner) to T34-5. Not driven by a test: Zone tool handles, overlay drawing and the window UI (manual check). Manual: Tools > Low Poly Worldbuilder > Zones > Zone Tool; Window > Low Poly Worldbuilder > Zones |
| T-35 | Zone hooks: tracker, volume blender and ambience | Done | EditMode ZoneHookTests 7/7, AZoneIsAScatterRegion, ZoneTests, ZoneEditingTests, Architecture, filtered; full suite at the session end; 0 warnings. **A tracked target crossing a border four times (0.3 m jitter on every step) raises exactly four enter/exit events plus the changes; ±0.6 m of jitter on a border raises none (and chatters with the 1 m band off).** **Volume weights change continuously across a 20 m feather (no step above its slope) and share 1 by priority.** **A crossfade moves at most 1/120 per frame at 60 Hz and sums to 1.** A zone scatters only inside its shapes (polygon and rotated box). Decisions T35-1 to T35-5 (components in the root API because of the dependency table). Not driven by a test: Audio playback, the scatter window's zone picker, Volume profiles at Start. Manual: Add Component > Low Poly Worldbuilder > Zone Tracker / Zone Volume Blender / Zone Ambience; Scatter by Rules > Region > Zone |
| T-36 | Map capture and Map asset | Done | EditMode MapCaptureTests 7/7, Architecture, Documentation (filtered); full suite at the session end; 0 warnings. **4 × 4 km at 1 px/m in 16 tiles: 4.6 s (8.2 s with PNG import), gate 60 s.** **Pillars at known positions are within 1 px of the expected map position (1 and 2 px/m).** **Tiles stitch exactly; styles switch.** Decisions T36-1 (Burst ray casts instead of camera and shader), T36-2. Not driven by a test: the window. Manual: Window > Low Poly Worldbuilder > Map Capture |
| T-37 | Map markers, runtime API and UI | Done | EditMode MapRuntimeTests 11/11, MapCaptureTests, ZoneTests, Bake, WorldStorage, WorldScene, WorldState, Architecture, Documentation (filtered, 54/54); full suite at the session end; 0 warnings. **A runtime marker lands at the view maths' position, follows its transform and obeys zoom visibility.** **UI Toolkit and uGUI controls put every marker at the same pixel (1e-3).** **0 bytes allocated per frame for 200 followers and for view refreshes.** Markers baked as archive section 6. Decisions T37-1 to T37-4 (Maps may read Zones, Unity.ugui reference). Not driven by a test: real pointer events in a panel, visual look. Manual: create a MapView or add Map View (uGUI) |
| T-38 | Advanced terraforming tools | Done | EditMode TerraformToolsTests 18/18, Architecture, Documentation, Brush, Undo (filtered, 58/58); 0 warnings. **A slope becomes shelves; 30 erosion iterations cut roughness below 60 %; Naturalize stays within half a voxel; a road from 8 m to 16 m follows its grade through a cut and a fill with smooth banks; every tool is one undo step and keeps the mesh watertight.** Decisions T38-1 to T38-5. Not driven by a test: the tool GUIs (handles, overlay, erosion progress). Manual: Terrace, Erode, Naturalize, Roughen, Path Ramp and Stamp in Tools > Low Poly Worldbuilder |
| T-39 | Region operations, resample, protection and measurement | Done | EditMode RegionAndProtectionTests 14/14, RegionCommandsTests 4/4 (filtered); 0 warnings. **Duplicate and mirror carry foliage, objects and zones; every writer leaves the field hash unchanged inside a protection volume; resampling 2 m to 1 m to 2 m keeps the shape within a coarse voxel; measurements match analytic values.** Decisions T39-1 to T39-5. Not driven by a test: Region, Measure, Protection and Resample GUIs. Manual: Tools > Low Poly Worldbuilder |
| T-40 | Rule-based material painting | Done | EditMode MaterialRuleTests 6/6 plus FieldUndo and Paint tests (filtered, 41/41); 0 warnings; benchmark Docs/Benchmarks/T-40_RulePaint.md. **A mountain is auto-painted by slope and height with one command (100 % of scored voxels); the enclosure rule agrees with a hand-labelled cave world on 99.9 %; the whole 4 × 4 km world takes 3.9 s (slope, height) and 8.2 s (with enclosure); undo restores the exact previous materials.** Decisions T40-1 to T40-6. Not driven by a test: the rules panel and the Scene view preview drawing. Manual: Tools > Low Poly Worldbuilder > Paint > Material Rules… |
| T-41 | World validator, bake report and chunk cost heatmap | Done | EditMode WorldValidatorTests 3/3, Bake and Architecture tests (filtered, 33/33); 0 warnings. **Seeded problems (missing prefab, buried rock, floating rock, lost rock, 50,000 instances in one cell) are all detected and the fixes work; the bake report lists the dense chunk first with a budget warning and the heatmap highlights it.** Decisions T41-1 to T41-5 (manifest version 3 rebakes once). Not driven by a test: the validator and report GUIs and the heatmap drawing. Manual: Tools > Low Poly Worldbuilder > Validate World; Bake window report section |
| T-42 | Editor workflow polish | Done | EditMode WorkflowPolishTests 6/6, WorldSceneTests (incl. UnsavedEditsSurvivePlayMode), BrushTests, ArchitectureTests, FieldUndo (filtered); 0 warnings. **Mirrored strokes give a mirror-symmetric field (max difference < 0.001 m); a dropped session recovers its journalled terrain and foliage strokes to the exact hash; Play Mode with unsaved edits loses nothing.** Decisions T42-1 to T42-8 (World window first, overlays as fallback; icons drawn in code). Not driven by a test: the window's look and interaction, pen hardware, the recovery dialog. Manual: Tools > Low Poly Worldbuilder > World |
| T-43 | Performance hardening and large-world support | Done | Full suite EditMode 427/427, PlayMode 54 passed, 4 skipped (Explicit audits pass when run by filter); reference world benchmark Docs/Benchmarks/T-43_ReferenceWorld.md; PERFORMANCE.md; 0 warnings. **A world shifted by 20 km has 7.6 µm vertex error and 0.16 mm physics drift, nothing reloads; a damaged chunk logs one error and is skipped; NF-P02 to NF-P05, NF-P08, BK-09 (incremental 3.83 s, full 58.9 s), NF-Q03, NF-Q04 pass. Approved exceptions (product owner 2026-12-19): NF-P01 (avg 0.59 ms, p99 0.97 ms, 0.8 % of steady frames above 1 ms), NF-P06 open time (Unity's scene load of 20,000 prefabs), NF-P07/RT-13 streaming spikes (worst 5.2 ms).** Decisions T43-1 to T43-15. Manual: Window > Geoshift > Development > Run Reference World Benchmark (T-43) |
| T-45 | Package conversion and release readiness | Done, IL2CPP open | Empty 6000.6.6f1 project, package installed by Git URL: EditMode 431/431, PlayMode 53 passed, 5 skipped (need benchmark worlds), 0 warnings; Mono player builds, runs and streams, instanced alpha clip variants in all four passes. **Not passed: the IL2CPP build.** This PC's Visual Studio lacks its installer component, so Unity finds no C++ toolchain; repair it, then run `./release.ps1 -CheckOnly -Il2Cpp`. Done before T-44 at the product owner's request (2026-12-25), so the manual is one page. Decisions T45-1 to T45-8. Manual: `release.cmd` |

## Before the Asset Store
Upload format: the classic asset, `Geoshift-x.y.z.unitypackage` (DECISIONS T45-9).

- [ ] **Licence:** `LICENSE.md` is a placeholder that grants no licence. It ships in the Git package, not in the classic
  asset. Decide on the text before anyone else gets the package.
- [ ] **IL2CPP build:** untested. Repair Visual Studio's C++ tools on this PC, then run `./release.ps1 -CheckOnly -Il2Cpp`
  (add `-AllowBreaking` while the next release has breaking changes).
- [ ] **Bake processor sample:** only in the Git package, because in a classic asset it would run in every bake. Decide
  whether the asset gets it in a form that is off by default, or leaves it out.

## Next session
**T-24 to T-43 are done (awaiting product owner review).** Full suite at the end of the 2026-12-19 session (after
T-43): EditMode 427/427, PlayMode 54 passed, 4 skipped (the 3 Explicit audits, run filtered: pass), 0 warnings. Next: **T-44** (T-45 was done first; only its IL2CPP check is open).

- T-43: `PERFORMANCE.md` holds the verdicts. Re-measure with `ReferenceWorldBenchmark.MeasureFromCommandLine` (about
  20 minutes) or `PlayerFromCommandLine` (player only, about 4 minutes); the reference world stays in
  `Assets/_WorldData` and `Logs/LPW/ReferenceWorld`. The three approved exceptions have BACKLOG follow-ups.

1. **Read first for T-40:** the T-40 ticket, DECISIONS T34-0 to T37-4, `Runtime/Zones/ZoneIndex.cs` (`MapEntries`, the
   accessor for the zone overlay), `Runtime/Api/ZoneArchive.cs` (the always-resident archive section pattern: one entry
   under its own `BakeLayers` id at chunk (0, 0)).
2. Ask the product owner before coding about anything structural.
3. Still open: stroke modes (BACKLOG BR-03), tile expansion UI (T07-3, BACKLOG), the T-29 to T-32 BACKLOG items, the
   T-09 sample `.bak` files (never commit their untracked `.meta` files; stage with
   `git add -A -- . ':!Samples/Tickets/T-09'`).

## Handoff notes for the next agent
- T-33:
  - `WorldInstance.CreateQueries` builds `Terrain`, `Objects`, `Foliage`, `State` and wires `Events`; deltas live in
    `WorldStateDeltas` (`ObjectOverrides` by key, `FoliageRemovals` per chunk) and are read by the layers on load.
  - Hiding: culling group −1 via `InstanceBatchRenderer.SetGroup` (`InstanceCullData.Id` keeps the original group or the
    foliage blob index); Merged objects collapse `ObjectMergeRange`s; colliders are disabled, not released.
  - Coarse lookup: `Runtime/Baking/CoarseTerrain.cs` (`CoarseChunkBaker`, `CoarseTerrainMap`), `Editor/Baking/CoarseBakeStep.cs`.
- T-32:
  - `WorldInstance.Dynamics` (`DynamicsSystem`) is created after all layers (`CreateDynamics`), ticked after the
    element layer; `DynamicsHub` on the runtime root lets components find it. Spawn records: `WorldPrefabRegistry.Spawns`,
    written by `ObjectRegistryStore.CollectSpawns`; `DynamicSpawnLayer` is the last streamer layer.
  - Streamer pins: `ChunkStreamer.Pin/Unpin`, masks in `CreateDynamics`.
- T-31:
  - `Editor.Objects.ObjectPlacement` (static core), `ObjectPlacementTool`, `ObjectPaletteOverlay`, `GroundingService`
    (attached in `FieldUndoStack.Of`), `ObjectMoveWatcher` (Undo.postprocessModifications).
- T-30:
  - Streamed GameObjects: `ObjectCollector.Collect(..., PrefabResolver, globals)` → `ObjectRecord.PrefabIndex` and
    `WorldPrefabRegistry` (`<data folder>/Prefabs.asset`, written by `ObjectRegistryStore.Update`; generated prefabs in
    `<data folder>/Prefabs`, stale ones deleted). With chunk records are in the chunk blobs (v2); By distance and Always
    are `WorldPrefabRegistry.Globals`.
  - Runtime: `WorldInstance` creates `AssetProvider`, `PrefabPool`, `GameObjectLayer` (streamer layer) and
    `ElementLayer` (ticked after the streamer; light budget and particle culling over every pooled instance).
  - Elements: `Elements.WorldElement`; adoption adds it (`ObjectAdoption.IsElement`, `AddElement`).
- T-29:
  - Placed objects: `WorldObject` (GUID, batch mode) → `ObjectCollector` → `WorldObjectRegistry` (prototypes by content
    hash, records sorted by GUID key, merged materials) → `ObjectBakeStep` / `ObjectChunkBaker` (archive layer 3,
    `ObjectBlob`) → `ObjectLayer` (instanced + merged) and `ObjectCollisionLayer` in `WorldInstance`.
  - The registry asset is `<data folder>/Objects.asset`, written by `ObjectRegistryStore.Update` in
    `BakeSource.CreateContext` only when its hash changes. Tests build registries in memory (`ObjectCollector.Collect`)
    and bake with `BakeContext.Objects`.
  - Blobs store prototype and merged-material indices into the registry: any change to the registry's order must
    rebake (the chunk hash includes them).
  - `ColliderProxyPool` (Streaming.Colliders) is shared by objects and foliage; `WorldInstance.ColliderPool` owns it.
  - `InstanceAssetCache` (Streaming.Instancing) converts materials to `LPWFoliageLit` and bakes child transforms into
    meshes; `FoliageRenderSet` uses its static helpers.
  - Adoption (`Editor.Objects.ObjectAdoption`) runs only in saved scenes with a World Authoring; it is a no-op in Play
    Mode (checked first: anything on `hierarchyChanged` runs in the GC-sensitive flight test).
- T-28:
  - `FoliagePainter.ScatterRegion` scatters a region in parallel 32 m blocks with `FoliageLineSolver`, the surface search
    shared with painting. It removes the target types inside the region first (replace).
  - Exclusion volumes are collected from the open scenes at stroke and scatter start (`FoliageScatterCommands`), not
    kept in a registry.
  - The ground palette index travels in the instance tint's alpha (`FoliageRenderSet.Convert`); strength and height are
    material properties cached per `FoliageMaterialGround`.
- T-27:
  - Wind is global shader data. The first world in `WorldManager.Instances` uploads it each frame; in Edit Mode only the
    Scene view preview does (`Editor.Core.WindPreview`), otherwise wind is cleared. Tests that render wind call
    `WindSystem.Upload` themselves and `WindSystem.ClearShaderGlobals` afterwards.
  - `LPWWind.hlsl` mirrors `WindSystem.StateAt` / `Sample`; change both together. The subgraph references the include
    by its GUID (`ec24b1965dc3469cbae57c1be34364cf`); keep that .meta.
  - Converted foliage materials are cached per source material and `FoliageMaterialWind`.
- T-26:
  - Terrain strokes reach foliage through `FieldUndoStack.StrokeRecorded`; always create the world's stack with
    `FieldUndoStack.Of(context)` (or `SculptTool.UndoStackOf`), never `new FieldUndoStack` in tools, or foliage will
    not follow.
  - Another system that must change with a terrain stroke in one undo step records its proxy inside a
    `StrokeRecorded` handler (Unity's group is still open there).
- T-25:
  - Every foliage edit goes through `FoliagePainter` (Editor/Painting). It is stateless apart from scratch buffers. Set
    `Recorder` to a `FoliageUndoStack` between `BeginRecording` and `EndRecording` to make the edit undoable.
  - `FoliageTile.RemoveRange` keeps order; `RemoveAtSwapBack` does not. Seeds are the stable instance IDs (selection
    items are `(tile, seed)`).
  - Tests that time Burst jobs must warm them up first: `CompileSynchronously` compiles on first use (tens of ms).
  - Test fields from `TestFields.FromSdf` must reach below voxel y = −8 when the surface is above it. Otherwise an air
    layer remains under the ground bricks and creates a hidden second surface (doubled scatter work).
- T-24:
  - `InstanceBatchRenderer` is shared by `FoliageLayer` (runtime) and `EditorFoliageView` (Scene view). Use
    `Allocate/Resize/Write/Free`; `Write` uploads only changed pages.
- T-23:
  - Authoring foliage: `AuthoringContext.Foliage` (`FoliageGrid`, one `FoliageTile` per world tile). It is loaded with
    the world, saved by `Save()` and counted in `HasUnsavedChanges`.
  - Edit through `FoliageGrid.Add/Remove/QuerySphere/QueryBox`, or a tile directly, then `MarkDirty`. `FoliageRef`
    indices change on swap-back removal; the seed is the stable ID.
  - Bake: `BakeContext.Foliage` and `FoliageTypes` (set by `BakeSource`). `FoliageChunkBaker` is in the runtime
    assembly, so a runtime test baker (`StreamingTestWorld`) can bake foliage too.
  - `FoliageTestData.Generate` (EditMode tests) makes 1 M instances in 0.5 s. A PlayMode copy may be needed for T-24,
    because the test assemblies are separate.
- T-22:
  - `WorldPlayModeBridge` (Editor/Baking) bakes on `ExitingEditMode`, with a fingerprint skip (`SourceFingerprint`), and
    adds bootstraps on `EnteredPlayMode`.
  - `WorldBuildProcessor` adds archives through `BuildPlayerProcessor` and strips authoring in `OnProcessScene`.
  - Options live in `WorldEditorSettings` (ScriptableSingleton in ProjectSettings).
  - `StreamingPreview` runs a `WorldInstance` in Edit Mode with `WorldLoadOptions.HideFlags = DontSave`. Runtime
    layers take a `HideFlags` parameter for that.
  - Debug data: `Debugging.WorldDebugStats` and `ChunkStateMap`. `ChunkStreamer.GetEntries`, `GetQueueLength` and
    `GetPendingReleaseCount` expose the state.
  - Player builds go to `Logs/LPW/...` (Unity refuses build paths in `Library`).
  - Burst AOT runs only in player builds: after adding Burst jobs, build a player once. The editor's JIT did not show
    the T22-9 crash. Bisect quickly by building an empty scene.
- T-20: `FarTerrainLayer` is ticked by `WorldInstance.Tick` after the streamer; it reads `TerrainVisualLayer.ActiveVersion`
  and `GetActiveChunk(i)` for its mask. The proxy is the terrain shader's `LPW_FAR_TERRAIN` variant; PlayMode tests
  that capture it must set `UnityEditor.ShaderUtil.allowAsyncCompilation = false` (see `FarTerrainPlayModeTests`).
  `StreamingTestWorld.Create` takes `farTileChunks`, `voxelSize` and `brickCapacity` for large test worlds.
- T-19: LOD levels are archive layers `BakeLayers.TerrainLod(l)`; blob v3 carries skirt indices after the surface.
  `TerrainLodTests` (EditMode) take about 2 minutes. Render checks: `TerrainLodPlayModeTests.Capture` and
  `CountHoles` (magenta background, a hole is background below terrain in its column).
- T-17: `WorldManager.LoadAsync` opens the archive on a worker thread, builds `WorldInstance` (own `NativeScope`,
  disposing logs leaks), prewarms pools, then waits for `IsAreaReady`. `WorldRunner` (on the world root) ticks the
  streamer in `LateUpdate`. Layers implement `IChunkLayer`; `Activate` may return false to continue next frame. Tests
  tick `world.Tick()` manually with `world.Runner.enabled = false`. `StreamingTestWorld` (PlayMode tests) bakes a
  synthetic world with the runtime baker into a temp archive. Measure GC with the "GC Allocated In Frame" recorder
  against a control pass (`System.GC` per-thread counters return 0 in Unity's Mono).
- T-16: `WorldBaker` drives `IBakeStep`s by slots; dirty detection is the summed brick hash over a ±1 brick footprint.
  Benchmark: `BakeBenchmark.RunFromCommandLine` (about 3 minutes in batch mode).
- T-15: editor view state lives in `ScriptableSingleton`s (`SectionViewController`, `EditorLayerRegistry`), bootstrapped
  after each domain reload; they re-apply every editor update and switch off in Play mode. Future layers (foliage,
  objects, zones) implement `IEditorLayerToggle` (parameterless constructor = found automatically) and their shaders
  call `LPW_ApplyClip(positionWS)` with `#pragma multi_compile_fragment _ LPW_EDITOR_CLIP` in every pass that writes
  colour or depth. `FieldMeshView.Material`/`Visible` swap or hide renderers without remeshing.
- T-14: `PaintOp` + `PaintRunner` (surface bricks only, parallel jobs) for material edits; `FillOperation` walks bricks
  in a background Burst job. `AuthoringContext.IsBusy` blocks tools while a job reads the field; long jobs should use
  `BeginBusy`/`EndBusy`. Paint settings: `BrushSession.instance.Paint`.
- T-13: palette globals through `PaletteBinder.Sync` (called by `AuthoringContext.Update`); the mesher splits triangles
  whose corners differ in material (`VertexMaterials`), so watertight checks weld by position (`TestFields.Weld`).
- T-12: `CliffOp` (runtime, public) + `CliffTool` (derives from `SculptTool`, consumes clicks in `ToolGUI`). Call
  `op.FitToTerrain(field)` before applying big ops whose vertical extent depends on the terrain. `FieldPreviewLayer`
  takes `FieldOpSettings` (previews pass `SkipRenormalize`) and meshes in parallel chunks; `LastCopyMs`, `LastOpMs`,
  `LastMeshMs` show where time goes.
- Test speed: `TestFields.AssertWatertight` used to take about 50 s on 68k triangles (an NUnit assert with an
  interpolated message per edge); it now asserts only on failure. Do not call it in a loop on large fields.
- The auto-mode classifier refuses killing every Unity process; stop a hung batch run with TaskStop on its
  background task (that ends its Unity too).
- T-11: `Editor.Tools.PathEditor` (nodes with radius, handles, `Version` counter) and `FieldPreviewLayer` (op on a brick
  copy, meshed, drawn as overlay) are reusable for T-12. `CaveTool` derives from `SweepTool`; Tunnel and Chamber consume
  mouse clicks in `ToolGUI`, so no stroke starts. Commit uses `SculptTool.ApplyAsUndoStep`.
- T-10: drag tools derive from `Editor.Tools.SweepTool` (`WorldTool.UsesDabs = false`, `StrokeDrag` with the mouse
  ray, `FieldUndoStack.RevertRecording` to re-apply while dragging). `WorldTool.ToolGUI` draws handles and reads keys
  before the tool handles the mouse. `SculptTool.ApplyOp(context, op, materialSource)` runs any `IFieldOp` with undo
  and timing; pass a surface point so new terrain far from solid voxels gets that surface's material.
- Every op now passes `TopologyGuard` (DECISIONS T10-4): sharp ops no longer give non-manifold meshes. New op types
  need a `RegisterGenericJobType` line for `PrepareJob<T>` and `FieldOpJob<T>` in `FieldOpRunner.cs`.
- `Samples/Tickets/T-09/*.lpwt.bak` were committed with T-09 (data store backups); Unity creates untracked `.meta` files
  for them. Left as is; decide whether sample data should drop its backups.
- The product owner approved T-00 to T-12 (2026-12-08). Next ticket: T-13. Default German keyboard note: `[`/`]`
  are AltGr keys there; the user can rebind in Edit > Shortcuts (they accepted the defaults).
- Undo: `SculptTool.UndoStackOf(context)` returns the world's `FieldUndoStack`; pass it as the recorder to
  `FieldOpRunner.Apply` between `BeginRecording` and `EndRecording`.
- Brushes: `BrushSession.instance.State` is the shared brush (size = radius in metres). `WorldTool.Pick` raycasts the
  context's field limited to its extent. Default brush assets are generated (`BrushLibrary.CreateDefaultAssets`, also
  run by `TicketDemoSceneBuilder.BuildAll`).
- Rebuilding all demo scenes rewrites the older scenes with new file IDs only (and the T-08 tile files with identical
  content); restore them with `git checkout -- Samples/Tickets/T-0X` unless their content changed.
  Their answers on world size, tiles and resolution are in DECISIONS.md P-4 to P-7.
- Target resolution 1 m voxels, 8³ bricks, implicit ground (`TerrainField` ctor `groundBrickY`). Demos use
  `SyntheticTerrainSource { SolidGround = true, GroundY = -8 }` or `TileOperations.FillFlat`.
- Meshing: `SurfaceNetsMesher` (pure, Burst, optional `TileExtent` clipping) and `FieldMeshView` (sections of 4³
  bricks, `Update(viewer)` per frame, `FieldMeshViewSettings.Extent`).
- World: `WorldAsset` (settings and tile extent) -> `WorldStorage`/`WorldDataStore` (tile files) -> `AuthoringContext`
  (what tools use) created by `Editor.Core.EditorWorldHost` for the scene's `WorldAuthoring`. Tools in T-08+ edit
  `context.Field`, then `field.CommitEdits()`; dirty tiles and remeshing follow automatically through dirty channels.
  Edits must stay inside `context.Extent` (P-6).
- Unity gotchas found: `NewScene` unloads assets only referenced from managed code (reload by path); NUnit
  `Is.Not.Null` does not see destroyed Unity objects (use `x != null`); jobs reject `Allocator.Temp` containers.
- Editing docs with Python from Bash: write files with `newline='
'` (repo uses LF). When inserting before a heading,
  re-append the heading (replace anchor with block + anchor). Long shell commands fail on Windows: write a script
  file first.
- Batch commands: see the lowpoly-worldbuilder skill. The demo scene list is in
  `Samples/Tickets/Editor/TicketDemoSceneBuilder.BuildAll`.
