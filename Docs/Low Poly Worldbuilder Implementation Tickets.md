# Low Poly Worldbuilder: Implementation Tickets

*Companion to the Requirements Specification v1.0 · Unity 6 (6000.x), URP · Internal tool first, package-ready later*

## 1. How to Use This Document

This document breaks the Requirements Specification into **independent, reviewable tickets** for an implementation agent. Each ticket builds on earlier ones, adds one isolated piece of functionality, and ends at a **review gate**: a concrete list of things a human can run, click and measure before the next ticket starts.

**Ticket anatomy**

- **Depends on:** tickets that must be finished and approved first.
- **Covers:** requirement IDs from the Requirements Specification (for example TC-06, ST-18). The agent must read those requirements before starting.
- **Scope:** exactly what to build. Anything not listed is out of scope.
- **Architecture:** suggested classes, namespaces, data layout and approach. These are strong suggestions. The agent may deviate only if it records the reason in `DECISIONS.md` (see the change rules below).
- **Review gate:** automated tests plus a manual demo script. The ticket is done only when every item passes.

**Rules for the implementation agent**

1. Work on one ticket at a time, in order. Do not start a ticket whose dependencies are not approved.
2. Stay inside the ticket scope. If something outside the scope is missing, add a note to `BACKLOG.md` instead of building it.
3. **Definition of done** for every ticket: code compiles without warnings; the ticket’s EditMode/PlayMode tests pass; earlier tests still pass; a demo scene exists at `Assets/LowPolyWorldbuilder/Samples/Tickets/T-XX/` *(from T-13 on: a "How to use" description in the CHANGELOG entry instead, DECISIONS P-8)*; public types have XML documentation; a `CHANGELOG.md` entry is added; no per-frame GC allocations in runtime code; no new assembly definitions.
4. **Contract changes:** the shared contracts in section 3 are the spine of the project. If a ticket needs to change one, the agent writes a short *Contract Change Note* in `DECISIONS.md` (what, why, which earlier tickets are affected) and updates the affected code and tests in the same ticket. The reviewer must approve the note.
5. Prefer the simplest implementation that meets the review gate. Performance work beyond the gate belongs to T-43.

**Phases**

- **Phase 0 Foundation:** T-00 to T-02
- **Phase 1 Terrain core and sculpting:** T-03 to T-15
- **Phase 2 Bake and runtime core:** T-16 to T-22
- **Phase 3 Foliage and wind:** T-23 to T-28
- **Phase 4 Objects, dynamics and gameplay integration:** T-29 to T-33
- **Phase 5 Zones and map:** T-34 to T-37
- **Phase 6 Advanced tools, hardening and packaging:** T-38 to T-45

A coverage matrix mapping requirement groups to tickets is at the end of this document.

## 2. Project Structure and Conventions

### 2.1 Folder layout (internal tool, package-ready)

The tool lives in one folder that mirrors the Unity package layout. Moving it to `Packages/` later is a mechanical step (T-45). **User world data never lives inside this folder**, so the folder can be replaced by a package without touching user content.

```
Assets/
  LowPolyWorldbuilder/            (the tool; later becomes the package root)
    Runtime/                      (assembly: LowPolyWorldbuilder.Runtime)
      Core/  Data/  Terrain/  Streaming/  Baking/  Foliage/
      Objects/  Dynamics/  Elements/  Wind/  Zones/  Maps/
      Settings/  Debugging/  Api/
    Editor/                       (assembly: LowPolyWorldbuilder.Editor)
      Core/  Brushes/  Tools/  Painting/  Baking/  Windows/  Inspectors/
    Shaders/                      (HLSL includes, shaders, Shader Graph subgraphs)
    Resources/LowPolyWorldbuilder/ (WorldResources.asset: shaders, default materials)
    Tests/EditMode/  Tests/PlayMode/
    Samples/Tickets/              (one demo scene per ticket; later Samples~)
    Documentation/                (later Documentation~)
    DECISIONS.md  BACKLOG.md  CHANGELOG.md
  _WorldData/                     (user content: World assets, baked output settings)
```

### 2.2 Assemblies

As requested, there are **no per-module assemblies**. Modularity comes from namespaces and folders only. Unity does not allow test assemblies to reference code in the default predefined assembly, so the minimum set of assemblies is:

- `LowPolyWorldbuilder.Runtime` (all runtime code, `allowUnsafeCode` on)
- `LowPolyWorldbuilder.Editor` (all editor code, Editor platform only)
- `LowPolyWorldbuilder.Tests.EditMode` and `LowPolyWorldbuilder.Tests.PlayMode`

No other assembly definitions may be added. This is also the final shape for the package (T-45).

### 2.3 Namespaces and allowed dependencies

The root namespace is `LowPolyWorldbuilder`. The public API a game developer uses sits directly in the root namespace.

- `LowPolyWorldbuilder`: `WorldManager`, `WorldInstance`, `WorldAsset`, `WorldLoadOptions` (public API root)
- `.Core`: math helpers, hashing, noise, RNG, pooling, native memory tracking, frame budget, logging
- `.Data`: world data store, tile files, binary formats, versioning and migration
- `.Terrain` with `.Terrain.Fields`, `.Terrain.Meshing`, `.Terrain.Materials`, `.Terrain.Lod`, `.Terrain.Collision`
- `.Streaming`: chunk grid, chunk sources, streamer, layers
- `.Baking`: runtime-side chunk archive format and readers
- `.Foliage`, `.Objects`, `.Dynamics`, `.Elements`, `.Wind`, `.Zones`, `.Maps`, `.Settings`, `.Debugging`
- `.Editor` with `.Editor.Brushes`, `.Editor.Tools`, `.Editor.Painting`, `.Editor.Baking`, `.Editor.Windows`, `.Editor.Inspectors`

**Dependency direction (enforced by a test in T-00):**

`Core` ← `Data` ← `Terrain` ← `Streaming` ← (`Foliage`, `Objects`, `Dynamics`, `Elements`) ← root API. `Wind`, `Zones`, `Maps` and `Settings` depend only on `Core` and `Data`. Runtime namespaces never reference `.Editor`. `.Editor` may reference everything.

### 2.4 Coding conventions

- All heavy loops are **Burst-compiled jobs** using `Unity.Mathematics` and blittable structs. No managed allocations in hot paths.
- Native memory is owned by classes implementing `IDisposable`, and allocated through `NativeScope` (T-01), which reports leaks in tests.
- **No static mutable state** except the instance registry inside `WorldManager` (PK-04). Everything else hangs off a `WorldInstance`.
- All randomness goes through `Core.Rng` with explicit seeds (deterministic bake, NF-Q02).
- Public API runs on the main thread unless documented otherwise. Background work uses jobs or `Awaitable.BackgroundThreadAsync`.
- Package-ready: no hard-coded `Assets/LowPolyWorldbuilder` paths. Use `Core.PackagePaths` (resolves the tool root at runtime in the editor) and the `WorldResources` asset for shader and material references.

## 3. Shared Architecture Contracts

These contracts are the spine. Tickets extend them; they do not silently change them.

### 3.1 Units and coordinates

- World units are metres. `VoxelSize` is a per-world float (default 2 m).
- **Voxel coordinate:** `int3`. World position = voxel × VoxelSize.
- **Brick coordinate:** `int3`, where `brick = floorDiv(voxel, BrickSize)`. `BrickSize` is a compile-time constant in `Terrain.Fields.FieldConstants`, decided in T-02 (candidates 16 and 32).
- **Chunk coordinate:** `int2` (x, z) from `ChunkGrid`, anchored at world origin; negative values allowed. **Section index:** `int` along Y within a chunk.
- Always use `CoordMath.FloorDiv/FloorMod` for negative coordinates, never `/` or `%`.

### 3.2 Field data model

- `TerrainField` holds a sparse map from brick coordinate to `Brick`. A `Brick` is either **uniform** (one `Voxel` value, no array) or **dense** (a `NativeArray<Voxel>` of BrickSize³). Dense bricks that become uniform are collapsed automatically.
- `Voxel` (6 bytes): `short Distance` (clamped, quantised signed distance; negative = solid), `byte MatA`, `byte MatB`, `byte Blend` (0–255 blend of MatB over MatA), `byte Tint`.
- Reads go through `FieldSampler` (`Sample`, `SampleGradient`, trilinear). Writes go through `FieldOp` jobs (T-09) or low-level `SetVoxel` used by tests and tools internals. Both mark bricks dirty in `DirtyTracker`.
- Jobs receive a read-only `FieldSnapshot` (struct of native containers), never the managed `TerrainField`.

### 3.3 Chunk model and content layers

- `ChunkGrid` converts between world positions, chunk coordinates and section indices for the current chunk size.
- Runtime content is organised as **layers**: each implements `IChunkLayer` (`Load(ChunkPayload)`, `Activate()`, `Deactivate()`, `Release()`). Planned layers: `TerrainVisualLayer`, `TerrainCollisionLayer`, `FoliageLayer`, `ObjectLayer`, `DynamicSpawnLayer`, `ElementLayer`.
- The `ChunkStreamer` drives layers using one radius per layer (`LayerRadii`) and a shared state machine (Unloaded → Queued → Loading → Ready → Active → Unloading). Adding a feature to the runtime means adding a layer, never editing the streamer’s core loop.

### 3.4 Chunk sources: one pipeline for editor and runtime

- `IChunkSource` provides payload for a chunk and layer set: `Awaitable<ChunkPayload> LoadAsync(ChunkCoord, LayerMask, CancellationToken)`.
- `BakedChunkSource` reads the baked archive (runtime and Play Mode). `LiveChunkSource` builds payloads from the authoring field on demand (editor Scene view). Because both feed the same layers and renderers, the editor shows what ships (product principle 4).

### 3.5 WorldInstance and modules

- `WorldInstance` owns: settings, `ChunkGrid`, the active `IChunkSource`, the `ChunkStreamer`, the layer list and the feature modules.
- Each feature module implements `IWorldModule` (`Init(WorldInstance)`, `Tick(float dt)`, `Shutdown()`) and is exposed as a property (`world.Terrain`, `world.Foliage`, `world.Zones`, `world.Wind`, `world.Dynamics`, `world.Map`, `world.State`, `world.Settings`, `world.Debug`). Modules are registered in `WorldInstance.CreateDefaultModules()`.

### 3.6 Persistence

