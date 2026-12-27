# Decisions

Deviations from the Implementation Tickets, contract change notes and resolved ambiguities.
Each entry: what, why, affected tickets. Newest last within each section.

## Project-level

### P-1 · Repository and data locations (2026-12-07, product owner)
- The git repository contains only the tool folder (`Assets/LowPolyWorldbuilder`), so it can be cloned into any
  Unity 6 project. User world data lives in `Assets/_WorldData/` and is **not** part of the repository.
- Sample and test worlds that ship with the tool live inside the tool folder (`Samples/`, `Tests/`).
- The folder's own `LowPolyWorldbuilder.meta` sits outside the repository; Unity regenerates it on clone.

### P-2 · Technical details in the docs are suggestions (product owner)
The product owner asked to treat technical details as suggestions and to prefer better or faster options.
Every such deviation is recorded here.

### P-3 · Use case and target resolution (2026-12-07, product owner)
- The tool is a **world editor, not a world generator**: users hand-author their own world. Generation stays limited
  to start states.
- The terrain must look cohesive next to normal 1 unit = 1 m assets (players, prefabs). Target voxel size is
  **1 m** (one default Unity cube). Somewhat finer (about 0.7 m) must still work, but optimise for 1 m.
- Consequence: the TR-02 budget (validated at 2 m in T-02) must be re-validated at 1 m, where 16³ bricks need about
  2.5 GB for 4 × 4 km. Storage layout, editor streaming of authoring data and the default world size must be
  revisited. **Questions Q-1 to Q-5 below must be answered at the start of the next session.**

### P-8 · No per-ticket demo scenes; no sample game (2026-12-08, product owner)
- **From T-13 on, tickets need no demo scene** under `Samples/Tickets/T-XX/`. A short **"How to use"** description in
  the ticket's CHANGELOG entry replaces it (menu path, steps, shortcuts, what to look for). Review-gate evidence comes
  from tests (and their logged measurements). The existing scenes T-00 to T-12 stay, with their builder and smoke test.
- **The sample game of T-44 is dropped** (playable sample, loading screen, options menu, minimap, HUD, choppable tree,
  enemies, save and restore, teleport) together with the rule that sample scripts use only the facade. T-44 keeps the
  documentation (Quick Start, manual, API reference, custom tool example, upgrade notes, tooltip audit) and the
  XML-documentation coverage test. Its gate becomes: a new user follows the Quick Start and paints their own terrain;
  the XML documentation test passes.
- Affects the Definition of Done (Implementation Tickets 1, Appendix A and B) and T-44; both are annotated there.

## T-00

### T00-1 · Unity 6000.6 package layout
In Unity 6000.6, **Burst** is a shim package and **Mathematics** is a built-in engine module
(`UnityEngine.MathematicsModule`). The runtime assembly references `Unity.Burst`, `Unity.Collections`,
`Unity.RenderPipelines.Core.Runtime` and `Unity.RenderPipelines.Universal.Runtime`; `Unity.Mathematics` needs no
reference. Affects T-45 (`package.json` dependencies must match the minimum supported editor).

### T00-2 · Complete dependency table
Section 2.3 leaves some modules unplaced. The enforced table (see `Tests/EditMode/Architecture/ArchitectureRules.cs`):

| Module | May reference |
|---|---|
| Core | nothing |
| Data | Core |
| Terrain | Core, Data |
| Baking | Core, Data, Terrain |
| Settings, Wind, Zones | Core, Data |
| Maps | Core, Data, Zones (T37-1) |
| Streaming | Core, Data, Terrain, Baking, Settings |
| Foliage, Objects, Dynamics, Elements | Core, Data, Terrain, Baking, Streaming, Settings, Wind, Zones |
| Debugging | all runtime modules and the root API (T21-5) |
| Root API (`LowPolyWorldbuilder`) | all runtime modules except Debugging (T21-5) |
| Editor | all runtime modules and the root API |
| Tests | everything |
| Samples | runtime and root API (files under a `Samples/**/Editor/` folder may also use Editor) |

Reasons: `Baking` (archive readers) sits between Terrain and Streaming because `BakedChunkSource` reads archives.
Streaming needs runtime settings (radii, budgets). Foliage needs `Wind` (wind mode) and `Zones` (scatter by zone, T-35).
Content modules do not reference each other; shared pieces go to Streaming (e.g. `Streaming.Instancing`).

### T00-3 · Stronger architecture tests
`ArchitectureTests` goes beyond the ticket's source scan of `using` directives:
- **IL check** of the compiled runtime assembly with Mono.Cecil (test-only dependency, NF-T06). C# resolves parent
  namespaces without `using` (code in `LowPolyWorldbuilder.Core` sees `WorldManager` directly), which no `using`
  scan can catch.
- Source scan also catches fully qualified `LowPolyWorldbuilder.X` references, ignoring comments and strings.
- Namespace must match the module folder under `Runtime/`.
- `UnityEditor` in runtime files must be inside `#if UNITY_EDITOR`.
- **Static mutable state** (PK-04) found by reflection: non-readonly statics and readonly static collections are
  rejected, except `WorldManager.s_Instances`.
- Self-tests prove each rule rejects a synthetic violation. Verified once for real with a probe file
  (forbidden `using` and an implicit root reference): both checks failed as expected.

### T00-4 · Compile-time log verbosity
`WorldLog` has no runtime log level (that would be static mutable state). `Verbose` calls are compiled in only with
the `LPW_LOG_VERBOSE` scripting define.

### T00-5 · Internal registry methods
`WorldManager.Register/Unregister` are `internal` (worlds register themselves; games use `LoadAsync` from T-17).
`InternalsVisibleTo` grants access to the Editor and test assemblies. Worlds still registered when Play Mode starts
(domain reload disabled) or exits are disposed with a warning, so native memory cannot leak across sessions.

### T00-6 · Demo scenes are generated by code
`Samples/Tickets/Editor/TicketDemoSceneBuilder.cs` builds every ticket demo scene (menu
*Window > Low Poly Worldbuilder > Development > Rebuild Ticket Demo Scenes* or `-executeMethod`), so scenes are
reproducible and reviewable as code. Sample scripts have no assembly definition (rule: no new assemblies) and compile
into the project's default assemblies, as imported package samples would.

### T00-7 · Namespace shadowing
Inside `LowPolyWorldbuilder.*`, the namespaces `LowPolyWorldbuilder.Editor` and `LowPolyWorldbuilder.Terrain` hide
`UnityEditor.Editor` and `UnityEngine.Terrain`. Always write those two types fully qualified.

## T-01

### T01-1 · Random numbers and hashing
- `Rng` is PCG32 (XSH-RR), verified against the reference sequence of `pcg32_srandom(42, 54)`. Chosen over
  `Unity.Mathematics.Random` (xorshift) for better statistical quality and independent streams per seed.
- `Hash` uses xxHash32 mixing for coordinates and lowbias32 for single values. Golden values were computed with an
  independent Python port.
- Direction and sphere sampling use rejection sampling instead of trigonometry, so results do not depend on the
  platform math library.

### T01-2 · Noise without permutation tables
Lattice gradients come from `Hash.Hash32(cell, seed)` instead of a 256-entry permutation table: any seed works, there
is no static data (PK-04), and the noise does not repeat every 256 units. Only `+ - *`, `floor` and `sqrt` are used.
Managed results are frozen as golden values. Burst results are checked against managed ones with a tolerance of 1e-5
(1e-4 for nested warp), because Burst may fuse multiply-adds. Measured Perlin range: about ±0.98 (documented as about [-1, 1]).

### T01-3 · NativeScope design
`NativeScope` is an instance owned by whoever owns the memory (a world, a test), never global. It tracks
`NativeArray` allocations, raw `Malloc` blocks and externally allocated containers (`Track`/`Untrack`, for hash
maps), by pointer and tag. At `Dispose` it frees leaked raw blocks and reports everything else as an error.

### T01-4 · Own pool and heap
`ObjectPool<T>` is used instead of `UnityEngine.Pool.ObjectPool<T>` to keep one small API with counters and a cap.
`MinHeap<T>` pops equal priorities in insertion order, so streaming order is deterministic, and supports O(n)
`RemoveAll` (cancel obsolete requests) and `Reprioritize` (camera moved).

## T-02

### T02-1 · Brick size 16³ (benchmark)
`Docs/Benchmarks/T-02_BrickSize.md`: on the synthetic 4 × 4 km world (2 m voxels), 32³ bricks need 1,290 MB and
**fail TR-02**; 16³ need 633 MB; 8³ (measured as an extra data point) need 388 MB at similar read cost but take about
twice as long to generate and hold 7× more table entries. Chosen: **16³** (`FieldConstants.BrickShift = 4`), the
spec's other candidate, within budget with headroom. The Requirements Specification (section 10) was updated from 32³.
The brick size is a constructor parameter of `TerrainField` (8, 16 or 32), so the choice can be revisited by changing
one constant. Options if the reference world (T-43) exceeds the budget: 8³ bricks, or a two-level layout
(32³ bricks of 8³ tiles, about 8³ memory with 32³ table sizes); see BACKLOG.

### T02-2 · Field details
- Distances are stored in **voxel units** (quantised to 1/16383 voxel within ±2 voxels), so they do not depend on
  the voxel size; Resample (T-39) only resamples positions.
- **Absent bricks are air.** Fully saturated air voxels are normalised to the canonical `FieldConstants.Air` value
  (no material), so empty space always collapses. Saturated solid voxels keep their material (needed for material
  inheritance, ST-17).
- `Tint = 0` means "no tint" (neutral). T-13 defines the rest of the encoding around that.
- Dense blocks: one native block per brick through `NativeScope` with a free list of up to 256 blocks
  (the suggested "pooled native allocation per brick"). Table: `NativeParallelHashMap<int3, int>` into a
  `NativeList<BrickRecord>`; removal swaps the last record into the hole.
- **Dirty tracking with channels:** writers add to a pending set; `Flush` copies it into every `DirtyChannel`.
  The remesher (T-04) and the data store (T-06) each drain their own channel, so neither steals the other's changes.
- `FieldSampler` caches the last brick. Its gradient (central differences, one-voxel stencil) is accurate within
  about ±0.5 voxels of the surface; farther out the stencil reaches the saturated band edge by design.
- `ComputeContentHash` is an order-independent 64-bit sum of per-brick xxHash3 values, computed in a Burst job.
- `FieldGenerator` + `IFieldSource`: Burst pipeline that classifies bricks conservatively and fills only surface
  candidates in memory-bounded batches. Each source registers its generic jobs with `RegisterGenericJobType`.
- `ArchitectureRules` treats types with `$` in their name (Burst direct-call codegen) as compiler generated.

### T02-3 · Demo scene smoke test
`Tests/PlayMode/DemoSceneSmokeTests` loads every ticket demo scene, runs ten frames (error logs fail the test) and
saves a camera capture to `<project>/Logs/LPW/Screens/` for visual review.

### T02-1 revision · 8³ bricks at 1 m (2026-12-07)
`Docs/Benchmarks/T-02_BrickSize_1m.md`: at the 1 m target resolution with the original 6-byte layout, 8³ bricks
needed 1,721 MB and 16³ needed 2,789 MB for the 4 × 4 km synthetic world. With split channels (T02-3) and the
implicit ground (T02-4): **8³ 719 MB**, 16³ 1,037 MB. Chosen: **8³** (`FieldConstants.BrickShift = 3`). Random reads
cost about 200 ns (was about 100 ns at 16³ with 6-byte voxels); trilinear sampling with the brick cache is unchanged at
about 87 ns. The two-level layout is no longer needed. The Requirements Specification (section 10) is updated.

### T02-3 · Split distance and material channels (contract change note, section 3.2)
- **What:** a brick no longer stores an array of 6-byte `Voxel`s. It has a **distance channel** (uniform value or
  2 bytes per voxel) and a **material channel** (uniform value, a 16-entry palette with 4-bit indices, or raw 4 bytes
  per voxel). `Voxel` stays the 6-byte value type of the API: reads assemble it, writes split it.
- **Why:** materials rarely vary much inside an 8³ brick (grass over rock, a few blends), so a surface brick needs
  1,024 + 320 bytes instead of 3,072. This is the largest single memory saving at 1 m.
- **Mechanics:** single-voxel writes expand a channel on demand (uniform → palette → raw when more than 16 values are in
  use; a full palette is compacted first). `CommitEdits` re-encodes: uniform channels collapse, raw channels with at
  most 16 values become palettes. The content hash hashes decoded materials, so palette order does not matter.
- **Affected:** T-02 code and tests (updated here). T-06 tile files should store the channels as they are (smaller
  files), with `ReadBrick`/`WriteBrick` as the simple path.

### T02-4 · Implicit ground below a ground level (contract change note, section 3.2)
- **What:** a field has an optional **ground level** (brick Y) and ground material. Absent bricks below it read as solid
  ground, absent bricks at or above it as air. Bricks equal to their default are removed, so deep solid costs nothing,
  and carving below ground stores only the carved bricks.
- **Why:** with Unity-terrain-like tiles (P-6) the ground must be solid all the way down without storing it, and the
  mesh must have no underside. Uniform solid bricks between the ground level and the surface (mountains) are still
  stored; a column-aware default could remove those too (BACKLOG).
- **Affected:** `FieldSnapshot.DefaultValue`, `FieldGenerator` (air bricks below ground are stored),
  `SyntheticTerrainSource.SolidGround`. The world host (T-07) sets the ground level from the flat start height.

## T-03

