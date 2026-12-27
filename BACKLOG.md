# Backlog

Things noticed outside the current ticket's scope. Each item names where it came from.

- (T-00) Enable XML documentation output for the runtime assembly so missing docs (CS1591) show up as warnings.
  Scheduled as a test in T-44; could move earlier.
- (T-00) CI pipeline definition that calls `run_tests.sh` on a build agent with a Unity license.
- (T-02) Column-aware ground default: uniform solid bricks between the ground level and the surface (mountain
  interiors, about 150 MB of table in the 4 × 4 km benchmark) could be implicit too (T-43). See DECISIONS T02-4.
- ~~(T-07) World expansion UI~~ Done: World Extent tab, Add Tiles / Remove Tiles (DECISIONS X-1, 2026-12-17).
- (T-02) Editor streaming of authoring tiles by view distance for worlds above about 4 × 4 km or below 1 m voxels
  (T-43). See DECISIONS P-4.
- (T-02) Trilinear sampling costs about 90 ns per sample: the brick cache thrashes when the 8 corners straddle
  bricks. A 2×2×2 brick neighbourhood cache would help the raycaster (T-08) and meshing (T-03).
- (T-03) Clip meshing to the tile extent (P-6) so the world's edge is an open edge exactly on the tile border; today
  the mesh ends half a cell past the last generated voxel. Belongs to T-07 with the extent.
- (T-03) The mesher's local copy reads voxels one by one through the sampler; a per-brick bulk copy would roughly
  halve the cost of large regions (T-43).
- (T-05) GBuffer pass so the terrain also draws in URP's Deferred renderer (TC-21 Should).
- ~~(T-07) Scene view UI to expand the extent~~ Done with X-1.
- (X-1) The crash-recovery journal (T-42) replays terrain bricks but not the asset's tile list: after a crash between
  adding a tile and saving, the recovered bricks of that tile stay clipped until the tile is added again.