- A world is a `WorldAsset` (ScriptableObject) plus a sibling data folder `<WorldName>.worlddata/` containing tile files: `terrain/tile_x_z.lpwt`, `foliage/tile_x_z.lpwf`, `zones.lpwz`, `map.lpwm`.
- Every file starts with a header (magic, format version, CRC32). Writes are atomic (temp file, then replace, keeping a `.bak`). Format migration goes through `IFormatMigrator`.
- Compression uses `System.IO.Compression.DeflateStream` (fast level) on a per-brick or per-block basis so reads stay random-access.
- Baked runtime data is a separate **chunk archive** (T-16): an index plus per-chunk blobs, readable with async file IO.

### 3.7 Undo

- Unity’s Undo system cannot hold large native data. The pattern is: a small `WorldUndoProxy` ScriptableObject with an integer revision is registered with `Undo.RecordObject`; the real data change is stored as a compressed **brick delta** in `FieldUndoStack`. On `Undo.undoRedoPerformed` the stack compares revisions and applies or reverts the matching delta, marking bricks dirty. One stroke equals one revision. The same proxy pattern is reused for foliage, objects and zones.

### 3.8 Vertex format

`TerrainVertex`: position (float3 in editor; quantised relative to chunk origin when baked), normal (packed), colour channel carrying `MatA`, `MatB`, `Blend`, `Tint` as four unorm8 values. No UVs. Shaders decode materials from the colour channel and use triplanar mapping.

## 4. Tickets: Phase 0 Foundation

### T-00 · Project skeleton and conventions

**Depends on:** none · **Covers:** PK-01 (partial), PK-03, PK-04, NF-T05

**Scope**

- Create the folder layout from 2.1 and the four assembly definitions from 2.2 (nothing else).
- Reference Burst, Mathematics, Collections and URP; set `allowUnsafeCode` on the runtime assembly.
- Add `DECISIONS.md`, `BACKLOG.md`, `CHANGELOG.md`, `.editorconfig`, and namespace stub files so every namespace in 2.3 exists.
- Add `Core.WorldLog` (leveled logging with a prefix), `Core.PackagePaths`, and an empty `WorldResources` ScriptableObject at `Resources/LowPolyWorldbuilder/`.
- Add `WorldManager` containing only the static instance registry (`Register`, `Unregister`, `Instances`), cleared on domain reload and Play Mode exit.
- Add a command-line test script (`run_tests.sh`/`.ps1`) for both suites.

**Architecture**

- `ArchitectureTests` (EditMode) scans all source files for `using LowPolyWorldbuilder.*` directives and fails when a file violates the dependency direction in 2.3 or when a runtime file references `.Editor`. It also fails if any `.asmdef` other than the four allowed exists.

**Review gate**

- Project compiles in Unity 6 with URP, with zero warnings.
- Both test suites run from the command line and pass (one trivial test each plus `ArchitectureTests`).
- Introducing a forbidden `using` makes `ArchitectureTests` fail (reviewer verifies once).

### T-01 · Core primitives

**Depends on:** T-00 · **Covers:** NF-Q02, NF-P08, PK-04

**Scope**

- `CoordMath` (`FloorDiv`, `FloorMod`, brick/voxel/world conversions, Morton index), `Aabb` helpers, `ChunkCoord` (`int2`).
- `Rng` (PCG-style, seedable, Burst-compatible) and `Hash` functions (`Hash32(int3, seed)`).
- `Noise` (Burst-safe 3D Perlin, ridged, Voronoi, domain warp), all deterministic and platform-independent.
- `ObjectPool<T>`, `MinHeap<T>` (for streaming priority), `FrameBudget` (stopwatch-based time slice).
- `NativeScope`: tracks native allocations by tag and exposes `AssertNoLeaks()` for tests.

**Architecture**

- Keep these as small, dependency-free types in `Core`. Noise and hashing must produce bit-identical results across Mono and IL2CPP, so avoid `System.Random` and `Mathf` randomness.

**Review gate**

- Unit tests: negative-coordinate floor division, Morton round-trip, hash and noise determinism (golden values stored in the test), noise value ranges, pool reuse without allocation, `NativeScope` detects a deliberately leaked allocation.

### T-02 · Sparse terrain field

**Depends on:** T-01 · **Covers:** TR-01, TR-02, MP-31 (storage), TC-02 (storage side)

**Scope**

- `Terrain.Fields`: `FieldConstants`, `Voxel`, `Brick` (uniform or dense), `TerrainField`, `FieldSampler` (point, gradient, trilinear), `DirtyTracker`, `FieldSnapshot`, and bounds tracking (union of non-uniform bricks).
- Automatic uniform collapse and expansion, and `EnsureBrick` so writing anywhere creates data (unbounded world).
- A benchmark harness comparing BrickSize 16 and 32 for memory and access cost on a synthetic 4 × 4 km world at 2 m resolution (flat ground, noise hills, 50 spherical caves). Choose one and record it in `DECISIONS.md`. The Requirements Specification lists 32³ as a starting value; update it if 16³ wins.

**Architecture**

- Store dense bricks in one pooled native allocation per brick, and the brick table as `NativeParallelHashMap<int3, int>` indexing into a brick array. Keep a managed facade (`TerrainField`) that hands out `FieldSnapshot` views to jobs.
- The distance value is clamped to about ±2 voxels and quantised to `short`, so only the surface band carries information.

**Review gate**

- Tests: get/set across brick borders in all eight sign octants, uniform collapse and expansion, gradient accuracy against an analytic sphere, no leaks.
- Benchmark report committed; the synthetic 4 × 4 km field uses less than 1 GB (TR-02).

## 5. Tickets: Phase 1 Terrain Core and Sculpting

### T-03 · Surface Nets mesher

**Depends on:** T-02 · **Covers:** TC-06, TC-05 (jitter parameter), TC-23 (vertex format)

**Scope**

- `Terrain.Meshing.SurfaceNetsMesher`: a Burst job that turns a brick-aligned region of a `FieldSnapshot` into a mesh. It reads one voxel of padding from neighbouring bricks so adjacent bricks produce identical vertices on shared borders.
- Output `MeshBuildResult` (native vertex and index lists) using the `TerrainVertex` layout from 3.8. Materials are copied from the voxels around each vertex.
- Normals from the field gradient (smooth normals). Faceted shading is done in the shader (T-05), so vertices stay shared.
- Seeded vertex jitter parameter (0–1) and removal of degenerate triangles.
- `MeshUploader`: converts a result to a `UnityEngine.Mesh` with `SetVertexBufferData` and `SetIndexBufferData`, no managed intermediate arrays.

**Architecture**

- Standard Surface Nets: one vertex per cell that straddles the surface, placed at the average of edge crossings, with quads split along the shorter diagonal.
- Keep the mesher stateless and pure: `Build(in FieldSnapshot, int3 brickMin, int3 brickMax, in MeshSettings) → MeshBuildResult`. LOD and chunk logic are added later (T-19) without changing this signature, by passing a `lod` field in `MeshSettings` that defaults to 0.

**Review gate**

- Demo scene displays a procedural sphere, torus and a noise terrain with a carved cave built directly in the field.
- Tests: closed shapes are watertight (every edge shared by exactly two triangles), no triangle has zero area, meshing a region as one piece versus brick by brick gives identical border vertices.
- Meshing one dense brick takes under 0.5 ms with Burst (record measured value).

### T-04 · Field mesh view and incremental remeshing

**Depends on:** T-03 · **Covers:** ST-20, TC-06

**Scope**

- `Terrain.Meshing.FieldMeshView`: renders a `TerrainField` in any scene (editor or play mode). It owns pooled `TerrainSectionRenderer` objects (GameObject with MeshFilter and MeshRenderer), one per dirty-tracked section.
- A remesh scheduler: consumes `DirtyTracker`, schedules mesher jobs for dirty sections and their border neighbours, limits mesh uploads per frame via `FrameBudget`, and prioritises sections nearest the camera.
- Sections are groups of bricks (configurable, default one brick) so this class does not depend on the chunk model.

**Architecture**

- `FieldMeshView` exposes `OnSectionMeshed(sectionCoord, Mesh)` so later layers (collision, editor picking) can subscribe.
- Renderers are created with `HideFlags` supplied by the host, so the editor can hide them from the hierarchy and the scene file.

**Review gate**

- Demo: a script subtracts a moving sphere from the field every frame. Only affected sections remesh (counter shown on screen), and the demo holds 60 FPS.
- No visible cracks between sections while the sphere crosses section borders.
- Stopping the demo releases all pooled objects and native memory (no leaks).

### T-05 · Terrain shader v1 (URP)

**Depends on:** T-03 · **Covers:** TC-04, TC-20 (partial), TC-21, TC-23

**Scope**

- `Shaders/Terrain/LPWTerrain.shader`: a custom URP HLSL shader with ForwardLit, ShadowCaster, DepthOnly and DepthNormals passes.
- Shading style selected by a material property (not a keyword), so switching is instant: **Faceted** (normal from screen-space derivatives of world position), **Smooth** (vertex normal), **Hybrid** (angle threshold property).
- Decodes `MatA`, `MatB`, `Blend`, `Tint` from the vertex colour and looks up colours from a 32×1 **palette lookup texture** (`_LPW_PaletteTex`, set globally). Textures arrive in T-13.
- Fog, main light and additional lights, shadows received and cast.

**Architecture**

- Put shared code in `Shaders/Include/LPWCommon.hlsl` (vertex decode, palette lookup, shading helpers) so later shaders (foliage, wind) reuse it.
- Keep everything inside one `CBUFFER` per material for SRP Batcher compatibility. Global values use `Shader.SetGlobal*` through `Terrain.Materials.PaletteBinder` (stub in this ticket).

**Review gate**

- Demo shows the T-03 shapes with a test palette. Switching Faceted/Smooth/Hybrid is instant with no remesh.
- Frame Debugger shows SRP Batcher batches; shadows are cast and received; works in Forward and Forward+ URP renderers.

### T-06 · World asset and data store

**Depends on:** T-02 · **Covers:** WA-01, WA-06, WA-07 (settings), DS-01 to DS-04, NF-Q01

**Scope**

- `WorldAsset` (ScriptableObject): GUID, voxel size, chunk size (stored now, used from T-16), shading defaults, and a reference to the data folder.
- `Data.WorldDataStore`: creates and manages `<WorldName>.worlddata/`, reads and writes terrain tile files (256 × 256 m footprint) with the header, CRC32, per-brick Deflate compression, atomic writes with `.bak`, and dirty-tile tracking.
- `Data.IFormatMigrator` and a version registry; one dummy migration used by the test.
- Menu: *Assets > Create > Low Poly Worldbuilder > World*.

**Architecture**