### T03-1 · Region ownership and padding
A region owns the voxel edges that start inside it. It computes vertices for cells from one voxel below its lower
faces up to its upper faces, so it reads voxels from 2 below (for gradients) to 1 above. Every edge is meshed by
exactly one region, and both neighbours compute the shared cells from the same field data. Border vertices agree to
within float rounding (below 1e-4 m in tests; the position is stored relative to each region's origin), not bit for
bit. The quad diagonal is chosen from positions relative to the quad's own voxel, so neighbours always split the same way.

### T03-2 · Jitter as a smooth displacement field
TC-05 asks for a seeded per-vertex jitter. Independent random offsets folded triangles over on a plain sphere at any
useful amplitude (skinny Surface Nets triangles). The jitter is therefore a smooth seeded Perlin displacement
(amplitude up to 0.45 voxel, frequency 0.4 per voxel), projected back onto the surface and clamped to the cell. A
displacement whose slope stays below 1 cannot fold triangles; tests check watertightness and outward winding at jitter 1.

### T03-3 · Vertex format and materials
`TerrainVertex` is 20 bytes: float3 position (relative to the region origin), normal as SNorm8×4 and the material bytes
as UNorm8×4 colour (MatA, MatB, Blend, Tint). Quantised positions are left to the bake (T-16), as section 3.8 says.
A vertex takes the materials of the solid cell corner closest to the surface; blending across more materials is T-13's
job (O-3). `MeshUploader` uses 16-bit indices up to 65,535 vertices.

### T03-4 · Measured cost
Meshing one dense 8³ brick at 1 m with jitter 0.5 takes **0.11 ms** (Burst, single thread, average over 1,004 dense
bricks of the synthetic terrain, about 96 triangles each). Gate: under 0.5 ms. The job compiles synchronously
(`CompileSynchronously`) so the first remesh in the editor is not run as managed code.

### T03-5 · Crossings kept inside edges (found in T-04)
Voxels at exactly zero distance (a carve brush hits them easily) put the edge crossing on a voxel corner, so several
cells could place their vertex on the same point: zero-area triangles, and holes once those are removed. Crossings
are clamped to [1/256, 255/256] of the edge, so every vertex lies strictly inside its own cell.

## T-04

### T04-1 · Section size 4³ bricks
The ticket suggests one brick per section; at 8³ bricks and 1 m that is an 8 m section, which would mean hundreds of
thousands of GameObjects for a 4 × 4 km world. Default `SectionBricks = 4` (32 m); configurable. The streamer later
works on chunks anyway (T-16 to T-19).

### T04-2 · Scheduling
- A changed brick marks every section whose meshing reads it: the sections of the bricks one step around it (meshing
  reads 2 voxels below and 1 above a region). Tests compare the remeshed sections with exactly this set.
- Dirty sections are meshed nearest to the viewer first (`MinHeap`), up to `MaxSectionsPerFrame` (default 32) as
  parallel Burst jobs that **complete inside `Update`**, so the field can be edited on the main thread right
  afterwards without a sync point. Uploads stop when the upload `FrameBudget` (default 2 ms) is spent; at least one
  upload happens per frame, and meshed but not uploaded sections wait in their slot. Jobs spanning frames are a T-43
  option.
- Sections that become empty return their renderer to the pool (`SectionRemoved`); `OnSectionMeshed(section, mesh)`
  is raised after each upload.
- Measured (`RemeshDemoPerformanceTests`): the carve demo (256 × 256 m terrain, a 5 m sphere carved every frame with
  managed `SetVoxel` calls) averages 6.5 ms per frame, worst 8.3 ms.

## T-05

### T05-1 · Shader structure
- Hand-written URP HLSL shader `LowPolyWorldbuilder/Terrain` with ForwardLit (`UniversalForward`), ShadowCaster,
  DepthOnly and DepthNormals passes. Lighting goes through URP's `UniversalFragmentPBR`, so main and additional
  lights, Forward+ (`_CLUSTER_LIGHT_LOOP` in URP 17), soft shadows, SSAO and fog behave like URP Lit.
- One `UnityPerMaterial` constant buffer shared by all passes (SRP Batcher). The shading style is a float property
  (`_ShadingStyle` 0 Faceted, 1 Smooth, 2 Hybrid; `_HybridAngle`), never a keyword.
- Faceted normal: cross product of screen-space derivatives of the world position, flipped to agree with the vertex
  normal, so it is correct on every graphics API. Hybrid uses the faceted normal where it deviates from the smooth
  normal by more than the threshold angle (crisp edges and ridges) and the smooth normal elsewhere.
- The shader is referenced from `WorldResources.TerrainShader`, so player builds include it without `Shader.Find`.
- Tint is provisional until T-13: 0 neutral, 1 to 255 scale brightness from 0.6 to 1.4.
- No GBuffer pass yet: in URP's Deferred path the terrain would not draw. Deferred is a Should item (TC-21); see BACKLOG.

## T-06

### T06-1 · Data does not know the terrain field
- The dependency rule lets `Data` use only `Core`, so `WorldDataStore` works on `TileData` (opaque brick payloads),
  not on `TerrainField` as the ticket sketches (`LoadTile`/`SaveDirtyTiles` on a field).
- `Terrain.Fields.FieldTileSerializer` converts a field's bricks inside a tile footprint to `TileData` and back.
  It stores the channels exactly as the field holds them (uniform, per-voxel distances, palette or raw materials;
  T02-3), so loading needs no re-encoding and keeps the content hash.
- The root-API `WorldStorage` glues asset, field and store together: create the field, load all, save all, save dirty.
  It turns field edits into dirty tiles through its own `DirtyChannel`.

### T06-2 · Storage tiles are the extent tiles
- DS-03 suggests 256 m storage tiles; here storage tiles equal the extent tiles from P-6 (`WorldAsset.TileSize`
  64/128/256 m, default 128). A tile is a whole number of bricks, so at 0.75 m voxels a "128 m" tile is 21 bricks
  (126 m). One grid for extent, expansion and files keeps a tile's data in exactly one file.

### T06-3 · File and integrity details
- Tile file `tile_x_z.lpwt`: a 16-byte header (magic, version, CRC-32 of the body, length) that never changes, then the
  body. The body holds a brick table (coordinate, flags, offset, compressed and raw length) and Deflate blobs.
  `TileFile.TryReadBrick` reads one brick without inflating the others.
- Atomic write: `.tmp` is flushed to disk, then `File.Replace` swaps it in and keeps `.bak`. A tile without bricks
  deletes its files.
- A damaged tile (checksum or format error) loads its `.bak` with a warning. A file from a newer format version is
  refused with a clear message instead of guessing.
- The data folder `<AssetName>.worlddata` sits next to the asset. Its name is pinned on first use, so renaming the
  asset later keeps the folder.
- `Crc32` and `FormatRegistry` are instances (no static state). The migrator chain runs one step per version.

## T-07

### T07-1 · Editor host without static state
- Each `WorldAuthoring` owns its `AuthoringContext` (field, storage, data store, tile extent, mesh view). The
  `[InitializeOnLoad]` class `Editor.Core.EditorWorldHost` has no fields; it subscribes to editor events and finds
  the world roots each editor update (`FindObjectsByType`). It drives meshing from the scene view camera in Edit Mode
  and the main camera in Play Mode; it is the only code that knows the difference.
- Saving: scene save writes changed tiles, and so does the overlay's "Save terrain" button. **Before a domain reload**
  (script change, entering Play Mode) changed tiles are saved automatically, because a reload would discard them. On
  editor quit nothing is saved automatically, which respects "Don't Save".
- Unity unloads assets that only managed code references when a new scene opens. `WorldCreator` reloads the asset by
  path after `NewScene` (otherwise the scene would reference a destroyed object).

### T07-2 · Extent clipping in the mesher
- `TileExtent` (a native set of tiles plus the tile size in bricks) is passed to the mesher. A quad is emitted only if
  its edge starts in a voxel column inside the extent. The decision depends on the column alone, so neighbouring
  sections agree.
- Columns up to two voxels outside the extent copy the nearest inside column in the mesher's local buffer, so border
  cells see an **open edge** (no side walls, no underside, no step towards the implicit ground outside).

### T07-3 · Tile expansion (P-6)
- `TileOperations.AddTile` / `AuthoringContext.AddTile`: the new tile starts at the asset's base height. Within the
  blend width (default 32 m) of each side that touches an existing tile, the height fades from that tile's edge height
  (topmost surface crossing in the neighbour's border column) to the base height with a smoothstep.
- Terrain is written through `HeightfieldSource` (one height per voxel column, vertical distance). Bricks between the
  surface band and the implicit ground level are written explicitly (air above the surface, solid below), so any base
  height works with any ground level.
- An interactive expansion UI (click a neighbour tile outline in the scene view) needs field picking and comes with
  T-08 (BACKLOG). The API and demo exist now.

### T07-4 · Wizard
- Menu *Tools > Low Poly Worldbuilder > New World...*; the logic sits in `Editor.Core.WorldCreator` (testable).
- Resolution presets follow P-7 (Coarse 2 m, Standard 1 m, Fine 0.75 m, Very fine 0.5 m, Custom) instead of the
  ticket's Chunky/Low Poly/Medium/Fine. The wizard adds tile size and the initial tile count (centred on the origin).
- World bounds overlay = outline of the tile extent; chunk grid = gizmo lines at the base height over the extent.

## T-08

### T08-1 · Field raycast
- `FieldRaycast.Cast` (pure, Burst) works in voxel space. The ray is first clipped to `TerrainField.DenseBrickBounds`
  plus one brick, since no surface lies outside it. A brick whose distance is constant at the band limit (absent, or
  uniform at ±2 voxels) is crossed in one step up to the plane where its own voxels stop deciding the trilinear value
  (its last voxel layer reads the neighbours). Dense bricks are sphere-traced with step `0.75 × |d|`, at least 0.1
  voxel (sculpted fields are not exact distances). A sign change is refined with 12 bisection steps and a final linear
  step. The normal is the field gradient.
- Only entries into solid count as hits. A ray that starts inside solid (camera clipped into a wall) first marches out.
- With a tile extent, voxel columns outside it read as air, matching the open edge of the mesh (T07-2).
- Main-thread entry point `FieldRaycaster`: an `IJob` run on the calling thread (Burst, compiled synchronously) with a
  persistent one-element result buffer, so a pick allocates nothing.
- Measured (`Docs/Benchmarks/T-08_Raycast.md`, 4 × 4 km at 1 m): mean 0.013 ms for camera rays 5° to 60° down,
  0.036 ms for rays near the horizon (p99 0.12 ms, slowest 0.21 ms of 2,000), 0.005 ms for misses into the sky,
  0.007 ms from inside caves. The gate (under 0.2 ms) is read as the mean; the rare slow horizon rays cross several
  kilometres of brick boundary layers. If that matters later, a coarser occupancy level (T-43) would fix it.

### T08-2 · Brush shape and weight
- `BrushShape` is the placed stamp (kind, centre, rotation, half extents, noise, image pointer, 256-float falloff
  table). The brush frame's local Y is the brush axis. `BrushMath.BrushWeight(localPos, in shape)` is pure and Burst
  compatible, as the ticket asks.
- Normalised distance per kind: Sphere = ellipsoid distance; Cylinder = max(radial, axial); Box = largest axis ratio;
  Image = radial distance over a square footprint, cut off beyond the axial reach. Weight = falloff(r) × image mask ×
  noise term `1 - amount × (1 - noise01)`.
- The falloff table holds values in [-1, 1], not [0, 1]: the Crater brush needs a centre that pushes the other way.
  Floats instead of bytes, so curves stay smooth; the table is 1 KB and jobs read it by reference.
- Brush size is a radius in metres; spacing is a fraction of the radius. Jitter (size, rotation, strength) and the
  noise seed come from `Hash(dab index, stroke seed)`, so they do not depend on mouse speed.
- Alignment presets (BR-05): surface normal, world up, view direction. The frame keeps local Z near world Z, so
  rotation and images do not spin while the cursor moves.

### T08-3 · Shared brush state, shortcuts and overlay
- One `BrushState` for every tool (BR-01), held by `BrushSession` (a `ScriptableSingleton` saved in the user's
  preferences folder). The static-state rule (PK-04) covers the runtime assembly only, so this editor singleton is allowed.
- Shortcuts are registered for `WorldToolShortcutContext`, which is active only while a `WorldTool` is active: `[`/`]`
  size, Shift+`[`/`]` strength (the "modifier for strength" of BR-08), plus an unbound "Toggle Invert". **Holding Ctrl
  (invert) and Shift (smooth) are read as mouse modifiers.** The Shortcut Manager cannot bind a bare modifier key, so
  these two cannot be rebound; the rebindable alternative is the toggle.
- The brush overlay is a UI Toolkit `Overlay` with `ITransientOverlay`, visible while a world tool is active. It polls the
  state every 150 ms so shortcut changes appear without a dependency from the state to the UI.

### T08-4 · Brush library and demo assets
- The eight default brushes are assets in `Editor/Brushes/Library/`, generated from `BrushLibrary.ConfigureDefault`
  (reviewable as code; *Rebuild Default Brushes* menu, also run by `TicketDemoSceneBuilder.BuildAll`). Every
  `BrushDefinition` in the project shows in the overlay, defaults first.
- Image brushes read any texture (non-readable ones through a render texture), downsampled to at most 256² and kept
  as native memory owned by the brush asset.
- The T-08 picking world (asset and data, about 200 KB) lives next to its demo scene, as a sample world (P-1). The
  test brush tool is a sample (`Samples/Tickets/T-08/Editor/TestBrushTool`), showing that tools build on the public
  `WorldTool` API.

## T-09

### T09-1 · Op interface (deviation from the ticket's signature)
The ticket sketches `Voxel Apply(float3 worldPos, in Voxel current)`. The implemented `IFieldOp` is
`FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)` plus `Prepare(in FieldRegion source)` and
`ReadMargin`. Why:
- Smooth and displacement need neighbours, so ops read a read-only copy of the field before the edit (`FieldRegion`),
  never bricks that other threads are writing.
- Raise/Lower needs the normal averaged under the brush and Smooth needs a volume correction: values computed once per
  dab in `Prepare` (run as a Burst job, written back into the op).
- `FieldSample` carries the distance as a float, so non-finite results are caught before quantisation (the fuzz test
  counts them) and the re-normaliser works on unquantised values.

### T09-2 · Op pipeline
`FieldOpRunner.Apply` (Burst jobs, completed inside the call): copy the brick-aligned write region plus a margin, prepare,
apply per voxel, inherit materials, re-normalise, pack per brick, then write only bricks whose content changed
(`WriteBrick` stores each channel compactly and removes default bricks) and `CommitEdits`. Brick columns outside the tile
extent are skipped (P-6). One call may touch at most 8,000 bricks (160 m cubed at 1 m); larger region operations belong
to the asynchronous ops of T-39 (ST-19).

### T09-3 · Raise, Lower and Smooth
- Raise/Lower displaces the field along the averaged normal (or world up): the new value is the old field sampled at
  `p ∓ direction × h`. The step `h` is `strength × weight × min(1.5 voxels, 0.08 × radius)` per dab, which keeps each dab
  inside the stored ±2 voxel band. The result is combined with the old surface by smooth union (Raise) or smooth
  difference (Lower), so Raise never removes and Lower never adds. The blend width is `Blend × 2 voxels × |weight|`:
  scaled by the weight, so the field stays exact where the brush does not reach. Negative weights (Crater) flip
  Raise into Lower.
- Smooth blends each distance towards its 3³ neighbourhood mean. With volume preservation, the mean change measured
  near the surface under the brush is subtracted again. Measured on a cube (12 dabs): plain smoothing lost 324 of 2,024
  voxels of volume, the volume-preserving smooth lost 32.

### T09-4 · Re-normalisation
`FieldRenormalizer` rebuilds only voxels the op changed. Voxels next to a sign change take the distance to the plane
through the edge crossings around them, `1 / sqrt(Σ 1 / f²)` over the nearest crossing fraction `f` per axis (exact for
planes). Other changed voxels take the shortest path to those over the 26 neighbours, in two sweeps (enough for the
±2 voxel band). Signs are never changed, so the surface does not move. Test: after six large raises the distances
around the new surface are within 0.15 voxel of the true values.

### T09-5 · Material inheritance (ST-17)
A voxel that becomes solid takes the material of the nearest solid voxel within two voxels (ties: the deeper one).
If there is none, it takes the air voxel's own material, which is the surface material near a surface, else the
default material. `FieldOpSettings.MaterialOverride` forces a palette material; its UI comes in T-14.

### T09-6 · Undo
- `FieldUndoStack` stores, per stroke, each touched brick before and after, decoded (3 KB) and Deflate-compressed
  (fastest level). Uniform bricks compress to a few bytes. Restoring writes the bricks back, so undo is bit-exact: 200
  strokes undone, then redone, give the recorded content hashes.
- One stroke is one Unity undo group. A `WorldUndoProxy` (hidden ScriptableObject) records the revision;
  `Undo.undoRedoPerformed` brings the field to the proxy's revision. A new stroke after undo drops the redo branch.
  Limits: 100 strokes or 512 MB of compressed data (`MaxSteps`, `MaxBytes`), oldest first.
- The stack is attached to the world's `AuthoringContext` through a new service slot (`GetOrCreateService`), so it lives
  and dies with the loaded world. **Terrain undo history does not survive a domain reload** (script change, entering
  Play Mode): the context is rebuilt, and older Unity undo steps then do nothing (BACKLOG).
- A stroke marks the scene dirty, so Unity offers to save it (scene save writes the tiles, T07-1).

### T09-7 · Responsiveness (ST-19)
- Sculpt tools remesh right after the dabs of a mouse event (`WorldTool.AfterDabs`) instead of waiting for the next
  editor update. The overlay shows op time and dab-to-visible time.
- Measured (`SculptPerformanceTests`, 512 m synthetic terrain, 64 sections per update): a 16-voxel dab is visible after
  at most 11.5 ms (gate 50 ms). A 48-voxel dab is visible after 49 ms, with no single call above 38 ms (gate 100 ms).
  Larger results arrive progressively through the mesh view's per-update section limit.

## T-10

### T10-1 · Flatten plane (product owner, 2026-12-08)
ST-03 asks for a plane that "stays editable with a gizmo while the stroke is active", which cannot happen during a mouse
drag. Decided with the product owner: the first click sets the plane (through the hit point, along the surface normal or
horizontal); it **persists across strokes** and is shown as a disc with a height arrow and two rotation rings.
PageUp/PageDown move it by one voxel, also while dragging. Escape or *New plane* in the overlay releases it. Each dab
centres the brush on the plane, so a plane moved away from the surface is still reached.

### T10-2 · Level range clamp (product owner, 2026-12-08)
The "optional range clamp" of ST-04 limits **how far the surface moves**: at most *Max cut* metres down and *Max fill*
metres up towards the target height, so terrain far from the target moves only part of the way and no slabs are left
floating. Per voxel this is exact without knowing the column's surface: a voxel above the target is removed only if
the old field shifted down by *Max cut* is air there (`max(d, min(plane, d(p + up·cut)))`, fill mirrored). Limits are
clamped to 32 voxels because they widen the read region. Level treats the brush as a vertical column (weight from the
horizontal slice through the brush centre), reaching from the brush to the target height.

### T10-3 · Op details
- `PlaneOp` and `HeightOp` blend each distance towards the target by brush weight × strength
  (`d + w·(target − d)`), with the target `plane`, `max(d, plane)` (cut only) or `min(d, plane)` (fill only). A full-weight
  voxel lands exactly on the plane; measured: within one voxel (gate), also for a tilted plane.
- `SweptOp` is the union of 8 exact round cones between 9 radius samples, so the profile can follow the brush falloff
  (`radius × lerp(tip, 1, falloff(t))`): a constant falloff gives a cylinder (ledge), a soft one a tapering ridge. Smooth
  union or difference with the *Blend* setting. Extrude starts half a radius inside the surface; Undercut starts a
  quarter radius outside the wall and runs along the reversed horizontal normal (the view direction when the normal is
  nearly vertical). The lip is a horizontal capsule along the wall at the top of the opening that the carve leaves out.
- Extrude and Undercut are drag tools: `WorldTool.UsesDabs` is false and `StrokeDrag` gets the mouse ray. The length is
  the closest point of the mouse ray on the sweep line (vertical mouse distance when the line points at the camera).
  While dragging the tool calls `FieldUndoStack.RevertRecording` and applies a new op for the current length, so the
  terrain follows the mouse and the stroke stays one undo step; `EndRecording` now drops bricks that ended unchanged
  (a drag back to zero records nothing). Ctrl with Extrude pushes the shape into the terrain.
- Level's eyedropper: *Pick* in the overlay, then click the terrain (Esc cancels).
- Material of new terrain far from solid voxels (ST-17 extension): T-09's inheritance looks two voxels around a new solid
  voxel, so a long extrusion got the default material away from the wall. `FieldOpSettings.FallbackMaterial` replaces
  the default in that case; the tools set it with `FieldOpSettings.AtSurface` from the click (Extrude, Undercut) or the
  dab (Flatten, Level), so a ledge pulled from rock stays rock.
- Screenshots for the review are copied from the PlayMode captures into `Samples/Tickets/T-10/Screenshots~/`; the `~`
  keeps Unity from importing them as textures.

### T10-4 · Topology guard (new step in the op pipeline)
The T-10 fuzz test found non-manifold meshes after sharp ops (for example after the first random Undercut): Surface
Nets joins two cells with four quads when their shared 2 × 2 voxel face has a checkerboard sign pattern (a feature
thinner than a voxel). `FieldOpRunner` now runs `TopologyGuard` after the op and before the re-normaliser: every
checkerboard face that touches a changed voxel gets its air corner nearest the surface made solid (inside the write
region and the extent); only when no air corner may change does a changed solid corner become air. The guard repeats
until no face is left (at most 32 passes; filling makes it converge). It changes the field by sub-voxel amounts and
also applies to the T-09 brush ops. `FieldOpResult.TopologyFlips` counts the changes. Faces that touch no changed voxel
(data from older versions or imports) are not repaired.
- Measured: before the guard, a random fuzz produced non-manifold meshes after 3 to 31 ops (all four new ops); with it,
  1,200 fuzzed ops (Flatten, Level, Extrude, Undercut; realistic and extreme sizes) stayed manifold.
- Cost: a parallel job marks changed voxels next to a sign change; the single-threaded repair visits only those and
  then only the voxels it flipped. The T-09 latency test measured a 16-voxel dab visible after at most 13.8 ms (gate
  50 ms) and a 48-voxel dab after 58.9 ms with no call above 48 ms (T-09: 49 and 38 ms; limit 100 ms).

## T-11

### T11-1 · Cave tool interaction (product owner, 2026-12-08)
- **Node placement:** a click puts a tunnel node at the hit point pushed into the terrain by a *Depth* setting (default:
  one tunnel radius) along the view ray; handles fine-tune it. When the ray hits nothing, air placement (BR-07) puts it
  at the air distance along the view ray.
- **Commit flow:** Tunnel and Chamber show a preview and change the terrain only on *Commit* (Enter or the overlay
  button), as one undo step. Entrance and Freehand act immediately like the other brushes (one undo step per stroke).
- **Walkable floor:** the floor is flattened across the tunnel; segments steeper than the slope limit (default 35°) are
  drawn red and the overlay shows the steepest slope. The tool does not change the path.
- **Paths are discarded on commit** (Ctrl+Z restores the terrain). Re-editable stored paths are backlog.

### T11-2 · Cave ops and preview
- `CapsuleSweepOp` (tunnel) reuses T-10's exact round cones between up to 32 nodes, evaluated in domain-warped space
  (`Noise.Warp`, the *wobble*), minus fractal noise on the radius. The floor term is `max(d, floorY − y)` with
  `floorY = centreY(t) − r(t)·(1 − Floor)` at the nearest point of the path: flat across the tunnel, following the path
  along it, and taken in unwarped space so it stays flat under wobble. One node gives a noisy sphere (Freehand dabs).
  `EllipsoidOp` (chamber) uses the usual ellipsoid distance bound with the same noise and floor. Entrance reuses
  `SweptOp` along the view direction (no noise).
- **Preview shows the rock to be removed** (deviation from "run the same op on a copy"): the preview runs the same op
  in `CaveOpMode.Intersect` on a copy of only the affected bricks. A carved copy would look the same as the mountain
  from outside, because the tunnel lies inside it; the removed volume, drawn as an overlay (solid where visible, faint
  behind terrain), shows where the cave goes. `FieldPreviewLayer` copies bricks with `ReadBrick`/`WriteBrick` into a
  temporary field without ground, applies the op with a private `FieldOpRunner`, meshes with `SurfaceNetsMesher` and
  draws with an editor-only overlay shader. Measured: 16.7 ms per update for the 60 m test tunnel (gate 100 ms).
- The preview rebuilds only when the path, the chamber or a cave setting changed (version check on Layout and Repaint).
- Commit runs the op on the real field as one undo step (`SculptTool.ApplyAsUndoStep`), then clears the path.
- Air placement (BR-07) is a shared brush setting (`BrushState.AirPlacement`, `AirDistance`, off by default) used by
  every `WorldTool` when the ray misses; `WorldTool.CursorInAir` tells tools the cursor is in the air.

## T-12

### T12-1 · Cliff tool interaction (product owner, 2026-12-08)
- **Drawing:** click nodes on the terrain along the **foot** of the cliff (like the tunnel path; nodes sit on the hit
  point, air placement when the ray misses). Handles move nodes, a "+" inserts, Delete removes. The **high side is on
  the left** of the drawing direction, shown by arrows; *Flip side* (F, or the overlay button) swaps it. Enter or
  *Commit* builds the cliff as one undo step, Esc cancels; the line is discarded on commit (as T11-1).
- **Mode:** the cliff **raises the high side** (adds rock) into a plateau that blends back into the old terrain; the low
  side is untouched except for the talus.
- **Strata:** **horizontal ledges at world heights** (multiples of the layer thickness), so neighbouring cliffs line up.
- **Height:** relative to the terrain under the line, **per node** (the node's radius, edited with a slider on a
  vertical post: `PathEditor.RadiusIsHeight`); new nodes take the *Height* setting (default 20 m). The ends taper.

### T12-2 · Cliff op
- **Profile:** the curve is smoothed (uniform Catmull-Rom, 4 points per node segment, through the nodes). Every column
  gets a signed horizontal distance `s` to the curve (nearest segment; at joints the averaged normal decides the side)
  and is lifted by `L(s)`: 0 in front; a face whose horizontal offset at height `y` above the foot is
  `y·cot(angle) + ledgeDepth·(G(foot + y) − G(foot))`, where `G` counts layers and steps by one within the top 12 % of
  each layer (the ledge tread), inverted by bisection; the full height on the plateau; a smoothstep back to 0 over
  1.5 cliff heights behind it. The height tapers to 0 over one cliff height past each end.
- **Talus** (deviation from "slope-limited smoothing term"): an analytic concave apron, quadratic from its toe to the
  point where the face reaches the talus height, with an average slope of 35°. A smoothing term would need several
  passes over the field; the apron is exact, cheap and stable.
- **Noise:** ridged noise (roughness, squashed vertically into bands) and low-frequency noise (erosion, stretched
  vertically into gullies) shift `s`, so they move steep parts sideways and leave the plateau flat.
- **Lift is a vertical displacement** of the old field (`d(p − L·up)`): the top follows the old terrain, the terrain's
  material moves up with it, and caves under the plateau move too. The re-normaliser fixes the distance scale on the
  face.
- **Face material** (addition): the face and talus get a palette material (default 2, rock in the default palette;
  -1 keeps the lifted material); the plateau keeps its own. Without it a cliff in grass terrain is a grass wall,
  because the displacement lifts the grass surface. To revisit with the material palette (T-13/T-14).
- **Bounds:** per curve point, the high side's reach (face, plateau, back slope; +15 % for curvature) and only the
  talus in front. `Create` guesses the vertical range (a quarter of the reach above and below the nodes: gentle
  terrain); `FitToTerrain` (used by the tool and the demo) samples the topmost surface every 6 m and fits the range to
  the terrain plus the cliff height, so the op touches fewer bricks and works on steeper terrain. Voxels below the
  fitted range are read clamped, which is correct as long as the range starts below the surface (the fit adds a margin).
- **Preview shows the added rock** (`CliffOpMode.AddedVolume`: solid only where the lift adds terrain), the mirror of
  T11-2's removed rock. It skips the re-normaliser (it only nudges vertices of a throw-away mesh), and
  `FieldPreviewLayer` now meshes in parallel chunks of 4 × 4 brick columns. Measured for the 104 m gate cliff:
  fit 5 ms, copy 5 ms, op 49 ms, mesh 13 ms; worst 75 ms per handle drag (gate 100 ms). Before these changes: 221 ms.
- **Defaults** (gate: default parameters only): height 20 m, face 80°, plateau 12 m, layers 5 m, ledges 2.5 m (2 m
  ledges barely show at 1 m voxels), talus 0.3 of the height, roughness 0.8 m, erosion 2 m, noise scale 6 m.

### T12-3 · Review outcome (product owner, 2026-12-08)
- T-12 approved. Rock as the default face material is fine.
- **Back of the plateau** (left to the agent): kept as is, a 12 m plateau and a smoothstep fall over 1.5 cliff heights.
  A wider fall (2 to 3 heights) reads more like an escarpment from behind, but grows the op box by 30 to 60 % and would
  push the gate preview (75 ms) over 100 ms. Users who want a long table land raise *Plateau*. Revisit together with
  the per-column cache in BACKLOG (T-12), which would make a wider default affordable.

## T-13

### T13-1 · Two materials per voxel and per triangle (resolves O-3, product owner 2026-12-08)
- The voxel keeps two materials (MatA, MatB, Blend; 4 bytes with the tint, MP-31). The third and fourth blend slots
  of MP-03 stay reserved.
- DX11 cannot read the other vertices of a triangle (no portable barycentrics), and interpolating material indices
  gives garbage. So **material indices are constant across every triangle**: the mesher keeps shared vertices where all
  three corners show the same materials and blend (`VertexMaterials.Canonical`, tint ignored) and gives every other
  triangle its own three vertices, re-expressed in the triangle's two strongest materials (summed corner weights,
  ties to the lower index; `VertexMaterials.MergeTriangle`). Only blend and tint interpolate. Neighbouring triangles
  agree along shared edges except where three materials meet (a corner holding neither kept material shows the
  dominant one), which is invisible at 1 m facets.
- **Hard-Edged** is exact and API independent: a split triangle stores its dominant material in MatA with flag bit 7
  (`VertexMaterials.DominantFlag`); a shared triangle has one blend value at all corners, which picks A or B.
- Cost: only seam triangles get extra vertices (test: under a quarter of the triangles on a two-material wavy field).
  Topology tests weld by exact position (`TestFields.Weld`); the vertex format (20 bytes) is unchanged.

### T13-2 · Tint encoding (product owner 2026-12-08)
`TintCode`: high nibble = hue (0 none, 1 to 15 around the wheel, mixed in at 35 %), low nibble = signed brightness
step (-8 to +7, 7 % each). 0 stays neutral, so existing data is unchanged (nothing painted tint before). The vertex
shader decodes it to a multiplicative colour, so tints interpolate smoothly. Replaces the provisional T05-1 meaning.

### T13-3 · Palette textures (product owner 2026-12-08)
- `MaterialPalette.TextureSize` (256, 512 default, 1024). `PaletteBinder` builds one `Texture2DArray` per kind
  (albedo sRGB, normal and mask linear), RGBA32 with mips, one slice per distinct texture. Any source size, format or
  import setting works: each texture is blitted to a temporary render texture of the slice size and read back (needs a
  graphics device, as rendering does). Compressed arrays are a T-43 option (BACKLOG).
- Normal maps are decoded with an RG/AG-agnostic unpack, so normal-map imports (DXT5nm, BC5) and plain RGB normal
  textures both work. Mask maps use the URP layout (R metallic, G occlusion, A smoothness).
- Entry parameters go into a 32 × 5 RGBA float lookup texture (`_LPW_PaletteParams`, read with `LOAD_TEXTURE2D`),
  layout documented in `LPWCommon.hlsl`. Indices beyond the palette show a generated hue ramp.
- Rebuilds: the parameter texture on every palette change (`MaterialPalette.Version`, bumped by `OnValidate`), the
  arrays only when the texture set, sizes or texture contents (`Texture.updateCount`) change.

### T13-4 · Blend mode and palette on the world (product owner 2026-12-08)
`WorldAsset.Palette` (null = built-in default palette) and `WorldAsset.MaterialBlendMode`. `AuthoringContext.Update`
syncs both each frame (cheap when unchanged) and also re-applies changed shading settings. `_LPW_BlendMode` is a global
float: no keywords, no material change, no remesh.

### T13-5 · Shader details
- Triplanar weights use the **shading normal** (faceted in Faceted style), so a facet never shows a projection seam;
  weights are `abs(n)^sharpness`. Sampling uses explicit gradients (`SAMPLE_TEXTURE2D_ARRAY_GRAD`) so the per-material
  branches are safe. Top surfaces are full triplanar too (no stretching even with steep blend angles); the top weight
  is a smoothstep over `normal.y` from the entry's blend angle and softness.
- Normal maps use the whiteout blend per projection. The DepthNormals pass still writes the geometric shading normal
  (SSAO ignores normal-map detail).
- Material indices are `nointerpolation` varyings (constant per triangle by T13-1).

## T-14

### T14-1 · Paint runner instead of the generic op runner
`PaintOp` is an `IFieldOp` (it also runs through `FieldOpRunner` with `SkipRenormalize`, tested to give the same
materials), but the tools apply it through `PaintRunner`: it visits only bricks with a dense distance channel inside
the brush bounds (the only bricks that hold surface-band voxels), reads neighbours straight from the field snapshot and
writes material channels only. A 100 m dab on the 4 × 4 km world takes about 14 ms (`Docs/Benchmarks/T-14_Paint.md`).

### T14-2 · Camera-facing occlusion: short SDF march, not `FieldRaycaster`
The ticket names `FieldRaycaster` for the occlusion test. A full raycast per surface voxel is too slow for 100 m
brushes, so the test marches the distance field from the voxel towards the camera for at most 24 voxels
(`PaintOp.OcclusionVoxels`). Overhangs, cave ceilings and ridges inside that reach hide what is behind them; terrain
farther away does not (a distant mountain in front of the brush can still be painted through; rare in practice because
the brush is placed by a ray from the camera).

### T14-3 · Erase paints the world's base material (product owner 2026-12-08)
`WorldAsset.BaseMaterial` (default 1). Erase blends it in and fades the tint to neutral. New worlds and new tiles are
filled with it.

### T14-4 · Tint paint targets hue and brightness (product owner 2026-12-08)
Tint paint moves the signed brightness nibble towards the target by opacity × falloff and switches the hue where that
amount is at least one half. Ctrl clears the tint.

### T14-5 · Fill: brick-level walk
Instead of a voxel BFS over `NativeQueue<int3>`, Fill walks bricks: a queue of brick slots and, per brick, bit sets for
visited, accepted and pending voxels. Inside a brick neighbours are read directly from its record; the six face
neighbours of a brick are resolved once per brick visit. The walk runs in a Burst job on a worker thread (cancelable
through the progress bar); painting and writing run in parallel jobs afterwards. Whole-world fill: 48.6 M voxels in
6.1 s (walk 4.3 s, write 1.8 s).
Fills that write more than 60 000 bricks ask first and are not undoable (the undo snapshot would need several GB);
smaller fills are one undo step.

### T14-6 · Busy flag
`AuthoringContext.IsBusy` is set while a fill job reads the field; tools refuse to start strokes meanwhile (a scene
view notification says why).

### T14-7 · Side-facing normal filter and tool UX
- The by-normal filter has a fourth direction, *Sideways* (normals within the angle of the horizontal plane), for walls.
- Paint tools: strength = opacity, brush falloff = hardness; Ctrl inverts (Paint → Erase, Replace swaps its materials,
  Tint clears), Shift smooths. Fill and Eyedropper are click tools; the Eyedropper returns to the previous tool.
- The brush overlay shows the palette as swatches (click to make active), the "Sculpt with active material" toggle
  (ST-17) for sculpt tools, and per-tool sections for the surface filter, Replace source, tint and fill thresholds.

## T-15

### T15-1 · Cutaway: keyword, globals, stripped from builds
`LPW_EDITOR_CLIP` is a global `multi_compile_fragment` keyword in the ForwardLit, DepthOnly and DepthNormals passes
(the depth prepass must clip too, or it would block the fragments behind the cut). `_LPW_ClipPlane` (normal and
offset), `_LPW_ClipBox` (world-to-unit-box matrix, so the box can turn around up) and `_LPW_ClipParams` (mode, flip)
are globals; the material stays SRP-Batcher compatible. `Editor.Painting.ClipVariantStripper` (`IPreprocessShaders`)
drops every variant with the keyword from player and asset bundle builds. The controller turns the keyword off in Play
mode. Shadow casting is not clipped: the cave keeps the lighting it has in the game.
Box semantics: a **section box** keeps what is inside and removes the rest (look into a cave by lowering the box top
below the ground); Flip removes the inside instead. Plane: the side the normal points to is removed.

### T15-2 · X-ray: editor-only material swap
X-ray swaps the section renderers' material (`FieldMeshView.Material`, `AuthoringContext.MaterialOverride`) for
`Hidden/LowPolyWorldbuilder/TerrainXRay`, which lives under `Editor/` and never ships. It draws front and back faces
opaque with a 4 × 4 Bayer dither (no sorting, depth writes); the dither pattern shifts per 3 m depth band and per face
side, otherwise stacked surfaces would keep the same pixels and hide each other. Back faces are tinted cool. Switching
x-ray on changes the paint surface filter from camera-facing to all surfaces (MP-21) and back when switched off.
Nothing is remeshed (tested: `TotalSectionsMeshed` unchanged, image restored exactly).

### T15-3 · Surface Classes (product owner 2026-12-08)
A `PaintOp` mode (`PaintMode.SurfaceClasses`) through `PaintRunner`, so it shares the surface-band and brick logic.
Classes from the angle of the field gradient: floor within *Floor angle* of up (default 40°), ceiling within *Ceiling
angle* of down (40°), walls in between; a *Transition* band (default 10°) blends the two neighbouring classes (soft in
Blended mode, a clean line in Hard-Edged mode). Tint is kept. Region: the tool's own box, started from the cutaway box
when that is on (*Use Cutaway Box* copies it again). Defaults: floor 6 Dirt, walls 3 Cave Rock, ceiling 2 Rock.

### T15-4 · Layer toggles and presets (product owner 2026-12-08)
`IEditorLayerToggle` implementations with a parameterless constructor are found through `TypeCache`; others call
`EditorLayerRegistry.Register`. The registry is a `ScriptableSingleton` (session state, no static mutable state) and
applies the state every editor update, so a reopened world follows it; Play mode shows every layer. Terrain registers
*Terrain* (`FieldMeshView.Visible`, meshes kept) and *Terrain Tint* (global `_LPW_HideTint`, 0 in players).
*Interior Only* turns the cutaway on as a box around the scene view pivot (if it was off) and hides the layers that
declare `HiddenByInteriorPreset` (tint now; foliage, objects and zones later). *Show All* shows all layers and turns
cutaway and x-ray off.

## T-16

### T16-1 · Sections are cubes of the chunk size (product owner 2026-12-08)
A chunk is a column of the chunk size in X and Z; it is split vertically into **sections that are cubes of the chunk
size** (64 m chunk → 64 m sections, stacked at multiples of 64 m). Each section is one mesh and one renderer. The
editor's `FieldMeshView` keeps its own 4³-brick sections; the runtime uses chunk-sized ones.

### T16-2 · `ChunkGrid` lives in Core, chunk size in whole bricks
The ticket puts `ChunkGrid` in Streaming, but Baking needs it and may not reference Streaming (T00-2). It is a small
blittable struct in `Core.ChunkGrid` (voxel size, brick shift, chunk size in bricks). The chunk size is rounded to
whole bricks and clamped to 16–512 m (`WorldAsset.ChunkSize`, default 64 m; the Bake window's slider snaps to
bricks). `WorldAsset.CreateChunkGrid()` and `WorldAsset.MeshSeed` (moved from `AuthoringContext`) are the single
source for editor and bake.

### T16-3 · Quantised positions and identical meshing (product owner 2026-12-08: same jitter and seed)
Baked meshes use the editor's `MeshSettings` (jitter, seed from the world GUID). Positions are 16-bit per axis,
relative to the section origin: `q = round(p / voxel · S) + S` with `S = TerrainBlob.QuantizeStepsFor(n)` (largest
power of two ≤ min(65535 / (n + 1), 1024)). To keep the shared border of two sections bit-identical after
quantisation, the mesher snaps the vertex offset inside its cell to the same grid when `MeshSettings.QuantizeSteps > 1`
(`offset = clamp(round(offset · S), 1, S − 1) / S`). The editor keeps `QuantizeSteps = 0` (unchanged). Normals are
3 bytes (the vertex format's snorm bytes, stored without the padding byte), material data is the packed `uint` of the
editor vertex; indices are 16-bit when a section has at most 65,535 vertices, else 32-bit. Cross-chunk watertightness and triangle count equal to a
whole-field mesh are tested.

### T16-4 · LZ4 in Burst instead of Deflate
The ticket asks for Deflate. `System.IO.Compression` runs only in managed code (allocates, cannot run in a Burst job),
so runtime decompression would cost main-thread time and GC. `Core.Lz4` is an LZ4 block codec written for Burst:
compression runs inside the bake job, decompression in a Burst job chained to the async read. Ratio on the reference
world: 472 MB raw mesh data → 353 MB (75%). Better ratios (LZ4HC, delta-coded positions) are in BACKLOG.

### T16-5 · Archive location (product owner 2026-12-08)
In the editor the archive is `Library/LowPolyWorldbuilder/<worldGuid>/world.lpwa`, next to the per-chunk cache; in
players it is `StreamingAssets/LowPolyWorldbuilder/<worldGuid>.lpwa`, copied at build time (T-22).
`Baking.ArchivePaths.Resolve` picks the right one; `WorldLoadOptions.ArchivePath` overrides it.

### T16-6 · Formats
- **Terrain blob v1** (`Baking.TerrainBlob`): magic `LPTB`, 16-byte header, then per section a 40-byte header
  (section Y, counts, bounds, index width) and its arrays, each padded to 4 bytes with zeroed padding (determinism).
- **Chunk archive v1** (`Baking.ChunkArchive`): magic `LPWA`, 64-byte header (grid, entry count, index CRC32), 32-byte
  index entries (chunk, layer, offset, length, raw length), blobs in Morton order of the chunk, then layer, so nearby
  chunks are near each other in the file. Written to a temp file, then replaced (a reader never sees half an archive).
- **Manifest v2** (`LPWM`, cache folder): per chunk the content hash, blob length and an "archive in sync" flag.

### T16-7 · Dirty detection and incremental assembly
Content hash of a chunk = sum of the per-brick xxHash values (`TerrainField.ScheduleBrickHashes`) over the chunk's
footprint padded by one brick, combined with the settings hash (grid, jitter, seed, blob revision) and the extent tiles
it touches. The sum is order-independent and cheap to update; a brick edit dirties exactly the chunks whose padded
footprint contains it (1 for an interior brick, up to 4 at a corner). Blobs are cached per chunk in the cache folder;
assembly copies unchanged blobs from the previous archive when the manifest says it is in sync (one sequential read),
else from the cache files. Changing the chunk size only invalidates the manifest; source tiles are never written.
A cancelled bake keeps finished chunks and marks the archive out of sync, so the next bake reassembles it.

### T16-8 · Bake driver and `IBakeStep`
`IBakeStep` is slot-based (`SlotCount`, `IsFree`, `Schedule`, `IsCompleted`, `Complete`, `Cancel`): the baker keeps
every worker thread busy with one Burst job per slot and collects finished chunks in a deterministic order (z, x).
`Editor.Baking.BakeService` (`ScriptableSingleton`) ticks the `WorldBaker` from `EditorApplication.update` with a
time budget, shows the Progress API bar with cancel, and cancels before an assembly reload. The method is
`StartBake`, not `Start`, because Unity treats `Start` on a ScriptableObject as a message. `BakeSource` uses the open
authoring field (marked busy) or loads the tiles into a temporary field.

## T-17

### T17-1 · Layers live in `Streaming.Layers` (resolves O-1)
`TerrainVisualLayer` (and later `TerrainCollisionLayer`) implement `IChunkLayer` in `Streaming.Layers`; meshing and
section renderers stay in Terrain.

### T17-2 · `LayerRadii` lives in Settings (resolves O-2)
`Settings.LayerRadii` (terrain visual 1,500 m, terrain collision 150 m) and `Settings.StreamingSettings` (frame
budget 2 ms, 8 concurrent loads, unload margin 32 m, view-direction weight 0.5). Streaming consumes both.

### T17-3 · Polled requests instead of `Awaitable<ChunkPayload>`
Contract 3.4 asks for `Awaitable<ChunkPayload> LoadAsync(...)`. An awaitable per chunk allocates (state machine,
continuation), which breaks RT-17 (no GC after warm-up). `IChunkSource` instead starts a read into a pooled
`ChunkReadRequest` and returns a `JobHandle` (`BeginRead`, `EndRead`, `Cancel`): `AsyncReadManager` reads the blob,
a Burst job decompresses it, the layer chains its own decode job. The streamer polls `IsCompleted` each frame.
`IChunkLayer` accordingly is `Load(entry)`, `PollLoaded(entry, out failed)`, `Activate(entry, FrameBudget)` (returns
false to continue next frame, so a large chunk uploads over several frames), `Deactivate`, `Release`, and
`BeginFrame` / `EndFrame(budget)` for per-frame housekeeping. A `LiveChunkSource` for the editor can implement the
same interface later. `IWorldModule` (3.5) is not needed yet; it arrives with the first module.

### T17-4 · Pools
Each `TerrainSectionRenderer` owns its mesh, so `SectionRendererPool` is also the mesh pool (the ticket's separate
`MeshPool`). Native load buffers (`LoadSlot`: read request, decoded mesh) are pooled separately and go back as soon as
a chunk is uploaded, so there are about as many as concurrent loads (24 in the 5 km flight), not one per active chunk.
Released meshes are cleared in `EndFrame` while the budget lasts. `WorldManager.LoadAsync` prewarms renderers and
records for the chunks within reach of the start position, 256 per frame (`WorldLoadOptions.Prewarm`).

### T17-5 · JIT warm-up in the editor
In the editor (Mono JIT) the first unload of a chunk cost 2–3 ms of compile time in a later frame, enough to break the
4 ms spike gate. `Core.JitWarmup.Prepare` compiles the streaming types when a world is created. In IL2CPP players it
does nothing measurable.

### T17-6 · Streaming owns the view in Play Mode
`EditorWorldHost` releases the authoring view in Play Mode when an active `WorldBootstrap` loads the same world, so
the baked runtime path is what you see (product principle 4); a scene without a bootstrap keeps the authoring view.
The runtime world lives in its own additive scene (`RuntimeContainer`, or `WorldContainerMode.ActiveScene`).

### T17-7 · Review gate evidence (product owner 2026-12-08)
No sample scene (P-8): the free-fly camera (`Assets/_WorldData/FreeFlyCamera.cs`, outside the repo) and a
`WorldBootstrap` are in the product owner's TestWorld scene. The profiler capture is replaced by an automated
PlayMode test: 5.6 km strip, default radii, 2 ms budget, the streamer ticked once per frame at 8 m per frame; a
warm-up round trip (out and back) and a measured pass check the worst tick; GC is read from the "GC Allocated In
Frame" counter and compared with a control pass of the same loop without streaming (the test runner itself allocates
about 290 KB per pass).

## T-18

### T18-1 · Cooking at load, in a job (contract change named by the ticket)
TC-30 and BK-03 describe colliders cooked at bake time. Unity cannot store cooked collision data outside Mesh assets,
so the bake stores only the mesh and the triangle material table, and `TerrainCollisionLayer` cooks when a chunk loads:
`Physics.BakeMesh(EntityId, bool convex, MeshColliderCookingOptions)` (verified in Unity 6000.6) runs in an `IJob`
per section, and the main thread only assigns the cooked mesh within the frame budget (worst 0.42 ms per frame in the
tests). Cooking options are `CookForFasterSimulation | UseFastMidphase`, the same on the collider so the cooked data
is reused. **No mesh cleaning:** it can remove triangles, which would break `RaycastHit.triangleIndex` → material.

### T18-2 · Collision mesh and layer
Collision uses LOD0 (product owner 2026-12-08); the optional coarser collision LOD needs LOD blobs and comes with T-19.
Each section gets a positions-only mesh (12 bytes per vertex) from the same terrain blob, so no second blob layer is
stored. `TerrainCollisionLayer` lives in `Streaming.Layers` (O-1); `Terrain.Collision.TerrainSectionCollider` holds the
GameObject, `MeshCollider`, mesh and triangle material table. Defaults: layer 0 (Default), "Untagged" (product owner
2026-12-08), set per load in `WorldLoadOptions.CollisionLayer` / `CollisionTag` or on the World Bootstrap (dropdowns).
Finding: assigning `MeshCollider.sharedMesh` while the GameObject is inactive did not stick for a pooled collider whose
mesh had been set to null before (the collider stayed empty). The collider is activated first, then assigned.

### T18-3 · Readiness API
`ReadyFlags` (Visual, Collision, All); `WorldInstance.IsAreaReady(position, radius, flags)` and
`GetAreaProgress(...)` count the layers' chunk states (no collider polling); `WaitUntilReadyAsync(...)` awaits it.
The `OnAreaReady` event lives on an `AreaWatch` (`world.WatchArea(position, radius, flags)`): a world-wide event could
not say which area became ready. Watches are re-evaluated only when a chunk changes state (`ChunkStreamer.StateVersion`)
or the watch moves. `LoadAsync` now waits for `WorldLoadOptions.ReadyFlags` (default All); collision is required only
within min(ready radius, collision radius), because it never loads beyond the collision radius.
The streamer now tries the next ready chunk when a layer's activation waits for worker threads (cooking) with budget
left, so one chunk's cooking does not hold up the others.

### T18-4 · Blob v2 and surface lookup
Terrain blob v2 adds one byte per triangle: the dominant palette material (corners share material A and B; B wins when
the mean blend is above one half). `TerrainBakeSettings.Revision` is 2, so the next bake rebuilds every chunk. Old v1
archives still load: the decoder derives the table from the vertex materials (the "migration"). `SurfaceLookup`
(`GetMaterial(RaycastHit)`, `TryGetSurface`) is a stateless static that finds the collider among the loaded worlds'
collision layers (dictionary lookup, no allocation) and returns the palette index, entry and surface tag
(`PaletteEntry.SurfaceTag`, MP-01).

## T-19

### T19-1 · Seam technique: flared skirts (spike result)
- **Compared:** skirts (open border edges extruded into the solid) against border-stitch variants (the finer chunk's
  border meshed from the coarser lattice when its neighbour is coarser).
- **Stitching cost:** one border variant per neighbour combination, so 2⁴ = 16 meshes per chunk and LOD (or re-meshing
  at runtime, which the ticket forbids). It also covers only neighbours one level apart.
- **Skirt cost:** they are built once at bake time, independent of the neighbours. Extra triangles on the hilly test
  field: LOD0 +5.6 % (572 on 10,290), LOD1 +11 %, LOD2 +23 %, LOD3 +44 % (68 on 156; a tiny absolute count).
- **Measured on that field** (`TerrainLodTests`, 44,800 rays per LOD pair at one border, aimed along the border strip
  from both sides, 12° to 88° elevation, across and almost along the border):
  - Gap from a border vertex to the neighbour's surface: at most 0.71 m between LOD0 and LOD1, 2.01 m between LOD1 and
    LOD2, 3.96 m between LOD2 and LOD3. Always within the skirt depth.
  - Without skirts, the rays see through at every mixed pair (93 to 7,765 rays).
- **Straight skirts were not enough.** Both chunks' last vertex columns lie in a strip up to one cell of the coarser
  level before the border, so the two surfaces can leave a narrow slot in plan view. Skirts going straight down (or
  along −normal, which on slopes leans away from the border) turn it into a shaft. Looking down it, or along it, shows
  the background:
  - 7 to 391 rays per mixed pair.
  - In the rendered test, 10 of 44 views with up to 575 background pixels. The first render found a single pixel.
- **Decision: flared skirts.** Each skirt vertex goes 2 cells (of its LOD) into the solid along −normal. Its component
  across the border is then set to exactly 1 cell outward (`SkirtBuilder`, `TerrainBakeSettings.SkirtFlareCells`). The
  gap between the two boundaries is at most one cell of the coarser level, so the coarser chunk's flared skirt always
  spans it, and the skirts of both chunks cross below the slot.
- **Result:**
  - 0 see-through rays for every LOD pair.
  - 0 for all 24 borders of a 4 × 4 chunk block × every neighbouring LOD pair (2.69 M rays).
  - 0 background pixels in 44 rendered views (8.55 M terrain pixels), including grazing views along every border near
    the viewer.
- **Rules:** skirts are left out toward chunks outside the tile extent (open world edge). Collision ignores skirts.

### T19-2 · LOD meshes and their bake
- `MeshSettings.Lod = L` meshes on cells of 2^L voxels: the grid samples every 2^L-th voxel (the same lattice in every
  chunk, so equal levels join exactly).
- Distances are truncated at 2 voxels. Interpolating the coarse samples alone would put every crossing near the middle
  of a coarse edge and terrace the surface, so each sign-changing coarse edge finds its crossing on the fine voxels
  along it.
- Normals come from the fine field's central differences. There is no jitter above LOD0; quantisation is
  `QuantizeSteps / 2^L` per coarse cell.
- Worst height error against the LOD0 surface on 50 m-wavelength hills: 0.27 / 0.41 / 0.57 / 1.15 m for LOD0..3.
  Triangles per level fall to about a quarter.
- **Bake:**
  - One `TerrainBakeStep(lod)` per level, archive layer `BakeLayers.TerrainLod(L)` (LOD0 stays layer 1; L > 0 is 16 + L).
  - `WorldAsset.LodLevels`: default 4, 1 to 6, and a slider in the Bake window; capped by `TerrainBakeSettings.MaxLodFor`
    (a section spans at least 2 cells).
  - Dirty detection pads the footprint by `PadBricksFor(lod)` (coarse cells read further).
  - `BakeContext.LodLevels` defaults to 1, so tools and tests that build a context bake LOD0 only unless they ask.
- **Blob v3:**
  - The header gains `marginVoxels`: positions cover a margin of one coarse cell plus the skirt reach, and the 16-bit
    quantisation is computed for it.
  - Sections gain `skirtIndexCount`: skirt indices follow the surface indices. The triangle-material table covers
    surface triangles only.
  - v1 and v2 still decode.
  - `TerrainBakeSettings.Revision` 3; the settings hash includes LOD, margin and flare. Every chunk rebakes once.

### T19-3 · Runtime LOD switching
- `Terrain.Lod.LodPolicy` (serializable struct on `WorldLoadOptions.Lod` and the World Bootstrap):
  - Ring starts default to 150 / 350 / 750 / 1,500 / 3,000 m, scaled by `Bias`; hysteresis 16 m; cross-fade 0.3 s.
  - The last baked level covers everything beyond.
  - With 64 m chunks, neighbouring chunks differ by at most one level (tested for any viewer position).
- `TerrainVisualLayer` keeps one set of renderers per chunk:
  - It loads the chunk at the level for its distance.
  - Each frame it checks active chunks for a ring change. It then reads and uploads the new level next to the old one
    (within the frame budget), dithers them into each other over the fade, and returns the old renderers to the pool.
    It never re-meshes.
- `_LPW_LodFade` is in `UnityPerMaterial` and is set through a `MaterialPropertyBlock` only while a chunk fades: those
  renderers leave the SRP Batcher for the fade. Every pass dithers, so shadows and depth fade too.
- **Throughput finding:** the first version counted fading chunks against `MaxConcurrentSwitches` (8). That allowed only
  about 27 switches per second, too slow even when walking. Only switches that are loading or uploading count now
  (`SwitchLoadsInFlight`); fades cost no main-thread time. Moving 256 m peaked at 33 switches in flight.
- **Collision LOD option** (T-18 answer "LOD0, coarser optional"): `WorldLoadOptions.CollisionLod` /
  `TerrainCollisionLayer.Lod`. It falls back to LOD0 for chunks without that level.
- **Deviation:** "triangle counts per ring in the debug HUD". There is no debug HUD before T-22
  (`WorldDebugOverlay`). `TerrainVisualLayer.GetTriangleCount(lod)` and `GetChunkCount(lod)` expose the numbers now;
  the tests log them, and T-22 shows them.
  - Estimate for the default rings within 1,500 m on the hilly test field: 1.03 M triangles with skirts (NF-P02:
    1.5 M).
  - Measured at runtime with test rings: 245,212 triangles for 172 chunks.

### T19-4 · Quad split avoids collinear triangles
- Found by reading the mesher while chasing the render-test pinhole; that pinhole turned out to be the T19-1 slot,
  and no pixel was traced to this. Quantised positions are often exactly collinear on even slopes. When the shorter
  diagonal makes a zero-area triangle, the mesher used to drop it, which leaves a T-junction (a classic source of
  pinholes).
- `EmitQuad` now takes the other diagonal when only one split has a degenerate triangle. The test uses
  region-independent offsets, so neighbouring regions decide alike. This changes LOD0 output slightly (covered by
  Revision 3).

## T-20

### T20-1 · Far tile bake
- **Answer:** coarsest LOD, 8 × 8 chunks. `FarTileBaker` meshes one far tile (8 × 8 chunks, 512 m by default) as one
  region at LOD 4 (cells of 16 voxels), over the height range of its chunks. It writes one section per tile.
- **Archive layer:** `BakeLayers.FarTerrain(tileChunks)` = 32 + log2(tile edge). The tile coordinate is the entry key,
  so the runtime reads the tile size from the archive alone.
- **Settings:** `WorldAsset.FarTileChunks` (0 = off, 4 / 8 / 16 in the Bake window). One `FarTerrainBakeStep` follows
  the LOD steps.
- **Dirty detection:** a tile hash combines its chunks' padded brick hashes (padding for LOD 4 is 5 bricks: the coarse
  mesher reads 33 voxels beyond). Editing one brick rebakes one chunk and one far tile (tested).