- (X-1) Removing a tile with a very tall terrain column captures every brick for undo (Deflate, main thread): a few
  hundred ms on extreme tiles. Fine for now; a bulk undo delta (like T-40's rule paint) would make it instant.
- (Spec) Could items not ticketed: ST-15 mesh stamps, FO-16 foliage on objects, WI-09 interactive grass, PO-11 data
  instances, DY-10 simulation LOD, MM-08 to MM-10 map extras.
- (T-08) Stroke modes (BR-03): single stamp, Shift-click straight line, spline stroke. Not in T-08's scope. Shift rule decided in
  DECISIONS.md O-7 (Shift-drag smooths, Shift-click without drag draws a straight line).
- (T-08) Air placement (BR-07, Should): place the brush at an adjustable depth along the view ray when nothing is hit.
- (T-08) Picking that ignores foliage and placed objects (ST-21) once those exist (T-25, T-31).
- (T-08) Raycast worst case: rays near the horizon over kilometres cost up to about 0.2 ms. A coarse occupancy level
  (for example per 4³ bricks) would let them skip larger empty regions (T-43).
- (T-09) Terrain undo history across domain reloads: the undo stack lives with the loaded world and is lost when scripts
  reload or Play Mode starts. A persistent stack (for example in `Library/`) keyed by world GUID could keep it.
- (T-09) Asynchronous, cancellable region operations above `FieldOpRunner.MaxBricks` (ST-19 long operations; T-39).
- (T-09) Material override UI (ST-17, "force the active palette material"): `FieldOpSettings.MaterialOverride` exists,
  the palette selection comes with T-14.
- (T-10) The topology guard repairs only checkerboard faces that an edit touches. A validator pass (T-41) could find
  and repair them in imported or older data.
- (T-10) Body-diagonal sign patterns (two voxels touching at one corner) still give a non-manifold vertex, though no
  open or doubled edge. Harmless for rendering; revisit with collision (T-18) or meshing extras (T-49) if needed.
- (T-11) Stored, re-editable cave paths (select a committed tunnel, edit, re-carve). Discarded on commit for now
  (DECISIONS T11-1).
- (T-11) Chamber rotation handle (the op supports a rotation; the tool places axis-aligned chambers).
- (T-11) Noise on Entrance (it uses `SweptOp`, which has no noise); a two-node `CapsuleSweepOp` would add it.
- (T-12) Stored, re-editable cliff lines (as for caves, T-11). The line is discarded on commit.
- (T-12) Cliff ops over steep or very uneven terrain: `FitToTerrain` samples every 6 m and keeps the lowest top surface;
  deep caves under a plateau below that range are not lifted. A per-column range (or a column table built in
  `Prepare`, which needs an op-owned buffer the runner can free) would be exact and faster.
- (T-12) Cut mode for cliffs (quarry, escarpment dug into the low side) and a "both" mode, if wanted.
- (T-12) The cliff op evaluates the curve distance for every voxel; a per-column cache would make large cliffs (and
  their preview) several times faster.
- (T-10) Curved Extrude and Undercut paths (drag along a curve) would reuse `SweptOp` segments; the path editor comes
  with T-11.
- (T-13) Compressed palette texture arrays (BC7/ASTC) and streaming of their mips; today slices are RGBA32 (about
  1.4 MB per 512² slice with mips). T-43.
- (T-13) Normal-map detail in the DepthNormals pass (SSAO); today it writes the geometric shading normal.
- (T-13) Material slots 3 and 4 (MP-03) stay reserved: if three-way junctions ever look wrong, a 24-byte vertex could
  carry a third material per triangle (DECISIONS T13-1).
- (T-13) Deferred rendering (GBuffer pass) is still missing (see T-05).
- (T-14) Undo for very large fills (over 60 000 bricks) would need a compressed or disk-backed undo snapshot.
- (T-14) Occlusion for camera-facing paint beyond 24 voxels (a coarse brick-level occupancy march would be cheap).
- (T-14) Fill could stream its writes per batch so the scene updates while a large fill is still walking.
- (T-15) MP-21 asks for an outline preview of what a stroke will paint in x-ray mode; today the brush ring shows only
  the brush volume.
- (T-15) Cutaway caps: the cut shows open rock (back faces are culled). A flat cap colour on back faces would read
  better in screenshots.
- (T-15) Cutaway for foliage, objects and zones: their shaders must include `LPW_ApplyClip` and the keyword (T-23+).
- (T-15) Surface Classes from MP-13 rule assets (enclosure, curvature) once auto painting exists.
- (T-14) Palette swatches show the side tint or albedo only; a rendered preview sphere per entry would be clearer.
- (T-16) Archive size: 353 MB for the 4 × 4 km reference world (75% of raw). Delta-coded positions and indices before
  LZ4, or LZ4HC at bake time, would shrink it; decompression stays cheap.
- (T-16) Bake on demand before Play Mode (or a warning when the archive is older than the source tiles); today Play
  Mode streams the last bake.
- (T-16) Bake window: per-step statistics once more steps exist (foliage, objects).
- (T-17) Android: `AsyncReadManager` cannot read StreamingAssets inside the APK; copy the archive to persistent storage
  on first start or read through `UnityWebRequest` (T-22, platform support).
- (T-17) Pools grow beyond the prewarm when a source moves into denser terrain (more sections per chunk than
  `PrewarmSectionsPerChunk`); a later top-up in budgeted steps would avoid the rare `new GameObject` after warm-up.
- (T-17) Far terrain: 1.5 km at 64 m chunks keeps about 1,700 chunks active; T-19 LODs should cut renderers and
  triangles at distance.
- (T-17) `EditorWorldHost.RuntimeStreams` searches the scene for bootstraps every editor update in Play Mode (editor
  only, small); cache it per Play Mode session if it shows up in profiles.
- (T-18) Split colliders per material for per-material PhysicsMaterials (TC-32 Could).
- (T-18) Collision readiness beyond the collision radius (for example a teleport target) needs an interest source
  there; a `world.Interests.Add(new PointInterestSource(...))` helper for spawn points would make it one call.
- (T-18) The interest scan costs up to 1.8 ms at a 1.5 km visual radius (about 2,000 chunk tests); an incremental ring
  update when a source moves less than a chunk would cut it.
- (T-19) Faint lines show along some LOD seams at grazing angles: the step between levels and the skirt faces shade
  slightly differently. Geomorphing the border vertices toward the coarser level, or matching normals at the border,
  would hide them.
- (T-19) Flared skirts can poke out of the neighbour's surface where it falls away steeper than about 63° right at the
  border (2 cells down, 1 across). Not seen in the tests; worth a look on real cliffs.
- (T-19) Triangle counts per ring belong in the T-22 debug overlay (`TerrainVisualLayer.GetTriangleCount(lod)`).
- (T-19) `TerrainLodTests` take about 2 minutes (2.7 M rays over 240 border/LOD combinations); split the sweep into a
  nightly category if the suite gets slow.
- (T-19) A chunk whose LOD0 bake is empty is not streamed even if a coarser level has a few triangles (coarse cells
  read one cell beyond). Rare, at surface edges only.
- (T-20) The proxy's drop fades around the first interest source only. With several distant interest sources, the
  border near the others gets no drop and may show specks where the proxy is higher than the chunk edge.
- (T-20) Far tiles never unload. A huge world crossed end to end keeps every tile it passed within the far distance
  (a few MB per 100 tiles). Unloading beyond 1.5 × far distance would bound it.
- (T-20) The proxy casts no shadows and gets none. Beyond the shadow distance that is invisible, but with a long
  shadow distance the border to the loaded area could show a lighting step.
- (T-20) The editor compiles the proxy's shader variant asynchronously, so the proxy appears a moment late the first
  time in a session. Players precompile it.
- (T-20) Find the sporadic editor allocations in the 5 km flight test (a few hundred bytes in 2 to 9 of 626 frames,
  full-suite runs only, also on T-19): profile with allocation call stacks in an editor session (DECISIONS T20-4).
- (T-20 review) While a chunk cross-fades between levels (0.3 s), a faint shade difference (about 4/255) and dithered
  chunk edges can show on large flat areas. Geomorphing instead of dithering would remove it.
- (T-20 review) Sculpting lags on a 4 × 4 km world (1024 tiles): the authoring view meshes and holds the whole world at
  LOD0. Profile and limit the editor view distance.
- (T-21) Tests that load a world without explicit `WorldLoadOptions.Settings` use the project-wide settings asset when
  the project has one; a project with very different defaults could slow or break the streaming tests. Pass explicit
  values in `StreamingTestWorld` loads if that happens.
- (T-21) The settings panel is IMGUI (allocates while shown). A UI Toolkit runtime options menu belongs to the game;
  RT-43 adaptive quality (scale radii to hold a frame time) is not ticketed.
- (T-21) `WorldSettings` has no Undo-aware "Reset to defaults" button and no per-field "reset" in the inspector.
- (T-22) The 5 km flight test now logs its outlier frames (x position and bytes). In full-suite runs, 2 to 9 frames
  allocate 0.7 to 4.6 KB; run alone, none do. The total criterion clips them (DECISIONS T22-12). Find the source with
  allocation call stacks (see the T-20 item).
- (T-22) The Streaming Preview and Play Mode use the archive in `Library`. A world whose `Library` cache was deleted
  bakes in full on the first Play Mode (about 1 minute for 16k chunks) with a progress bar; a "bake in background
  first" hint in the World inspector would help.
- (T-22) `BakeCommand` bakes worlds one after another on the main thread. CI with many worlds could bake them in
  parallel processes, one world each (`-lpwWorld`).
- (T-22) The Burst AOT crash (T22-9) is a toolchain bug. Report it to Unity with a reproduction:
  `xxHash3.StreamingState` in an `IJobParallelFor`, Windows x64 player, Unity 6000.6.6f1.
- (T-24) LOD cross-fade for foliage (FO-33, `FoliageType.CrossFade`): dither between LODs in `LPWFoliageLit`, with a
  fade factor per instance from the cull job.
- (T-24) Foliage on GLES/WebGL (constant-buffer BRG): the renderer reports `Supported = false` and draws nothing.
- (T-24) Editor Play Mode is about 4× slower than the player on the foliage benchmark (23 vs. 103 FPS, same 571k
  instances and 9 draws). Profile the editor path (job safety checks, Burst in the editor, the render-texture path of the
  batch-mode measurement) before T-26 adds foliage to more scenes.
- (T-25) Tool presets (`BrushPreset`) do not store the foliage palette (`BrushSession.Foliage`: selection, enabled types,
  overrides). It lives for the editor session only. Store it per world if users miss it.
- (T-25) Painting with many types selected scatters each type separately (about 9 to 15 ms per type for a 20 m dab). A
  single pass over the crossings for all types would scale better with large palettes.
- (T-25) Select tool: very large selections (tens of thousands) move through managed lists. Fine for hand edits; move
  to a Burst job if bulk moves become common.
- (T-25) The palette overlay polls the world's type list every 0.5 s to notice new types. An event from `WorldAsset`
  would avoid the poll.
- (T-26) Conformance runs synchronously at stroke end. A fill or a huge cave over a densely planted area (hundreds of
  thousands of instances) may stall for a moment; split large strokes into tile batches or run them over several
  frames if that shows.
- (T-26) The first terrain stroke after a domain reload compiles the conformer's Burst jobs (about 0.5 s, once).
- (T-27) Separate wind-capable URP shaders for grass, leaf cards and trees (WI-04). Product owner, 2026-12-11: later;
  `LPWFoliageLit` with a Wind Mode covers all foliage for now.
- (T-27) Custom wind with Shader Graph under BatchRendererGroup: the renderer uploads no inverse matrix, which Shader
  Graph's DOTS path reads for normals and the *LPW Wind* subgraph's object-space output. Upload `unity_WorldToObject`
  for groups whose material is not `LPWFoliageLit`.
- (T-27) `FoliageTypeCreator` picks the wind mode from the prefab's size, so a rock becomes Bush or Tree. Detect
  non-plants (no foliage-like material, name) or default large static objects to None.
- (T-27) Radial wind zones (fans, explosions; WI-01 Could) and the radial blend in `LPWWind.hlsl`.
- (T-27) Wind moves vertices but not normals; bent grass keeps its lighting. Rotate normals by the bend if it shows.
- (T-29) Instanced objects are drawn with `LPWFoliageLit`: vertex colours, normal maps and custom shaders of the source
  materials are lost. Carry vertex colour, and keep materials whose shader already supports DOTS instancing (with the
  T24 build variant setting) instead of converting them.
- (T-29) Merged meshes keep position, normal, colour and UV0 only (no tangents, no UV1+ such as lightmap UVs).
- (T-29) Objects load within the terrain visual radius. Add an objects radius to `LayerRadii` with a migration that
  fills it for existing settings assets (a new field would read as 0).
- (T-29) Mesh colliders of placed objects and foliage cook at runtime; in players the mesh needs Read/Write or prebaked
  collision. The World Validator (UX-08) should flag non-readable collider meshes.
- (T-29) Auto-generated far proxies for objects (PO-07 Could) and per-chunk merged LOD meshes, so merged objects could
  honour LODs and cull distances instead of falling back to instancing.
- (T-29) An option on the Project Settings page to turn automatic object adoption off (now `ObjectAdoption.Enabled`,
  session only).
- (T-30) By distance and Always placements are checked linearly every tick; add a spatial index (or chunk-bucketed
  lists) if worlds carry thousands of global elements.
- (T-30) Prefab instances that get a `WorldElement` through adoption become variants (T30-4). Offer "Apply World
  Element to prefab" in the inspector, or store element settings in the record instead of the instance.
- (T-30) Asynchronous providers: `ObjectGameObjectLayer` waits for `IsReady` but has no timeout or error reporting for
  prefabs that never load; add both with the Addressables sample provider.
- (T-30) VFX Graph distance culling and a reverb-zone-specific load radius (now the element load distance).
- (T-30) Light budget in the editor (Scene view) is not applied; lights in the World Scene render as authored.
- (T-31) Placement tool: rotate the ghost with keys (yaw steps) and a "replace selected with palette" command.
- (T-31) Grounding checks only the pivot; long objects on slopes could be checked at several footprint points.
- (T-31) Erase mode for the object brush (Ctrl-drag) removing tool-placed objects in the brush.
- (T-32) EditMode unit tests for `ChunkMembershipTracker` hysteresis and `ChunkStreamer.Pin` reference counts.
- (T-32) Spawn layer radius: a per-profile spawn radius (now the terrain collision radius).
- (T-32) Teleport detection runs in Update; a FixedUpdate hook would close the one-physics-step gap for plain moves.
- (T-32) Inspector for World Dynamic showing the live state (chunk, frozen, held) in Play Mode.
- (T-33) `WorldObjects.GuidOf(key)` is linear (used by `Capture` only); add a key map if snapshots of worlds with many
  overrides get slow.
- (T-33) The coarse lookup holds top surfaces only; caves and overhangs are invisible to `GetApproximateHeight` and to
  coarse raycasts. A second layer (lowest surface) would cover underground spawning.
- (T-33) Re-enabling a Merged object re-reads its whole chunk blob; a cached index copy per hidden range would make it
  instant for frequently toggled objects (doors).
- (T-33) Foliage removed in an unloaded chunk without a prior query is stored unverified (index only, T33-7); an
  editor-side lookup by position would let tools remove foliage anywhere.
- (T-33) Coarse values on the outermost cells of a world follow the field's cut-off edge; clamp corners to the extent
  when painting world borders.
- (T-34) The overlay's terrain heights are sampled when a zone changes; after big terrain edits toggle the overlay or
  edit a zone (`ZoneOverlayDrawer.InvalidateHeights()`); hooking `FieldUndoStack.StrokeRecorded` would do it
  automatically.
- (T-34) Painted 2D mask shapes (ZN-03 Could) and a polygon top-face fill in the overlay.
- (T-34) Zone-tool picking uses the terrain hit, so a cave zone is selected from the list or its handles, not by
  clicking in the air; a ray test against 3D shapes would fix that.
- (T-34) Custom property types are edited as a number in the window; an `IZonePropertyDrawer` would give them UI.
- (T-35) Reverb zones driven by zones (the rest of WE-07), and an inspector-side preview of zone ambience.
- (T-35) Zone events on `world.Events` (one tracker per interested object works today).
- (T-35) Scatter by zone uses bounding boxes for spheres and hulls; a convex-volume region type would make them exact.
- (T-35) `ZoneVolumeBlender` blends Volume weights; blending two profiles into one runtime Volume would need a profile
  interpolation helper.
- (T-37) A Map editor window to place and list markers (MapMarker components are the authoring surface today), marker clustering
  (MM-10), fog of war (MM-08, reveal mask in snapshots), multi-level maps (MM-09), height-sliced captures (MM-01 Could).
- (T-37) The UI controls draw tiles as UI elements; a single-texture path (virtual texturing) for huge maps would cut element counts.
- (T-39) Resample as a real Undo entry instead of a backup folder; a convex-volume editor for protection; protection volumes in
  the bake/runtime; region tool rotation handle and live preview of the placement; settings of the T-38 and T-39 tools in tool presets.
- (T-40) Material rule masks: one-click *Mask from zone* / *Mask from protection volume* buttons (today the box, sphere or
  cylinder is typed into the rule).
- (T-40) The rule preview colours by the palette side tint only; a preview through the real terrain shader would show
  textures too.
- (T-41) Chunk triangle and instance budgets and the hot-spot limit are constants; expose them in the world settings.
- (T-41) Validator: a *Replace prefab* action for missing prefabs.
- (T-42) Move the remaining IMGUI windows (Bake, Map Capture, Protection, Resample, Scatter) and older overlays to UI
  Toolkit and the `UiText` table; host Protection, Resample and Scatter in the World window instead of opening windows.
- (T-42) Journal zones, protection volumes and markers too; journal foliage tiles incrementally like terrain.
- (T-42) Symmetry for the drag tools (Cave, Ramp, Region, Stamp placement) and for object placement.
- (T-42) Keyboard shortcuts to switch World window tabs and a searchable tool palette.
- (Rocky) Field picking (brush cursor, `FieldRaycaster`, foliage and object grounding) follows the unchiseled surface;
  in the Rocky style it could apply `RockFacetProjector` to the hit, or ground on the section meshes.
- (Rocky) Per-material or painted rockiness (rock and cliff materials chiseled, grass smooth) instead of the whole world.
- (Rocky) Creases follow the 1 m Surface Nets grid and zigzag slightly; snapping crease vertices onto the plane
  intersection line would straighten them.
- (T-43) Floating origin: spread the instanced re-upload after a shift over several frames (one frame re-uploads every
  resident page today, about 48 bytes per instance); origin-aware leaf flutter and per-instance phase (they pop once at a
  shift); a floating origin in the editor (Scene view authoring far from Unity's origin).
- (T-43) Per-pass GPU timing (terrain, foliage, objects, shadows) in the benchmark recorder; FrameTimingManager gives only
  the whole frame.
- (T-43) Pre-warm collider proxies, instance pages and pooled chunk records from the baked chunk statistics, so a new
  peak (first visit of a denser area) allocates nothing.
- (T-43) Terrain merging: free the hidden per-chunk meshes of merged chunks (VRAM pays far chunks twice) and keep one
  16-bit index buffer per group when it fits; merge near chunks of the same LOD too when the camera is static.
- (T-43) Indirect instanced draws: cull and write the indirect arguments on the GPU (compute) so the visible-index upload
  disappears; share one visible buffer between the passes of a frame.
- (T-43) Lazy field loading: jobs that read `TerrainField.Snapshot` directly do not load missing tiles (editor services
  read only around edits today); `WorldBounds` grows as tiles arrive, so a ray started from it during loading can start
  too low; foliage tiles still load eagerly (about 1 s on the reference world).
- (T-43) World Scene open time with many placed objects (NF-P06 exception, product owner 2026-12-19): Unity's
  `OpenScene` of 20,000 prefab instances takes 10.1 s (2.2 s deserialising, 7.8 s integrating). Store placed objects in
  the world data folder (as foliage is) and create GameObjects only around the Scene view or on selection; the T-29
  object model would change, so this needs its own ticket.
- (T-43) Incremental bake: patch the archive in place (or write a delta) instead of rewriting all 559 MB (about 2.3 s of
  the incremental bake), and hash only the chunks whose bricks, foliage or objects changed since the last bake.
- (T-43, found in the reference player) Placed objects whose collider is a MeshCollider on a non-readable mesh (the
  nature pack ships Read/Write off) get no collision in a player: "CollisionMeshData couldn't be created because the mesh
  has been marked as non-accessible", logged with a stack trace for every proxy (about 1,700 in a run; costly in a
  development player while streaming). Extend the "Non-readable meshes" validation check to object colliders (with the
  Enable Read/Write fix), or cook the collision meshes at build time; log once per mesh at runtime.
- (T-43, NF-P01 exception, product owner 2026-12-19) One BatchRendererGroup shared by foliage and objects: each renderer
  culls the camera and the 4 shadow cascades on its own, and those callbacks (0.6 to 0.8 ms in the slowest steady frames)
  are what pushes 1 to 2 % of steady frames above 1 ms. A shared group halves the callbacks.
- (T-43, NF-P07/RT-13 exception, product owner 2026-12-19) Streaming spikes while walking through the reference world
  (worst 5.6 ms): slice large activations (collider proxies, many sections) over several frames, scan only the ring that
  entered or left the radius instead of the whole radius per layer (1.9 ms), and fix the non-readable collider meshes.
- (T-43, NF-P01) One steady frame per reference player run spends 2.3 to 12.6 ms in the dynamics unload policies
  (`DynamicsSystem.Tick`, `LastTickPhases.y`), with 200 rigidbodies and nothing loading. Find which policy action
  (freeze, resume, respawn) runs then; it may also be the thread being preempted.
- (T-45) With an empty shader cache, the first draw of the terrain shader right after it compiled has wrong colours (one
  draw, random colour, right again within the same frame; seen in batch mode, 6000.6.6f1). Cause inside Unity unknown;
  not checked whether a player's first frame is affected.
- (X-2) `BakeTests.CancelKeepsTheArchiveAndTheNextBakeContinues` failed once in a full suite run (2026-12-27: archive 7 bytes
  shorter than a fresh bake) and passed in every repeat. Cause unknown; check whether baking is fully deterministic.
- (X-2) Tests in an open editor (`unity command test run`): `CrashRecoversCompletedStrokesFromTheJournal` always fails there,
  because `StrokeJournal.OnWorldLoaded` discards a journal of the same process outside batch mode;
  `FiveKilometreFlightStaysWithinBudgetWithoutAllocations` exceeds its allocation limit; `TerrainStaysVisibleInPlayMode`
  failed once in a full run. All three pass in batch mode (`run_tests.ps1`).
- (T-45) `run_tests.ps1` still uses `Start-Process -Wait`, which can hang on helper processes Unity leaves running. Use
  `WaitForExit` as `release.ps1` does.
- (T-45) Support for editors older than 6000.6 (several projects use 6000.3): needs a `Unity.Mathematics` reference and
  package dependency there, and a test run per editor version.
- (T-45) The manual in the package is a short page; the full one is T-44, which is still open.