- The tile file contains a brick table (coordinate, offset, length, flags) followed by compressed brick blobs, so single bricks can be read without decompressing the tile.
- `WorldDataStore.LoadTile(int2)` and `SaveDirtyTiles()` operate on a `TerrainField` through `FieldSnapshot` import/export, never on private brick internals.

**Review gate**

- Create a world asset, fill it with the synthetic field from T-02, save, trigger a domain reload, load: the field hash is identical.
- Simulated crash during a write (test kills the write after the temp file is created) leaves the previous version intact.
- A deliberately bumped format version triggers the dummy migrator and loads correctly.

### T-07 · World scene, editor world view and setup wizard

**Depends on:** T-04, T-05, T-06 · **Covers:** WA-02, WA-03, WA-04 (Empty, Flat), UX-02 (partial), UX-04 (partial), CH-06 (grid overlay)

**Scope**

- `WorldAuthoring` MonoBehaviour on a scene root named `World`, referencing a `WorldAsset`.
- `Editor.Core.EditorWorldHost`: loads tiles through `WorldDataStore`, creates a `FieldMeshView` with hidden, non-saved renderers, and keeps it alive in Edit Mode and Play Mode. Loads all tiles for now; view-distance streaming arrives in T-17 and T-22.
- Setup wizard (EditorWindow): choose a name, resolution preset (Chunky 4 m, Low Poly 2 m, Medium 1 m, Fine 0.5 m), chunk size, starting state (Empty or Flat at height h). It creates the asset, data folder and a scene with the `World` root.
- Scene view overlay: statistics (bricks, triangles), toggleable chunk grid overlay and world bounds gizmo.

**Architecture**

- The host is the only place that knows about Edit Mode versus Play Mode. Tools later talk to an `AuthoringContext` (field, dirty tracker, data store, undo) exposed by the host.
- Terrain data is never serialised into the scene. The scene stores only the `WorldAuthoring` component and a reference.

**Review gate**

- A new world is created through the wizard in under one minute and shows flat ground.
- Close and reopen the scene: the ground reloads. The scene file is under 50 KB and contains no mesh data.
- Grid and bounds overlays toggle correctly. Entering Play Mode keeps the terrain visible without errors.

### T-08 · Brush engine and field picking

**Depends on:** T-07 · **Covers:** BR-01 to BR-06, BR-08, ST-21

**Scope**

- `Terrain.Fields.FieldRaycaster` (runtime): ray versus field by stepping through bricks (3D DDA, skipping uniform bricks) and sphere-tracing inside dense bricks. Returns `FieldHit` (position, normal, distance).
- `Editor.Brushes`: `BrushDefinition` (ScriptableObject: shape Sphere/Cylinder/Box/Image, falloff curve baked into a 256-entry lookup, spacing, rotation, jitter), `BrushState`, and `BrushStrokeSampler` which emits dabs at a fixed spacing along the cursor path, independent of mouse speed.
- `Editor.Tools.WorldTool` base class (derives from `EditorTool`) with the stroke lifecycle `StrokeBegin`, `Dab`, `StrokeEnd`, and cursor drawing in the Scene view (disc, volume wireframe and falloff ring).
- Overlay for brush settings (UI Toolkit) and shortcuts via `[Shortcut]` for size, strength, invert (Ctrl) and smooth (Shift).
- The default brush library as assets: Soft Round, Hard Round, Rocky, Ridge, Crater, Plateau, Cliff Chisel, Smooth Blob.

**Architecture**

- Brush shape evaluation is a pure function `float BrushWeight(float3 localPos, in BrushShape)` in `Terrain.Fields` so jobs in T-09 can call it from Burst code. The editor-side `BrushDefinition` converts to that blittable struct.

**Review gate**

- With a test brush tool selected, the cursor follows the terrain surface, including the inside of an overhang and cave in the test scene.
- Unit tests: the stroke sampler produces identical dab positions for the same path sampled at different speeds; raycast results match an analytic sphere to within one voxel.
- Raycast cost is under 0.2 ms on the synthetic 4 × 4 km world.

### T-09 · Field operations, undo and first sculpt tools

**Depends on:** T-08 · **Covers:** ST-01, ST-02, ST-16, ST-17, ST-18, ST-19, ST-20, ST-22

**Scope**

- `Terrain.Fields.Ops`: `interface IFieldOp { Aabb Bounds { get; } Voxel Apply(float3 worldPos, in Voxel current); }` and a generic Burst job `FieldOpJob<TOp>` that applies an op to every voxel in the affected bricks, allocating bricks on demand and collapsing uniform ones afterwards.
- `SdfCombine` helpers (smooth union, smooth difference, with a *Blend* parameter) and a `FieldRenormalizer` (limited-iteration sweep around the edited region) so the field stays well behaved.
- **Material inheritance (ST-17):** newly solid voxels copy the material of the nearest existing surface voxel unless an *Active material override* is set (the override is wired up in T-14).
- `Editor.Core.FieldUndoStack` and `WorldUndoProxy` as described in 3.7: compressed brick deltas, depth limit 100 steps or 512 MB.
- Tools: **Raise/Lower** (push along averaged normal or world up) and **Smooth** (volume-preserving option).

**Architecture**

- `BrushOp : IFieldOp` combines a `BrushShape`, falloff, strength, mode and the smooth-union parameter. All later tools in this phase implement `IFieldOp` rather than touching bricks directly.
- A stroke is one undo revision. The dirty tracker feeds T-04’s remesh scheduler automatically.

**Review gate**

- A brush of up to 16 voxels shows its result within 50 ms of each dab (timing shown in the HUD). Larger brushes show partial results progressively. The editor never blocks more than 100 ms.
- 200 strokes followed by 200 undos restores the field bit-exactly (hash comparison).
- Fuzz test: 1,000 random ops never produce NaN or infinite values, and the mesh of a closed solid stays watertight.

### T-10 · Flatten, Level, Extrude and Undercut

**Depends on:** T-09 · **Covers:** ST-03, ST-04, ST-05, ST-06

**Scope**

- **Flatten:** plane defined by the first click (position and normal, or horizontal), modes cut, fill, both, with a gizmo to adjust the plane while the stroke is active.
- **Level:** absolute height from a numeric value or an eyedropper, with optional range clamp.
- **Extrude:** drag from the surface to pull terrain along the normal, view direction or an axis; drag distance sets length, falloff shapes the profile.
- **Undercut:** carves horizontally into a wall, following the reversed normal, with an optional lip.

**Architecture**

- `PlaneOp`, `HeightOp`, `SweptOp` (a smooth union of a sphere swept along a capsule path, used by Extrude and Undercut). All are `IFieldOp` structs in `Terrain.Fields.Ops`; the four tools live in `Editor.Tools` and only translate mouse input into op parameters.

**Review gate**

- In the cliff-wall test scene: Extrude makes a ledge, Undercut makes an overhang, Flatten produces a plane within one voxel, Level sets a target height. Each is one undo step.
- Screenshots of each result are committed with the demo scene for the review.

### T-11 · Path editor and Cave tool

**Depends on:** T-10 · **Covers:** ST-08, BR-07 (air placement)

**Scope**

- `Editor.Tools.PathEditor`: a small, self-contained 3D path editor (add, move, insert, delete nodes with handles; per-node radius). It does not depend on the Splines package.
- **Cave tool** with four modes: Tunnel (path, radius, radius noise, wobble, floor flattening), Chamber (noisy ellipsoid), Entrance (carve inward along the view direction from the surface), Freehand (subtract with noise).
- **Air placement:** when the cursor ray hits nothing, place the brush at an adjustable depth along the view ray.
- Preview before commit, then one undo step on commit.

**Architecture**

- `Terrain.Fields.Ops.CapsuleSweepOp` evaluates the distance to a polyline with radius interpolation and adds domain-warped 3D noise (`Core.Noise`) to the radius. A floor term lifts the lowest part of the tube toward a flat walkable plane.
- **Preview** runs the same op on a temporary copy of only the affected bricks (`FieldPreviewLayer`), meshed by the standard mesher and drawn as an overlay. Commit applies the op to the real field.

**Review gate**

- A 60 m tunnel is drawn under the test mountain. Walls look natural, the floor is walkable (slope within the configured limit), and the path stays editable until commit.
- Preview updates in under 100 ms per handle drag. Commit is undoable.

### T-12 · Cliff tool

**Depends on:** T-11 · **Covers:** ST-07

**Scope**

- Draw a curve on the terrain with the `PathEditor`. The tool builds a cliff face along it with adjustable height, face angle, roughness, strata (ledges) and a talus (rubble slope) at the base. Live preview, then commit.

**Architecture**

- `CliffOp : IFieldOp` builds a local frame along the curve and lifts one side with a steepened sigmoid height profile. Strata are produced by quantising height with a smooth step; roughness is ridged noise; talus is a slope-limited smoothing term near the base.

**Review gate**

- Drawing a 100 m curve on gentle terrain yields a believable cliff with ledges in one preview-and-commit cycle, using default parameters only. Preview in under 100 ms; commit is undoable.

### T-13 · Material palette and triplanar terrain shader

**Depends on:** T-12 · **Covers:** MP-01, MP-02, MP-03, TC-20, MP-31

**Scope**

- `Terrain.Materials.MaterialPalette` (ScriptableObject): up to 32 entries with name, type (solid colour or textured), tint, albedo, optional normal and mask textures, triplanar scale and sharpness, surface type tag, and optional separate top/side settings with a blend angle.
- `PaletteBinder` builds a `Texture2DArray` per texture kind plus a lookup texture for entry parameters, and sets them as globals. It works in editor and at runtime.
- Terrain shader upgrade: triplanar sampling from the arrays, top/side variants, blending of up to two stored materials per voxel (the third and fourth blend slots are reserved), and a `_LPW_BlendMode` property that switches **Blended** and **Hard-Edged** instantly (Hard-Edged picks the dominant material per triangle using a flat-interpolated value).
- Palette inspector built with UI Toolkit, and the palette reference on `WorldAsset`.

**Architecture**

- Finalise the `Tint` byte encoding (suggest 4-bit brightness and 4-bit hue shift) and record it in `DECISIONS.md`.
- All palette data stays in global shader properties so the SRP Batcher stays valid for all terrain renderers.

**Review gate**

- Swap textures and solid colours in the palette and see the demo terrain update immediately.
- Switching Blended and Hard-Edged is instant. No stretching on vertical cliffs or cave ceilings. SRP Batcher still active.

### T-14 · Material paint tools

**Depends on:** T-13 · **Covers:** MP-04, MP-10, MP-11, MP-12, ST-17 (override), MP-30

**Scope**