- **No mesher snapping for the proxy:** `QuantizeSteps` 0. At this LOD the chunk quantisation would leave 4 steps per
  16 m cell (a mean error of 3 m on gentle hills). The blob still stores positions on a 16-bit grid of 1/64 voxel.
- **Accuracy against the real surface,** on one tile at 1 m voxels (`FarTerrainTests`):

  | Hills | Error range | Mean error | Triangles (vs LOD0) |
  |---|---|---|---|
  | 600 m | ±0.17 m | 0.04 m | 2,296 (1/237) |
  | 150 m, steep | −2.04 to +1.73 m | 0.26 m | — |

### T20-2 · LOD vertex materials from the surface (also coarse chunk LODs)
- The overview render showed the proxy almost entirely in rock colour. A coarse cell's solid corner, whose material
  the vertex took, is often up to 16 voxels deep, under a thin top layer.
- Above LOD0 the mesher now takes the material of the first solid fine voxel below the vertex, stepping against the
  normal (`SurfaceNetsMesher.SurfaceMaterial`).
- This also corrects LOD1 to LOD3 chunks. `TerrainBakeSettings.Revision` is now 4.

### T20-3 · Runtime: resident tiles, merged draw groups, chunk mask, drop
- **Resident tiles:** `FarTerrainLayer` sits outside chunk streaming. At world load it loads every far tile within
  `WorldLoadOptions.FarDistance` (default 3 km, 0 = off; also on the World Bootstrap) of an interest source; loading
  waits for them. Tiles that come within range later also load, and none unload.
- **Deviation (draw calls):** tiles are merged into draw groups of 2 × 2 tiles (1 km, one renderer each, no shadows).
  - Unmerged, a 60° 16:9 view of the horizon sees up to 49 tiles of 512 m within 3 km; merged, at most 18 groups
    (`FarTerrainTests` sweep). The PlayMode views measured 18.
  - The bake granularity stays at the answer's 8 × 8 chunks: rebakes and loads stay small.
- **Hiding:** "hide where nearer LODs fully cover them" is done per pixel, not per tile.
  - A toroidal R8 chunk mask (`_LPW_FarMask`, rebuilt from `TerrainVisualLayer.ActiveVersion` only when the shown
    chunks change) clips the proxy wherever a chunk is shown. Proxy and chunks therefore never overlap, which rules out
    z-fighting.
  - Groups whose chunks are all shown, or that lie beyond the far distance, are not drawn at all (28 of 64 in the test).
  - A depth offset of 1 (`_LPW_DepthOffset`) is kept as the ticket asks.
- **Drop:** the proxy is lowered by `Drop` (default 4 voxels), so at the border of the loaded area the step goes down.
  - Looking outward from the loaded area, a ray past a chunk's edge then always meets the proxy's top surface, never
    the underside of a proxy clipped higher. Without the drop, the overview showed specks of background there.
  - The drop applies in full within the loaded radius around the first interest source and fades to zero at twice that
    distance. The 3 km silhouette therefore keeps its true height: with the drop measured from the camera instead, it
    sat 1.9 px low, and views from a camera far from the interest source showed specks.
- **Shader:** `LPW_FAR_TERRAIN` is a `multi_compile_local` variant of the terrain shader (built into players; the
  editor compiles it asynchronously on first use). Shadow casting is off for the proxy.
- **Measured** (PlayMode, 6.4 km world at 4 m voxels with 64 m chunks, so tiles are 512 m as with the defaults):
  - Silhouette: 8 horizon views at 3 km against a reference with every chunk loaded to 3.4 km. Mean difference
    0.17 px, 99th percentile 1 px, worst 2 px. Without the proxy, 95,992 pixel rows of terrain are missing.
  - Gaps: 0 background pixels below the terrain in the horizon views, in 4 overviews from 2.9 km and in 18 border views.
  - No z-fighting: loaded terrain changed by the proxy in 75 pixels over 18 views (SSAO). The control without mask and
    drop changed 21,925 pixels in 3 views.
  - Draw calls: at most 18 proxy groups in view.
  - 5 km flight with the proxy: worst far-layer tick 0.42 to 0.87 ms across runs (asserted < 1 ms); median GC per
    frame equal to the control pass.
- **Finding:** `Texture2D.GetPixelData` allocated managed memory on every mask rebuild (+2.5 KB over the flight). The
  layer keeps its own `NativeArray` and uploads it with `SetPixelData`.

### T20-4 · Flight test GC criterion
- In full-suite runs, the 5 km flight's measured pass exceeded the control by 1.1 to 6 KB over 626 frames. The excess
  came from 2 to 9 frames with a few hundred bytes each, at random positions.
- The same happens with the proxy disabled, and on the T-19 commit (1 of 2 suite runs failed there, +2.4 KB). It
  passes when the test runs alone. Allocation from the streaming code would show in every streaming frame.
- The check is now:
  - the median frame equals the control's (466 B in both, within 16 B);
  - at most 2 % of frames exceed the control's highest frame (4 to 6 of 626 seen);
  - the total excess is at most 8 KB (was 1 KB).
- Finding the allocating frames' source is in BACKLOG.

### T20-5 · Review finding: LOD levels at different heights on flat ground
- **Product owner report (LargeWorld, 4 × 4 km, mostly flat at height 0):** square shapes and dotted lines in the
  ground around the camera.
- **Measured** from the baked archive: flat ground sat at a different height per level: −0.0098 / −0.0078 / −0.031 /
  −0.125 m for LOD0..3. The LOD rings, made of square chunks, showed as squares with steps at their borders.
- **Two causes:**
  - Coarse levels snapped vertices to 1/(QuantizeSteps / 2^L) of a coarse cell, which is 12.5 cm at LOD3 (T19-2). They
    now snap to the LOD0 grid of 1/QuantizeSteps voxel.
  - The edge margins differed: LOD0's jitter keeps vertices 0.01 voxel inside their cell, while coarse levels kept
    1/256 of a coarse cell. Coarse levels now keep the same 0.01 voxel (when jitter is on), and their refined crossing
    margin is in fine voxels.
- **Result:** flat ground at 0, 3.5 and 7.3 m has the same height at every level (`LodFlatGroundTests`). Sculpted
  terrain had the same rounding as up to ±6 cm noise. `TerrainBakeSettings.Revision` is 5.
- **Rendered check** of the user's scene after the fix: no squares or lines once the levels have switched.
  - While a chunk cross-fades (0.3 s), it can show a shade difference of about 4/255.
  - On fast flights, about 650 chunks switch at once; the backlog drains in about 0.5 s.

## T-21

### T21-1 · Settings scope (product owner 2026-12-09)
One project-wide `WorldSettings` asset in a Resources folder (`Assets/_WorldData/Resources/LowPolyWorldbuilderSettings`,
loaded with `Resources.Load` so players have it without static state); `WorldAsset.SettingsOverride`,
`WorldBootstrap.Settings` and `WorldLoadOptions.SettingsAsset` override it (most specific first). Without any asset the
world creates built-in defaults in memory and destroys them on unload.

### T21-2 · Values reuse the existing structs; `LodPolicy` moves to Settings
`WorldSettingsValues` composes `LayerRadii`, `StreamingSettings` and `LodPolicy` instead of flat fields, so the
streamer and layers keep their types and the table walks one struct level. `LodPolicy` moved from `Terrain.Lod` to
`Settings` (Settings may only use Core and Data, and Streaming already consumes Settings). `WorldLoadOptions` and the
bootstrap lost their separate radii, streaming, LOD and far distance fields (breaking, pre-release).

### T21-3 · Preset values (product owner 2026-12-09)
| | Low | Medium | High | Ultra |
|---|---|---|---|---|
| Visual radius (m) | 750 | 1,000 | 1,500 | 2,000 |
| Far distance (m) | 1,500 | 2,000 | 3,000 | 4,500 |
| LOD bias | 0.6 | 0.8 | 1.0 | 1.4 |
| LOD hysteresis (m) | 24 | 16 | 16 | 16 |
| Frame budget (ms) | 1.5 | 2 | 2 | 3 |
| Concurrent loads | 4 | 6 | 8 | 12 |

Presets never touch the collision radius (gameplay). "Hysteresis" in the table is the LOD hysteresis; the unload
margin (RT-15) stays a separate setting no preset sets. A preset stores full values plus the list of paths it sets, so
custom presets can set any subset. `ViewDistanceScale` multiplies visual radius, LOD bias and far distance, is not part
of any preset, and does not change `ActivePreset`.

### T21-4 · Reflection table: built once, used only off the frame path
`SettingsTable.Default` is a read-only static built at first use (allowed by the PK-04 check: readonly, not a
collection). Reading and writing through it boxes values, which is fine for menus, presets and JSON. Applying settings
to a world copies structs into the streamer and layers directly and allocates nothing. JSON uses `JsonUtility` on the
values object (not the table), so a round trip is exact and missing keys keep their value.

### T21-5 · Debugging may use the root API (dependency table change)
The settings panel (and the T-22 debug overlay) must find loaded worlds (`WorldManager`, `WorldBootstrap`), which live
in the root API. Debugging may now reference the root API; the root API may no longer reference Debugging (no cycle).
Table T00-2 and `ArchitectureRules` are updated.

### T21-6 · Interest sources that follow settings
Radii are per interest source (RT-11). Sources the world creates (`WorldManager.LoadAsync`, `world.AddInterest`) follow
`world.Settings`; sources a game adds itself keep their own radii. A settings change sets their radii and asks the
streamer for a rescan (`ChunkStreamer.RequestRescan`). The distant terrain's chunk mask is resized when the visual
radius or far distance grows (`FarTerrainLayer.MaskReach`), and the layer now exists even at far distance 0.

### T21-7 · Review gate "demo UI" (product owner 2026-12-09)
No demo scene (P-8): a PlayMode test proves the reaction time, and `Debugging.WorldSettingsPanel` is a drop-in runtime
panel for the TestWorld. Tool presets (UX-06) live in the per-user brush session file, shown on a Preferences page.

### T21-8 · Releases of shown chunks are budgeted
The 5 km flight's warm-up tick had crept to 3.7 to 4.1 ms (gate 4 ms; also on the T-20 commit): the interest scan
released every chunk that left the unload radius in the same frame, which costs about 3 ms when a fast move drops a
large band at once. Shown chunks now go to a release list processed after the scan: at least
`ChunkStreamer.MinReleasesPerFrame` (4) per frame, more while the frame budget lasts; a chunk wanted again meanwhile
stays. Queued, loading and ready chunks are still released at once (cheap). Worst warm-up tick now 2.5 to 2.7 ms,
after warm-up 2.7 to 2.8 ms (the forced releases share the activation phase). The settings PlayMode test waits for its
world's scene unload, so it does not add editor GC noise to the flight test that follows.

## T-22

### T22-1 · Play Mode streams World Scenes (product owner 2026-12-09)
The ticket says the bridge "switches the world to `BakedChunkSource`". World Scenes from the wizard have only a World
Authoring (the editor view), so the product owner chose to auto-stream the baked world. After Play Mode starts,
`WorldPlayModeBridge` adds a World Bootstrap ("LPW Play Mode Streaming") for every World Authoring whose world has an
archive and no bootstrap yet. The authoring view then releases its context, the same as with a hand-placed bootstrap
(T17-6). This also resolves the T-20 review item "Play Mode keeps the full-resolution authoring view".
*Project Settings > Low Poly Worldbuilder > Stream World Scenes* switches it off. The option is stored in the
`WorldEditorSettings` ScriptableSingleton at `ProjectSettings/LowPolyWorldbuilderEditor.asset`, so it is shared by the
team and not in `Assets`.

### T22-2 · Bake before Play Mode, and the fingerprint
Gate: "an unchanged world adds under 3 seconds".
- The incremental bake runs on `ExitingEditMode` through `WorldBaker.RunToCompletion` with a cancellable progress bar.
  Cancelling sets `isPlaying = false`.
- An unchanged world still loads its sources when it is not open in a scene. On the 2,152-tile LargeWorld that took
  13.3 s: 11.7 s to load the tiles, 1.6 s to hash and compare 16,448 chunks.
- `SourceFingerprint` stores a hash of the world asset's JSON, the archive's size and write time, and the name, size
  and write time of every source file. If it matches, the bake is skipped: 0.08 s on LargeWorld.
- No fingerprint is trusted while the world is open with unsaved or uncommitted edits.
- Any other bake changes the archive's write time and so invalidates the fingerprint.
- With the world open in the scene (the usual case), the check without a fingerprint uses the loaded field: 1.7 s.

### T22-3 · Builds: `BuildPlayerProcessor` instead of `IPreprocessBuildWithReport`
`BuildPlayerProcessor.PrepareForBuild` can add files to the player's StreamingAssets
(`AddAdditionalPathToStreamingAssets`), so the archive goes from `Library` straight into the build. Nothing is copied
into `Assets/StreamingAssets` or has to be cleaned up afterwards.
- The worlds are found through `AssetDatabase.GetDependencies` of the build's scenes, so it works for bootstraps and
  World Scenes alike.
- The file name is `StreamingAssets/LowPolyWorldbuilder/<guid>.lpwa`, the path `ArchivePaths.PlayerArchive` has read
  since T-17. The ticket says a `<guid>/` folder; a flat file is one fewer level, and `BakedChunkSource` already takes
  its path from `ArchivePaths.Resolve`, which meets the ticket's "path provider" requirement.
- A missing or invalid archive throws `BuildFailedException`. *Bake on build* (default on) bakes first.

### T22-4 · Scene processing
`IProcessSceneWithReport` removes World Authoring components from built scenes (RT-05; the authoring context is
released first). If *Stream World Scenes* is on and a scene has no bootstrap for that world, it adds a World Bootstrap
on the same object. The bridge handles Play Mode, which also calls scene processors with no report.

### T22-5 · Command-line bake
Arguments are prefixed `-lpw` so they cannot clash with Unity's own: `-lpwWorld`, `-lpwClean`, `-lpwOut`.
- Validation opens the archive (header and index CRC) and decompresses every blob to its recorded size. That catches a
  damaged blob, which the index CRC does not.
- Exit codes: 0 ok, 1 bake failed or archive invalid, 2 no world matched.
- `RunWithArgs` is the testable core; `Run` exits the editor.

### T22-6 · Bake processors
`IWorldBakeProcessor` lives in the Editor assembly (bakes run only there).
- Implementations with a parameterless constructor are found through `TypeCache`. `IsActive(context)` lets each
  decide per bake; tests pass their own through the `WorldBaker` constructor.
- `OnChunkBaked` receives the blob as a read-only view, valid only during the call.
- Each call is wrapped in try/catch, so a broken processor logs and the bake continues.
- The sample is switched on through an EditorPrefs menu toggle, so it stays silent by default.

### T22-7 · Streaming Preview runs the runtime path in Edit Mode
The preview builds a real `WorldInstance` with hide flags DontSave in the active scene and ticks it from
`EditorApplication.update` around the Scene camera or a transform.
- Container, renderers, colliders and materials all carry DontSave. `RuntimeContainer.Release` uses DestroyImmediate
  outside Play Mode.
- Cross-fade is 0, because editor time does not advance like Play Mode time.
- It stops before Play Mode, script reloads, closing its scene and quitting.
- The authoring view of the previewed world is hidden through `FieldMeshView.Visible`; the terrain layer toggle
  respects that.
- The overlay's *View distance* multiplies the world's view scale.

### T22-8 · Debug view
- The per-frame cost stays in `WorldDebugStats.Gather`, which does not allocate. Text formatting allocates and runs
  only while an overlay is shown (in-game overlay every 10 frames, Scene overlay every 250 ms).
- Draw calls come from the "Draw Calls Count" profiler counter when available, with an estimate next to it
  (section renderers + far groups).
- The chunk map is a point-filtered texture, one pixel per chunk, drawn from `ChunkStreamer.GetEntries` (added in this
  ticket together with `GetQueueLength` and `GetPendingReleaseCount`).

### T22-9 · Burst AOT crash in the brick hash job
The first player build failed: Burst's AOT compiler (bcl, `OptimizeModule`) died with a stack overflow. The editor's
JIT compiles the same code without trouble.
- Bisecting by removing `[BurstCompile]` from groups of files (42 s per build) found `TerrainField.BrickHashJob`. The
  crash came from `xxHash3.StreamingState` (decoding the palette directly was not enough).
- The job now hashes the header, the distances and each 64-voxel block of decoded materials with one-shot
  `xxHash3.Hash64`, chained through SplitMix.
- Raw and palette bricks with the same content still hash the same.
- The hash values change, so every chunk rebakes once after the update. The bake detects that itself; no revision bump
  is needed.

### T22-10 · Headless players
`-nographics` players have a Null graphics device, and `Texture2DArray` creation throws there. `PaletteBinder` skips
its texture arrays then, so servers and headless checks can stream (collision included).

### T22-11 · Review gate "Build a Windows player and run the sample scene"
There is no sample scene (P-8, and the T-44 sample game is dropped). `PlayerStreamingCheck.RunFromCommandLine` builds the
gate's setup instead:
1. Creates a hilly 1 × 1 km World Scene (3 LODs, far tiles) in `Assets/_WorldData/LPW Player Check`, with its own
   settings asset (220 m view, 64 m collision).
2. Bakes it through `BakeCommand` (the CI path).
3. Builds a Windows Mono player into `Logs/LPW/PlayerCheck/Player`; Unity refuses build paths inside `Library`.
4. Runs the player with `-batchmode -nographics`; a `StreamingTraceRecorder` on the camera visits 7 checkpoints.

`PlayerParityPlayModeTests` then runs the same scene in Editor Play Mode and requires the two traces to be identical.
At every checkpoint they list the active terrain chunks with their LOD, the active collision chunks, the triangle count
and the far tile counts.
- The scene has no World Bootstrap, so it also proves the build processor (T22-4) and the Play Mode bridge (T22-1) add
  the same one.
- The test is ignored when the check has not been run.

### T22-12 · Flight test GC total: clipped frames
With the T-22 tests in the run, the 5 km flight's GC total exceeded its cap (control + 8 KB) in about half the
full-suite runs, by 1 to 2 KB. The median per frame always equalled the control.
- The excess sits in 2 to 9 frames of up to 4.6 KB each (logged now). Run alone, the test shows none.
- A clean heap before measuring (collect, wait for finalizers, collect) did not remove them.
- The total now clips each frame at the control's highest frame + 128 B; the raw total is still logged. No streaming
  pattern escapes:
  - Per-load garbage of 41 to 180 B (about 200 loads per pass) stays below the clip and still exceeds the 8 KB total.
  - Larger per-load garbage turns every load frame into an outlier, and the outlier assertion allows at most 2 % of
    the frames.
- Only rare large spikes are left to the outlier count, as T20-4 intended.
- Finding their source stays in BACKLOG (T-20).

## T-23

### T23-1 · Foliage storage tiles and chunk grid (product owner, 2026-12-10)
- Foliage tiles (`foliage/tile_x_z.lpwf`) use the **world's tile size** (64, 128 or 256 m; `WorldAsset.TileWorldSize`), not a
  fixed 256 m. A tile's terrain and foliage share the `tile_x_z` name, and X and Z quantise to tile/65,535: 1 to 4 mm.
- Baked foliage uses the **terrain chunk grid**: one blob per chunk under `BakeLayers.Foliage` (2). Instances belong to
  the chunk that contains their position (CH-05). Blob positions are re-quantised relative to the chunk (FO-30).

### T23-2 · Instance height (product owner, 2026-12-10)
Y is a 16-bit step of 1/64 m above a **per-tile base height**, so a tile covers 1,024 m at 1.6 cm steps.
- The first instance centres the window on itself.
- When an instance falls outside the window, the base moves by whole metres and every Y in the tile shifts by a whole
  number of steps, so existing positions stay exact. If the tile's instances would then span more than the window, the add
  fails (returns -1).
- A blob uses the lowest instance's whole metre as its base. Its Y step grows only if a chunk spans more than 1,024 m,
  which only chunks larger than the tile can do.

### T23-3 · Instance layout and file formats
- `FoliageInstance` is 24 bytes with no padding (checked by a test), in this field order: rotation, seed, normal (uints),
  position (3 × ushort), type/variant (ushort), scale (3 bytes), flags.
  - Rotation: smallest-three, 2 + 3 × 10 bits, worst error 0.2°.
  - Normal: octahedral, 2 × 16 bits.
  - Scale: per axis, 2^((b − 128) / 32), covering 0.06 to 15.6 in 2.2 % steps.
  - TypeVariant: 12 bits type, 4 bits variant (4,096 types per world, 16 variants per type).
  - Flags: bits 0–4 ground material, as in the ticket.
- Tile file body v1: coordinate, tile size, base height, Y step, the tile's type GUIDs, the count, then the raw instances
  with file-local type IDs. The magic is "LPWF" and the file has the same header, CRC, `.bak` and migration path as
  terrain tiles. The body is not Deflated: random seeds and rotations leave little to gain (1 M instances = 22.9 MB).