- `PaintOp : IFieldOp` writes `MatA`, `MatB`, `Blend` and `Tint` only on voxels within the surface band inside the brush volume. Blending keeps the two strongest materials: the new material is blended in by opacity × falloff, and the weakest existing material is dropped.
- Tools: **Paint**, **Erase** (reset to base material), **Replace** (A to B only where A exists), **Smooth** (blend relaxation), **Eyedropper**, **Fill**, and **Tint paint**.
- **Surface filter:** *Camera-facing only* (gradient dot view direction plus an occlusion test with `FieldRaycaster`), *All surfaces in volume*, *By normal* (angle range around a chosen direction).
- **Fill:** flood fill across connected surface voxels with thresholds for normal angle, existing material and maximum distance.
- The *Active material override* used by sculpt tools (ST-17) is now selectable in the palette overlay.

**Architecture**

- Painting reuses `BrushStrokeSampler`, `BrushOp` shape evaluation and `FieldUndoStack` unchanged. Fill runs as a Burst job using a breadth-first search over a `NativeQueue<int3>` limited to the surface band.

**Review gate**

- On an overhang, default painting affects only camera-facing surfaces, while *All surfaces in volume* paints hidden surfaces. Fill respects the thresholds. All strokes undo.
- A 100 m brush stroke stays smooth, and painting the whole 4 × 4 km test field with Fill finishes asynchronously in under 10 seconds.

### T-15 · Cave painting workflow

**Depends on:** T-14 · **Covers:** MP-20, MP-21, MP-22, MP-23

**Scope**

- **Cutaway view:** `Editor.Painting.SectionViewController` with a plane or box gizmo, flip button and global shader properties (`_LPW_ClipPlane`, `_LPW_ClipBox`). The terrain shader discards fragments beyond the clip.
- **X-ray mode:** an editor-only terrain material variant that renders back faces and interior surfaces semi-transparently with dithering.
- **Isolation toggles:** an `IEditorLayerToggle` registry. Terrain registers now; foliage, objects and zones register in their own tickets.
- **Surface Classes command:** within a box region, assign materials to floors, walls and ceilings using angle thresholds, as one undoable operation.

**Architecture**

- Clip data is global and only active in the editor. The player build strips the clip code path with a shader keyword so there is no runtime cost.

**Review gate**

- In the cave test world, the floor, walls and ceiling of a 30 m cave are painted with at most three commands or strokes.
- Cutaway and x-ray toggle without remeshing. Builds contain no clip keyword variants.

## 6. Tickets: Phase 2 Bake and Runtime Core

### T-16 · Chunk grid and terrain bake pipeline

**Depends on:** T-15 · **Covers:** CH-01 to CH-05 (terrain), BK-01 to BK-04, BK-09, DS-05, WA-07

**Scope**

- `Streaming.ChunkGrid` (chunk size, position to chunk and section conversions, bounds, neighbour lookup).
- `Baking.ChunkArchive` (runtime-readable format) with a header, an index (chunk coordinate and layer to offset and length) and one blob per chunk and layer. Terrain blob v1 contains sections with quantised positions (relative to the section origin), packed normals, material colours and indices (16-bit when possible), Deflate-compressed.
- `Editor.Baking.WorldBaker`: finds dirty chunks by comparing a per-chunk content hash (hash of the source bricks plus bake settings) to a stored manifest, meshes each dirty chunk’s sections with one voxel of padding, writes blobs, and updates the manifest. The cache lives in `Library/LowPolyWorldbuilder/<worldGuid>/`.
- Runs in the background with a progress bar and cancel. Deterministic output order.
- Bake window tab (first version): Bake, Clean, progress, last bake statistics.

**Architecture**

- The baker is a pipeline of `IBakeStep` objects (`TerrainBakeStep` now; foliage, objects and others add steps later). Each step produces blobs for a chunk and registers a layer ID in the archive index.
- Changing chunk size only invalidates the manifest. It never writes source data.

**Review gate**

- Bake the synthetic 4 × 4 km world. Changing the chunk size from 64 m to 128 m and back leaves all source files byte-identical.
- Editing a single brick rebakes only the affected chunks (log shows counts). Two consecutive bakes of the same data are byte-identical.
- Full bake time of the synthetic world is recorded against BK-09.

### T-17 · Runtime load, unload and terrain streaming

**Depends on:** T-16 · **Covers:** RT-01 to RT-05, RT-07, RT-10, RT-11 (terrain visual), RT-13 to RT-15, RT-17, RT-18

**Scope**

- `WorldManager.LoadAsync(WorldAsset, WorldLoadOptions)` returning a `WorldInstance`, and `Unload`/`UnloadAsync`. `WorldInstance` initially has the settings, `ChunkGrid`, source, streamer and the terrain layer.
- `Streaming.ChunkStreamer`: the state machine from 3.3, a priority queue (distance and view direction), cancellation of obsolete requests, hysteresis, max concurrent loads, and a `FrameBudget` for main-thread work.
- `IInterestSource` and `InterestSet` (union of sources, each with its own `LayerRadii`).
- `BakedChunkSource`: reads blobs from the archive on a worker thread, decompresses and prepares `NativeArray` data off the main thread.
- `Terrain.TerrainVisualLayer`: creates pooled section renderers and uploads meshes with `SetVertexBufferData` within the frame budget.
- `Streaming.RuntimeContainer`: creates a dedicated additive scene for the world and removes it on unload. `WorldBootstrap` component for zero-code loading.

**Architecture**

- `LoadAsync` completes when all chunks within `ReadyRadius` reach the Active state; progress is the fraction of required chunks active.
- Pools: `SectionRendererPool` and a `MeshPool`. No `Instantiate` or `Destroy` after warm-up.
- Unload tears down in reverse: layers, streamer, source (closing file handles), pools, container scene, then `WorldManager.Unregister`.

**Review gate**

- A sample scene with a free-fly camera streams the baked world smoothly. `LoadAsync` completes only when the area around the camera is ready, and reports progress.
- 50 load/unload cycles return managed and native memory to baseline within 1% (automated PlayMode test).
- With a 2 ms budget, a profiler capture of a 5 km straight flight shows no streaming-related frame spike above 4 ms; the profiler shows zero GC allocations in the streaming path after warm-up.

### T-18 · Terrain collision and readiness API

**Depends on:** T-17 · **Covers:** TC-30, TC-31, TC-32, RT-11 (collision radius), RT-12

**Scope**

- `Terrain.Collision.TerrainCollisionLayer` with its own radius. For each section it builds a collider mesh (LOD0, or an optional coarser collision LOD), cooks it in a job, and assigns it to a pooled `MeshCollider` on the main thread within the frame budget.
- **Readiness API:** per-chunk flags (visual ready, collision ready), `world.IsAreaReady(position, radius, ReadyFlags)`, `world.WaitUntilReadyAsync(position, radius, flags)` and the `OnAreaReady` event.
- **Surface lookup:** the terrain blob gains a per-triangle dominant-material table (blob v2, with migration). `SurfaceLookup.GetMaterial(RaycastHit)` returns the palette entry and surface tag.
- Configurable collision layer and tag.

**Architecture**

- **Contract change to record in `DECISIONS.md`:** TC-30 and BK-03 describe cooked colliders prepared at bake time. Unity has no public API to store cooked collider data outside Mesh assets, so cooking runs in a job when the collision layer loads (using the job-safe `Physics.BakeMesh`; verify the exact signature in the installed Unity 6 version). The bake stores only the mesh and the triangle material table.
- Readiness is derived from layer state, not from polling colliders.

**Review gate**

- A grid of downward raycasts over the collision radius hits terrain wherever surface exists (no holes), including cave floors and ceilings.
- A rigidbody dropped into a freshly loaded area lands on the terrain; `IsAreaReady(..., Collision)` is false before and true after the colliders exist.
- `SurfaceLookup` returns the correct palette material on a painted test patch. Cooking never causes a main-thread spike above the budget.

### T-19 · Terrain LOD chain and seam handling

**Depends on:** T-18 · **Covers:** TC-10, TC-11, TC-12, TC-14

**Scope**

- Bake an LOD chain per chunk: LOD0 at authored resolution, each next level at double the voxel size (default 4 levels, configurable to 6). `MeshSettings.lod` from T-03 drives sampling stride.
- **Seam technique spike (first deliverable):** compare *skirts* (border vertices extruded downward along the surface) with *border-stitch variants* (the finer chunk border is meshed from the coarser lattice when its neighbour is coarser). Record the decision and measurements in `DECISIONS.md`, then implement the chosen technique. Skirts are the fallback.
- Runtime LOD selection per chunk by distance ring with hysteresis, plus dithered cross-fade between levels (`_LPW_LodFade`).
- Per-chunk distance culling uses the layer radii; frustum culling is handled by Unity renderers.

**Architecture**

- `Terrain.Lod.LodPolicy` maps chunk distance to a LOD index and exposes the LOD bias from settings. `TerrainVisualLayer` holds one mesh per LOD per section and swaps renderers, never re-meshing at runtime.

**Review gate**

- Automated test: for every adjacent chunk pair and every LOD pair in the synthetic world, the maximum gap between border geometries stays within the allowed tolerance. A rendered-image test looking along chunk borders finds no background pixels.
- LOD changes are not visibly popping with cross-fade enabled. Triangle counts per ring are shown in the debug HUD and stay within NF-P02.

### T-20 · Distant terrain proxy

**Depends on:** T-19 · **Covers:** TC-13

**Scope**

- Bake a merged ultra-coarse proxy per **far tile** (default 8 × 8 chunks) and keep all far tiles within the far distance resident for the whole session.
- Far tiles hide where nearer LODs fully cover them and use a small depth bias to avoid z-fighting.

**Architecture**

- `FarTerrainLayer` is always active, independent of chunk streaming. It loads its tiles at world load from a dedicated archive section.

**Review gate**

- Looking toward the horizon at 3 km shows the full world silhouette with no gaps between the loaded area and the proxy. Far terrain costs fewer than 30 draw calls and no visible z-fighting.

### T-21 · Settings, presets and Project Settings page

**Depends on:** T-17 · **Covers:** RT-40, RT-41, RT-42, UX-01 (partial), UX-06

**Scope**

- `Settings.WorldSettings` (defaults asset) and `WorldRuntimeSettings` (mutable mirror at `world.Settings`) with `OnSettingsChanged`. Fields now: layer radii, hysteresis, LOD bias, frame budget, max concurrent loads. Future tickets add fields through the same mechanism.
- `QualityPreset` assets (Low, Medium, High, Ultra), `ApplyPreset`, scalar helper `ViewDistanceScale`, JSON export and import, and a PlayerPrefs helper.
- A *Project Settings > Low Poly Worldbuilder* page (`SettingsProvider`) and inspector for `WorldSettings`.

**Architecture**

- Fields are plain public fields marked `[RuntimeAdjustable]`. A small reflection-built table (created once) powers the inspector, JSON and preset application, so new settings never need extra plumbing.

**Review gate**

- A demo UI changes radii and presets at runtime and the streamer reacts within a second. JSON round trip preserves all values (test). The Project Settings page shows and saves defaults.

### T-22 · Play Mode flow, build pipeline and streaming preview

**Depends on:** T-21 · **Covers:** BK-05, BK-06, BK-08, RT-05, RT-18, RT-53 (basic), UX-05, CH-06

**Scope**

- **Play Mode:** `WorldPlayModeBridge` runs an incremental bake before entering Play Mode (progress shown), then switches the world to `BakedChunkSource`. Entering Play Mode with an unchanged world adds under 3 seconds.
- **Streaming Preview:** in Edit Mode, simulate runtime streaming around the Scene camera or a chosen transform using the baked data, with the debug overlay.
- **Build:** `IPreprocessBuildWithReport` verifies or runs the bake and copies the archive to `StreamingAssets/LowPolyWorldbuilder/<guid>/`. `IProcessSceneWithReport` strips authoring components. A command-line entry point (`BakeCommand.Run`) for CI.
- `IWorldBakeProcessor` public interface with one sample implementation that logs per-chunk statistics.
- `Debugging.WorldDebugOverlay`: colours chunks by state and shows loaded counts, triangles, draw calls, memory and queue length, in Play Mode and Streaming Preview.

**Architecture**

- `BakedChunkSource` takes a path provider so the same code reads from `Library` in the editor and from `StreamingAssets` in builds.

**Review gate**

- Build a Windows player and run the sample scene: it streams identically to the editor. The command-line bake runs headless and produces a valid archive. The overlay shows correct chunk states while flying through the world.

## 7. Tickets: Phase 3 Foliage and Wind

### T-23 · Foliage data model, storage and bake

**Depends on:** T-22 · **Covers:** FO-01, FO-02, FO-03, FO-30, WI-03 (setting only), CH-05 (foliage)

**Scope**

- `Foliage.FoliageType` (ScriptableObject created from a prefab via a context menu) with all settings from FO-02, `FoliageVariant` (prefab, weight, overrides) and `FoliageSet` (types with ratios).
- `Foliage.FoliageMeshExtractor`: collects meshes, submeshes, materials and the LODGroup chain from a prefab into a `FoliageMeshSet` (ignores colliders and scripts).
- `Foliage.FoliageInstance` (24 bytes): `ushort3 position` (quantised inside a 256 m storage tile), `uint rotation` (packed quaternion), `byte3 scale` plus `byte flags` (bits 0–4 ground material index, bits 5–7 reserved), `ushort typeVariant`, `uint seed` (random per instance, also the stable instance ID within its tile), `uint packedNormal` (surface attachment direction).
- `FoliageGrid`: in-memory spatial hash (8 m cells) per storage tile for fast edit queries, plus `foliage/tile_x_z.lpwf` read/write in `WorldDataStore`.
- `FoliageBakeStep` (an `IBakeStep`): partitions instances into chunks, sorts them by type and variant, and writes a foliage blob with per-type runs.
- `Core.TransformVariation`: a shared struct (yaw, tilt, scale range, offset, align-to-normal) reused by objects later.
- A test utility to generate 1,000,000 random instances.

**Architecture**

- Foliage never creates GameObjects. Everything from authoring to runtime is `FoliageInstance` arrays plus type tables.

**Review gate**

- Create types from sample grass, bush and tree prefabs (the tree has a LODGroup). Generate 1 million instances, save, reload and bake: the blob is within 24 bytes per instance plus small overhead.
- Editing queries on the grid return correct neighbours. No GameObjects are created for instances.

### T-24 · Foliage rendering

**Depends on:** T-23 · **Covers:** FO-31, FO-32, FO-34, UX-04 (foliage stats)

**Scope**

- `Streaming.Instancing.InstanceBatchRenderer`: a `BatchRendererGroup` wrapper shared by foliage and (later) objects. It registers batches per chunk or editor cell, uploads instance data into `GraphicsBuffer`s, and implements `OnPerformCulling` with a Burst job that does frustum culling, distance culling, LOD selection per instance and density thinning, then writes draw commands. Shadow culling has its own distance.
- `Foliage.FoliageLayer : IChunkLayer` for runtime streaming (loads the foliage blob and registers batches).
- `Editor.Core.EditorFoliageView`: renders the in-memory `FoliageGrid` tiles in the Scene view using the same renderer, limited by the editor view distance.
- A basic foliage shader (`LPWFoliageLit`) written for **DOTS instancing** (required by BRG), based on the URP Lit conventions. Wind is added in T-27.
- Runtime density multiplier and per-type draw distance multipliers exposed as settings fields (T-21 mechanism).

**Architecture**

- The renderer lives in `Streaming.Instancing` only to respect the dependency direction in 2.3, so both `Foliage` and `Objects` can use it.
- Fallback documented in `DECISIONS.md`: `Graphics.RenderMeshInstanced` per chunk, if BRG proves unworkable in the installed Unity version (R-06).

**Review gate**

- A test scene shows at least 500,000 visible mixed instances (grass, bushes, trees with three LODs) at 60 FPS on the reference PC.
- Draw calls scale with types × LODs, not with chunk count (check in the Frame Debugger). Shadows work with their own distance.
- Changing the density multiplier changes the visible count deterministically (the same instances disappear and reappear). Streaming the foliage layer at runtime produces no per-frame GC allocations.

### T-25 · Foliage painting tools

**Depends on:** T-24 · **Covers:** FO-04, FO-10, FO-11

**Scope**

- Foliage palette overlay with thumbnails, search, multi-select, enable/disable per type and per-type brush overrides.
- **Paint:** density-aware top-up so repeated passes never pile up, independent of mouse speed, honouring slope, altitude, allowed-material mask and minimum spacing.
- **Erase** (all types or only selected), **Select/Move** with the transform gizmo, **Replace**, **Modify** (scale or rotate inside the brush), **Re-randomise**.
- Foliage undo through the proxy pattern in 3.7 (`FoliageUndoStack`).

**Architecture**

- Candidate positions come from a jittered grid whose jitter is seeded by `Hash(cell, typeId, worldSeed)`. A dab fills missing density by accepting candidates that are not already occupied (checked through `FoliageGrid`), so repeated passes are idempotent.
- Candidates are projected onto the surface in 3D by moving along the field gradient by the sampled distance, which works on slopes, walls and cave ceilings. Material mask and slope come from the surface point’s voxel and normal.
- The instance normal is stored in `packedNormal`; alignment percentage blends between world up and that normal.

**Review gate**

- Automated test: replaying the same stroke at two different speeds and with three passes gives a density within ±10% of the target.
- Grass hangs from a cave ceiling when *Align to surface* is 100%. Erase affects only selected types. Everything undoes, and a 20 m dab on a 100,000-instance area responds within 50 ms.

### T-26 · Foliage terrain following

**Depends on:** T-25 · **Covers:** FO-13

**Scope**

- `Foliage.FoliageConformer` runs at the end of every sculpt stroke that changed the field. It processes instances inside the stroke’s bounds in a Burst job:
  - surface within tolerance: keep
  - otherwise search along the stored normal (both directions) up to the snap distance (default 2 m)
  - otherwise search the nearest surface within a radius by gradient descent
  - otherwise remove
- Rotation updates toward the new normal according to the type’s alignment setting. Ground material index (`flags`) refreshes from the new surface.
- Toggles: per type and per session (*Update foliage on sculpt*).
- Conformance results are recorded in the same undo revision as the sculpt stroke, so one undo restores both.

**Architecture**

- `FieldUndoStack` raises a stroke-end event with the changed bounds. This is an additive extension of the T-09 contract. Record it in `DECISIONS.md`.

**Review gate**

- Automated test: 200 random sculpt operations on a field with 50,000 instances leave every instance within a quarter voxel of the surface and none inside solid.
- Carving a cave through a grass hillside leaves no floating or buried grass. Undo restores everything. Conformance of 10,000 affected instances takes under 20 ms.

### T-27 · Wind system

**Depends on:** T-24 · **Covers:** WI-01 to WI-08, FO-02 (wind mode), WI-05

**Scope**

- `Wind.WindSystem` module: global wind plus `WorldWindZone` components (box, sphere, global override; direction, speed, strength, turbulence, gust pulse, falloff, priority, blend mode). A registry packs up to 16 active zones into a global array each frame, only when changed, plus global time and a generated tileable noise texture (`_LPW_WindNoise`).
- `Shaders/Include/LPWWind.hlsl` with a function that displaces a vertex by wind for the modes Grass, Bush, Tree and Custom, using vertex colour masks (R = flexibility, G = phase). A Shader Graph subgraph wraps it. The foliage shader from T-24 gains wind, and a per-type Wind Mode material property.
- `FoliageMeshExtractor` generates a mask from height above the pivot when a mesh has no painted mask (option).
- CPU sampling API `world.Wind.Sample(position)`, using the same noise functions from `Core.Noise`.
- Wind quality levels (Off, Low, Medium, High) and simplified wind on far LODs.
- Editor: wind preview toggle (animated in the Scene view) and zone gizmos.

**Architecture**

- Wind is global shader data, so any material that includes `LPWWind.hlsl` reacts, including placed objects with wind-capable materials. Types with Wind Mode *None* do not call the function.

**Review gate**

- 100,000 wind-animated grass instances add no measurable CPU frame time (±0.1 ms).
- A rock and a tree placed in one zone: only the tree moves. Crossing a zone border changes the animation smoothly. The CPU sampler returns the expected direction and strength inside and outside zones (unit tests).

### T-28 · Foliage scatter rules, exclusion zones and ground colour

**Depends on:** T-26 · **Covers:** FO-14, FO-15, FO-35

**Scope**

- **Scatter by rules:** a region operation (box, polygon or whole world) for a type or set, with filters (material, slope, altitude), noise-based clumping and a seed. Deterministic and undoable.
- **Exclusion volumes:** a `FoliageExclusion` component (box or polygon) that blocks painting and scatter, and optionally removes existing instances inside.
- **Ground colour blending:** the foliage shader blends the base of grass and small plants toward the palette colour of the ground material stored in `flags`. A per-type strength setting controls it. Painting terrain materials refreshes the ground material index of nearby instances (hooked into the T-14 stroke-end event).