- Blob v1 (inside the archive's LZ4): a 64-byte header (count, runs, quantiser, instance position bounds), runs of 12 bytes
  (type/variant, start, count) sorted by type and variant, then the instances. In the gate, raw blobs take
  24.21 B per instance and compressed ones 23.29 B.

### T23-4 · Edit index: counting sort instead of a hash map
The 8 m "spatial hash" per tile is a flat cell index: per-cell start offsets plus instance indices sorted by cell.
- A Burst counting sort rebuilds it on the first query after an edit: 1.2 to 1.5 ms for the tile in the gate.
- Queries then read only the cells they overlap: 0.04 to 0.05 ms for a 10 m sphere among 1 M instances.
- It needs no per-entry removal (indices move on swap-back removal) and is deterministic.
- Each tile also keeps a seed set, so a new instance never reuses an ID (FO-30: the seed is the stable ID). Bulk loads
  skip the set; it is rebuilt on the next single add.

### T23-5 · Type IDs: grid table vs. world registry
- `WorldAsset.FoliageTypes` is the world's append-only type registry. A removed type leaves a null slot, so IDs never
  change. **Baked IDs are indices into this list** (the runtime resolves types from it in T-24).
- In memory, a `FoliageTypeTable` (GUID per ID) is seeded from the registry. Loading remaps file-local IDs by GUID; an
  unknown GUID gets a new ID, so its instances are kept, not dropped.
- The bake maps the table to the registry (`FoliageBakeStep.TypeRemap`). It leaves out instances whose type has no asset
  or is not registered.
- T-25 must register a painted type in the asset (`RegisterFoliageType`) and in the table (`GetOrAdd`). Their IDs need
  not match; the remap handles any difference.
- Each `FoliageType` has its own GUID (serialised, like `WorldAsset.Guid`), so files do not depend on AssetDatabase GUIDs
  and runtime code can read it.

### T23-6 · Gate tree with a LODGroup (product owner, 2026-12-10)
The nature pack has no LODGroup. The test builds a temporary prefab: `LP_Tree_01` as LOD0 (above 40 % screen height)
and `LP_Tree_01_NL` as LOD1 (above 5 %), in `Assets/_LPW_T23_Temp`, deleted afterwards. Pack tests are ignored when the
pack is missing.

### T23-7 · Mesh set stored in the type
`FoliageMeshExtractor` output (`FoliageMeshSet`: parts with mesh, submesh, material and root-relative matrix, per LOD,
with screen heights and fade widths) is serialised in each `FoliageVariant`. It is refreshed in `OnValidate` and by
`RefreshMeshes`. The runtime renderer (T-24) then needs no prefab traversal. Only enabled `MeshRenderer`s under active
objects count. Skinned meshes, colliders and scripts are ignored. Collidable types (FO-12) will read the prefab's
colliders in T-46.

### T23-8 · Type defaults by size
*Foliage Type from Prefab* guesses settings from LOD0's bounds:
- Below 0.8 m: grass (4 per m², no shadows, grass wind).
- Up to 3 m: bush.
- Taller, or with a LODGroup: tree (0.02 per m², capsule collision mode, tree wind).

Everything stays editable in the inspector.

## T-24

### T24-1 · BatchRendererGroup with "Keep All" variants (product owner, 2026-12-10)
- Foliage renders through `BatchRendererGroup` (R-06 confirmed for 6000.6 / URP 17.6). `ProjectSettings/GraphicsSettings.asset`
  now has *BatchRendererGroup Variants = Keep All* (`m_BrgStripping: 2`), so player builds keep the DOTS instancing
  variants without a scene renderer that uses them. This project setting lives outside the tool repo.
- The `RenderMeshInstanced` fallback is not written: BRG works on every device the tool targets (D3D11/12, Vulkan, Metal:
  raw buffers). `InstanceBatchRenderer.Supported` reports false on the Null device and on constant-buffer-only platforms
  (GLES/WebGL); there foliage is simply not drawn (BACKLOG).

### T24-2 · One shared buffer and one batch instead of batches per chunk
The ticket suggests batches per chunk. That makes draw commands scale with chunks, against FO-32. Instead:
- One `GraphicsBuffer` (raw) and **one batch** per renderer. Layout: a 64-byte zero header, `capacity` × 48-byte
  `PackedMatrix` (3 × 4, as Entities Graphics), `capacity` × float4 tint. Metadata uses per-instance arrays (MSB).
- Chunks (and editor tiles) take allocations of whole 512-instance pages. A page keeps its AABB for coarse culling.
- A CPU mirror of the buffer allows growth by doubling (re-upload once); growth happens a handful of times per session.
- Draw commands = groups × LODs × parts that have visible instances (benchmark: 9, constant while turning around 3.3 M
  instances). Culling is a parallel Burst job over pages (AABB, then per-instance sphere vs. frustum planes per split,
  distance, density hash and LOD), followed by a counting sort into draw commands.

### T24-3 · Shader: own SH globals, no inverse matrix
- With BRG, URP reads the probe SH from `unity_DOTSInstanceGlobalValues` unless per-instance SH is uploaded. `LPWFoliageLit`
  uses its own `_LPW_SHAr..._LPW_SHC` globals, set by the renderer from `RenderSettings.ambientProbe` when it changes.
- No `unity_WorldToObject` is uploaded (saves 48 bytes per instance). Normals use M·(n / s²) with the per-axis scale,
  exact for the TRS matrices foliage uses.

### T24-4 · Materials converted in memory (product owner, 2026-12-10)
Pack materials are not DOTS-instancing capable. `FoliageRenderSet` creates an `LPWFoliageLit` material per source material in
memory (base map and colour with tiling, smoothness, metallic, cull mode, alpha clip). Prefabs and their materials stay
untouched; nothing is saved as an asset.

### T24-5 · Mesh parts with a transform
Parts whose `LocalToRoot` is not identity are baked into a copied mesh when the mesh is readable (BRG draws one matrix per
instance). Non-readable meshes with a transform are drawn at the root, untransformed; the pack meshes are readable, and
most foliage prefabs keep their mesh at the root anyway.

### T24-6 · Distance settings per class plus a per-type API
FO-34 asks for per-type draw distance multipliers "through the settings API". Settings are per world, types are assets, so
`FoliageSettings` has per-class multipliers (grass, bush, tree, other, by `FoliageType.WindMode`) plus a global one and the
density scale. `FoliageLayer.SetTypeDistanceScale(typeId, scale)` sets a single type at runtime. The new
`LayerRadii.Foliage` radius (default 600 m, scaled by the view distance scale) caps chunk loading.

### T24-7 · Residency by draw distance
A chunk loads only the type runs whose draw distance reaches it (plus a 24 m margin), so far chunks hold only trees
(benchmark: 3.2 M of 3.3 M resident, test world: 39k of 150k). A chunk reloads in the background when an excluded type comes
within range or every kept type is far away (hysteresis 12 / 72 m), at most 4 reloads at once. Loading and reloading
allocate nothing after warm-up (test: 0 bytes over 120 ticks along a 250 m circle).

### T24-8 · No LOD cross-fade yet
LODs switch hard (by metres, or by LODGroup screen height through the camera's field of view and LOD bias). Cross-fade
(`FoliageType.CrossFade`, FO-33) is not in T-24's scope: BACKLOG.

### T24-9 · Gate measured in a player (product owner, 2026-12-10)
`FoliageRenderBenchmark` builds a Windows player and runs it at 1920 × 1080 (Docs/Benchmarks/T-24_Foliage.md). Editor Play
Mode numbers are a reference only (`FoliageBenchmarkPlayModeTests`, explicit). In a batch-mode editor the recorder renders
the camera itself into a 1080p render texture, because no Game view presents frames.

### T25-1 · Candidates from grid lines along all three axes instead of a projected 2D grid
The ticket projects a jittered grid onto the surface along the field gradient. A 2D (XZ) grid cannot give even density
on walls and ceilings, and projection clusters points on steep slopes. `FoliageScatterJob` does this instead:
- It lays a jittered 2D grid of lines along each world axis (spacing `sqrt(1 / (√3 · density))`).
- It finds every surface crossing exactly: a voxel column scan, then a linear solve inside the trilinear cell.
- It keeps a crossing when the surface normal's dominant axis is the line's axis, with probability
  `1 / (√3 · |n_axis|)`.
Together these give the target density per m² of surface at any orientation: sphere test 2,513 for a target of 2,513,
with even caps and bands. Floors, walls, overhangs and cave ceilings all work. Jitter and seeds come from
`Hash(cell, axis, band)` salted with the world and the type (T25-3), as the ticket asks.

### T25-2 · Occupancy by seed and distance, with a quantisation margin
A dab first gathers the type's instances near the brush (Burst, from `FoliageGrid`). It rejects a candidate whose seed
already exists, or which lies within `max(0.25 · spacing, MinSpacing)` of an existing or newly accepted instance of the
same type. Existing instances block 2 cm further than new ones (`FoliageOccupancyJob.QuantizationTolerance`): stored
positions are quantised, so without the margin a candidate rejected at the radius could pass in the next dab. The
result does not depend on mouse speed or pass count: identical counts at two speeds, and a second dab adds 0.

### T25-3 · World seed and type salt
The world seed is `Hash.Combine(WorldAsset.MeshSeed, 0xF0116E5D)`. The type salt is a hash of the type's GUID, not its
runtime type ID, so the same type scatters the same way in every world. IDs can differ between worlds and after
registry changes.

### T25-4 · Density and strength
`FoliageType.Density` (or the palette override) is instances per m² of surface. Brush strength is the share of that
density a dab fills; falloff lowers it towards the edge. Both thin candidates with a hash of the seed, so a weaker
pass followed by a stronger one fills up without moving existing instances.

### T25-5 · Painting ignores `PositionJitter`
The scatter grid is already jittered. Moving instances after the occupancy check would break idempotence, so the painter
evaluates variations with zero position jitter. Rotation, scale and alignment apply as usual.

### T25-6 · Which types a tool acts on
Every tool acts on the palette types that are **selected and enabled**. Erase with *Only selected types* off removes
every **enabled** type, so an unticked (disabled) type is locked against all tools. Modify changes scale by up to 10 %,
or turns by up to 15° about the instance's up axis, per dab at full weight; Ctrl reverses it. Both step sizes are
choices (the ticket gives none).

### T25-7 · Undo with tile snapshots
`FoliageUndoStack` (proxy pattern, 3.7) keeps a copy of each tile's instances before and after a stroke, in native
memory (no GC while painting). Tiles that end unchanged are dropped. The stack holds at most 100 strokes and 256 MB. A
diff per instance would be smaller but would need stable indices, which erase does not keep.

### T25-8 · Editor uploads only changed pages
`InstanceBatchRenderer.Resize` changes a tile's allocation in place. `Write` compares each 512-instance page with the
uploaded one and sends only the pages that differ (`LastWritePages`). This resolves the T-24 BACKLOG item about
whole-tile uploads. Runtime streaming still allocates whole chunks.

### T25-9 · How the 50 ms gate is measured
`FoliagePaintTests.TwentyMetreDabOnA100kArea` covers a 160 × 160 m area with about 105,000 instances of three types,
then runs radius-20 m dabs: paint a new type, top up a full type, erase half; twice each. Each dab is timed from start to
end of edit + editor upload (convert + changed pages) + undo capture, in batch-mode Editor with Burst safety checks on.
The first use of each job (synchronous Burst compile) is warmed up beforehand. Worst dab: 34.4 ms.

### T25-10 · Entering Play Mode saves the worlds (fix, 2026-12-11)
Found by the product owner: foliage painted and not saved was gone after Play Mode. The project disables domain reload
(Enter Play Mode Options), so `EditorWorldHost.SaveAndReleaseAll` (before a reload) never ran. Play Mode releases the
editor copy of a streamed world, and Edit Mode then reloads it from disk. Unsaved sculpting was lost the same way.
`EditorWorldHost` now saves every world with unsaved changes on `ExitingEditMode`, and again before it releases a
context in Play Mode. With domain reload enabled this matches the old behaviour (the reload saved too). Regression test:
`WorldSceneTests.UnsavedEditsSurvivePlayMode` (fails without the fix).

### T25-11 · Erase, Replace and Modify draw anew each dab (fix, 2026-12-11)
Found by the product owner. Erase seemed broken: it removed a few plants, and passing over them again removed none.
Erase and Replace thinned with a fixed hash per instance, so at the default strength of 0.5 every pass chose the same
half, and the falloff edge even less. Now every dab of every stroke has its own salt (`FoliageTool.DabSalt`). Each dab
removes or replaces about strength × weight of what is left, so a few passes clear an area. Strength 1 at full weight
still takes everything in one dab. The painter methods keep a `salt` parameter; the same salt repeats the same choice
(tests).

Modify scale had two issues:
- Scale is stored in log steps of about 2.2 %, so changes below half a step (weak strength, brush edge) rounded back
  and did nothing. They now round up or down at random by seed and dab salt, so weak dabs add up on average.
- Modify stops at 0.07× to 15× (the storage format holds 1/16 to 15.6×). The tool now shows "Scale limit reached"
  once per stroke. The product owner saw a "cap" on bushes and none on trees; both stop at the same 15×, which only
  looks larger on trees.

### T26-1 · Stroke-end event inside the stroke's undo group (extends the T-09 contract)
`FieldUndoStack.StrokeRecorded(Aabb bounds, string name)` is raised by `EndRecording` after the terrain proxy is
recorded but before Unity's undo group closes. The bounds are the world box of the changed bricks. A handler that
records objects with `Undo.RecordObject` joins the stroke's group: `FoliageUndoStack.EndRecording(name, true)` does this.
Its proxy then undoes and redoes with the terrain proxy, so one Ctrl+Z restores terrain and foliage. Additive: no
existing member changed.

### T26-2 · Every terrain stroke conforms foliage
`FieldUndoStack.Of(context)` creates the world's stack (`SculptTool.UndoStackOf` now forwards to it) and attaches the
world's `FoliageConformService`. All terrain edits that go through the stack trigger conformance at stroke end: sculpt,
caves, cliffs, flatten and level, fills, surface classes and material painting. With material painting the surface
does not move, so instances only refresh their ground material (product owner, 2026-12-11: keep, never remove).

### T26-3 · Nearest-surface search scans voxel edges instead of gradient descent
The ticket suggests gradient descent for the fallback search. The SDF is clamped to ±2 voxels, so its gradient is zero
farther from the surface and descent would stall. Instead, `FoliageConformJob` scans the voxel edges within the type's
`SearchRadius`. It takes the closest exact crossing whose normal suits the type's slope and altitude range (materials are
not checked, T26-2). This runs only for instances the search along the normal missed.

### T26-4 · Order of the search, and tolerances
1. Within 0.05 voxel of the surface, the instance is kept. Its normal, rotation and ground material refresh in place
   when the surface turned by more than 2° or was repainted.
2. Otherwise it searches along the stored normal: one Newton step as a first guess, bracketed by a quarter voxel each
   way. Then it marches a quarter voxel at a time in both directions up to `SnapDistance` (default 2 m). The crossing
   is refined by Illinois false position.
3. Otherwise the edge scan of T26-3 within `SearchRadius` (default 4 m).
4. Otherwise the instance is removed.

Tests:
- After 200 random sculpt and cave operations on 50,000 instances, the worst distance to the surface is 0.05 m (limit
  a quarter voxel, 0.25 m).

### T26-5 · Rotation follows the surface by the type's alignment
A moved instance is turned by the rotation between its aligned up vectors before and after, `lerp(up, normal, align)`.
`align` is the type's (per variant) `AlignToNormal`. Its yaw, tilt, scale and any Modify edits stay. A palette
*Align to surface* override used while painting is not stored per instance, so conformance uses the type's value.

### T26-6 · Settings
- Per type: `FoliageType.FollowTerrain` (on), `SnapDistance` (2 m) and `SearchRadius` (4 m), in a *Terrain following*
  section.
- Per session: `FoliagePaintSettings.UpdateOnSculpt`, switched in the Foliage overlay and under *Tools > Low Poly
  Worldbuilder > Foliage > Update Foliage on Sculpt*.

### T26-7 · Speed
A Burst job reads each tile first, so no tile changes while others are read. Then each tile:
- Instances that stay inside the tile's quantiser box are overwritten in place (`FoliageTile.SetRange`); seeds and
  order stay.
- Only removed instances and those that cross into another tile go through `RemoveRange` and `AddRange`.

Gate: 10,000 moved instances conform in 7.9 ms (limit 20 ms), after a warm-up for the synchronous Burst compile.

### T27-1 · The wind mask is derived in the shader, not baked into meshes
The ticket has `FoliageMeshExtractor` generate a mask from the height above the pivot. Instead, `LPWFoliageLit` derives
it per vertex: flexibility = object-space height ÷ `_WindHeight` (the variant's LOD0 top, set on the converted material),
phase from a hash of the instance position. No mesh copies are made, non-readable meshes work, and the mask follows the
type's LODs without extra memory. Per type, `FoliageType.WindMask` switches to painted vertex colours (R = flexibility,
G = phase). Product owner, 2026-12-11: height is the default, vertex colours an option per type.

### T27-2 · Wind is a uniform branch in LPWFoliageLit, not a shader keyword
Product owner, 2026-12-11: extend `LPWFoliageLit` only (separate grass, leaf-card and tree shaders are in BACKLOG). The
mode is a material float (`_WindMode`: 0 None, 1 Grass, 2 Bush, 3 Tree) read in a uniform branch in every pass (forward,
shadow, depth, depth-normals), so shadows move with the plant. Keywords would multiply the forward pass's variants by
four, and materials converted at runtime would need variants a player build may have stripped. A type with Wind Mode
None skips the wind code in the branch (WI-03). Converted materials are cached per source material and wind setting
(`FoliageMaterialWind`, heights quantised to centimetres).

### T27-3 · `WindQuality` lives in Core
The runtime settings (`Settings.WindSettings`) and the wind system (`Wind.WindSystem`) both need the quality levels, and
the dependency table forbids Settings ↔ Wind references. The enum is in `Core`; `WorldInstance` maps the settings onto
its `WindSystem`.

### T27-4 · Shader globals come from the first loaded world; the editor preview drives Edit Mode
Wind is global shader data (one set for all materials), but every world has its own `WindSystem` (its own zones and
settings, and `world.Wind.Sample`). The first world in `WorldManager.Instances` uploads the globals each frame. In Edit
Mode, `Editor.Core.WindPreview` (menu *Tools > Low Poly Worldbuilder > Wind > Preview Wind in Scene View*) runs its own
`WindSystem` with the scene's zones and the first World Authoring's settings. When the preview is off, it clears the
globals (quality Off), so foliage draws unmoved while editing.

### T27-5 · `WorldWindZone` is in the root namespace and registers with the loaded worlds
No static registry may hold mutable state (PK-04). The component lives in the root API next to `WorldManager`: on
enable it adds itself to each loaded world's `WindSystem` (through `IWindZoneSource`), on disable it removes itself, and a
world finds existing zones once when it is created. The zone's wind blows along the GameObject's forward axis; box zones
use its rotation; scale is ignored (size and radius are fields).

### T27-6 · Zones are a global vector array, uploaded only when changed
WI-02 suggests a structured buffer. The zones are 16 × 5 `float4` in `_LPW_WindZones` (`Shader.SetGlobalVectorArray`),
which every pass, the SRP Batcher and BatchRendererGroup draws read without binding a buffer per material. `Upload` sends
time and the global wind (three vectors) each frame and the array only when a zone changed (`ZoneUploads` counts it).
Above the zone limit (settings, default 16), the lowest-priority zones are dropped. Zones apply from low to high
priority: additive zones add their vector, turbulence and gust; override zones lerp toward theirs. Both use a smoothstep
falloff outside the volume.

### T27-7 · Evaluation at the pivot; the CPU sampler matches High quality
Shaders evaluate the zones and gust noise at the instance origin, so a plant moves as one and crossing a zone border is
smooth per plant. Displacement scales with the height above the pivot (an angle-like bend: Grass 0.35, Bush 0.12, Tree
0.04 per unit of wind), plus a slow sway and, at High quality within the detail distance, leaf and branch flutter. A bent
tip also sinks to keep the length roughly. `WindSystem.Sample` returns the wind vector with gusts and turbulence from the
same noise texels as the GPU (bilinear, repeat). It does not depend on the quality setting: gameplay wind stays the same
when graphics quality changes. Low and beyond the detail distance use the noise mean (pulse only), Off draws unmoved.

### T27-8 · Custom wind mode keeps the prefab's material
*Custom* means the type's own shader adds wind with the *LPW Wind* subgraph (Shaders/Include). The converter then keeps
the source material, if its shader has a `DOTS_INSTANCING_ON` variant; otherwise it warns and draws the type with
`LPWFoliageLit` without wind. The renderer uploads no inverse matrix (T-24), which Shader Graph's DOTS path reads for
normals and for the subgraph's object-space output (BACKLOG).

### T27-9 · Culling padding and settings changes
- Wind-animated groups get culling spheres 20 % larger, so swaying tips are not culled at the screen edge.
- Fix found on the way: every settings change (also wind-only) re-applied the foliage settings, which incremented
  `FoliageRenderSet.Version` and refreshed all loaded foliage. The version now changes only when a draw distance changed
  (or on `Build`).

### T27-10 · How the CPU gate is measured
Product owner, 2026-12-11: in a player build, wind on vs. off, main-thread CPU time; editor numbers only for reference.
`WindBenchmark` reuses the T-24 benchmark world with bushes and trees hidden (only grass with Wind Mode Grass is drawn)
and a still camera. `WindBenchmarkRecorder` switches the wind quality between High and Off every second, skips 20 frames
after each switch, and compares `FrameTiming.cpuMainThreadFrameTime` medians. Interleaving cancels thermal and
background drift.

## T-28

### T28-1 · Scatter by rules replaces the target's instances in the region
Product owner, 2026-12-12: running a scatter again *replaces*. `FoliagePainter.ScatterRegion` first removes the
instances of the target types inside the region (`FoliageVolumeSelectJob`), then places new ones; other types and
hand-painted instances of other types stay. The same rules give the same instances, so a rerun changes nothing.
Persistent rule assets (a scene component that remembers region, filters and seed) were not chosen; the window keeps
its last settings for the session.

### T28-2 · The region scatter shares the painting grid and runs in parallel blocks
The ticket asks for a Burst job over surface-band voxels with a hashed jitter per voxel. Instead the region scatter reuses
the painting candidate grid (T25-1): one jittered point per grid cell and axis, its seed fixed by the cell. Painting and
scatter therefore place the same plants at the same density, and a scatter is a deterministic function of the world
position, not of thread order. The region is split into 32 m XZ blocks (`FoliagePainter.ScatterBlockSize`); each block
spans the stored bricks of its column plus the implicit ground level, so sky and deep rock are not scanned. A block
owns the candidates whose coarse point lies in its half-open box, and writes them to its own `NativeStream` index; the
output is read back in block order. `FoliageLineSolver` holds the surface search both jobs use. Blocks outside the
world's tiles are skipped (implicit ground continues beyond them).

### T28-3 · Rules combine with each type's own filters
`FoliageScatterRules` (seed, density scale, slope, altitude, material mask, clumping, clump size) intersect with the
type's filters: a rule can narrow a type's range but not widen it. The rules seed is mixed into the grid salt
(world seed, type GUID, rules seed), so another seed gives another layout of the same density. For a Foliage Set, each
type scatters at its density × its share of the set (FO-03).

### T28-4 · Clumping is a noise weight on the thinning hash
Each candidate is kept when its seed hash is below `1 − clumping × (1 − smoothstep(0.4, 0.6, n))`, with `n` 3D Perlin
noise at the candidate over the clump size. Full clumping leaves bare ground where the noise is low and the full
density where it is high (about half the mean density). The same hash thins brush strength, so scatter and paint layouts
nest.

### T28-5 · Exclusion volumes: box or polygon prism, cleared on demand
Product owner, 2026-12-12: `FoliageExclusion` (box, rotated with its transform, or a polygon in local XZ with a height
range) blocks painting and scatter at all times. Instances already inside are removed only by *Clear Foliage Inside*
(inspector button, one undo step). Spline shapes for roads are left to the road and zone tickets. The test uses the final
position with a 2 cm margin in X and Z (`ContainsAnyNear`), so quantising a stored position never moves an instance
inside. Volumes are collected from the open scenes at stroke or scatter start (no static registry).

### T28-6 · Ground colour: index in the instance tint, settings on the material
FO-35 and the ticket: the base of grass and small plants blends toward the palette colour of the ground material
(`FoliageInstance.GroundMaterial`, T-23). The renderer's per-instance `_LPWInstanceTint` has an unused alpha; it now
carries the ground index, so no new per-instance data is uploaded. Strength (`FoliageType.GroundBlend`, 0 = off) and
fade height (`GroundBlendHeight`, share of the variant's LOD0 height) are material properties, cached per source
material, wind and ground setting (`FoliageMaterialGround`), like wind (T27-2). The vertex shader reads the palette's
top colour (row 2 of `_LPW_PaletteParams`) times the mean of its albedo slice (smallest mip), so textured entries blend
toward their average colour. New grass types get `GroundBlend = 0.6`. Per-voxel terrain tint (T-14) is not included.

### T28-7 · Repainting re-tints through the T-26 stroke hook
Painting terrain materials already ends with `FieldUndoStack.StrokeRecorded`, and `FoliageConformService` refreshes the
ground material of every instance in the stroke's bounds (T-26, product owner 2026-12-11). Changed tiles re-upload, and
the new index changes the tint. No new hook was needed.

### T28-9 · Transparent foliage materials are converted to alpha clip (T-24 fix)
`LPWFoliageLit` is opaque. A source material with URP Surface Type Transparent (or a queue above 2500) was converted
without clipping, so the pack's grass cards drew their transparent texels as a dark square (visible in the T-24 and
T-28 captures). It is now converted with `_ALPHATEST_ON` and a cutoff of 0.5; alpha-tested sources keep their cutoff.
Sorted transparency is not supported for foliage (BRG, thousands of instances).

### T28-10 · Alpha clip is a `multi_compile`, not a `shader_feature` (T28-9 fix)
`_ALPHATEST_ON` was a `shader_feature` in `LPWFoliageLit`. It is enabled only on materials converted at runtime, which a
build cannot see, so players had no clip variant and drew grass cards with a black background (the editor compiles
missing variants on demand). It is now `multi_compile_local_fragment` in all four passes: twice the fragment variants
of this shader in a build, no runtime cost.

### T28-8 · Tree colliders move to T-29
Product owner, 2026-12-12: foliage colliders (FO-12, scheduled in T-46) are built in T-29 together with the pooled
collider proxies for placed objects. A note in the T-27 handoff named FO-35 for them by mistake.

## T-29

### T29-1 · Prototypes are found by content, not by prefab
Objects whose meshes, materials, child transforms, LODs, colliders and render settings match share one
`ObjectPrototype`, whether they are prefab instances, unpacked copies or plain GameObjects. Prefab overrides are
therefore honoured without generated prefabs. The content hash rounds transform values to 1e-4 (rotated copies differ
by float round-off, and −0 must equal 0) and identifies assets by GUID, file ID and import hash, so a reimported mesh
rebakes its chunks. 200 copies of one rock give one prototype and one draw group.

### T29-2 · A bake-generated registry asset holds prototypes and records (D-4)
`Objects.WorldObjectRegistry` (`<data folder>/Objects.asset`, referenced from `WorldAsset.ObjectRegistry`) stores the
prototypes with direct mesh and material references (resident, as D-4 says for the default provider), the records and
the merged materials. Builds include it through the world asset. `ObjectRegistryStore.Update` collects the objects
from the loaded scenes that hold the world before every bake; the asset is rewritten only when its hash changes and
created only once the world has objects. Without an open World Scene (command-line bake) the last registry is baked
again. The Play Mode fingerprint (T22) includes the scene's object hash, so moving an object rebakes before Play.
T-30 adds the prefab registry and the provider interface for GameObject-mode objects.

### T29-3 · The Auto heuristic
PO-05: objects made only of Transform, MeshFilter, MeshRenderer, LODGroup, Box/Sphere/Capsule/Mesh colliders and World
Object are batchable; anything else (scripts, rigidbodies, lights, missing scripts) is GameObject. A batchable Auto
object is Instanced when its prototype is used at least 4 times (`ObjectCollector.InstancedThreshold`), has a LODGroup
or a cull distance, or cannot be merged; otherwise Merged. GameObject records are baked (prefab, transform, layer,
tag) but streamed only from T-30: until then their authoring objects stay active in Play Mode and in builds.

### T29-4 · Merged meshes: per chunk and material, only what merging can honour
The Merged objects of a chunk are combined in a Burst job into one mesh per material, layer and shadow setting
(position, normal, colour, UV0; 32-bit indices; mirrored objects flip their winding). A merged mesh cannot cull single
objects by distance, switch LODs per object, or belong to two chunks, so objects with a LODGroup, a cull distance or
bounds over several chunks are drawn Instanced instead, even when Merged is requested (PO-07, CH-05). Merged meshes
use the original materials through pooled standard renderers; tangents and UV1+ are dropped (BACKLOG).

### T29-5 · Instanced objects use the foliage instancing path
Each prototype is one `InstanceBatchRenderer` group with its LOD chain (a separate renderer from foliage). Materials
are converted to `LPWFoliageLit` without wind or ground colour by `Streaming.Instancing.InstanceAssetCache`, which now
also holds the surface copy and child-transform mesh baking that `FoliageRenderSet` used (no behaviour change for
foliage). A LODGroup's last cull-off height becomes a draw distance at a 60° field of view; prototypes without a cull
distance draw up to 1000 m. Vertex colours and custom DOTS shaders are not carried over (BACKLOG).

### T29-6 · Objects spanning chunks: listed in each chunk, reference counted by GUID
The bake lists an object in every chunk its XZ bounds overlap (a bounds ending exactly on an edge stays in one) and
flags it shared. The visual layer draws shared objects from `ObjectInstanceTable` (one allocation, keyed by the GUID's
64-bit key, a reference per active chunk, rewritten only when the set changes); the collision layer counts references
the same way and keeps one set of proxies. Unshared instances stay in their chunk's own allocation.

### T29-7 · Radii: objects with the terrain view, colliders with terrain collision
Objects load within `LayerRadii.TerrainVisual` and are cut by each prototype's draw distance; collider proxies load
within `LayerRadii.TerrainCollision`. A separate objects radius was not added: existing settings assets would read it
as 0 and show no objects (BACKLOG).

### T29-8 · Collider proxies are a shared pool in Streaming
`Streaming.Colliders.ColliderTemplate` (Box, Sphere, Capsule, Mesh, relative to the root; shear is dropped) and
`ColliderProxyPool` (one GameObject per collider, a free stack per kind) are shared by `ObjectCollisionLayer` and
`FoliageCollisionLayer`, because content modules do not reference each other. Both apply templates over the frame
budget. Mesh colliders cook when assigned; in players their meshes need Read/Write or prebaked collision (BACKLOG).
Foliage (product owner, 2026-12-12): a type with *Collision* Capsule or Box uses the prefab's own capsule or box
collider, otherwise a trunk capsule (radius 8 % of the crown width, 0.1 to 1 m) or a box around the bounds; Mesh uses
the prefab's colliders. Types with Grass wind never collide.

### T29-9 · Adoption in saved World Scenes, undoable
Product owner, 2026-12-12: anything dropped anywhere is adopted and moved under `World/Objects`. On
`hierarchyChanged`, scenes with a path and a World Authoring adopt root objects that have a renderer and no camera,
light, reflection probe or Low Poly Worldbuilder component (managers, zones, exclusions), are not hidden and not
EditorOnly. Children dropped straight under `Objects` get the component in place. Duplicated objects (same GUID) get a
new GUID in hierarchy order, so the original keeps its own. Untitled scenes (tests, previews) are left alone.

### T29-10 · Play Mode and builds
When a world streams in Play Mode, the authoring copies of its Merged and Instanced objects are deactivated after the
bootstraps are added (Play Mode reverts it), so nothing draws twice. Built scenes lose them (`WorldBuildProcessor`).
Objects are matched by GUID against the registry's records.

### T29-11 · Archive layer and statistics
Objects use archive layer 3 (`BakeLayers.Objects`); `ObjectBlob` v1 holds instances (80 bytes, every mode so collision
covers merged objects), merged sections, vertices and indices, LZ4-compressed. `BakeStatistics.ObjectInstances` counts
records per chunk they overlap.

## T-30

### T30-0 · Product owner answers (2026-12-12)
1. **Overrides (PO-09 Should): generated variants.** Root position, rotation, scale, name, active state, layer and tag
   are per-object record data and never create variants. Real content overrides (materials, child transforms, component
   values, added or removed components) produce one generated prefab variant under `_WorldData` per distinct override
   set, shared by every copy with the same changes.
2. **Prefab registry: a separate asset.** A bake-generated `WorldPrefabRegistry` (`<data folder>/Prefabs.asset`), read
   only through `IWorldAssetProvider` (default `RegistryAssetProvider`), so an Addressables provider can replace it.
   The T-29 object registry keeps prefab indices instead of direct prefab references.
3. **Element adoption: add and move under Objects.** Lights, particle systems, VFX, audio sources and reverb zones,
   volumes, probes and decals dropped into a World Scene get `WorldElement` (and `WorldObject`) and move under
   `World/Objects` with a notice, like T-29 objects. Global volumes get the Always rule. The main camera, the directional
   sun and managers stay where they are.
4. **Light budget defaults: 32 realtime lights, 4 shadow-casting**, runtime settings in the World Settings (per
   quality preset); priority first, then distance.

### T30-1 · Shared asset pieces live in Streaming
`IWorldAssetProvider`, `RegistryAssetProvider`, `WorldPrefabRegistry`, `GlobalPlacement`, `ElementLoadRule` and
`PrefabInstancePool` are in `Runtime/Streaming/Assets`: Objects (GameObject layer) and Elements (element layer, light
budget) both use them and must not reference each other (T00-2). `WorldInstance` owns the provider and the pool.

### T30-2 · The object registry keeps prefab indices
`ObjectRecord.Prefab` (a direct reference) became `PrefabIndex` into the prefab registry, plus `TagIndex`, `Active`,
`LoadRule` and `LoadDistance`. The chunk blob is v2 (96-byte instances with prefab, tag, layer and an Inactive flag);
`ObjectChunkBaker.Revision` 2 rebakes old caches.

### T30-3 · Load rules: With chunk in chunk blobs, the rest as global placements
With chunk objects go into the chunk blobs and stream with `ObjectGameObjectLayer` (terrain visual radius, GUID reference
counts for objects spanning chunks, CH-05/WE-03). By distance and Always placements go to `WorldPrefabRegistry.Globals`
and are handled by `ElementLayer`, which checks each placement's bounds against every interest source each tick and
unloads 10 m past the load distance (hysteresis). The list is linear; a spatial index is BACKLOG if worlds get thousands.

### T30-4 · Override detection and generated prefabs
Root position, rotation, scale (and the Euler hint), name, active state, layer, tag, static flags and sibling order are
record data. Everything else is a content override: property modifications (with their object references), added
components (JSON; `WorldObject` ignored), removed components, added and removed GameObjects. The sorted text, hashed
with the source prefab's GUID, names the variant `<data>/Prefabs/v_<name>_<hash8>.prefab`, saved with
`PrefabUtility.SaveAsPrefabAsset` on the instance root (Unity makes it a variant). One-off objects become
`o_<name>_<hash8>.prefab`, hashed from the JSON of every component below the root, so identical one-offs share a prefab.
File names carry the hash, so an existing file is reused and files no longer used are deleted on the next bake.
Consequence: a `WorldElement` added to a prefab instance (adoption does this) is an override, so an element prefab gets
one variant per distinct element settings. Put `WorldElement` on the prefab asset to avoid the variant.

### T30-5 · Scene hash covers prefab identity
`ObjectRegistryStore.SceneHash` (the Play Mode fingerprint) is now the object hash plus the prefab registry hash (keys,
tags, global placements), computed in a dry run that generates nothing.

### T30-6 · Inactive objects
An inactive root World Object is kept as an inactive GameObject-mode object (it may be activated by game code); objects
below an inactive parent are skipped as before.

### T30-7 · Pool and events
`PrefabInstancePool` instantiates inactive instances once, then reuses them (transform, layer, tag and active state set
on acquire). Its `Activated` and `Releasing` events let `ElementLayer` track lights and particle systems of every
streamed instance, whether placed by chunk or globally. Lookups use preallocated lists: 0 bytes GC after warm-up.

### T30-8 · Light budget
`LightBudget` ranks non-directional element lights by `WorldElement.Priority` (higher first), then distance to the camera
(`Camera.main`, else the first interest source), enables the first `MaxRealtimeLights` and lets the first
`MaxShadowLights` keep their authored shadow mode; the rest render without shadows or are disabled. Lights are restored
when their instance returns to the pool. Defaults 32 and 4 (T30-0), in `WorldSettingsValues.Elements`. Baked lights are
not supported (WE-05).

### T30-9 · Particle culling and prewarm
Particle systems of an element pause beyond `WorldElement.EffectDistance` (default 120 m, 0 never) and resume when the
camera comes back; with `Prewarm`, looping systems simulate one duration on load. VFX Graph components are adopted as
elements and stream, but culling them is left to VFX Graph's own bounds culling (no package reference).

### T30-10 · Element types by name
Adoption recognises Volume, DecalProjector and VisualEffect by type name, so the Editor assembly needs no reference to
the Core RP, URP or VFX packages. Global volumes get Always, looping audio sources By distance at their max distance.
Cameras and directional lights are never adopted.

## T-31

### T31-0 · Product owner answers (2026-12-13)
1. **Palette: Object Set assets.** A new Object Set asset (prefabs, weights, transform variation), made with
   *Create > Low Poly Worldbuilder > Object Set*, like the T-28 Foliage Set. The palette overlay lists sets and single
   prefabs; a prefab dragged onto the palette is added to the current set.
2. **Grounded check after each stroke.** When a sculpt stroke or fill ends, grounded objects in the edited area are
   checked; floating or buried ones raise a Scene view notice and are listed in a *Grounding* window with Snap to ground
   per object and for all. Nothing moves on its own.
3. **Clear under object: a persistent toggle.** *Clear foliage under* on World Object (on for objects placed with the
   tool): the footprint is an exclusion volume; existing foliage under it is removed when placed or moved (undoable),
   and later painting and scatter skip it.

### T31-1 · Placement core is a static, testable class
`Editor.Objects.ObjectPlacement` holds surface search, snapping, placing, brush scatter, Snap to ground and clearing;
`ObjectPlacementTool` (a `WorldTool`, so brush size and strokes work like every other tool) and the tests call it. Session
settings are a `ScriptableSingleton` in the preferences folder (`ObjectPlacementSettings`), like the brush session.

### T31-2 · Surface search
The terrain is hit with `FieldRaycaster`; other placed objects with `Physics.RaycastAll` against colliders of World
Objects only (the ghost has none). Brush scatter rays start 500 m above the field's top. Grid snap re-searches the ground
below the grid point; vertex snap moves to the nearest vertex of the placed object under the mouse (readable meshes).

### T31-3 · Ghost preview without a GameObject
The ghost is drawn with `Graphics.RenderMesh` from the next prefab's meshes and materials at the transform the next click
will use (same seed), so it cannot be hit by raycasts, saved, or picked.

### T31-4 · Grounded check compares ground heights, not object heights
`WorldObject` stores the terrain height under it and the XZ position it was measured at (placement, Snap to ground,
moves, Ignore). After a stroke (`FieldUndoStack.StrokeRecorded`) `GroundingService` re-measures grounded objects in the
stroke bounds; a change beyond 5 cm lists the object (floating if the ground went down). Fix moves it by the change, so a
deliberate sink depth is kept; Snap to ground puts the pivot on the ground. Objects whose reference was taken at another
XZ are re-baselined, not reported. Grounded is set only when the tool places on the terrain (not on other objects).
Moves are followed through `Undo.postprocessModifications`, processed when the drag ends, and never during undo/redo.

### T31-5 · Footprint = mesh bounds box
Clear foliage under uses the box of the object's meshes in its local space (colliders if it has no meshes), extended 1 m
up and down, added to the exclusion buffer next to `FoliageExclusion` components. Clearing joins the placement's (or
move's) undo group.


## T-32

### T32-0 · Product owner answers (2026-12-13)
1. **Freeze: generic freeze plus callbacks.** Rigidbodies become kinematic with saved velocities; renderers, colliders,
   animators and the object's MonoBehaviours (except LPW components) are disabled and restored exactly on resume.
   Scripts implementing `IWorldFreezable` get `OnWorldFreeze` / `OnWorldResume` callbacks to pause and resume their own
   processes (for example an enemy's pathfinding), and can opt out of the generic part.

### T32-1 · Components find the world without static state
`WorldDynamic` and `WorldInterest` find the world's `DynamicsSystem` through a hidden `DynamicsHub` component on the
world's runtime root (`FindAnyObjectByType` once on enable); the system also registers components enabled before the
world loaded (`RegisterExisting`). This keeps the "no static mutable state" rule.

### T32-2 · Streamer pins (additive contract)
`ChunkStreamer.Pin(chunk, layerMask) → PinHandle` and `Unpin(handle)`: per-layer reference counts; pinned chunks are
wanted at priority 0 in the scan and never pass the unload check. Masks are built by `WorldInstance`: Collision =
terrain, object and foliage collision and the spawn layer; Full = every layer.

### T32-3 · Keep Chunk Loaded pins every chunk within 8 m
Pinning only the membership chunk left a gap when a platform crossed a border (the next chunk started loading on
arrival). The system pins every chunk within `DynamicProfile.PinMargin` (8 m) of the object, at most four, pinning the
new set before dropping the old one.

### T32-4 · "Chunk would unload" = not Active in the terrain collision layer
Freeze, Despawn and Custom react to the state of the object's membership chunk in the terrain collision layer (terrain
visual if the world has no collision layer): an object beyond the collision radius has no ground and must not simulate.
Spawned objects ignore it until their chunk has been loaded once (collision can follow the spawn layer by a frame).

### T32-5 · Spawn records in the prefab registry, spawn layer without I/O
Spawned objects are baked into `WorldPrefabRegistry.Spawns` (prefab via the T-30 `PrefabResolver`, so overrides become
variants) instead of chunk blobs: records are few and small. `DynamicSpawnLayer` loads within the terrain collision
radius, so a spawned object always has ground. Its authoring copy is hidden in Play Mode and stripped from builds.

### T32-6 · Teleport detection and an explicit teleport
The tracker flags a move longer than `TeleportDistance` (20 m) between two updates as a teleport and the guard holds
the object; detection runs in the world's Update, so one physics step can pass first. `Dynamics.Teleport(...)` moves
and holds at once and is the recommended way.

### T32-7 · State as text
`IWorldPersistent.CaptureState` returns a string (JSON or anything); states are kept per GUID in the system
(`GetState`). Snapshots for save games follow with T-33 (RT-60).

### T32-8 · Tracked Despawn deactivates
A Tracked object with Despawn is deactivated (it stays registered) and, with Respawn at home, reactivated at its
registration position when its home chunk loads again. Spawned objects go back to the pool (`IWorldObjectPool`, default
the world's prefab pool).

### T33-0 · Product owner answers (2026-12-13)
1. **Merged objects: cut from the mesh.** The object bake stores each object's index range per merged section
   (`ObjectMergeRange`, object blob v3); disabling a Merged object collapses its triangles in place (the index range
   points at vertex 0, zero-area triangles) and disables its colliders. The blob revision bump re-bakes every object
   chunk automatically.
2. **World loaded/unloaded: static events on `WorldManager`** (`OnWorldLoading`, `OnWorldLoaded`, `OnWorldUnloaded`),
   a second documented exception to the no-static-state rule (`ArchitectureRules.AllowedStaticState`; cleared on Enter
   Play Mode with domain reload off). Every other event is on `world.Events`.
3. **Foliage IDs: re-match by position.** A removal stores chunk, blob index, type and world position. If the instance
   at the index still has that type and position (within 5 cm), it is removed; otherwise the nearest instance of the
   same type within 0.5 m; otherwise the removal is dropped for that load (kept in the state, so a later re-bake that
   restores the instance finds it again).

### T33-1 · Object index from the resident registries, not a new archive section
The ticket suggests an always-resident index section. The world's `WorldObjectRegistry` (placed objects: GUID,
transform, bounds, mode) and `WorldPrefabRegistry.Spawns` (spawn records) are already resident ScriptableObjects, so
`WorldObjects` builds its index from them at load: GUID map plus chunk buckets (`ObjectChunkBaker.ChunkRange` of the
bounds), stamp de-duplication for objects spanning chunks. No archive format change, no second source of truth.

### T33-2 · Coarse lookup layout
`BakeLayers.Coarse` (4), one blob per terrain chunk: (cells+1)² corner heights (NaN where a column has no surface)
plus cells² dominant materials (255 = none), 16 cells of 4 m per 64 m chunk; LZ4 like every blob. The heights are found
by sphere tracing the field from the chunk's top brick down to the first crossing, so they are the top surface (caves
and overhangs below it are ignored). `CoarseTerrainMap` loads every coarse blob into one flat array when the world
loads (on the background thread in `LoadAsync`); about 1.4 KiB per chunk. `GetApproximateHeight` interpolates
bilinearly over the cell, skipping NaN corners. Test world: worst error 0.005 m over 2,000 samples (1 m voxels).
Bake statistics count (layer, chunk) slots, so totals now include one coarse slot per chunk.

### T33-3 · Hiding in place, rebuilding only on restore
Disabling is instant and allocation-free: instanced objects and foliage get culling group −1 (CPU cull data only, the
instance stays uploaded; `InstanceCullData.Reserved` became `Id`, holding the original group or the blob index), Merged
objects collapse their index range, colliders get `Collider.enabled = false` (the proxy stays, so re-enabling is free).
Re-enabling an instanced object restores its group; a Merged object re-reads its chunk blob in the background and
re-uploads the indices (`ObjectLayer.PendingPatches`); a foliage instance reloads only its chunk in the background
(the decode skips the remaining removals).

### T33-4 · Deltas keyed by GUID for objects, per chunk for foliage
Objects can span chunks (T29), so their overrides are keyed by GUID (`ObjectOverrides`, entries only where the state
differs from the bake). Foliage instances belong to one chunk; removals are stored per chunk and applied in the
decode jobs of `FoliageLayer` and `FoliageCollisionLayer`. Removed foliage colliders are kept but disabled.

### T33-5 · Snapshot format
`WorldStateSnapshot` is a plain `[Serializable]` class: JSON through `JsonUtility`, binary through `BinaryWriter`
("LPWS" magic, version 1). Objects by GUID with their enabled state, foliage removals by chunk, index, type name and
position, dynamic objects' `IWorldPersistent` states by GUID. Restoring a snapshot from another bake ignores unknown
GUIDs. `WorldLoadOptions.State` restores before the first chunk streams in, so restored-away objects never appear.

### T33-6 · Event order
Load: `WorldManager.OnWorldLoading` (the world exists, nothing streamed: subscribe to `world.Events` here), then
`Events.OnChunkLoaded` per terrain chunk and `Events.OnAreaReady` per watch, then `WorldManager.OnWorldLoaded` when
`LoadAsync` completes. Unload: `Events.OnUnloading` (all still loaded), `Events.OnChunkUnloaded` for every loaded
chunk, `WorldManager.OnWorldUnloaded` last. Chunk events come from a new additive streamer event
`ChunkStreamer.ChunkActiveChanged` (every layer, forwarded as `Events.OnLayerChunkChanged`). `OnWorldLoading` was added
to the two events agreed in T33-0: without it the first chunk events would be missed. Zone events come with the zone
tickets.

### T33-7 · `QueryFoliage` answers from loaded foliage only
Foliage has no resident index (millions of instances); queries scan the loaded chunks' CPU cull data. Documented on
`WorldFoliage`. Removing an instance in an unloaded chunk needs its `FoliageInstanceId` from an earlier query or
collider hit; the removal is then stored unverified (type unknown) and applied by index when the chunk loads.

### T33-8 · Terrain raycasts: physics first, coarse where collision is not loaded
`world.Terrain.TryRaycast` casts against the physics scene; if that misses, it marches the coarse heights and accepts a
hit only where terrain collision is not loaded (`IsPrecise = false`), so loaded areas never report coarse hits through
real holes such as cave entrances.


## T-34

### T34-0 · Product owner answers (2026-12-13)
1. **Numeric blending: priority stack plus feather.** Covering zones sort by priority (a child beats its parent at equal
   priority); a numeric property starts at the schema default and blends towards each zone from the lowest priority to
   the highest by that zone's weight. Categorical properties take the highest-priority covering zone's value.
2. **Storage: a world data file.** All zones live in `zones.lpwz` in the world's data folder, edited only with the Zone
   tool and zone window. No scene objects.
3. **Editor scope: full** (tool, overlay and labels, list window with filter, isolate and multi-select, schema-driven
   UI Toolkit inspector).

### T34-1 · Zone weight and containment
Shapes report a **signed distance** (negative inside; exact for spheres and boxes, a close bound for polygons with a Y
range and for hulls). A point is inside a zone when the distance is at most 0. The zone's **weight** is
`saturate(-distance / feather)`: 0 on the border and 1 one feather inside (1 everywhere without a feather). The feather
band lies **inside** the border, so zones never reach beyond their drawn outline, and it applies to the Y range as well
(a polygon with a thin Y range feathers vertically). A zone with several shapes uses the smallest distance (union).
Monotonic and continuous across the border by construction (tested to 0.25 m steps).

### T34-2 · Inheritance
A zone's value for a property is its own, else its parent's (up the chain), else none; a zone with no value at all
leaves the property alone (it neither pulls the number towards the default nor wins a categorical lookup). Nesting is
by `ParentId` and does not imply geometric containment. `ZoneEditing.SetParent` refuses loops.

### T34-3 · Query index
`ZoneIndex` is a snapshot built from a copy of a `ZoneSet`: a 64 m grid (`Dictionary<long, ShapeRef[]>`) of shapes, each
registered in every cell its bounds touch (plus 16 m for `GetZonesNear`). A query takes one cell, rejects shapes by
bounding box, computes distances, and keeps the covering zones in a stack buffer of 32 (insertion-sorted); extra
overlap beyond 32 drops the lowest priorities. `GetProperty<T>` reinterprets the typed result with
`UnsafeUtility.As` (no boxing). Measured in the editor (Mono, no Burst) with 200 random zones of 12-corner polygons:
about 3.5 µs per `GetFloat` or `GetString`/`GetZoneAt`, zero GC collections over 400,000 queries (gate 5 µs).
`ZoneIndex` is the public API (`world.Zones`), not a wrapper: `GetZoneAt`, `GetZonesAt`, `GetZoneStackAt` (zone, distance,
weight), `GetZonesNear` (margin, for hysteresis), `GetProperty<T>`, `GetFloat/Int/Bool/String/Color/EnumIndex`,
`GetZoneById`, `GetZoneByName`, `SignedDistance`, `GetWeight`.

### T34-4 · Data and archive
- `ZoneSet` (zones plus a **snapshot of the schema**) serialises to a small versioned binary (`LPWZ`), values sorted by
  key, so the bytes are stable (write, read, write is identical) and the content hash is meaningful. Values are stored by
  property **key**, so adding, removing or reordering schema properties keeps every value (a value whose property is
  gone stays in the file, unused).
- The archive holds the set as **one entry** under the new `BakeLayers.Zones` (5) at chunk (0, 0), LZ4-compressed, written
  by `ZoneBakeStep` only when the world has zones. It is unrelated to terrain chunks (always resident, read when the world
  loads in `WorldInstance.CreateQueries`, `world.Zones`; an archive without zones gives an empty index). The runtime needs
  no schema asset (the snapshot travels with the zones). The bake hash is the set's content hash, so an unchanged set
  rebakes nothing. `SourceFingerprint` already covers `zones.lpwz` (every file of the data folder).
- `WorldAsset.ZoneSchema` references the schema; the authoring context syncs the snapshot at load. A damaged
  `zones.lpwz` is logged and replaced by an empty set (the file stays until the next save).
- Custom property types: `IZonePropertyType` (id, blendable, blend) registered in an instance `ZoneTypeRegistry` passed
  to `new ZoneIndex(set, types)` or `WorldLoadOptions.ZoneTypes` (no static registry, PK-04). Without a registered type
  the value is categorical. The window edits a custom value as a number.

### T34-5 · Editor
- **Undo:** zones are small, so `ZoneUndoStack` keeps the serialised set before and after each step (100 steps) and
  records a `WorldUndoProxy` revision with Unity's undo (the proxy pattern of section 3.7). Edits with the same merge key
  within a second, with nothing undone in between, share one step (handle drags, typing).
- **Tool:** `ZoneTool` has Edit mode (click selects the zone under the cursor with a pick through the zone index;
  vertex, insert ("+"), delete, Y-range, box centre, size and yaw, sphere radius and hull point handles) and Draw mode
  (click points on the terrain, Enter creates a zone, Shift+Enter adds a shape to the selected zone). Polygon points are
  2D; the Y range defaults to the clicked heights widened by 50 m below and 200 m above (settings in the overlay).
- **Overlay:** `ZoneOverlayDrawer` draws a translucent 6 m fence along each polygon border draped on the terrain (heights
  sampled every 8 m, cached per zone version), wire volumes for boxes, spheres and hulls, and name labels; it is a layer
  toggle ("Zones") in the View overlay. A top-face fill was left out: a polygon over hills has no single height.
- **Window:** `ZoneWindow` (Window > Low Poly Worldbuilder > Zones): filter (name, tag, text values), tree-ordered
  multi-select list, isolate, overlay and label toggles, duplicate, delete, frame, and a schema-driven inspector. Each
  property row has a "set" toggle: off means inherited. Several selected zones are edited together.

## T-35

### T35-1 · Components live in the root API (deviation from the ticket's `Zones.` namespace)
`ZoneTracker`, `ZoneVolumeBlender` and `ZoneAmbience` find the world through `WorldManager.Instances`, which the dependency
table (T00-2) does not allow the Zones module to reference. They are in `Runtime/Api` (root namespace), like
`WorldWindZone`. Their logic lives in Zones and is testable without Unity objects: `ZoneMembership` (enter, exit,
change with hysteresis), `AmbienceMixer` (fades) and `ZoneIndex.GetStackWeights` (volume weights). Each component also
takes an explicit index (`UseIndex`) for tests and custom setups; by default it follows the first loaded world and
resets when that world changes.

### T35-2 · Tracker rules
A zone is entered when the target is at least `Hysteresis` metres inside its border (signed distance ≤ −h) and left when it
is more than `Hysteresis` metres outside (> +h); default 1 m, 0 turns the band off. Check interval default 0.1 s. Per
update: exits, then entries (highest priority first), then one `OnZoneChanged(previous, current)` when the highest-priority
zone changed. A target placed deep inside a zone reports its entries on the first check. C# events carry the zone; the
UnityEvents (wired in the inspector) carry zone names (`string`, and `string, string` for changed). Hysteresis comes from
`ZoneIndex.GetZonesNear(position, margin)`, whose cell grid reaches 16 m beyond each shape (`ZoneIndex.MaxMargin`).
Zone events are per tracker, not on `world.Events` (the T33-6 note about zone events on `WorldEvents` was left for when a
need appears; BACKLOG).