**Architecture**

- Scatter iterates surface-band voxels from the field in a Burst job and places candidates from a hashed jitter per voxel, so results do not depend on thread order.

**Review gate**

- Scattering the *Forest Floor* set over a 1 km² region twice with the same seed gives identical results (hash comparison). Exclusion volumes keep their area clear.
- Repainting the ground under grass changes the grass tint after the stroke. Undo works for all three features.

## 8. Tickets: Phase 4 Objects, Dynamics and Gameplay Integration

### T-29 · Placed objects: records, batching and instanced rendering

**Depends on:** T-24 · **Covers:** PO-02, PO-05 (Merged, Instanced), PO-06, PO-07, CH-05

**Scope**

- `Objects.WorldObject` component: stable GUID, batch mode (Auto, Merged, Instanced, GameObject), optional cull distance, grounded flag.
- Editor auto-adoption: GameObjects dropped under the `World` root (or the `Objects` child) receive `WorldObject`, with a short notice.
- `Objects.ObjectRecord` (guid, prefab reference, matrix, bounds, mode) and `ObjectCollector` that gathers records from the open World Scene at bake time.
- `ObjectBakeStep`: assigns each record to every chunk its bounds overlap (reference counted), classifies *Auto* objects with the heuristic from PO-05, and writes: merged meshes per chunk and material (static combine job), instance runs per prefab and LOD for instanced objects, and collider templates.
- `Objects.ObjectLayer` (partial): renders Merged and Instanced objects through `InstanceBatchRenderer` and standard renderers, honours LODGroups and cull distance, and creates pooled **collider proxies** from the collider templates inside the collision radius.

**Architecture**

- Multi-chunk objects use a global `ObjectInstanceTable` keyed by GUID with a reference count, so an object spanning chunks appears exactly once and stays while any overlapped chunk is active.
- Collider templates support Box, Sphere, Capsule and Mesh colliders. Proxies are plain GameObjects from a pool with the template applied.

**Review gate**

- Dragging a rock prefab onto the terrain and pressing Play shows it in the correct chunk, loading and unloading with it.
- 200 copies of the same rock bake to one instanced batch per LOD. An object spanning two chunks appears once and stays visible while either chunk is loaded. Colliders exist only inside the collision radius.

### T-30 · GameObject-mode objects, asset provider and world elements

**Depends on:** T-29 · **Covers:** PO-05 (GameObject), PO-09, PO-10, WE-01 to WE-08

**Scope**

- `IWorldAssetProvider` and the default `RegistryAssetProvider`, backed by a bake-generated `WorldPrefabRegistry` asset that references every prefab used by GameObject-mode objects (decision D-4).
- GameObject-mode objects: the bake stores prefab reference, transform, active state, layer and tag; the layer instantiates from pools, per prefab, when the chunk activates. One-off non-prefab GameObjects are baked into generated prefabs under `_WorldData`.
- `Elements.WorldElement` component (auto-added to lights, particle systems, VFX, volumes, audio, probes, decals) with a **load rule**: With chunk, By distance, Always. `ElementLayer` implements the rules, including by-distance loading independent of chunk membership.
- URP Volume handling (global volumes always loaded; local volumes load with chunks).
- `Elements.LightBudget`: caps active realtime lights and shadow-casting lights by priority and distance.
- Particle and VFX culling and optional prewarm, and ambient audio distance loading.
- Editor: elements always visible in the World Scene regardless of streaming.

**Review gate**

- A point light, a particle system, a local volume and an audio source placed in the World Scene appear and disappear with chunks in Play Mode. A large light with *By distance* loads when the player is near but outside its chunk.
- The light budget limits active shadow-casting lights to the configured number. Instantiating a GameObject-mode object uses the pool (no allocation after warm-up).

### T-31 · Object placement tool

**Depends on:** T-29 · **Covers:** PO-01, PO-03, PO-04, PO-08, FO-15 (clear under object)

**Scope**

- Object palette overlay (prefabs, weights, sets). Placement with ghost preview, surface raycast against terrain (`FieldRaycaster`) and other objects (`Physics.Raycast` in the editor), align to normal, sink depth, yaw and tilt randomness and scale range through `TransformVariation`, snapping (surface, grid, vertex), and brush scatter mode with density and spacing.
- *Snap to ground* command for selections, and the **Grounded flag** workflow: after terrain edits, a list of floating or buried objects with a one-click fix (never silent).
- *Clear under object*: optional removal of foliage under an object’s footprint (uses the exclusion mechanism from T-28).
- Undo for all placement operations through standard Unity Undo (objects are real GameObjects).

**Review gate**

- Place 50 varied rocks in one stroke with random rotation and scale. Randomisation behaves as configured. Terrain edits under a grounded rock produce an entry in the floating list, and *Snap to ground* fixes it.

### T-32 · Dynamic objects, interest sources and collision guard

**Depends on:** T-30 · **Covers:** DY-01 to DY-09

**Scope**

- `Dynamics.WorldDynamic` component and `world.Dynamics.Register` API with modes **Spawned**, **Tracked** and **Independent**, and unload policies **Keep Chunk Loaded**, **Freeze**, **Despawn** and **Custom** (`IWorldDynamicHandler`), with a `DynamicProfile` asset for defaults.
- Bake step and `DynamicSpawnLayer` for Spawned objects (prefab, home position, GUID, parameters).
- `ChunkMembershipTracker`: budgeted updates (default every 0.2 s or after a minimum move), hysteresis at chunk borders, `OnEnterChunk` and `OnLeaveChunk` events.
- `CollisionGuard`: objects flagged `NeedsTerrainCollision` are held (kinematic or frozen through an interface) until `IsAreaReady(..., Collision)` is true. Also exposed for the player.
- `WorldInterest` component for additional interest sources, optional velocity look-ahead (DY-07), default pool `IWorldObjectPool`, and `IWorldPersistent` callbacks.

**Architecture**

- **Contract change note (additive):** the streamer gains `Pin(chunk, minLayers) → PinHandle` and `Unpin` so that *Keep Chunk Loaded* can hold chunks. Pins are reference counted and count as interest when deciding what to unload.

**Review gate**

- 1,000 automated spawn and teleport tests with rigidbody objects show no fall-through.
- A patrolling enemy crossing ten chunk borders is never despawned under *Keep Chunk Loaded*, and is frozen and resumed correctly under *Freeze*. A moving platform crossing a border stays continuously loaded.
- A Spawned object despawns and respawns with state restored through `IWorldPersistent`.

### T-33 · Queries, state deltas and snapshots

**Depends on:** T-32 · **Covers:** RT-50, RT-51, RT-52, RT-60, RT-61, DY-08, TC-40, FO-36

**Scope**

- **Coarse lookup (TC-40):** a bake step writes a 4 m grid of top-surface height and dominant material into an always-resident archive section. `world.Terrain.GetApproximateHeight`, `GetApproximateSurface`, `TryGetGroundPosition`, `TryRaycast` (physics where loaded, coarse data elsewhere), `IsPositionLoaded`, `GetChunkAt`.
- **Object index:** an always-resident lightweight index (GUID, position, type, bounds) powering `FindObjectsInRadius` and `TryGetObject`. `QueryFoliage` answers from loaded foliage only (documented).
- **State deltas:** `WorldStateDeltas` records hidden or removed objects and foliage instances per chunk. Deltas are applied whenever a chunk loads. Removing a foliage instance rebuilds only that chunk’s buffers asynchronously.
- `world.Objects.SetEnabled(guid, bool)` and `world.Foliage.Remove(instanceId)`.
- `world.State.Capture()` and `Restore()` producing a serialisable `WorldStateSnapshot` (JSON and binary), including dynamic-object persistence data.
- Complete the event set from RT-52.

**Review gate**

- Chopping a tree keeps it chopped across chunk unload and reload, and across a snapshot restore in a new session.
- Approximate height matches true height within one voxel on the test world. `FindObjectsInRadius` returns objects in unloaded chunks. Events fire in the expected order (documented in the test).

## 9. Tickets: Phase 5 Zones and Map

### T-34 · Zones: data, authoring and runtime queries

**Depends on:** T-33 · **Covers:** ZN-01 to ZN-06

**Scope**

- `Zones.ZoneSchema` (ScriptableObject defining typed properties: float, int, bool, string, colour, enum, with defaults, ranges and units; starter template Temperature, Humidity, Danger Level, Ambient Audio). Custom property types through an interface.
- `Zones.ZoneData` stored in `zones.lpwz` and copied into the baked archive by a `ZoneBakeStep` as an always-resident section.
- Shapes: spline polygon with a Y range, and 3D volumes (box, sphere, convex hull of points). A zone may have several shapes. Nesting (parent and child), priority, and feather distance.
- `Zones.ZoneIndex`: spatial grid (64 m cells) of candidate shapes, 2D point-in-polygon, Y range check and signed distance for feathering.
- Runtime API: `GetZoneAt`, `GetZonesAt(position, list)`, `GetProperty<T>(position, key)` (distance-weighted blend for numeric values, highest priority for categorical), `GetZoneById`, `GetZoneByName`.
- Editor: Zone tool using `PathEditor` (polygon points snapped to the terrain), height-range handles, tinted overlay and labels, a zone list window with filter, isolate and multi-select, and a schema-driven property inspector (UI Toolkit). Undo through the proxy pattern.

**Architecture**

- Zone queries must not allocate. `GetZonesAt` fills a caller-provided list, and `GetProperty` accumulates weights in a stack-allocated buffer.
- Zone data is independent of chunk streaming and is loaded when the world loads.

**Review gate**

- Draw nested zones (*Northlands* containing *Forest*) and a 3D cave zone under a mountain. The cave query returns the cave zone inside the cave and the mountain zone on the surface above it.
- Sampling a feathered temperature along a straight line changes smoothly and monotonically across the border (test).
- Average query time is under 5 µs with 200 zones (benchmark test). Adding a property to the schema keeps existing values.

### T-35 · Zone hooks: tracker, volume blender and ambience

**Depends on:** T-34 · **Covers:** ZN-07, ZN-08, ZN-09, WE-07 (zone ambience)

**Scope**

- `Zones.ZoneTracker` component for any transform: `OnZoneEntered`, `OnZoneExited`, `OnZoneChanged` (C# events and UnityEvents), throttled and with hysteresis.
- `ZoneVolumeBlender`: blends URP Volume weights or profiles according to zone membership and feathering.
- `ZoneAmbience`: crossfades ambient audio by zone.
- Hook the foliage *Scatter by rules* region selector (T-28) to accept a zone as its region.
- Expose zone polygons and labels through an accessor used by the map overlay (T-37).

**Review gate**

- A tracked player walking back and forth across a border raises exactly one entered and one exited event per crossing (jittering near the border produces no chatter).
- Post-processing volume weights change smoothly across the feather distance. Ambient audio crossfades without clicks.

### T-36 · Map capture and Map asset

**Depends on:** T-33 · **Covers:** MM-01, MM-02

**Scope**

- `Maps.MapAsset`: captured texture layers, world-to-map transform, tile information, and references for marker types and the zone overlay.
- `Editor.Windows.MapCaptureWindow`: choose region (whole world or rectangle), pixels per metre, style, optional contour lines. Output: tiled textures with mip chains, imported with correct settings.
- Styles through a replacement shader (`LPWMapStyle`): *Shaded* (height tint plus hillshade), *Material colours* (palette colours), *Flat* (for zone-based styling), and a custom material option.

**Architecture**

- The capture does not need streaming. It meshes the field directly at a chosen LOD with the existing mesher, renders tiles with a temporary orthographic camera into render textures (up to 4096² per tile), and writes PNG assets.

**Review gate**

- A 4 × 4 km world captures at 1 pixel per metre in tiles in under 1 minute. Three test pillars at known positions appear within one pixel of their expected map position. Tiles stitch seamlessly, and switching styles works.

### T-37 · Map markers, runtime API and UI

**Depends on:** T-36, T-35 · **Covers:** MM-03, MM-04, MM-05, MM-06, MM-07

**Scope**

- `Maps.MapMarkerType` assets (icon, colour, label style, category, zoom visibility, clamp to edge, rotate with owner). `MapMarker` component for authoring markers and text labels in the World Scene, baked into the map data. Automatic zone-name labels.
- Runtime `world.Map` module: `AddMarker`, `Remove`, `Move`, `SetVisible`, `SetDiscovered`, `WorldToMap`, `MapToWorld`, `GetMarkersInRect`, and marker events. Markers can follow a transform.
- UI Toolkit `MapView` control (pan, zoom with tile and mip selection, rotate, follow target, click-to-world position, marker layer, zone overlay) and a minimap variant (square or circular mask, north-up or rotating).
- A uGUI equivalent (`MapViewUGUI`) with a marker pool.

**Architecture**

- Marker position updates are batched in one array, with no per-frame allocation. UI controls read from that array.

**Review gate**

- A marker added at runtime at a world position appears at the matching map position, follows its transform and obeys zoom visibility. The UI Toolkit demo and the uGUI demo behave the same. Marker updates allocate nothing per frame.

## 10. Tickets: Phase 6 Advanced Tools, Hardening and Packaging

### T-38 · Advanced terraforming tools

**Depends on:** T-12 · **Covers:** ST-09, ST-10, ST-11, ST-12, ST-13

**Scope**

- **Terrace** (height interval, slope), **Erode** (thermal plus a simple hydraulic approximation, iteration count and strength, region or brush), **Naturalize** (small fractal detail, amplitude at most half a voxel), **Roughen** (Perlin, ridged, Voronoi), **Path/Ramp** (flatten along a spline with width and embankment slopes), **Primitive stamps** (sphere, box, capsule, cone with Unity handles; add, subtract, smooth union).

**Architecture**

- Each is an `IFieldOp` or a small iterative job in `Terrain.Fields.Ops`, with the tool class in `Editor.Tools`. Erosion runs as asynchronous iterative Burst jobs over the surface band with progress and cancel. Path and stamps use the preview-and-commit pattern from T-11.

**Review gate**

- Before and after scenes for each tool are committed. Applying Erode and Naturalize to a rough sculpt produces a clearly more natural result. A ramp connects two heights with smooth embankments. All tools undo.

### T-39 · Region operations, resample, protection and measurement

**Depends on:** T-33 · **Covers:** ST-14, ST-23, ST-24, TC-03

**Scope**

- **Region tool:** box or sphere selection with move, rotate, scale, duplicate, mirror, delete and fill. Copy and paste of terrain, optionally with the foliage, objects and zones inside (rotation uses trilinear resampling of the field).
- **Resample:** change the world’s voxel size with a preview, as one undoable operation (documented as lossy when going coarser), including migration of foliage and objects.
- **Protection volumes:** boxes, spheres and convex volumes that every `FieldOpJob` respects (writes rejected inside). Stored in the world data.
- **Measurement overlay:** height, slope and distance at the cursor and an optional height grid.

**Architecture**

- `ProtectionVolumes` is a blittable list passed into `FieldOpJob`. Protection is checked in the job, so no tool can bypass it.
- Resample is a job that reads the old field with trilinear sampling and writes a new field, then swaps stores atomically.

**Review gate**

- Duplicating and mirroring a mountain section carries its foliage and objects. A test runs every tool inside a protection volume and the field hash stays unchanged.
- Resampling from 2 m to 1 m and back keeps the overall shape within one coarse voxel. Measurements match analytic values.

### T-40 · Rule-based material painting

**Depends on:** T-15 · **Covers:** MP-13, MP-30

**Scope**

- `Terrain.Materials.MaterialRule` assets and `MaterialRuleSet` (ordered): conditions on slope, altitude, curvature, **enclosure** (cave detection), noise and world-position masks (including zone or volume masks), with the material and blend as output.
- Apply to a brush area, selection or the whole world, with a preview, as one undoable operation.

**Architecture**

- Curvature comes from the field gradient divergence. Enclosure casts a fixed set of rays over the normal hemisphere with `FieldRaycaster` logic in a Burst job and takes the blocked fraction. The preview uses the `FieldPreviewLayer` from T-11, limited to the visible region.

**Review gate**

- One command auto-paints a mountain by slope and height. Cave interiors are classified by the enclosure rule with at least 95% agreement against a hand-labelled test world.
- Applying the rule set to the whole 4 × 4 km world finishes asynchronously in under 10 seconds. Undo restores the previous materials.

### T-41 · World validator, bake report and chunk cost heatmap

**Depends on:** T-33 · **Covers:** UX-08, UX-09, BK-07

**Scope**

- `Editor.Windows.WorldValidator` with pluggable `IValidationCheck` classes: missing prefabs, objects far outside the world, floating or buried objects, foliage hot spots, chunks over triangle or instance budgets, non-readable meshes, shaders lacking instancing or wind support, schema errors. Click to focus, and *Fix* actions where possible.
- Bake report (`BakeReport.json` and a window view): chunk counts, triangle and instance counts, memory estimates, warnings, top ten most expensive chunks.
- **Chunk cost heatmap** overlay in the Scene view with a metric selector (triangles, instances, draw calls, memory, estimated cost), reading statistics from the bake manifest.

**Review gate**

- Seeded problems (missing prefab, buried rock, 50,000 instances in one cell) are all detected, and the available fixes work. The heatmap highlights the dense chunk and the bake report lists it.

### T-42 · Editor workflow polish

**Depends on:** T-41 · **Covers:** BR-05 (projections), BR-09, BR-10, UX-03 (complete), UX-11, UX-12, UX-13, UX-14, WA-08

**Scope**

- Symmetry (mirror across X, Z or a vertical plane; radial N-fold) for all brush tools. Pen pressure mapping to size and strength. Image brush projection modes (view, normal, world Y).
- Complete the **World window** with all tabs (Overview, Terrain, Materials, Foliage, Objects, Zones, Map, Bake, Debug) from the pieces added by earlier tickets.
- Tidy hierarchy (system objects grouped and hidden), dirty-tile indicator, Ctrl+S saving scene and world data together, and no lost edits on Play Mode or domain reload.
- Autosave with a stroke journal and crash recovery for authoring data.
- Centralised UI string table.

**Review gate**

- Symmetric strokes mirror correctly. A forced editor crash during a session recovers all completed strokes on restart. Entering Play Mode with unsaved edits loses nothing.

### T-43 · Performance hardening and large-world support

**Depends on:** T-42 · **Covers:** NF-P01 to NF-P08, NF-Q03, NF-Q04, WA-09, BK-09

**Scope**

- A **reference world generator** and a PlayMode performance suite (test-only use of Unity’s performance testing package) that builds the reference world from 6.1 (including 1.5 million foliage instances, 20,000 objects, 40 zones, 200 dynamics) and records CPU, GPU, memory, draw calls and GC.
- GC audit (zero steady-state allocations) with `ProfilerRecorder`, a leak audit across 50 load/unload cycles with every layer active, and fixes for whatever the audits find.
- `PERFORMANCE.md` reporting every NF-P target as pass or fail with the measured value.
- **Floating origin:** `world.Origin.Shift(delta)` re-bases all layers. Suggested approach: translate the runtime container for GameObject content, add a per-batch origin offset for instanced content, and re-base dynamic objects and interest sources. Confirm the approach in a short spike first.
- Corrupt or missing chunk file handling (graceful skip with a clear error).

**Review gate**

- `PERFORMANCE.md` is complete and every Must target passes, or has an approved exception. A world shifted by 20 km shows no vertex jitter and stable physics.

### T-44 · Sample game and documentation

> **Changed by the product owner (DECISIONS P-8, 2026-12-08):** the sample game and the facade-only rule for sample scripts are dropped. T-44 keeps the documentation and the XML-documentation coverage test; its gate is the Quick Start (a new user paints their own terrain) and the XML documentation test.

**Depends on:** T-43 · **Covers:** UX-07, UX-10 (sample), API-04, API-05

**Scope**

- A playable sample that uses only the public API: loading screen with progress, options menu bound to `world.Settings` and presets, map and minimap, zone-driven temperature HUD, a choppable tree (state deltas), an enemy using *Freeze* and another using *Despawn*, save and restore through `WorldStateSnapshot`, and teleport with `WaitUntilReadyAsync`.
- Documentation: Quick Start, manual chapters per tool, API reference pages, a custom tool example, upgrade notes, and a tooltip audit.
- An XML-documentation coverage test for all public types and members.

**Architecture**

- `ArchitectureTests` is extended: sample scripts may only use types from the root `LowPolyWorldbuilder` namespace (the public API facade), proving the facade is sufficient.

**Review gate**

- A new user follows the Quick Start and has a player walking on their own painted terrain in under 10 minutes. The XML documentation test passes. The sample runs from a clean build.

### T-45 · Package conversion and release readiness

**Depends on:** T-44 · **Covers:** PK-01 to PK-04, API-05

**Scope**

- Add `package.json` (placeholder name `com.yourcompany.lowpolyworldbuilder`, Unity 6000.0, dependencies on Burst, Mathematics, Collections, Universal RP, Shader Graph, optional AI Navigation), move the tool folder to `Packages/`, and convert `Samples/` to `Samples~` and `Documentation/` to `Documentation~` with the samples entry in `package.json`.
- Fix path assumptions: `PackagePaths`, shader include paths (use package-relative includes), `Resources` lookup, tests registered through the project manifest `testables` entry.
- Confirm the assembly layout is unchanged: still only Runtime, Editor and the two test assemblies.
- Licence placeholder, `CHANGELOG.md` finalisation, semantic version 0.1.0.

**Review gate**

- A fresh Unity 6 project imports the package with no errors or warnings. The wizard creates a world, the sample runs, and a Mono build and an IL2CPP build succeed. The full test suite passes from the fresh project. Existing user data in `_WorldData` is untouched by the move.

## 11. Extension Tickets (Should and Could items)

These tickets cover remaining **Should** requirements. They can be scheduled after T-33 in any order that fits project needs, each only needing the dependencies shown. They use the same rules and ticket anatomy as above and have shorter descriptions because they follow established patterns.

### T-46 · Collision extras

**Depends on:** T-33 · **Covers:** FO-12, TC-33

- **Foliage colliders:** types marked *Collidable* get capsule, box or mesh colliders from a pool within a configurable radius of interest sources. Grass never has colliders.
- **Editor colliders:** optional toggle that creates terrain colliders in the World Scene so editor physics and physics-based placement work.
- **Review gate:** walking into a tree trunk blocks the player only inside the radius; colliders are recycled as the player moves (pool counters flat); the editor toggle lets a rigidbody settle on the terrain in Edit Mode simulation.

### T-47 · Impostors and far object proxies

**Depends on:** T-33 · **Covers:** FO-33, PO-07 (far proxies)

- Billboard or impostor LOD for tree types (generated from the prefab or assigned), with cross-fade in the foliage renderer.
- Optional per-chunk merged simplified proxy for placed objects beyond a configurable distance.
- **Review gate:** a forest at 1 km renders with at least 50% fewer triangles than without impostors, with no visible popping; the draw-call count does not grow.

### T-48 · Navigation per chunk

**Depends on:** T-33 · **Covers:** TC-34

- Optional integration with AI Navigation, compiled only when the package is present (a `versionDefines` entry in the existing Runtime assembly definition, no new assembly). NavMesh data is built per chunk at bake time and loaded and unloaded with the chunk. A hook interface lets custom navigation systems receive chunk-ready events.
- **Review gate:** an agent paths across chunk borders and through a cave; NavMesh data appears and disappears with chunks; projects without AI Navigation compile cleanly.

### T-49 · Meshing quality extras

**Depends on:** T-19 · **Covers:** TC-07, TC-08

- Feature-preserving meshing option (sharp creases on cliff edges and ridges) as an alternative mode in the mesher, selectable per world.
- **Cleanup** operation and bake option removing floating fragments and sub-voxel slivers below a size threshold.
- **Review gate:** cliff edges stay crisp at 2 m resolution without breaking watertightness or seams; cleanup removes seeded specks without touching large features.

### T-50 · Runtime extras

**Depends on:** T-43 · **Covers:** RT-06, RT-08, RT-16, RT-43, TC-14 (GPU occlusion), TC-22

- Several simultaneous `WorldInstance` objects with an optional coordinate offset. `PrepareAsync(position, radius)` for teleports.
- RAM cache of recently unloaded chunk data (LRU, size budget). Adaptive quality controller that holds a target frame time.
- Unity 6 GPU Occlusion Culling compatibility for terrain and objects, and Adaptive Probe Volume support (including streaming) with documentation of the no-baked-lightmap limitation.
- **Review gate:** backtracking over a just-visited area loads instantly from cache; the adaptive controller keeps a target frame time while flying through dense areas; probe volumes light terrain and objects consistently.

### T-51 · Start states and import

**Depends on:** T-07 · **Covers:** WA-04 (noise hills, heightmap), WA-05

- Wizard options for noise hills (seed, scale, amplitude, live preview) and RAW/PNG heightmap import. One-click Unity Terrain import (heightmap to field, layers to palette materials, trees and details to foliage types).
- **Review gate:** a sample Unity Terrain converts into a world with matching shape within one voxel, materials mapped and trees converted to foliage.

### Remaining Could items (not ticketed)

Mesh import as terrain stamp (ST-15), foliage painting on object surfaces (FO-16), interactive grass bending (WI-09), object data-instance storage (PO-11), simulation LOD for dynamics (DY-10), fog of war, multi-level maps and marker clustering (MM-08 to MM-10). They are tracked in `BACKLOG.md` and can become tickets later.

## 12. Coverage Matrix

Every requirement ID in the Requirements Specification maps to a ticket. Items marked *built incrementally* grow across several tickets and are completed in the last one listed.

- **World and data:** WA-01 T-06 · WA-02, WA-03 T-07 · WA-04 T-07 and T-51 · WA-05 T-51 · WA-06, WA-07 T-06 and T-16 · WA-08 T-42 · WA-09 T-43 · WA-10 T-32 · TR-01, TR-02 T-02 · TR-03 T-17 · DS-01 to DS-04 T-06 · DS-05 T-16
- **Chunking and bake:** CH-01 to CH-05 T-16, T-23, T-29 · CH-06 T-07, T-22 · BK-01 to BK-04 T-16 · BK-05, BK-06, BK-08 T-22 · BK-07 T-41 · BK-09 T-16 and T-43 · PK-01 to PK-04 T-00 and T-45
- **Terrain core:** TC-01 T-09 and later · TC-02 T-02, T-07 · TC-03 T-39 · TC-04 T-05 · TC-05, TC-06, TC-23 T-03 · TC-07, TC-08 T-49 · TC-10 to TC-12 T-19 · TC-13 T-20 · TC-14 T-19 and T-50 · TC-20, TC-21 T-05 and T-13 · TC-22 T-50 · TC-30 to TC-32 T-18 · TC-33 T-46 · TC-34 T-48 · TC-40 T-33
- **Brushes and sculpting:** BR-01 to BR-04, BR-06, BR-08 T-08 · BR-05 T-08 and T-42 · BR-07 T-11 · BR-09, BR-10 T-42 · ST-01, ST-02, ST-16 to ST-20, ST-22 T-09 · ST-03 to ST-06 T-10 · ST-07 T-12 · ST-08 T-11 · ST-09 to ST-13 T-38 · ST-14, ST-23, ST-24 T-39 · ST-21 T-08
- **Materials:** MP-01 to MP-03, MP-31 T-13 · MP-04, MP-10 to MP-12, MP-30 T-14 · MP-13 T-40 · MP-20 to MP-23 T-15
- **Foliage and wind:** FO-01 to FO-03, FO-30 T-23 · FO-04, FO-10, FO-11 T-25 · FO-12 T-46 · FO-13 T-26 · FO-14, FO-15, FO-35 T-28 · FO-31, FO-32, FO-34 T-24 · FO-33 T-47 · FO-36 T-33 · WI-01 to WI-08 T-27
- **Objects, dynamics, elements:** PO-01, PO-03, PO-04, PO-08 T-31 · PO-02, PO-05 (Merged, Instanced), PO-06 T-29 · PO-05 (GameObject), PO-09, PO-10 T-30 · PO-07 T-29 and T-47 · DY-01 to DY-07, DY-09 T-32 · DY-08 T-32 and T-33 · WE-01 to WE-08 T-30
- **Zones and map:** ZN-01 to ZN-06 T-34 · ZN-07 to ZN-09 T-35 · MM-01, MM-02 T-36 · MM-03 to MM-07 T-37
- **Runtime and API:** RT-01 to RT-05, RT-07 T-17 · RT-06, RT-08 T-50 · RT-10, RT-11 T-17, T-18, T-24, T-29 · RT-12 T-18 · RT-13 to RT-15, RT-17, RT-18 T-17 · RT-16, RT-43 T-50 · RT-40 to RT-42 T-21 · RT-50 to RT-52, RT-60, RT-61 T-33 · RT-53 T-22 and T-41 · API-01 to API-03 T-17 onward · API-04 T-17 and T-44 · API-05 T-44 and T-45
- **Editor experience:** UX-01 T-07, T-08, T-21 · UX-02 T-07 · UX-03 built incrementally, completed T-42 · UX-04 T-07, T-22, T-24 · UX-05 T-22 · UX-06 T-08, T-21 · UX-07 T-44 · UX-08, UX-09 T-41 · UX-10 every ticket, sample in T-44 · UX-11 to UX-14 T-42
- **Non-functional:** NF-P01 to NF-P08, NF-Q03, NF-Q04 T-43 · NF-Q01 T-06 · NF-Q02 T-01 and T-16 · NF-Q05 every ticket · NF-C01 to NF-C05 verified in T-43 and T-45 · NF-T01 to NF-T06 every ticket (tests are part of the definition of done)

## Appendix A: Ticket Kickoff Prompt Template

Use this text to start the implementation agent on each ticket.

```
You are implementing ticket T-XX (title) of Low Poly Worldbuilder.

Read first:
- Implementation Tickets: sections 1 to 3 and the ticket T-XX.
- Requirements Specification: the requirement IDs listed under Covers.
- DECISIONS.md and the CHANGELOG.md entries of earlier tickets.

Rules:
- Implement only what the Scope lists. Put anything else in BACKLOG.md.
- Follow the Architecture notes. If you deviate, write the reason in DECISIONS.md.
- Respect namespaces and dependency direction. Add no assembly definitions.
- Add tests, a demo scene under Samples/Tickets/T-XX (from T-13 on: a "How to use" description instead, DECISIONS P-8), XML docs and a CHANGELOG entry.
- Do not break earlier tests. No per-frame GC allocations in runtime code.

When finished, reply with:
1. A summary of what was built and where.
2. The review gate checklist with a pass or fail and evidence for each item.
3. Deviations and open questions.
```

## Appendix B: Review Checklist Template

The reviewer runs this for every ticket before approving the next.

- All automated tests (EditMode and PlayMode) pass from the command line, including `ArchitectureTests`.
- Every item of the ticket’s review gate is demonstrated in the demo scene (from T-13 on: by tests and the "How to use" steps, DECISIONS P-8), with the evidence the agent provided.
- Scope check: nothing was built outside the ticket, and no new assemblies were added.
- Performance numbers from the gate are recorded and within budget.
- `DECISIONS.md` entries are justified, and any contract change note is approved.
- Public types have XML documentation, `CHANGELOG.md` is updated, and no new warnings appear.
- The previous tickets’ demo scenes still work.