### T35-3 · Volume blender
Each entry names a zone and a `Volume`; the weight is the zone's share in the **priority stack**
(`ZoneIndex.GetStackWeights`: the highest-priority covering zone takes its feather weight, the next takes its weight of what
is left, and so on), times the entry's *Max Weight*. Shares never sum above 1; a child zone replaces its parent's look; the
feather gives a continuous ramp (tested: no step above the feather's slope). `FadeSeconds` (default 0.3 s) additionally
smooths teleports and hard borders; 0 follows the zones exactly. An entry's optional `VolumeProfile` is assigned to its
Volume at Start ("profiles"). The blender follows a transform or the main camera.

### T35-4 · Ambience
The text of a zone property (default "Ambient Audio") selects a sound by key (case-insensitive) from the component's list
(clip, volume). The highest-priority covering zone decides (categorical rule). The wanted sound rises and every other falls by
`dt / FadeSeconds` per frame, so a crossfade sums to exactly 1 and no step exceeds `dt / fade` (tested at 60 Hz: 120 steps,
largest step 1/120). Silent sounds are stopped. Reverb zones driven by zones (the rest of WE-07) are not built (BACKLOG).

### T35-5 · Scatter by rules and the map accessor
- *Scatter by Rules* has a **Zone** region: each shape of the zone is scattered in turn as one undo step. Polygons and boxes
  (with their yaw) are exact; spheres and hulls scatter over their bounding box (documented on
  `FoliageScatterCommands.RegionsOf`), because the scatter regions are polygon or box volumes. Overlapping shapes of one
  zone replace each other's instances with the same seed, so the result stays deterministic.
- `ZoneIndex.MapEntries` (the accessor for the map overlay, T-37): one entry per shape with the zone, label, colour, closed
  outline in world (x, z), label position and priority, sorted low to high priority (draw order). A box is its rotated
  rectangle, a sphere a 24-gon, a hull its horizontal bounding rectangle.

## T-36

### T36-1 · Capture by Burst ray casts, not by camera (deviation from the ticket's Architecture note)
The ticket meshes the field and renders it with an orthographic camera and a replacement shader (`LPWMapStyle`). Instead every
map pixel is one `FieldRaycast.Cast` straight down from above the terrain, in a parallel Burst job per tile. Reasons: pixel
positions are exact (no camera or projection error, pillars land within a fraction of a pixel), it needs no GPU and no
temporary meshes, it honours the world's tile extent exactly like the picking does, it runs in batch tests, and every pixel
depends only on its own world position, so tiles stitch exactly (tested: 48 px tiles and one 256 px tile give identical
pixels). A 4 × 4 km world at 1 px/m (16 M rays, 16 tiles) takes 4.6 s, 8.2 s with PNG export and import
(`Docs/Benchmarks/T-36_MapCapture.md`). The styles are Burst shading jobs over the hit data (height, normal, palette
material), not a shader: *Shaded* (three-colour height tint, range from a 256 × 256 pre-scan, with hillshade from a
configurable light), *Material colours* (palette tint of the surface voxel, light hillshade), *Flat* (one colour).
**Custom** keeps the ticket's custom-material option: the tile's colours and a data texture (RGB normal, A height 0 to 1) are
blitted through the user's material (`_LPW_Color`, `_LPW_Data`, `_LPW_HeightRange`). Contour lines are drawn per pixel from
the height and slope (about one pixel wide, seamless across tiles).

### T36-2 · Map layout
`Maps.MapAsset` covers a world rectangle from `WorldMin` by `WorldSize`; pixel (0, 0) is its south-west corner, x grows east, y
grows north (+z), so a tile's bottom row is its south edge. Tiles are `TilePixels` squared (16 to 4096), row by row from the
south (index = y × TilesX + x); the last row and column hold transparent padding. Pixels without terrain are transparent.
`WorldToMap` gives normalised 0 to 1 coordinates, `WorldToPixel` pixels with centres at half integers. Tiles are PNG assets
(sRGB, clamped, bilinear, mips, compressed), one set per style layer, named `<Name>_<Style>_<x>_<y>.png`, next to the
`MapAsset`. Recapturing under the same name keeps the asset (references stay valid). The zone overlay and marker types are
fields on the asset for T-37 (`ShowZoneOverlay`, `MarkerTypes`). Height-sliced captures for caves (MM-01 Could) are not done.

## T-37

### T37-1 · Maps may read Zones (resolves O-4; product owner 2026-12-13)
The zone overlay and area labels need `ZoneIndex.MapEntries`, so the dependency table now reads *Maps → Core, Data, Zones*
(both are leaf modules; `ArchitectureRules` updated). `Runtime.asmdef` also references `Unity.ugui` for the uGUI control
(no new asmdef; product owner 2026-12-13).

### T37-2 · Authored markers: `MapMarker` components, `markers.lpwm`, one archive section
Markers authored in the World Scene are `MapMarker` components (type, text, discovered flag; position and heading come from the
transform). Saving the world (`AuthoringContext.Save`) collects them into **`markers.lpwm`** (a derived snapshot, kept in the
world data like `zones.lpwz`, so a bake from storage without the scene still sees them); a bake from the open world collects
them straight from the scene. The bake writes them as one always-resident LZ4 section (`BakeLayers.Markers` = 6, chunk
(0, 0)), `MarkerBakeStep`, loaded in `WorldInstance.CreateQueries` into `world.Map`. Types are stored by **name** and resolved
against `MapAsset.MarkerTypes` at load (a marker whose type is not listed there is skipped). The scene components stay the
source of truth; a Map editor window and a stand-alone marker list were not built (BACKLOG).

### T37-3 · Runtime `world.Map` (`Maps.WorldMap`)
`AddMarker(type, position | transform, text)` returns a `MarkerHandle` (slot and generation: a removed marker's handle stays
invalid when its slot is reused), `Remove`, `Move`, `Follow`, `SetVisible`, `SetDiscovered`, `SetText`, `TryGetPosition`,
`WorldToMap` and `MapToWorld` (normalised 0 to 1, south-west origin, from the `MapAsset`), `GetMarkersInRect(worldRect,
list)` (adds to a caller-owned list, skips hidden and undiscovered unless asked) and `MarkerAdded`, `MarkerRemoved`,
`MarkerChanged`. All markers live in one `MapMarkerRecord[]`; UI controls read it through `GetRecord(slot)` (`ref readonly`)
and `Version`, and `Tick()` (every frame, from the world) refreshes follower positions in one pass. A follower that moves
bumps `Version` but raises no event (moving markers would spam). A follower whose owner is destroyed stays where it was.
`WorldAsset.Map` holds the captured map.

### T37-4 · One view model, two controls
`MapViewModel` (centre, zoom, rotation, follow, world to screen and back, tile visibility, marker placement with zoom range,
clamp-to-edge (rectangle or circle), scale-with-zoom and rotate-with-owner) is shared by the UI Toolkit `MapView` /
`MinimapView` and the uGUI `MapViewUGUI`, so they place markers, tiles and clicks identically (tested to 1e-3 px). **Zoom is
screen pixels per map pixel** (1 = the capture at its own resolution). The map shows north-up; `RotationDegrees` turns it
clockwise; following a target with *Rotate with target* puts its heading up. The whole map is one content block (tiles and
zone overlay in map pixels) moved by a single translate, scale and rotate; off-screen tiles are hidden. Mips come from the GPU
sampling of the imported mip chains. Both controls pool their marker objects, skip work when nothing changed and allocate
nothing per frame once pooled (tested). The UI Toolkit controls are built in code (no UXML element registration); they
carry USS class names. The uGUI control builds its children itself and uses the legacy `Text` with the built-in font (no
TextMeshPro dependency). The zone overlay draws filled outlines (UI Toolkit `Painter2D`, uGUI an ear-clipped mesh) and the
zone names as labels (the automatic area labels, MM-04/05); markers are interactive-free (pointer ignore).
Not done: marker clustering (MM-10), fog of war (MM-08), multi-level maps (MM-09), tests that drive pointer events
through a real panel (the maths and `OnPointerClick` are tested).

## Product owner answers (2026-12-07, resolve Q-1 to Q-5)

### P-4 · World size and memory budget (Q-1, Q-2)
- **4 × 4 km stays the target.** Worlds usually start smaller; some may reach about 6 × 6 km.
- A **higher editor memory budget is acceptable for larger worlds**, but storage must be optimised as far as
  reasonable. The tool is an upgraded, volumetric version of the Unity terrain editor, not a world where every block
  is filled: data only exists near the surface.
- Result (T02-1 revision): the 4 × 4 km synthetic world at 1 m now needs **719 MB** (was 1.7 to 2.8 GB), so TR-02's
  1 GB holds at 1 m. Expect about 1.6 GB at 6 × 6 km and about 4× more at 0.5 m voxels (fine resolution is for
  smaller worlds). Editor streaming of authoring data by view distance is not needed now (BACKLOG, T-43).

### P-5 · Brick layout (Q-3)
"Benchmark first, then decide" was approved. Outcome: 8³ bricks with split channels and implicit ground (T02-1,
T02-3, T02-4).

### P-6 · World extent: terrain tiles like Unity terrain (Q-4, resolves O-6)
Changes WA-03, WA-04 and ST-22 (the Requirements Specification is annotated):
- The world has an **extent made of square terrain tiles**, like Unity terrain "batches". The tile size is chosen at
  creation (64, 128 or 256 m; 128 m default, confirmed by the product owner) and is the same for every tile. Data store tiles (T-06) use
  the same footprint.
- A new world starts with a chosen grid of tiles (for example 4 × 4). It **grows tile by tile in any direction**: the
  user picks where (like Unity's *Create Neighbor Terrains*).
- **A new tile starts flat** at the world's base height, **blended into the neighbouring terrain** along shared
  edges, so it connects without steps.
- Inside the extent the ground is solid down to infinity (implicit ground, T02-4); at the extent's edge the mesh just
  ends (open edge, like Unity terrain): no side walls, no underside.
- Sculpting and painting are limited to the extent; ST-22 (editing outside data extends the world) becomes "expand
  the extent with a tile first". To schedule: extent and tile list in `WorldAsset` (T-06), flat start and extent
  clipping in the world host (T-07), the expand tool with edge blending in T-07 (or a follow-up ticket if T-07 grows
  too large; ask then).

### P-7 · Resolution and art style (Q-5)
- The resolution is a **per-world setting**. About **1 m facets** is the normal detailed end (assets of 400 to 500
  triangles next to it); finer resolutions (down to 0.5 m) must stay possible.
- Wizard presets (T-07), confirmed by the product owner: Coarse 2 m, **Standard 1 m (default)**, Fine 0.75 m, Very fine 0.5 m, plus a custom
  value. Default shading: Faceted (T-05).

## Open issues found in the documents (to resolve in the named ticket)

- **O-1 (resolved in T-17, T17-1):** the layer classes live in `Streaming.Layers`; meshing and collision building stay
  in Terrain.
- **O-2 (resolved in T-17, T17-2):** `LayerRadii` is defined in Settings; Streaming consumes it.
- **O-3 (resolved in T-13, T13-1):** MP-03 asks for up to four blended materials per surface point, the voxel format
  stores two (MatA, MatB, Blend). Decision: two per voxel and two per triangle; slots 3 and 4 stay reserved.
- **O-4 (resolved in T-37, T37-1):** the map's zone overlay needs Maps to read Zones: allowed (Maps → Core, Data, Zones).
- **O-6 (T-07, resolved by P-6):** "Flat ground at a chosen height" and "the world has no bounds" (WA-03, WA-04) do not say how far the
  flat ground extends, or how deep the solid goes. The field treats absent space as air, so a start state is a finite
  slab: its sides and underside are surfaces that cost triangles. To ask before T-07: a finite flat area of a chosen
  size (proposal: 1 × 1 km, extended by sculpting), or an infinite ground plane (needs a "solid below Y" default in the
  field and mesher).
- **O-5:** UX-10 asks for feature modules as separate assemblies "where practical"; the tickets (by request) use
  only four assemblies. The tickets win.
- **O-7 (resolved 2026-12-08, product owner):** BR-03 (Shift-click = straight line) and BR-08 (Shift held =
  smooth) both use Shift. Decision: **Shift held while dragging = smooth; Shift-click without dragging = straight line
  from the last dab of the previous stroke to the click.** Implement when stroke modes are built (BACKLOG, BR-03).

## T-38

### T38-1 · Column-shift ops (Terrace, Erode)
Terrace and Erode treat the top surface as a height function: they find the height of each column near a voxel (`SurfaceColumn`,
search of 12 voxels) and move the surface by sampling the old field shifted vertically. Only columns whose surface faces up
change, so walls, ceilings and caves are left alone. Distances saturate at 2 voxels, so the gradient is read at the column's
surface voxel. Terrace interval is limited to 10 voxels for the same reason.

### T38-2 · Erosion approximations and runs
The hydraulic mode is a slope-weighted diffusion (no water simulation). A region run applies one op per iteration as a parallel
Burst job; the tool runs iterations on editor updates within 25 ms each, so progress and Esc-cancel work (the ticket's
"asynchronous iterative jobs"). Cancelling restores the terrain through the undo recording. A run owns the world's undo recording,
so strokes are ignored while it runs.

### T38-3 · Roughen and Naturalize amplitude
One application moves the surface by at most 1.5 voxels (Naturalize 0.5), because distances saturate at 2 voxels. Repeated dabs
add up because the noise is a function of the world position.

### T38-4 · Path Ramp is a pure distance combination
The bed is `min(max(field, cut plane), fill plane)` of a plane that rises or falls from the bed edge at the embankment angle, so it
needs no column search. Consequences: a fill also solidifies caves below it down to the op bounds, and the road height comes
from the node heights (linear along the Catmull-Rom curve). Banks reach at most the *Reach* setting from the bed's edge.

### T38-5 · Tests and review gate
No before/after scenes (P-8); the gate evidence is the tests in `TerraformToolsTests`. Settings of the new tools are not part of
tool presets yet (BACKLOG).

### T39-1 · Protection lives on the field
`ProtectionList` is a managed list on `TerrainField`, copied into a NativeArray per op. It is checked in the op job and again in
`PackJob` (protected voxels keep the source value), so no op can bypass it. Preview copies share the list. Convex volumes are created
through `ProtectionVolume.Prism` (API only, no editor tool yet).

### T39-2 · Resample strategy
The whole world is resampled brick by brick plus a margin; the ground level keeps its height in metres (rounded to a brick, flagged by
`GroundShifted`). The editor requires the tile size in metres to stay a whole number of bricks so foliage tiles and objects need no
migration. Going coarser saturates distances at the new voxel size (lossy, documented).

### T39-3 · Resample undo is a backup folder
The ticket asks for one undoable operation. Resample keeps a backup of the data folder (`<folder>~resample_backup`) and a *Restore
backup* button instead of an Undo entry, because the terrain store is swapped on disk. One backup is kept (BACKLOG: a real Undo entry).

### T39-4 · Region semantics
Move deletes the source and pastes the copy; paste of foliage keeps its orientation and scales with the placement (mirroring does not
flip plants). Objects are found by transform position, zones by the centre of a shape. Region commands group their undo steps.

### T39-5 · Tests and review gate
No scenes (P-8). Evidence: `RegionAndProtectionTests` and `RegionCommandsTests`. Tool GUIs are not driven by tests.

## T-40

### T40-1 · Rule data and order
`MaterialRule` and `MaterialRuleSet` assets live in `Terrain.Materials`; the job reads the blittable `MaterialRuleData`
(`Terrain.Fields.Ops`). A set entry is either a shared rule asset or inline settings. Each condition is a range with a soft
edge (`RuleRange`); a rule's weight is the product of its conditions, the mask, the noise and its opacity. Rules apply top
to bottom and each one blends its material over the result so far (layer order); there is no "first match wins".

### T40-2 · Curvature and enclosure
Curvature is the Laplacian of the distance over two voxels (the divergence of the gradient of a distance field), in 1/m,
positive on ridges. Enclosure casts 16 rays (configurable) over the normal hemisphere with `FieldRaycast.Cast` inside the
Burst job and takes the blocked fraction. Two shortcuts keep a whole 4 × 4 km world under 10 s: rays stop once so many
escaped that no enclosure rule can accept the voxel any more, and voxels of one 2³ cell whose normals agree (dot > 0.8)
share the result. Rays run only when every cheaper condition of an enclosure rule already passed. Without the shortcuts the
world took 124 s; with early exit alone 29 s; with both 8 s (Docs/Benchmarks/T-40_RulePaint.md).

### T40-3 · Undo of a whole world
Brick snapshots (Deflate) cannot hold 440,000 bricks within the 512 MB undo budget, and fills that large are not
undoable (T14-4). Rule paint records a `MaterialDeltaLog` instead: per changed brick a bit mask and run-length coded
previous materials (11 MB for the whole 4 × 4 km world). `FieldUndoStack.RegisterBulk` (additive) makes it one Unity
undo step through `IBulkUndoDelta`; undo writes the old materials back, redo re-applies the rules (deterministic). The
brush (Rule Paint tool) uses ordinary brick undo per stroke.

### T40-4 · Zone and volume masks
Rules cannot see the Zones module (Terrain may not reference Zones). A rule's world mask is a box, sphere or vertical
cylinder (the zone footprint shape), optionally inverted with a soft border, set in the rule's fields. Filling a mask from an\nexisting zone with one click is in BACKLOG.
Selections apply over the Region tool's selection bounds (a sphere selection uses its bounding box).

### T40-5 · Preview
The preview copies the bricks within 64 m horizontally and 40 m vertically of the Scene view pivot, applies the rules to the
copy and draws it through `FieldPreviewLayer` coloured by palette material (new `_UsePalette` mode of the preview shader,
the side tint of each palette entry). It is rebuilt at most twice a second when the view moved, the rules changed or a
stroke was made.

### T40-6 · Tests and review gate
EditMode `MaterialRuleTests`: auto-painting a mountain (grass, rock by slope, snow by height) matches the expected material
on 100 % of the scored surface voxels; the enclosure rule agrees with a hand-labelled cave world on 99.9 % of surface
voxels (cave recall 100 %); a world application through `RulePaintTask` undoes to the exact previous hash and redoes to the
applied hash. The 4 × 4 km timing is the benchmark (generation alone takes 20 s, too slow for the test suite).
## T-41

### T41-1 · Cost statistics live in the bake manifest
The heatmap must read the bake manifest, which held only hashes and lengths. Manifest version 3 adds sections, triangles
and instances per blob. An older manifest does not match the version, so the first bake after the update rebakes
everything once (the source data is untouched). `WorldBaker.ManifestCosts` exposes the records; `BakeReport.Build` turns
them into per-chunk costs after every finished bake.

### T41-2 · Cost estimates
Per chunk: triangles of LOD 0 terrain only (other LODs never draw at the same time); instances of foliage and objects;
draw calls estimated as terrain sections plus one instanced batch per 1,023 instances per layer; memory as the
uncompressed baked bytes of every layer; and a combined cost `triangles / 1 M + instances / 100 k + draw calls / 1,000`.
Only the ranking matters. Budgets default to 60,000 triangles and 25,000 instances per chunk (constants on `BakeReport`;
BACKLOG: expose them in the world settings).

### T41-3 · Heatmap controls live in the window, not a Scene view overlay
The ticket asks for a Scene view overlay with a metric selector. The product owner asked (2026-12-14) for tool controls
in inspector-style windows rather than Scene view overlays, so the heatmap draws in the Scene view but its switch, metric
and opacity sit in the Bake window's report section (and the World window's Bake tab from T-42). Settings are kept per
editor session (`SessionState`).

### T41-4 · Validator checks
Grounding: an object is buried when the field is solid at the top centre of its bounds, and floating (grounded objects
only) when a ray from its bottom centre finds no ground within 0.3 m. Objects outside the world's tiles are reported only
by the outside check. Hot spots count foliage per 16 m cell (limit 10,000; both on `ValidationContext`); *Thin* removes a
deterministic random subset down to the limit as one foliage undo step. Wind support of Custom-wind shaders is detected by
the shader source including `LPWWind.hlsl` or the LPW Wind subgraph GUID. Missing prefabs have no automatic fix (the user
must pick a replacement). Fix-all runs every fix once, then the checks again.

### T41-5 · Tests and review gate
EditMode `WorldValidatorTests` (3): seeded problems (missing prefab asset, buried rock, floating rock, rock 700 m outside,
50,000 instances in one cell) are all detected and the fixes work (the hot spot thins to 10,000 and undoes to 50,000); a
real bake writes `BakeReport.json`, lists the dense chunk first with a budget warning, and the heatmap's hottest chunk by
instances, cost and draw calls is that chunk; project checks are found through the type cache.
## T-42

### T42-1 · World window first, overlays as fallback
The product owner asked (2026-12-14) for the tools in an inspector-style window instead of Scene view overlays, with
grouped tools, icons, an always visible active state and quick switching. `WorldWindow` (Tools or Window > Low Poly
Worldbuilder > World) is a UI Toolkit window with an icon tab rail (the nine tabs of the ticket), grouped tool tiles, an
"active tool" card under the header and the active tool's settings below the tiles. The settings are the existing overlay
panels hosted in the window (`Overlay.CreatePanelContent`), so there is one implementation of every setting. While a
World window is open the tool overlays (Brush, Foliage, Objects, Zones, LPW View, Low Poly World) hide; with the window
closed they come back as before, so UX-03's overlays remain as the fallback. Clicking the active tile or pressing Esc in
the Scene view leaves a tool (Esc only when the tool did not use it to cancel something). A tool switched elsewhere
(shortcut, toolbar) moves the window to its tab.

### T42-2 · Icons drawn in code
No icon assets ship: `LpwIcons` holds about 60 glyphs as short vector paths on a 16 × 16 grid, rendered once with
`Painter2D` into white `VectorImage`s and tinted by the stylesheet (`-unity-background-image-tint-color`), so they are
sharp at any display scale and follow the active, hover and light or dark skin states.

### T42-3 · Map and Bake tabs host the IMGUI windows
The Map Capture and Bake windows are IMGUI. Their tabs draw a hidden instance of the window in an `IMGUIContainer`
(`OnGUI` became internal) instead of a rewrite. Opening the window from its menu shows that same instance, so both views
share their state. Protection, Resample, Scatter and the Zone list stay separate windows, opened from command tiles.

### T42-4 · Symmetry and pen pressure
Symmetry lives in `BrushState` (mode Off, Mirror X, Mirror Z, Mirror X and Z, vertical Plane at an angle, Radial with 2
to 32 copies, around a centre that can snap to the Scene view pivot). `WorldTool.ApplyDabs` repeats every dab for every
copy, reflecting or rotating position, normal and view direction, inside the same stroke and undo step; the mirror planes
and the mirrored cursors are drawn in the Scene view. Drag tools (Cave, Ramp, Region …) do not use dabs and are not
mirrored. Pen pressure (`Event.pressure` for `PointerType.Pen`) scales size and/or strength between a minimum share and
full; the mouse is always full pressure. BR-05 projection modes were already complete since T-08 (`BrushAlignment`:
surface normal, world up, view direction).

### T42-5 · Stroke journal in Library, process id detects a crash
After every completed stroke (a new revision of the terrain or foliage undo stack, no mouse button held, no job busy;
polled twice a second) the changed tiles are written to `Library/LPW/Recovery/<world guid>` in the normal tile formats,
then a manifest. Only terrain tiles touched since the last write are rewritten (from `StrokeRecorded` bounds; undo
rewrites all), foliage dirty tiles are rewritten in full. Saving, a domain reload (which saves first), Play Mode (saves
first) and a clean quit delete the journal. The manifest records the editor process id; a journal of the current process
found at load time is stale and deleted, one of another process means a crash and the user is asked to recover or
discard. Recovered tiles are imported and marked unsaved. Zones, protection volumes and markers are not journalled (they
are small and saved with the scene); BACKLOG.

### T42-6 · Ctrl+S, Play Mode and domain reload
Unity saves only dirty scenes, and the scene save writes the world data (since T-07). The journal poll now marks a
world's scene dirty while the world has unsaved edits, so Ctrl+S and Unity's save prompts cover the world data; the
window's Save button saves the world, then the open scenes. Play Mode and domain reload already saved before (T-07,
T-22); `WorldSceneTests.UnsavedEditsSurvivePlayMode` is the gate test.

### T42-7 · Hierarchy, dirty tiles, string table
*Tidy hierarchy* (Overview tab) moves placed objects under `Objects` (optionally one child per source prefab) and markers
under `Markers`, as one undo step; system objects were already hidden. Unsaved terrain tiles are outlined orange and
foliage tiles green in the Scene view, and the world root shows an "unsaved" badge in the Hierarchy. `UiText` is the
string table; the new UI and the touched overlays use it, older windows move over as they are next changed (BACKLOG).

### T42-8 · Tests and review gate
EditMode `WorkflowPolishTests` (6): dab symmetry for every mode (positions, normals and view directions); pressure
mapping; a mirrored Raise stroke leaves the field mirror-symmetric about the world's middle (max difference under 0.001 m
over a 3D probe grid); crash recovery: a terrain and a foliage stroke are journalled, the world is dropped unsaved, and
recovery restores the exact field hash and the foliage, saved afterwards; every icon parses and renders; the World window
builds all nine tabs. Play Mode: `WorldSceneTests.UnsavedEditsSurvivePlayMode`.

### T42-9 · Follow-up after product owner feedback (2026-12-15)
- Shift + mouse wheel scales the brush (10 % per notch); the Place Objects tool in Click mode scales the next object
  instead (`ObjectPlacementSettings.ScaleMultiplier`, also in Brush mode scatter).
- Tool settings: a tool's own section now sits above the generic brush settings, and the World window scrolls the
  settings into view when a tool is picked. The material palette shows for sculpt tools only while *Sculpt with active
  material* (ST-17, the one use case) is on.
- Region tool: its Scene view panel took no clicks (the click handler ran first and placed the selection behind it, and
  the base tool started a stroke). The panel now draws first and `WorldTool.ScenePanelRect` blocks strokes under it; with
  the World window open the panel lives in the window instead (`WorldTool.SettingsGUI`). Measure got the same guard.
- The world tools no longer carry `[EditorTool]`, so they are not listed in the Scene view Tools overlay; the World
  window, menus and shortcuts activate them (`ToolManager.SetActiveTool` does not need the attribute).
- Material borders. Cause of the hard, saw-tooth borders: a vertex took its material from the single nearest solid voxel,
  so borders followed the voxel staircase. Cause of the bright, washed-out seams: colours mixed linearly in linear light,
  which pushes the mixed band towards the lighter material. Fixes: the mesher weights all solid corners of a cell
  trilinearly (LOD0; coarser LODs unchanged); the shader mixes albedo in gamma-2 space and shapes the blend with
  world-space value noise and a contrast (`MaterialPalette.BlendNoise`, default 0.4, and `BlendNoiseScale`, 1.5 m; 0 is
  the old linear blend). No case of out-of-range material ids (which would show the rainbow fallback colours of unused
  palette slots) was found. Still limited: two materials per triangle, so three-material junctions stay crisp.
- Zones: per-zone eye toggle in the Zone window list, the overlay switch renamed *Show zones*, and a View card in the
  World window's Zones tab.

### T42-10 · Three materials per seam triangle
Feedback: triangle-shaped seams where more than two materials meet. Cause: a seam triangle kept only its two strongest
materials, so a corner holding a third one snapped to the dominant material, a hard edge along the triangle. Seam
triangles now keep three: `TerrainVertex` grows to 24 bytes with `Materials2` (MatC and its weight, vertex attribute
TEXCOORD1 unorm8 × 4), `VertexMaterials.MergeTriangle` has a three-material overload, and the terrain and X-ray shaders mix
the three by their interpolated weights (noise-shaped and perceptual like the two-material blend). Terrain blob version 4
stores the extra word (versions 1 to 3 still decode, without it) and bake manifest version 4 rebakes once. Hard-Edged
mode, surface lookups and the far terrain still use the dominant material. Four or more materials in one triangle keep
the three strongest.

### T42-11 · One order-independent blend for all triangles
Feedback: junctions of three or more materials still showed triangle shapes. Causes: the three-material triangles used
a different shaping than their two-material neighbours, the border noise was keyed to the slot (A, B, C) whose order
differs between neighbouring triangles, and vertices still kept two materials only. Now vertices keep three
(`Materials2` on plain vertices too, compared when sharing vertices), and the shader computes one weight per material,
merges slots holding the same material and shapes the weights with noise keyed by the material id plus a height-blend
style band, so the colour depends only on the (material, weight) pairs and neighbouring triangles agree on every shared
edge. `LPW_ShapeBlend` is kept for reference but no longer used by the terrain surface.

## T-43

### T43-1 · Damaged and missing chunks: blob checksums, one clear error, skip
NF-Q03. Every archive blob now carries a checksum: the low 32 bits of xxHash3 over the compressed bytes, stored in the
index entry's reserved int; header flag bit 0 (`ChunkArchive.FlagBlobChecksums`) says the archive has them. Older
archives (flag clear) still load, unchecked. The decode job checks the hash before LZ4, so a damaged blob never reaches
the decoder. `ChunkReadRequest.Error` tells *missing*, *read failed*, *checksum mismatch*, *decompress failed* and
*cancelled* apart. `BakedChunkSource` logs **one** error per chunk and layer, naming the chunk, the layer
(`BakeLayers.Describe`), the reason and the archive, and saying to bake again; the chunk is skipped and retried only after
it leaves the radius and comes back (no error spam). `IsAreaReady` and load readiness count a failed chunk as done, so a
load never waits on it. A missing or damaged archive at load time throws `FileNotFoundException` /
`InvalidDataException` with "bake it first" / "bake the world again" and registers no world. `BakeCommand.Validate`
checks the checksums too. Tests: `RobustnessPlayModeTests`, `ArchiveIntegrityTests`.

### T43-2 · Floating origin: Unity space at the API, world coordinates inside
Answer of the product owner (2026-12-19): all runtime API positions are **Unity space**, so game code keeps using
`transform.position`; snapshots keep absolute world positions; `world.Origin.ToWorld / ToUnity` convert. Inside, every
structure (chunks, culling data, zone and map records, dynamic home positions, tracked positions) stays in absolute world
coordinates; conversions happen only where positions enter or leave (transforms, interest sources, API calls).
`Core.OriginFrame` holds the offset in **whole metres** (exact in single precision up to 16,777 km; section and chunk
origins re-base without rounding), so `Shift` rounds the delta.

### T43-3 · How each layer re-bases (spike result)
The ticket's suggested approach was confirmed in a spike, with one change for instanced content:
- **GameObject content** (terrain sections, collision, distant terrain, merged objects, collider proxies, pooled
  GameObject objects and elements) lives under the runtime root; the root moves to `-offset`, children use
  root-local placement (`SetLocalPositionAndRotation`), so nothing else moves.
- **Instanced content (foliage, objects):** instead of a per-batch origin offset in the shader, the CPU copy of the
  matrices stays absolute and the **GPU copy is written relative to the origin** (a Burst job on upload;
  `InstanceBatchRenderer.Rebase` re-uploads the used pages after a shift, 48 bytes per resident instance, once).
  This keeps every DOTS-instanced shader working unchanged (foliage, objects, user shaders). Culling converts the
  camera's planes (`d - n·o`) and position into world coordinates, so culling data never changes.
- **Materials:** the terrain shader gets `_LPW_Origin`, so triplanar texturing and the distant terrain mask stay fixed to
  the world. Wind gust noise adds `_LPW_WindOrigin` (the origin wrapped by the noise scale, exact in float); leaf
  flutter and the per-instance phase use Unity-space positions and pop once at a shift (barely visible; documented).
- **Physics:** colliders move with the root; registered dynamic objects outside the root move with their rigidbodies;
  `Physics.SyncTransforms` runs once.

### T43-4 · What a shift moves
Manual `world.Origin.Shift(delta)` moves the world content, registered dynamic objects, point interest sources and area
watches; it raises `OnShifted(delta)` for everything else (player, camera rig, particles, caches): the tool never moves
scene objects it does not own (RT-04). The optional `AutoShiftDistance` (0 = off, the default) shifts when the first
transform interest source is farther than the distance from Unity's origin in X or Z, re-centres on it and moves that
transform's root along unless the shift already moved it. Streaming does not notice a shift (no chunk changes state).
Review gate test `FloatingOriginPlayModeTests`: a world 20 km out, shifted by 20,480 m: vertex error 7.6 µm (9.8e-4 m
before), a resting box drifts 0.16 mm over 300 physics steps, 44 chunks stay active, none reloads.

### T43-5 · Measurements without the performance testing package
Answer of the product owner (2026-12-19): no new package. `Debugging.WorldBenchmarkRecorder` records with
`ProfilerRecorder` (memory, draw calls, batches, SetPass, triangles, GC per frame) and `FrameTimingManager` (CPU and GPU
frame time) in a Windows **development** player (render counters and GC per frame need one; frame timing stats are
switched on for the build only). The world's main-thread cost is new public data: `WorldInstance.LastTickMilliseconds`
(also a `LPW.World.Tick` profiler marker) plus `InstanceBatchRenderer.LastFrameCullMilliseconds` (all culling callbacks
of a frame; the culling jobs run on workers).

### T43-6 · Reference world
Answer of the product owner (2026-12-19): **1 m voxels** (6.1 says 2 m; 1 m is the stricter case and the T-16 bake
benchmark used it), measured in the Windows player as in T-24. `Editor/Benchmarks/ReferenceWorldBenchmark` generates
4 × 4 km of noise mountains up to 150 m with 16 cliffs, 30 rock overhangs, 24 cave systems with entrances and 30 closed
caves; 1.5 million foliage instances (a 5 per m² meadow of 235 m radius around the centre, bushes and trees everywhere),
20,000 placed objects (rocks, trees, plants and 100 lamp elements), 40 zones and 24 markers; the player recorder spawns
the 200 dynamic objects. "500,000 visible at once" is read as instances within their draw distance; the report gives
the instances drawn after frustum culling as well. NF-P06 Scene view navigation is measured by a batch-mode stand-in
(terrain and foliage views updated plus a 1080p render per step, no Scene view overhead); Scene view interaction itself
needs a manual check.

### T43-7 · Audits as opt-in Play Mode tests
Answer of the product owner (2026-12-19): the GC, leak and draw-call/triangle audits are `Explicit` Play Mode tests in
the editor (`PerformanceAuditPlayModeTests`, category *Performance*) on the reference world with every layer active,
ignored when the world has not been generated. Run them with
`./run_tests.ps1 -Platform PlayMode -Filter PerformanceAuditPlayModeTests` after
`ReferenceWorldBenchmark.CreateFromCommandLine`.

### T43-8 · What the audits found and fixed
GC audit (every layer, 200 dynamics, walking the reference world at 4 m per frame):
- `ColliderProxyPool` free lists are lists whose capacity grows with the proxies created, so releasing never allocates
  (a `Stack` grew on release).
- Terrain LOD cross-fades share one `MaterialPropertyBlock` per layer (each section renderer made its own on first fade).
- Pooled chunk records of the foliage collision, object collision and GameObject object layers reserve their lists to the
  largest size any record needed (`Reserve`), in one step instead of doubling per record and reuse.
- `FreezeState` (dynamics unload policy *Freeze*) used `GetComponentsInChildren<Rigidbody>()` (an array per freeze) and
  `Type.Namespace` (a string per behaviour); now a reused list and an assembly check.
- `IJob.Run()` allocates managed memory in the editor; the new terrain merge jobs are scheduled and completed instead.
What stays: a pool reaching a new peak (more proxies, instance pages, records than ever before) allocates once. The audit
verdict is therefore: median allocation per frame equal to the control (same render, world unloaded), steady state
without allocating frames after 30 settling frames (two frames of editor noise allowed), and while streaming at most
one frame in five with pool growth (measured: 14 of 141 frames, 38 KB in all, at 240 m/s through unvisited land).
Pre-warming those pools is in BACKLOG. Leak audit: 50 load/unload cycles with every layer: managed and native memory,
meshes, materials and GameObjects back at the baseline; nothing to fix.

### T43-9 · Far terrain chunks drawn merged (NF-P02 draw calls)
The reference world at the default 1,500 m terrain radius showed about 1,860 terrain chunks, one renderer each: 2,470
draw calls on average against the 400 target (SetPass calls 80–108, GPU 3 ms, so the cost was CPU-side submission).
Answer of the product owner (2026-12-19): merge far chunks in T-43. `TerrainVisualLayer` now draws chunks at
`MergeFromLod` (default LOD2, 350 m) and coarser through one renderer per group of `MergeGroupChunks` (default 4) chunks
per side, doubling per coarser level (LOD3 8 × 8, at most 16 × 16). Design:
- The per-chunk path (loads, uploads, LOD switches, cross-fades) is unchanged; merging is an overlay. A merged chunk's
  own renderers stay uploaded but hidden (`forceRenderingOff`); VRAM pays the far chunks twice (small at LOD2+).
- The layer keeps a CPU copy of each merged chunk (chunk-local vertices, 32-bit indices) copied at upload, freed when the
  chunk leaves the merged levels (pooled records would otherwise keep the largest copy each held).
- A group is rebuilt (one Burst job concatenating its members, upload into a hidden pooled renderer, then swap) when its
  members change. Additions wait `MergeDelaySeconds` (0.25 s) so a ring of chunks joining costs one rebuild; removals
  rebuild at once. At least one rebuild per frame, more within the frame budget.
- A chunk that switches LOD leaves its group first and starts its cross-fade only once the group was rebuilt without it,
  so fades look as before. A group with a single member draws nothing (the chunk draws itself).
Tests: `TerrainLodPlayModeTests.FarChunksAreDrawnMergedAndLookTheSame` (visible triangles equal the per-chunk count,
the merged and unmerged images match pixel for pixel, the invariant holds after moving 256 m, renderers 186 → 76).

### T43-10 · Foliage and objects drawn with indirect BRG commands (NF-P02 draw calls)
With direct `BatchDrawCommand`s Unity splits every command into draws of at most 256 instances (the size of
`unity_DOTSVisibleInstances`), so 5,000 visible grass instances of one part were 20 draws, and foliage was about 1,000 of
the 1,400 draw calls in the reference world. Answer of the product owner (2026-12-19): indirect BRG draws.
`InstanceBatchRenderer` now emits one `BatchDrawCommandIndirect` per visible (part, LOD) and pass. The culling job
writes the visible instance indices and the `IndirectDrawIndexedArgs` into CPU arrays of a per-pass slot (raw and
indirect-args graphics buffers, pooled per frame), and `OnFinishedCulling` uploads them with `GraphicsBuffer.SetData`,
which Unity orders before the draws. The shader reads the indices through the BRG's indirect visibility buffer (window
offset and size 0 in raw-buffer mode). GPU-written arguments (a compute cull) were not needed: the counts are on the
CPU after culling anyway. `IndirectDraws` (default: `SystemInfo.supportsIndirectArgumentsBuffer`) switches back to direct
commands, for example on GLES. Test: `FoliageRenderTests` renders the same view both ways, and the images match
(fewer than 1 pixel in 500 differ, from MSAA). Measured in the draw-call audit: worst view 219 draw calls (was 703).

### T43-11 · The editor loads the field lazily (NF-P06 World Scene open time)
Opening the reference World Scene took 74 s. Reading and decompressing the 1,024 tile files took 48 s of that, single
threaded; the import into the field took 3.5 s and foliage 1 s. Answer of the product owner (2026-12-19): lazy field
loading. The editor's `AuthoringContext` (opened by `EditorWorldHost`) now starts with an empty field.
`WorldStorage.Pump` reads tiles on worker threads (`MaxParallelReads`, processor count minus two), nearest to the Scene
view first, and imports finished tiles within 12 ms per editor update (`LoadBudgetMilliseconds`). The imported bricks
mark the meshes dirty, as an edit does, but never become unsaved changes. Correctness while tiles are missing:
- `TerrainField.ResidencyCallback` is set while tiles are missing. Every field entry point that reads the field
  calls it with the brick range it is about to read, and that range loads at once, with its reads in parallel:
  - `GetVoxel`
  - field op, paint and region-capture bounds
  - raycasts: the columns the ray crosses
  - `TrySurfaceHeight`
- Whole-field consumers load everything first: `GetBrickCoords` (used by resample, rule paint, fill, tile add and
  remove, scatter), content hashes, the bake (`BakeService`), *Validate*, *Map Capture* and `SaveAll`.
  `GetLoadedBrickCoords` is the non-loading variant the mesh view uses. `SaveDirty` needs nothing: only edited tiles are
  dirty, and an edit loads its tiles first.
- The Scene overlay shows "Loading terrain: N tiles left".
Jobs that read `Snapshot` directly do not load. The editor services that do this read only around edits, and those are
loaded already. Runtime streaming is unaffected: it reads baked chunks. `AuthoringContext`'s old constructor still loads
eagerly. Tests: `LazyFieldLoadingTests`. The benchmark now opens the editor first, so the bake measurements (BK-09) find
the field in memory, as they do while someone works in the editor.

### T43-12 · Bake after an edit (BK-09)
The incremental bake took 10.8 s with the field in memory. Phases measured on the reference world:

| Phase | Time | What it was |
|---|---|---|
| Object collection | 4.7 s | collecting the 20,000 scene objects into the registry on every bake |
| Hashing | 3.5 s | 2.2 s of it one `File.Exists` per chunk blob |
| Meshing | 0.03 s | |
| Archive rewrite | 2.2 s | |

Fixes:
- One directory listing replaces the 28,000 `File.Exists` calls; hashing now takes 1.5 s.
- `ObjectRegistryCache` reuses the collected registry while nothing changed. The cache is dropped by any recorded change
  (`ObjectChangeEvents`), any asset import, a scene opening or closing, Play Mode and domain reload. A bake also
  collects again if the world's set of objects differs or a transform moved: `Transform.hasChanged` catches moves made
  by scripts without Undo. Collecting resets that flag, which nothing else in the tool uses.
- The benchmark measures the bake from the start, including object collection, and opens the editor first, so the
  field is in memory as it is while someone works.

Result: 3.99 s after a single-chunk edit. The first bake of an editor session still collects the objects (25.7 s on
the reference world, which includes storing the registry once). Patching the archive in place is in BACKLOG.

### T43-13 · Main-thread cost: what was fixed and what is excepted (NF-P01, NF-P07)
The player measurement now attributes every millisecond:
- `WorldInstance.LastTickPhases` and `DynamicsSystem.LastTickPhases` split the tick.
- `InstanceBatchRenderer.LastFrameFinishMilliseconds` covers the indirect upload, which is now counted as world cost.
- The streamer phases are recorded for the slowest frame.

Fixes:
- The view direction only orders the load queue, so turning in place no longer rescans every layer when nothing is
  queued. Those rescans were the steady 6 ms frames.
- A rescan now runs one layer at a time: at least one per frame, more within the frame budget, round robin. The walk's
  worst streaming frame went from 12.5 ms to 5.6 ms (scan 3.4 → 1.9 ms). `ChunkStreamer.IsIdle` and
  `IsScanPending(layer)` tell settle loops that a layer still waits for its scan.
- The culling scratch arrays (two instance-sized arrays per pass, 8 MB of TempJob allocations per pass on the
  reference world) are kept with the indirect slot.

Measured in the reference player: steady world cost 0.62 ms on average, p99 0.95–1.08 ms. 1–2 % of steady frames
exceed 1 ms, mostly in the BRG culling callbacks of the two instanced renderers (camera plus 4 shadow cascades each).
Product owner (2026-12-19): NF-P01 is an approved exception, and a shared BRG for foliage and objects goes to BACKLOG.
Streaming while walking at 10 m/s still exceeds the RT-13 budget in single frames: a 3.5 ms activation, mostly
collider proxies that log a Unity error each because the pack's meshes are not readable, plus a 1.9 ms layer scan.
Product owner (2026-12-19): NF-P07's main-thread part is an approved exception, with slicing activations, an
incremental ring scan and the mesh fix in BACKLOG. The leak part of NF-P07 passes.

### T43-14 · World Scene open time with 20,000 placed objects (NF-P06)
With lazy loading, the tool's part of opening the World Scene takes 0.9–1.8 s: the world data, then the first
terrain around the Scene view. Unity's own `OpenScene` of the reference scene takes 5.4–10.1 s depending on the run
(85 MB of YAML; 2.2 s deserialising and 7.8 s integrating 20,000 prefab instances in the slow run). Product owner
(2026-12-19): approved exception. Moving placed objects out of the scene is in BACKLOG.

### T43-15 · Benchmark robustness
- The recorder sets `Application.runInBackground`: a windowed player without it pauses when it loses focus. Two runs
  hung that way while the machine was in use.
- The recorder's settle wait gives up after 2 minutes and reports what was still busy.
- The draw-call budget is measured in a separate turn with the 200 dynamic test objects hidden (NF-P02 counts the
  world's terrain, foliage and objects). The editor audit adds a shadow-casting sun, as in the player.
- `ReferenceWorldBenchmark.PlayerFromCommandLine` builds and runs only the player, for iterating on runtime costs.

## T-45

### T45-1 · The source stays in `Assets`; the package is built from it
The ticket moves the folder to `Packages/`. Instead `release.ps1` assembles the package from the last commit. The demo
scenes, their builders, the benchmarks and the tests keep working in the development project, and nothing moves for the
existing world data. GUIDs and assembly names are the same in both forms.

### T45-2 · Package ID and distribution (product owner, 2026-12-25)
`com.fabiankopetzky.geoshift`, published to a local Git repository (`geoshift-releases/geoshift.git` next to the Unity
project), one commit and tag per version, plus a `.tgz`. Projects install it by `file:///` Git URL. Each project stays on
its commit (`packages-lock.json`) until it is updated.

### T45-3 · Minimum editor 6000.6, not 6000.0
Mathematics is an engine module and Burst a shim there (T00-1), so the asmdefs do not fit older editors, and only
6000.6.6f1 is tested. AI Navigation is not listed: nothing uses it before T-48.

### T45-4 · Compatibility gate
A release is compared with the previous one: asset GUIDs, shader names and properties, and the output of `ApiSurface`
(runtime API, serialized fields and enum values of both assemblies, members that implementers must provide). A removal or
change stops the release unless `-AllowBreaking` is given, which raises the minor version (major from 1.0.0 on). Other
public editor members are only listed. Behaviour changes with the same names are not detected; the tests and the update of
worlds made with the previous release cover part of that. `[MovedFrom]` is not understood: such moves count as breaking.

### T45-5 · Bake data belongs to one tool version
The bake manifest and the Play Mode fingerprint contain the package version. After an update everything is baked once.
Before, a changed mesher would have kept old chunks, because only the source data was hashed.

### T45-6 · The build sets BatchRendererGroup Variants to Keep All
T24-1 set this by hand in the development project only. A new project strips the variants and foliage is invisible in
players. `BuildRequirements` sets it when a build contains a world and logs that. There is no public setter, so it goes
through the serialized property; `PackageTests` fails if Unity renames it.

### T45-7 · Tests that depended on this project's settings
Found by running the suite in an empty project: `WorldSceneTests` needed *Domain Reload* off (it sets it itself now), and
`CutawayRenderTests` compared the first draw after shader compilation, which has wrong colours with an empty shader cache
(it renders once before comparing now; BACKLOG).

### T45-9 · Development files are left out, not switched off (product owner, 2026-12-27)
Replaces the first half of T45-8. A classic asset under `Assets` does not get the `GEOSHIFT_PACKAGE` define, so the menus
would have come back there. `release.ps1` leaves the files out of both forms. The check project tests the clean release first
(types, menus, assemblies, worlds), then adds the development files through `.asmref` files to run tests and players.
Demo scenes are development files too (see P-8); the bake processor sample ships only in the package, because in a classic
asset it would run in every bake. Asset Store: classic format, since paid UPM packages are not available there yet.

### T45-8 · Development menus and reports
*Window > Geoshift > Development* is compiled out of the package (`GEOSHIFT_PACKAGE`, a version define on the package
itself), because those commands write into the tool folder. Benchmark reports of an installed package go to `Logs/LPW`.

## Script icon and plain new assets

### X-2 · One slot in new assets, icons per area (product owner request, 2026-12-27)
- New palettes, zone schemas and rule sets have one slot. `ZoneSchema.ApplyStarterTemplate`, `CreateStarter` and
  `MaterialRuleSet.ResetToMountainPreset` stay as API for scripts and tests. ZN-02's starter template is no longer the default.
- The built-in palette of worlds *without* a palette asset keeps its eight colours: existing worlds and samples use it.
- `WorldAsset` base material and the active paint material default to 0. The demo worlds T-08 to T-12 never stored a base
  material, so the old value 1 is written into them.
- Tools still default to indices up to 6 (cliff faces, cave surfaces). `PaletteBinder` and the map capture show the first
  entry for missing indices 0 to 7; from 8 on the coloured ramp still marks missing materials.
- Not changed: quality presets (Low to Ultra) and the brush library. They are working parts of the tool, not placeholder
  content, and projects refer to them.
- Icons (`Editor/Icons`, 256 px) are set in each script's `.meta`, by area; code without an area has `Generic`.
  `NewAssetTests` fails for a script without an icon and checks the icon of every asset type. The World window keeps its
  own glyphs (`LpwIcons`). `SceneIconDefaults` turns the Scene view icons off, or every placed object would show one.
- `MaterialRuleSet` and `WorldInterest` moved to their own files: Unity finds the script of an asset or component only
  in a file with the same name.

## Rename

### R-1 · Product name Geoshift (product owner, 2026-12-15)
User-facing names use **Geoshift**: menu paths, Create and Add Component menus, settings and preference pages, shortcut
ids, window and overlay titles, log prefix and the public shader names (`Geoshift/Terrain`, `Geoshift/FoliageLit`;
materials reference shaders by GUID, so they keep working). Internal names stay *Low Poly Worldbuilder* / *LPW*:
namespaces (`LowPolyWorldbuilder.*`), assemblies, class and file names, the tool folder, hidden shaders, shader
properties (`_LPW_*`), file formats and extensions, runtime GameObject names, Library and Logs folders. Component
classes were not renamed: their names carry no brand, and a rename would gain nothing visible. The specification and
ticket documents and the history in this file keep the old name.

## Rocky shading style

### RK-1 · Rocky is a mesh style, not a shader or a brush (product owner request, 2026-12-16)
The request: terrain whose surface looks like stylised low-poly rock, with larger flat faces, thin bevels and groups of
smaller facets, instead of flat shading that shows every Surface Nets triangle. A shader cannot merge triangles into
larger faces (it only sees one triangle's derivatives) and a brush would bake the look into the field, where every
later sculpt would smooth it away again. So Rocky is a fourth `ShadingStyle` that also switches on a mesher stage
(`MeshSettings.Rock`, `RockFacets`); the shader shades it flat like Faceted. The settings live on the world asset and
only act in the Rocky style (`WorldAsset.RockFacets`, `CreateMeshSettings`), and the editor view remeshes when they
change (`AuthoringContext.ApplyMeshSettings`, which also picks up jitter changes now).

### RK-2 · Facet planes per Voronoi cell, vertices moved along their normal
Tried first and dropped: carving the distance field with a piecewise-linear offset. Stored distances are clamped at
2 voxels, so the carve could not go deeper than about 1.6 voxels. That only gave a subtle wobble and could not flatten
curved ground into faces.
What ships (`RockFacetProjector`): jittered 3D Voronoi cells of *Rock Facet Size*. Each cell fits a plane to the
field's surface around its site (weighted mean of surface points and normals, voxels within one voxel of the surface)
and tilts it at random by *Rock Relief*. A vertex moves along its field normal to the lower envelope (min) of the
nearby planes on convex surfaces and the upper envelope (max) on concave ones. The two are blended by the field's
Laplacian at 1.5 voxels, so the blend is continuous. Each neighbour plane is pushed back by a slope times its extra
site distance: inside a cell its own plane wins (one flat face), faces meet where their planes intersect, and a
chamfer is left where a plane is cut off (*Rock Bevel* sets the slope). A per-pair min/max choice made spikes at triple
junctions, so both envelopes treat every cell alike. Planes with low normal coherence (thin ridges, two sheets) and
planes turned away from the vertex normal fade out, so those vertices stay put. Detail chips are a second layer of
cells (0.5 × size, at least 4 voxels) whose planes are the large facet's plane tilted further, active in large cells
picked by *Rock Detail*. Moves are clamped to 2.5 voxels per layer. Rocky meshes with jitter 0
(`WorldAsset.EffectiveJitter`): jitter pushed vertices across facet borders and made the faces noisy.

### RK-3 · Seams, bake and limits
Only vertex positions change, never topology, so meshes stay watertight. Planes come from the field in world order and
normals from the field gradient, so neighbouring sections, the bake and LODs agree. Tests mesh a torus brick by brick
and match every triangle of the whole region within 0.1 mm. With `QuantizeSteps` the moved position is snapped again
onto the bake grid; the 2.5-voxel limit stays inside the 4-voxel section margin. The terrain and far-tile settings
hashes include the rock settings only when Rocky is on, so other worlds keep their bake. Costs: about 0.8 ms per dense
8³ brick against 0.12 ms without (plane fits are cached per meshing job). Known limits: creases follow the 1 m mesh,
so they zigzag slightly; field picking (brush cursor, foliage and object placement, `FieldRaycaster`) still uses the
unchiseled surface (backlog).

## World extent tools

### X-1 · Add and remove tiles in the editor (product owner request, 2026-12-17)
- Resolves the BACKLOG items "World expansion UI" (T-07) and "Scene view UI to expand the extent". The World window has
  a new tab **World Extent** with two tools: *Add Tiles* (`ExpandWorldTool`) and *Remove Tiles* (`ShrinkWorldTool`).
  The unit is the extent **tile** (P-6, 64/128/256 m), not the bake chunk: the extent is made of tiles, chunks are a
  bake subdivision of them.
- Ghosts: every free tile that touches the extent at a side **or a corner** (8-neighbourhood, so corners of a
  rectangle can be filled in one click). Each ghost is drawn at the mean surface height where it meets the extent
  (sampled once per extent or field change), so it sits next to the terrain it joins; picked by a ray–plane test.
- Adding is `TileOperations.AddTile` (T07-3, blend width setting, default 32 m) with an `IFieldEditRecorder`: every
  brick the generator writes is captured first, so the terrain undo restores the empty space.
- **Removing deletes data** (answer to "removing tiles needs a decision on deleting their data files"): every brick in
  the tile's columns is removed from the field (so a re-added tile starts clean), the tile's foliage tile is dropped,
  placed objects whose pivot lies on the tile are destroyed, and zones whose shapes are all centred on the tile are
  deleted. Protection volumes and map markers stay (they are not tied to terrain). Saving deletes the tile's terrain and
  foliage files. A dialog lists the counts and asks first; the last tile cannot be removed.
- Both are **one Unity undo step**: the asset's tile list (`Undo.RecordObject`), terrain bricks (`FieldUndoStack`),
  foliage (`FoliageUndoStack`, joined), objects (`Undo.DestroyObjectImmediate`) and zones, collapsed into one group as
  in the region commands. `Editor.Core.ExtentUndoSync` (a world service created on load) re-syncs the native
  `TileExtent` from the asset after undo and redo (`AuthoringContext.SyncExtent`).
- Meshes along a changed border are rebuilt by marking the tile plus a one-brick ring dirty
  (`TileOperations.MarkBorderDirty`), so the open edge moves with the extent.
- The world asset is saved together with the world data (scene save, World window Save, Play Mode, domain reload), so
  the tile list on disk matches the data files.

### X-2 · Foliage and object view layers (editor only)
- Two new `IEditorLayerToggle`s, shown in the Foliage and Objects tabs and in the View card of the Debug tab:
  - **Foliage** hides the editor foliage view (`EditorFoliageView.LayerVisible`, combined with the Streaming Preview
    in `EditorWorldHost`). Data and painting are untouched.
  - **Objects** hides every `WorldObject` through Unity's **Scene visibility** (`SceneVisibilityManager`), which
    affects only the Scene view: Game view, Play Mode, bakes and builds still see the objects. Objects placed while the
    layer is hidden are hidden too (re-applied on hierarchy change). Unity stores Scene visibility across sessions while
    the layer state is session-only, so an EditorPrefs flag remembers that this layer hid them and the next session
    shows them again.
- Both are part of the *Interior Only* preset now (the layer docs of T-15 planned this).
