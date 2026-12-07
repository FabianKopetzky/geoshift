# Low Poly Worldbuilder: Requirements Specification

*Version 1.0 (draft for review) · Unity 6 (6000.x) · Universal Render Pipeline · Edit-time authoring, read-only baked runtime*

## 1. Introduction

### 1.1 Purpose

This document turns the original concept, user story and feature list into a complete requirements specification for **Low Poly Worldbuilder**, a Unity 6 package for building and shipping open worlds with a low poly look. It defines what the product must do, how it must behave, the quality bar it must meet, and the technical approach recommended to get there. It is written to be used directly for planning, implementation and acceptance testing.

### 1.2 Product vision

Low Poly Worldbuilder is a volumetric terrain and world-authoring toolset. In the editor, a developer sculpts one seamless world, with overhangs, caves, cliffs and no height limit, paints materials, foliage and objects onto it, and iterates quickly. At runtime, the same world is automatically split into chunks, streamed around the player, optimised, and exposed through one central API, so the finished world drops into any 3D game with a few lines of code.

### 1.3 Confirmed decisions

These were confirmed with the product owner and are fixed inputs to everything below.

- **CD-1: Edit-time authoring only.** Terrain, materials, foliage and objects are authored in the editor and baked. At runtime the terrain is read-only. Consequence: no runtime density field, no runtime meshing and no runtime deformation are needed. Meshes, collision, instance data and lookup data are all produced by the bake. The only runtime changes allowed are non-terrain state deltas, for example removing a foliage instance or a placed object (see RT-60).
- **CD-2: URP only.** The package targets the Universal Render Pipeline in Unity 6 (Render Graph compatible). HDRP and the Built-in pipeline are not supported. All shaders are Shader Graph and/or URP-compatible HLSL.
- **CD-3: Target world size about 4 × 4 km, architecture must scale beyond.** There is no fixed world size at creation. The world grows wherever content is authored, similar to expanding Unity’s Terrain but without manually managing tiles or neighbours. The architecture must scale to at least 16 × 16 km without redesign (floating origin may be required past about 10 km).

### 1.4 Scope

**In scope**

- A volumetric (true 3D) low poly terrain with editor sculpting tools
- Material painting, foliage painting, prefab placement and wind
- Support for dynamic objects and world elements (lights, particles, volumes) that load and unload with the world
- Zones/biomes and a map/minimap toolset (nice-to-have features, specified below)
- A baking pipeline and a runtime streaming system with a central API

**Out of scope for version 1** (extension points are noted where relevant)

- Runtime terrain deformation (digging, craters, building). Excluded by CD-1.
- HDRP, Built-in pipeline, and mobile/WebGL optimisation targets
- Baked lightmaps for streamed chunks. Lighting strategy is realtime plus Adaptive Probe Volumes (see TC-22).
- Water, ocean and river rendering. A hook for a global water level is provided for use by other assets.
- Sky, weather, day/night, AI, character controllers, networking. The API is netcode-agnostic and provides stable IDs.
- Full procedural world generation. Only simple noise and heightmap starts are provided.

### 1.5 Target users

- **Primary:** solo and indie developers who want to build a semi-large open world quickly and without needing terrain-tech knowledge
- **Secondary:** small teams, where artists build the world while programmers integrate it
- **Tertiary:** technical artists and engineers who extend the package (custom tools, brushes, shaders, API consumers)

### 1.6 Conventions

- Priorities use MoSCoW: **Must** (required for a usable v1), **Should** (important, planned for v1 if schedule allows), **Could** (desirable, later).
- Requirement IDs have a module prefix and number, e.g. TC-04. Section 11 maps every item of the original vision to these IDs.
- Numeric targets are initial budgets to be validated in the Milestone 0 prototype and then frozen.

## 2. Product Principles

1. **Iteration speed first.** Every tool gives instant feedback. Heavy work is incremental, asynchronous and cancellable.
2. **Natural by default.** With default settings, quick strokes should produce plausible, attractive terrain without tweaking.
3. **One world, many chunks.** The artist edits one continuous world. Chunking is a non-destructive bake-time setting that can change at any time.
4. **Same data and renderer for authoring and runtime.** The editor view uses the production chunk, LOD and foliage systems, so what you edit is what ships.
5. **Data, not GameObjects.** Terrain, foliage and bulk content live in compact data files, keeping scenes small, fast and merge-friendly.
6. **Modular and extensible.** Tools, brushes, bake steps, zone properties and renderers are plug-in points with public interfaces.
7. **Integrates, does not take over.** The game talks to the world through one central API and keeps control of its own scenes, loading flow and settings.

## 3. System Architecture

### 3.1 Layers

- **Authoring layer (editor only):** scene tools, brushes, palettes, inspectors, undo, editor rendering.
- **World Data layer:** the World Asset and its binary authoring data (terrain field, materials, foliage, objects, zones). This is the single source of truth.
- **Bake pipeline:** converts authoring data into runtime chunk data (meshes, LODs, cooked colliders, foliage buffers, object lists, nav data, lookup data).
- **Runtime layer:** streaming, rendering, pooling, queries and the public API.
- **Shared core:** math, spatial indexing, serialization, jobs/Burst code used by all layers.

### 3.2 Terrain representation

**TR-01 (Must)** Terrain is a true 3D solid, not a heightfield. Any point in space may be solid or empty, so overhangs, caves, arches, tunnels, floating islands and vertical cliffs are all natively representable, with no vertical limit.

**Recommended approach (decision D-1):**

- Store terrain as a **sparse signed distance field (SDF)** in fixed-size **bricks** (for example 16³ or 32³ voxels) at the world’s authored resolution. Bricks that are entirely inside or outside are stored as a single value, so memory scales with surface area, not volume.
- Mesh with **Surface Nets** by default: clean topology and good triangle quality for low poly. An optional feature-preserving mode (dual-contouring style) gives crisper cliff edges (TC-07).
- Alternatives rejected: heightmaps (cannot represent caves/overhangs), Marching Cubes (irregular triangles, heavy output), direct vertex sculpting (topology and retopology problems at scale).

**TR-02 (Must)** Memory and disk for authoring data must scale with surface area. For a 4 × 4 km world at 2 m resolution (validated at 1 m, DECISIONS.md P-4), resident authoring data in the editor must stay under 1 GB (target to validate).

**TR-03 (Must)** Because CD-1 makes runtime read-only, the runtime never needs the field. It loads only meshes, colliders and instance data produced by the bake.

### 3.3 Chunking model

**CH-01 (Must)** Authoring storage tiles and runtime chunks are independent. Authoring data is split into storage tiles purely for file organisation. Runtime chunks are generated at bake time from a **chunk size** setting.

**CH-02 (Must)** Chunk size is changeable at any time without losing or altering authored data. Changing it only invalidates the bake cache. The editor offers only sizes that are an integer multiple of the voxel size (range 16–512 m, default 64 m).

**CH-03 (Must)** A runtime chunk is an **XZ column** spanning the whole vertical extent of the world, subdivided into vertical **sections** of mesh/collider (only non-empty sections exist). Streaming works on columns, since players move mainly horizontally.

**CH-04 (Must)** Chunk coordinates are anchored at the world origin, deterministic, and may be negative. Content IDs (object GUIDs, foliage instance IDs) do not change when chunk size changes.

**CH-05 (Must)** Objects and foliage are assigned to chunks by position. A large object whose bounds overlap several chunks is registered with each overlapped chunk, instantiated only once, and reference-counted so it stays loaded while any overlapped chunk is loaded.

**CH-06 (Should)** A chunk grid overlay and a per-chunk debug view (cost, instance counts, memory, state) are available in the Scene view.

### 3.4 Data storage

**DS-01 (Must)** The World Asset (ScriptableObject) holds settings and references. Bulk data is stored in binary files next to it, not inside the scene.

**DS-02 (Must)** Authoring data lives in the project (version-controlled). Baked output is a cache in `Library/` (not version-controlled) and, for builds, is written to `StreamingAssets` as a chunk-addressable archive.

**DS-03 (Should)** Authoring data is split into storage tiles (default 256 × 256 m) so changes touch few files, version-control conflicts stay small, and teams can work on different regions.

**DS-04 (Must)** All formats are versioned with automatic migration. Opening data from an older package version never silently corrupts it.

**DS-05 (Must)** Binary chunk data supports random access and fast async reads (no need to read the whole archive). Mesh data is stored quantized (e.g. 16-bit positions relative to chunk origin).

### 3.5 Bake pipeline

**BK-01 (Must)** Baking is incremental. Only chunks affected by changes since the last bake are rebuilt (including neighbours needed for seams and LOD stitching).

**BK-02 (Must)** Baking runs in the background using jobs/Burst, never freezes the editor, shows progress, and can be cancelled.

**BK-03 (Must)** Bake outputs per chunk: terrain meshes for all LODs, cooked collision meshes, foliage instance buffers, static object lists and merged/instanced batches, optional NavMesh data, coarse lookup data, and the far-distance proxy.

**BK-04 (Must)** Baking is deterministic: identical input yields identical output.

**BK-05 (Must)** Entering Play Mode uses the cached bake. If the cache is out of date, only dirty chunks are rebuilt first. Target: entering Play Mode with an unchanged 4 × 4 km world adds under 3 seconds.

**BK-06 (Must)** The bake runs automatically as part of a player build (build preprocessor) and can be started manually or from the command line (CI).

**BK-07 (Should)** A bake report lists chunk counts, triangle counts, instance counts, memory estimates, warnings (missing prefabs, objects far outside the world, oversized chunks) and the most expensive chunks.

**BK-08 (Should)** Custom bake steps can be added by implementing a public interface (e.g. `IWorldBakeProcessor`).

**BK-09 (Must)** Targets: full bake of the 4 × 4 km reference world in under 10 minutes on the reference workstation; incremental bake after editing a single chunk visible in Play Mode in under 5 seconds.

### 3.6 Package structure and dependencies

**PK-01 (Must)** Delivered as a Unity Package Manager package with separate assembly definitions: Core, Runtime, Editor, Shaders, Tests. Samples and documentation ship inside the package.

**PK-02 (Must)** No third-party dependencies. Only Unity built-in modules and Unity first-party packages are allowed: **Burst, Mathematics, Collections, Jobs, URP and Shader Graph** (decision D-2). **AI Navigation** is an optional dependency, enabled only if installed.

**PK-03 (Must)** Uses only public Unity APIs, works with both Mono and IL2CPP, and is safe with domain reload enabled or disabled.

**PK-04 (Must)** No global static mutable state outside `WorldInstance`, so the system survives domain-reload-off Play Mode and does not preclude multiple worlds.

## 4. Functional Requirements

### 4.1 World Asset and World Scene (WA)

**WA-01 (Must)** A World Asset is created from the Create menu or a setup wizard. One asset is one world. A project may contain multiple worlds.

**WA-02 (Must)** The **World Scene** is a normal Unity scene with a `World` root object referencing the World Asset. Opening it shows the whole world, streamed with editor LODs and a configurable editor view distance. All authoring (terrain, materials, foliage, objects, zones, map markers) happens here.

**WA-03 (Must)** The world has no predefined bounds. Its extent is the union of authored content. Sculpting or painting beyond the current extent simply creates new data. The current bounds are shown in the editor. *Revised by the product owner (DECISIONS.md P-6): the extent is a set of equal square terrain tiles (64, 128 or 256 m) that the user expands tile by tile in any direction; a new tile starts flat and blends into its neighbours.*

**WA-04 (Must)** Starting states at creation: **Empty**, **Flat ground** at a chosen height. **(Should)** **Noise hills** (seed, scale, amplitude, live preview) and **Heightmap import** (RAW/PNG, with scale and offset).

**WA-05 (Could)** One-click import from a Unity Terrain (heightmap to field, splat layers to palette materials, trees and details to foliage types).

**WA-06 (Must)** Vertical extent is not limited by the format. The practical range (about ±16 km, float precision) is documented.

**WA-07 (Must)** Chunk size, LOD distances, view distances, shading style and bake options can be changed at any time non-destructively. Changing **resolution** is an explicit, undoable Resample operation (TC-03).

**WA-08 (Should)** Autosave of authoring data with crash recovery (journal of unsaved strokes).

**WA-09 (Should)** Floating-origin support for very large worlds: an API to shift the world origin, with all runtime systems origin-aware.

**WA-10 (Should)** Other scenes may be open additively next to the World Scene. Dynamic-object components (section 4.8) work in them.

**Acceptance criteria**

- A new world can be created and is immediately sculptable with no size input.
- Painting 1 km away from existing content works without any extra step, and the new area appears in the next bake.
- Changing the chunk size from 64 m to 128 m and back changes nothing in the authored data (verified by a binary diff of the data files).

### 4.2 Terrain Core (TC)

**Geometry and resolution**

**TC-01 (Must)** Terrain supports overhangs, caves, cliffs, arches and arbitrary elevation, as defined in TR-01.

**TC-02 (Must)** Resolution (voxel size) is a per-world setting from 0.25 m to 16 m, with presets: *Chunky* (4 m), *Low Poly* (2 m), *Medium* (1 m), *Fine* (0.5 m). Average triangle edge length is approximately the voxel size. The setting must be chosen at creation and shown clearly with a preview.

**TC-03 (Must)** **Resample:** change the resolution of an existing world with a preview, as a single undoable operation. It is documented as lossy (detail may be lost when going coarser).

**TC-04 (Must)** Shading style is a per-world setting: **Faceted** (flat shaded), **Smooth**, or **Hybrid** (faceted above an angle threshold, smooth below). Switching is instant (shader-side) and requires no re-bake.

**TC-05 (Should)** **Organic irregularity:** a seeded vertex jitter (0–1) breaks the regular grid look that Surface Nets would otherwise show.

**TC-06 (Must)** Mesh quality: watertight surfaces, consistent winding, no degenerate or zero-area triangles, and no visible cracks between neighbouring chunks or LOD levels at default settings.

**TC-07 (Should)** Feature-preserving meshing option to keep sharp creases on cliff edges and ridges.

**TC-08 (Should)** A **Cleanup** operation removes tiny floating fragments and sub-voxel slivers (size threshold configurable), also available as a bake option.

**LOD and culling**

**TC-10 (Must)** At bake time the terrain generates an LOD chain. LOD0 is the authored resolution and each next level doubles the voxel size. Default 4 levels (configurable up to 6), with configurable distances and hysteresis.

**TC-11 (Must)** Neighbouring chunks at different LOD levels join without visible cracks (stitching or skirts; technique chosen in Milestone 0).

**TC-12 (Should)** LOD transitions are hidden with dithered cross-fade or geomorphing.

**TC-13 (Should)** **Distant terrain:** beyond the loaded radius, the world is shown as merged ultra-coarse proxy meshes that are always resident and cost few draw calls (default far distance 3 km, configurable).

**TC-14 (Must)** Per-chunk frustum and distance culling. **(Should)** Compatible with Unity 6 GPU Occlusion Culling for terrain and objects.

**Rendering**

**TC-20 (Must)** One shared terrain shader (Shader Graph plus HLSL) providing: triplanar texturing, palette materials, vertex tint, selectable shading style, fog, shadows, and SRP Batcher compatibility. No UV unwrapping is required, because caves and cliffs make UVs impractical.

**TC-21 (Must)** Terrain casts and receives shadows and works in URP Forward and Forward+. **(Should)** Deferred.

**TC-22 (Should)** Indirect lighting through Adaptive Probe Volumes (including their streaming). Baked lightmaps are unsupported in v1 and this is documented.

**TC-23 (Must)** Vertex data is compact: quantized position, packed material indices and weights, tint, and optional normal.

**Collision**

**TC-30 (Must)** Collision closely matches the visual LOD0 surface. Colliders are MeshColliders per section, with cooked data prepared at bake time and loaded asynchronously. An optional coarser collision LOD saves memory.

**TC-31 (Must)** Collision is streamed in a configurable radius around each interest source (default smaller than the visual radius). The API reports whether collision is ready for any position (RT-12).

**TC-32 (Must)** Terrain layer and tag are configurable. A surface lookup API maps a `RaycastHit` (triangle index) to the palette material, for footsteps, impact effects and per-surface friction logic. **(Could)** Optional split colliders per material for per-material PhysicsMaterials.

**TC-33 (Must)** Editor tools never depend on cooked colliders (brushes raycast the field directly). **(Should)** Optional editor colliders so editor physics, ragdolls or physics-based placement work in the World Scene.

**TC-34 (Should)** Optional per-chunk NavMesh baking through AI Navigation, loaded and unloaded with the chunk. Alternatively, a hook lets custom navigation systems receive chunk-ready events and mesh data.

**Queries without loaded colliders**

**TC-40 (Must)** A coarse always-resident lookup (default 4 m cells) stores top-surface height and dominant surface material. It answers `GetApproximateHeight(x, z)` and `GetApproximateSurface(x, z)` anywhere in the world, even in unloaded areas, for spawning, AI planning and map building. In loaded areas, precise Physics raycasts are recommended. Overhang and cave areas return the top surface only, and this is documented.

**Acceptance criteria**

- An automated test finds zero open mesh edges and zero seam cracks across every chunk border and LOD pair in a 4 × 4 km reference world containing caves, overhangs and cliffs.
- A grid of downward raycasts over the loaded radius hits terrain colliders everywhere surface exists (no collision holes).
- Switching shading style on a 4 × 4 km world is visually instant (under 1 frame of editor repaint) and needs no re-bake.

### 4.3 Brush System and Terraforming Tools (BR / ST)

**Shared brush system**

**BR-01 (Must)** One brush system serves terrain sculpting, material painting, foliage painting and object scattering, so brushes, presets and hotkeys behave identically everywhere.

**BR-02 (Must)** Brush parameters: size, strength/opacity, falloff curve (presets plus custom curve), spacing, rotation, and per-stamp jitter (size, rotation, strength).

**BR-03 (Must)** Stroke modes: continuous stroke, single stamp (click), and straight line (Shift-click). **(Could)** Spline stroke.

**BR-04 (Must)** Default brush library: Soft Round, Hard Round, Rocky (noise-modulated), Ridge, Crater, Plateau, Cliff Chisel, Smooth Blob. Presets are saved and shared as assets.

**BR-05 (Must)** Custom brushes from a grayscale texture, projected along the view direction, surface normal or world Y. **(Could)** Custom 3D brushes from a mesh or SDF asset (for stamping rocks, arches).

**BR-06 (Must)** The brush is volumetric: it acts on the 3D region around the hit point, so overhangs and walls are edited correctly from any camera angle. A cursor projected on the surface shows size, falloff and affected area, including inside caves.

**BR-07 (Should)** **Air placement:** when the cursor ray hits nothing (e.g. inside a cave or in open sky), the brush can be placed at an adjustable depth along the view ray, so material can be added or carved in free space.

**BR-08 (Must)** Standard hotkeys: `[` and `]` size, a modifier for strength, Ctrl to invert, Shift to smooth. All shortcuts use Unity’s Shortcut Manager and are rebindable.

**BR-09 (Should)** Symmetry: mirror across X, Z or an arbitrary vertical plane, and radial N-fold symmetry around a pivot.

**BR-10 (Should)** Pen pressure maps to size and/or strength.

**Terraforming tools**

**ST-01 (Must)** **Raise / Lower:** adds or removes terrain at the brush. By default it pushes along the averaged surface normal (so it also works on walls), with an option for world-up.

**ST-02 (Must)** **Smooth:** relaxes the surface in 3D with adjustable strength, with an option to preserve volume.

**ST-03 (Must)** **Flatten:** flattens to a plane defined by the first click (position plus normal, or horizontal). Modes: cut only, fill only, both. The plane stays editable with a gizmo while the stroke is active.

**ST-04 (Must)** **Level:** brings terrain to an absolute world height, entered as a value or picked with an eyedropper.

**ST-05 (Must)** **Extrude:** drag from the surface to pull terrain outward along the normal, view or an axis, to create ridges, ledges and overhangs. Drag distance sets length, and falloff shapes the profile.

**ST-06 (Must)** **Undercut:** carves horizontally into a wall to form overhangs and ledges, with an optional lip.

**ST-07 (Must)** **Cliff tool:** draw a line or curve; the tool builds a cliff face along it with adjustable height, angle, roughness, strata/ledges, erosion noise and talus at the base. A live preview is shown before committing.

**ST-08 (Must)** **Cave tool** with four modes:

- *Tunnel:* a 3D path with handles, radius, radius noise, wobble, and floor flattening so tunnels are walkable
- *Chamber:* a noisy ellipsoid cavity
- *Entrance:* carve inward from the surface along the view direction
- *Freehand:* subtract with noise

Caves must look natural out of the box (automatic noise and smooth blending with the surrounding rock). Paths and chambers remain editable until committed.

**ST-09 (Should)** **Terrace:** stepped shelves with a configurable height interval and slope.

**ST-10 (Should)** **Erode and Naturalize:** thermal and hydraulic-style erosion approximations over a brush or box region, plus a *Naturalize* pass that adds small fractal detail so sculpts look less like computer-generated blobs.

**ST-11 (Should)** **Roughen:** add or subtract procedural noise (Perlin, ridged, Voronoi) with scale and amplitude.

**ST-12 (Should)** **Path / Ramp:** draw a spline to carve a flat path, road bed or ramp with configurable width and embankment slopes that blend into the surroundings.

**ST-13 (Should)** **Primitive stamps:** add, subtract or smooth-union spheres, boxes, capsules and cones with standard Unity handles, for fast blocking-out of arches, mesas and rock formations.

**ST-14 (Should)** **Region operations:** box or sphere selection with move, rotate, scale, duplicate, mirror, delete, and copy/paste of terrain, optionally including the materials, foliage and objects inside.

**ST-15 (Could)** Import a mesh as a solid stamp (voxelisation) for hand-modelled arches and landmarks.

**Behaviour and quality**

**ST-16 (Must)** All add/subtract operations blend smoothly into existing terrain (smooth union/difference) with a *Blend* parameter, and keep the distance field well-behaved so later tools do not produce spikes, holes or stair-stepping. A re-normalisation pass runs automatically where needed.

**ST-17 (Must)** **Material inheritance:** newly created surface inherits the material of the surface it grew from (carving a cave keeps the rock material; raising ground keeps the ground material). The user can instead force the active palette material.

**ST-18 (Must)** **Undo/Redo:** every stroke or operation is exactly one Unity undo step. Undo is memory-bounded by storing compressed deltas of the changed bricks. Default depth is 100 steps or 512 MB, whichever comes first, and is configurable.

**ST-19 (Must)** **Responsiveness:** the cursor updates every frame. For a brush up to 16 voxels in radius, edited geometry is visible within 50 ms of a dab. Larger brushes show partial results progressively. Nothing blocks the editor for more than 100 ms. Long operations (erosion, resample, large region ops) run asynchronously with progress and cancel.

**ST-20 (Must)** Only affected bricks and chunks are remeshed and uploaded. LOD0 near the camera updates first. Coarser LODs and far proxies update in the background.

**ST-21 (Must)** Brush picking raycasts the field directly (ray-marching with empty-brick skipping), so it works inside caves, on overhangs and without colliders. Foliage and placed objects can be optionally ignored by picking.

**ST-22 (Must)** Editing outside existing data extends the world automatically (WA-03). *Revised (DECISIONS.md P-6): edits stay inside the tile extent; the world grows by adding tiles.*

**ST-23 (Should)** **Protection mask:** protect regions from edits (box or painted), to guard finished areas.

**ST-24 (Should)** **Measurement overlay:** height, slope angle and distance at the cursor, plus an optional height grid.

**Acceptance criteria**

- A new user can produce a believable mountain with a cliff face, an overhang and a walkable cave using only the default brushes and tools in under 15 minutes, without changing any parameter (usability test).
- A 200-stroke session on the 4 × 4 km reference world keeps the editor above 30 FPS, and undoing all strokes restores the data bit-exactly.
- Carving a cave in the middle of a painted grass hillside produces rock-coloured cave walls (material inheritance) and leaves no foliage floating in the carved space (FO-13).

### 4.4 Material Painting (MP)

**Palette**

**MP-01 (Must)** A **Material Palette** asset holds an ordered list of at least 16 entries (target 32). Each entry has: name, type (solid colour or textured), tint, textures (albedo, optional normal, optional mask), triplanar scale and sharpness, and a surface type tag used by the surface lookup (TC-32) and by gameplay code.

**MP-02 (Should)** Textured entries can use separate settings for top-facing and side-facing surfaces (e.g. grass on top, rock on cliffs) with an adjustable blend angle.

**MP-03 (Must)** Each surface point blends up to four materials. A world-level **Material Blend** mode switches instantly between *Blended* (smooth transitions) and *Hard-Edged* (each triangle takes its dominant material, giving a crisp low poly look).

**MP-04 (Should)** A paintable **tint layer** (multiplicative colour and brightness variation) adds gradients and variety on top of materials.

**Painting tools** (all reuse the shared brush system, BR-01 to BR-10)

**MP-10 (Must)** **Paint** (opacity and hardness), **Erase** (reset to the base material), **Replace** (change material A to B only where A exists), **Smooth** (blend relaxation) and **Eyedropper** (pick the material under the cursor).

**MP-11 (Must)** Painting is volumetric and acts on every surface within the brush volume, including walls, overhangs and cave interiors. A *Surface Filter* controls what is affected: *Camera-facing only* (default), *All surfaces in volume* (reaches hidden surfaces), or *By normal* (e.g. only surfaces facing down, for ceilings).

**MP-12 (Must)** **Fill:** flood-fill a connected surface region with thresholds for normal angle, existing material and maximum distance.

**MP-13 (Should)** **Rule-based auto painting:** rule assets assign materials by slope, height, curvature (convex/concave), enclosure (detects cave interiors via sampling), noise and world-position masks. Rules can be applied to a brush area, a selection or the whole world, with a preview, as one undoable operation.

**Cave and interior workflow**

**MP-20 (Must)** **Cutaway view:** an adjustable clipping plane or box in the Scene view, moved with a gizmo and flippable, applied to the editor view of terrain, foliage and objects, so the interior of caves and tunnels can be seen and painted.

**MP-21 (Should)** **X-ray mode:** terrain renders semi-transparent with interior surfaces visible, combined with the *All surfaces in volume* filter and an outline preview of what will be painted.

**MP-22 (Should)** **Isolation toggles:** hide foliage, objects, zones or the terrain tint to keep painting readable, with one-click presets such as *Interior Only*.

**MP-23 (Should)** **Surface Classes command:** within a selected region, assign materials to floors, walls and ceilings in one step using angle thresholds. This is the quickest way to dress a cave system.

**Performance**

**MP-30 (Must)** Painting updates only affected bricks and chunks. Brush sizes of 100 m or more remain smooth. Applying a rule or fill over the whole 4 × 4 km reference world completes in under 10 seconds, asynchronously.

**MP-31 (Must)** Material storage must stay compact (default at most 4 bytes per surface voxel for materials plus tint).

**Acceptance criteria**

- Painting the floor, walls and ceiling of a 30 m cave takes no more than three commands or strokes using cutaway view and *Surface Classes*.
- Switching *Material Blend* between Blended and Hard-Edged is instant and needs no re-bake.
- No visible texture stretching on vertical cliffs or cave ceilings (triplanar verified on test scenes).

### 4.5 Foliage (FO)

**Foliage types and variants**

**FO-01 (Must)** A **Foliage Type** asset is created from a prefab. The package extracts meshes and materials from all renderers and respects an existing LODGroup. Colliders and scripts on the prefab are ignored unless the type is marked *Collidable* (FO-12).

**FO-02 (Must)** Per-type settings:

- Density (instances per m²) and minimum spacing
- Scale range (uniform, with optional non-uniform range)
- Yaw (random or fixed), maximum random tilt, and *Align to surface* (0–100%)
- Position jitter and vertical offset (sink into the ground)
- Slope range, altitude range, and an allowed-materials mask
- Shadow casting/receiving, layer, draw distance, LOD distances, cross-fade
- Colour variation (random tint per instance)
- Wind mode (WI-03) and collision mode (FO-12)

**FO-03 (Must)** **Variants:** each type holds a weighted list of variants (prefab, weight, optional scale/rotation/tint overrides). **Foliage Sets** group several types with ratios (for example *Forest Floor*: grass, ferns, flowers, mushrooms), so one stroke paints a natural mix.

**FO-04 (Must)** A foliage palette in a Scene view overlay with thumbnails, search, multi-select, per-type enable/disable and per-type brush overrides.

**Painting behaviour**

**FO-10 (Must)** **Paint** behaves as a user expects:

- It is **density-aware**: holding the brush tops up to the target density, and instances never pile up on repeated passes
- Results do not depend on mouse speed (strokes sample at fixed spacing)
- It respects slope, altitude and material filters
- Instances land on any surface, including cave ceilings and walls, and honour surface alignment

**FO-11 (Must)** Further tools: **Erase** (all types or only selected types), **Select/Move** (individual or multiple instances with the standard transform gizmo), **Replace** (swap type), **Modify** (scale or rotate instances inside the brush), and **Re-randomise** (reapply variation to a region).

**FO-12 (Should)** **Collision:** a type may define a collider (capsule, box or mesh from the prefab). Colliders are created from a pool only within a configurable radius around interest sources. Grass and small plants have no colliders.

**FO-13 (Must)** **Terrain following:** when a terrain edit changes the surface under existing instances, affected instances are re-evaluated at the end of the stroke:

- If the surface moved within the snap distance (default 2 m, configurable), the instance is re-snapped along its stored attachment direction
- If it is now buried or floating beyond the snap distance, it is re-snapped to the nearest valid surface within a search radius, or removed if there is none
- The behaviour can be turned off per type or per session, and undo restores every changed instance

**FO-14 (Should)** **Scatter by rules:** auto-populate a region or the whole world per type or set, using material mask, slope, altitude, noise-based clumping, exclusion areas and a seed. Re-runnable and undoable.

**FO-15 (Should)** **Exclusion zones:** no-foliage volumes or splines (roads, buildings) block painting and scatter, with an optional *Clear under object* for placed objects.

**FO-16 (Could)** Paint foliage onto the surfaces of placed static objects such as large rocks.

**Data and rendering**

**FO-30 (Must)** Instances are stored as compact data, not GameObjects. Target at most 24 bytes per instance (quantized position relative to the chunk, packed rotation, scale, type/variant ID, seed). The editor remains responsive with at least 1,000,000 instances.

**FO-31 (Must)** Rendering uses GPU instancing in per-chunk batches (BatchRendererGroup or equivalent core API) with SRP Batcher-compatible materials. Culling is per chunk (frustum and distance) plus per-instance culling and LOD selection in jobs or compute. Shadow rendering has its own distance and culling.

**FO-32 (Must)** Performance target on the reference PC: at least 500,000 visible mixed instances (grass, bushes, trees) at 60 FPS. Draw calls scale with *types × LODs*, not with chunk or instance count.

**FO-33 (Should)** Billboard/impostor LOD for trees, with cross-fade, generated or authored.

**FO-34 (Must)** Runtime **density scale** (0–1, deterministic thinning via per-instance hash) and per-type draw distance multipliers, exposed through the settings API (RT-40).

**FO-35 (Should)** **Ground colour blending:** grass and small plants can blend their base colour towards the terrain colour beneath them, so repainting the ground automatically re-tints the plants.

**FO-36 (Should)** Runtime removal and restoration of individual instances (a chopped tree) without rebuilding the chunk (RT-60).

**Acceptance criteria**

- Painting grass over a 20 m radius at density D yields a measured density within ±10% of D, regardless of stroke speed or repeated passes.
- Raising a hill under painted grass leaves every blade attached to the new surface (automated test on random edits).
- The 500,000-instance reference scene holds 60 FPS on the reference PC.

### 4.6 Wind (WI)

**WI-01 (Must)** A central wind system provides a **global wind** (direction, speed, strength, turbulence, gust frequency, noise scale) and any number of local **Wind Zones** (`WorldWindZone` component). Zones can be a box, a sphere or a global directional override, with direction, speed, strength, turbulence, gust pulse, falloff distance, priority and blend mode (additive or override). **(Could)** Radial zones (fans, explosions).

**WI-02 (Must)** Wind is evaluated on the GPU. Zones are uploaded as a small structured buffer, and an animated noise texture drives variation. There is no per-instance CPU work, and cost scales with the number of active zones (default limit 16, configurable).

**WI-03 (Must)** Each Foliage Type has a **Wind Mode**: *None*, *Grass* (bends from the base, strongest at the tip), *Bush* (whole-plant sway plus leaf flutter), *Tree* (trunk sway, branch and leaf flutter) or *Custom* (own shader using the provided subgraph). Types set to *None*, and every object without a wind-capable material, are never affected.

**WI-04 (Must)** The package ships wind-capable URP shaders (foliage lit, grass, leaf cards, tree) and a Shader Graph subgraph plus HLSL include for adding wind to custom shaders. Documentation defines the vertex mask convention (for example vertex colour R = flexibility, G = phase). **(Should)** An automatic mask derived from height above the pivot for meshes without painted masks.

**WI-05 (Should)** Placed static objects with wind-capable materials (such as trees) respond to wind too, with a per-material toggle.

**WI-06 (Must)** CPU sampling API (`World.Wind.Sample(position)`) returns a wind vector consistent with the shaders, for particles, cloth and gameplay.

**WI-07 (Should)** Wind quality levels (Off, Low, Medium, High) in the runtime settings, and simplified wind on distant LODs.

**WI-08 (Should)** Editor preview: animated wind in the Scene view (toggle) and zone gizmos showing direction and volume.

**WI-09 (Could)** Interactive bending: players and moving objects push grass through a small influence texture around interest sources.

**Acceptance criteria**

- Turning wind on for 100,000 grass instances adds no measurable CPU frame time (within ±0.1 ms).
- A rock and a tree standing next to each other inside one wind zone: only the tree moves.
- Entering a wind zone volume changes the shader result smoothly across the falloff distance, with no visible pop.

### 4.7 Placed Objects (PO)

Placed objects are static or semi-static objects such as huge rocks, trees, ruins and props that belong to the terrain.

**PO-01 (Must)** Two equivalent ways to place objects: the **Object Placement tool** (palette, click-to-place, brush scatter) and ordinary Unity **drag and drop** of any prefab into the World Scene.

**PO-02 (Must)** **Belonging:** any GameObject under the world’s `Objects` root, or carrying a `WorldObject` component, is a placed object. Dropping a GameObject anywhere in the World Scene adopts it automatically (with a short notice) by adding `WorldObject` and a stable GUID. At bake time each object is assigned to chunks by its bounds (CH-05).

**PO-03 (Must)** Full transform control with the standard Unity gizmos. Helpers: surface snap, grid and vertex snap, align to normal, sink/embed depth, and a *Snap to ground* command for selections.

**PO-04 (Must)** **Placement tool:** raycasts the terrain and other placed objects, shows a ghost preview and places on click. Options: random yaw and tilt, random uniform scale range, align-to-normal percentage, offset, weighted prefab sets, and a brush scatter mode with density and minimum spacing. Randomness settings share the same controls as foliage.

**PO-05 (Must)** **Runtime batch mode** is chosen per prefab or object, with an automatic heuristic as the default:

- **Merged:** static meshes of a chunk are combined per material at bake time. Best for many unique or small pieces.
- **Instanced:** repeated prefabs render through GPU instancing like foliage. Best for rocks and trees reused many times.
- **GameObject:** a real pooled prefab instance is created when the chunk loads. Required for scripts, animators, audio, lights, triggers and anything non-static.

The heuristic selects *Instanced* or *Merged* for objects that only have MeshFilter, MeshRenderer, LODGroup and colliders, and *GameObject* for everything else.

**PO-06 (Must)** Colliders of merged and instanced objects are created from a pool only within the collision radius, so visual and collision distances are independent.

**PO-07 (Must)** LODGroups are honoured in every batch mode. Each prefab or object has an optional cull distance. **(Could)** Auto-generated far proxies (a merged simplified mesh per chunk for objects beyond a set distance).

**PO-08 (Should)** **Grounded flag** (on by default for objects placed with the tool, off for drag-and-drop): after a terrain edit, the editor lists objects that are now floating or buried and offers a one-click *Snap to ground*. Objects are never moved silently.

**PO-09 (Must)** Placed prefabs stay real prefab instances in the editor. The bake stores the prefab reference, transform, active state, layer and tag. **(Should)** Per-instance property overrides are supported by baking an override-aware generated prefab.

**PO-10 (Must)** One-off scene GameObjects that are not prefab instances are baked into generated prefab assets automatically.

**PO-11 (Should)** For very high counts, the placement tool can store objects as **data instances** (like foliage, with full per-instance transforms) instead of GameObjects, editable with the select tool. The default is GameObjects, expected to be comfortable up to a few thousand.

**Acceptance criteria**

- Dragging a rock prefab onto the terrain and pressing Play shows the rock in the right chunk, loading and unloading with it.
- 200 copies of the same rock bake to a single instanced batch per LOD, not 200 draw calls.
- An object that spans two chunks appears exactly once and stays visible while either chunk is loaded.

### 4.8 Dynamic Objects (DY)

Dynamic objects do not belong to the terrain but must be taken into account when chunks load and unload. They may move, be non-static and have their own lifecycle: enemies, creatures, moving platforms, gameplay triggers, vehicles.

**DY-01 (Must)** A `WorldDynamic` component (or the equivalent `World.Dynamics.Register` call) registers any GameObject with the world. The object keeps its normal life in its own scene and is not baked, unless it is a *Spawned* object.

**DY-02 (Must)** Three binding modes:

- **Spawned (chunk-bound):** authored in the World Scene, baked as a spawn record (prefab, home position, parameters, GUID). It is instantiated when its home chunk loads and despawned when the chunk unloads.
- **Tracked (runtime-registered):** created by game code and registered. The world tracks the chunk it currently stands in and applies its unload policy.
- **Independent:** not affected by streaming at all (for example the player), but can act as an interest source.

**DY-03 (Must)** **Unload policy** applied when a tracked or spawned object’s chunk would unload:

- *Keep Chunk Loaded:* pins the chunk at a configurable minimum detail (collision only, or full)
- *Freeze:* disables renderers, physics and scripts (via an interface) and resumes on reload
- *Despawn:* returns to the pool or destroys, optionally respawning at its home position when the chunk loads again
- *Custom:* calls user callbacks (`IWorldDynamicHandler`)

Defaults are *Freeze* for tracked objects and *Despawn* for spawned objects. Policies are set per object and as defaults in a Dynamic Profile asset.

**DY-04 (Must)** The world updates each registered object’s chunk membership on a budgeted schedule (default every 0.2 s or after moving a minimum distance, with a per-frame cap), with hysteresis so objects on chunk borders do not cause load/unload flicker. It raises `OnEnterChunk` and `OnLeaveChunk` events.

**DY-05 (Must)** **Collision guard:** a dynamic object flagged `NeedsTerrainCollision` is held still (kinematic or frozen) until the terrain collision beneath it is ready, then released. This prevents falling through the ground after spawn, chunk reload or teleport. The same check is available for the player through the API (RT-12).

**DY-06 (Must)** **Interest sources:** any transform can be registered as an interest source with its own radius profile (player, cutscene camera, remote player, vehicle, AI director). The loaded area is the union of all interest sources. A `WorldInterest` component is provided.

**DY-07 (Should)** Look-ahead: an interest source’s velocity extends loading in the direction of travel, for vehicles and flight.

**DY-08 (Should)** **Persistence hooks:** an `IWorldPersistent` interface (`CaptureState`, `RestoreState`) is called when objects are frozen, despawned or respawned. The package does not write save files, but offers a `WorldStateSnapshot` (JSON/binary) the game can plug into its save system.

**DY-09 (Should)** A default pool implementation for spawned objects (`IWorldObjectPool`), replaceable by the game.

**DY-10 (Could)** Simulation LOD: frozen distant objects may receive a lightweight `OnFarTick` callback for abstract AI simulation.

**Acceptance criteria**

- A rigidbody enemy spawned into a chunk whose collision is not yet ready stays frozen until the ground exists, then drops onto it (no fall-through in 1,000 automated spawn/teleport tests).
- A patrolling enemy walking across ten chunk borders is never despawned while its policy is *Keep Chunk Loaded*, and is frozen and resumed correctly under *Freeze*.
- A moving platform crossing a chunk border remains continuously loaded.

### 4.9 World Elements (WE): Lights, Particles, Volumes, Audio

**WE-01 (Must)** Any GameObject under the `Objects` root, or carrying a `WorldElement` component (added automatically), can be a world element: lights, particle systems, VFX Graph effects **(Should)**, URP Volumes, audio sources and reverb zones, trigger volumes, decal projectors and reflection probes. Elements are baked as GameObject-mode objects.

**WE-02 (Must)** Each element has a **load rule**: *With chunk* (default), *By distance* (loads when an interest source is within a given distance, regardless of chunk membership; for large lights and volumes) or *Always* (resident for the whole session).

**WE-03 (Must)** Elements larger than a chunk are registered with every overlapped chunk (CH-05).

**WE-04 (Must)** URP Volumes: global volumes are *Always*, local volumes load with their chunks, and volume blending works across chunk borders.

**WE-05 (Should)** **Light budget:** a limiter caps active realtime lights and shadow-casting lights by priority and distance, designed for URP Forward+. Baked lights are unsupported in v1.

**WE-06 (Should)** Particle and VFX elements are culled or paused when far or off-screen, with a *Prewarm* option for ambient effects such as fog and dust.

**WE-07 (Should)** Ambient audio emitters and reverb zones load by distance, and can be driven by zones (ZN-08).

**WE-08 (Must)** In the World Scene, elements are always visible and editable like normal scene objects, independent of streaming.

### 4.10 Zones and Biomes (ZN)

Nice-to-have in the original concept; specified here as **Should** so that it can be scheduled after the core.

**ZN-01 (Should)** A **Zone** has a name, ID (GUID), colour, priority, tags and property values.

**ZN-02 (Should)** A **Zone Schema** asset defines the available properties (name, type: float, int, bool, string, colour, enum; default, range, unit). A starter template includes Temperature, Humidity, Danger Level and Ambient Audio. Users can extend the schema, and custom property types can be added through an interface.

**ZN-03 (Should)** Zone shapes: **spline polygon with a Y range** (default), **3D volume** (box, sphere or convex mesh, for caves and interiors) and **painted 2D mask** **(Could)**. A zone may combine several shapes.

**ZN-04 (Should)** **Overlap and blending:** zones can be nested (parent and child) and are evaluated by priority. A *feather distance* at borders blends numeric properties smoothly; categorical properties take the highest-priority value. A query can return the full stack.

**ZN-05 (Should)** **Authoring:** a Zone tool in the Scene view to click-draw polygons snapped to the terrain, edit vertices, set height ranges and colours, with a tinted overlay and labels. A zone list window supports filter, isolate and multi-select.

**ZN-06 (Should)** **Runtime query API**, always available regardless of chunk streaming (zone data is small and permanently resident, with a spatial index; target under 5 µs per query):

- `GetZoneAt(position)` and `GetZonesAt(position, list)`
- `GetProperty<T>(position, key)` (blended where numeric)
- `GetZoneById` and `GetZoneByName`

**ZN-07 (Should)** **Tracking:** a `ZoneTracker` component for any transform (typically the player) raises `OnZoneEntered`, `OnZoneExited` and `OnZoneChanged` (C# events and UnityEvents), throttled and with hysteresis.

**ZN-08 (Should)** Optional zone-driven hooks: ambient audio, scatter-by-rules restricted to a zone (FO-14), and map overlays (MM-05).

**ZN-09 (Should)** A `ZoneVolumeBlender` component blends URP Volume weights or profiles according to zone membership and feathering.

**Acceptance criteria**

- A player walking across a feathered border sees a temperature value change smoothly, with `OnZoneChanged` raised exactly once per crossing.
- A cave zone (3D volume) under a mountain returns the cave zone inside the cave and the mountain zone on the surface directly above.

### 4.11 Runtime World Management (RT)

**Lifecycle**

**RT-01 (Must)** **Load:** `WorldManager.LoadAsync(WorldAsset, WorldLoadOptions)` returns a `WorldInstance`. It is awaitable (Unity `Awaitable`), coroutine-friendly and callback-friendly. Options include: initial interest source or position, required-ready radius, progress reporting, container mode and a settings preset.

**RT-02 (Must)** The load completes when the area around the initial interest source is ready (visuals, collision and objects, within the required-ready radius). Further streaming continues in the background. Progress (0–1) is reported.

**RT-03 (Must)** **Unload:** `Unload()` / `UnloadAsync()` removes everything: chunks, pooled objects, GPU buffers, native memory, event subscriptions and the runtime container. It is safe to call when switching to a main menu. Test: 50 load/unload cycles return memory to baseline within 1%.

**RT-04 (Must)** **Container:** runtime content lives under a runtime root. By default this is a dedicated additive scene created by the package, which keeps the game scene clean and makes unloading trivial. Alternatively it can be parented into the active scene. Game scene objects are never touched.

**RT-05 (Must)** The authoring World Scene is not needed at runtime. Authoring-only components are stripped from builds. The World Scene itself can also run in Editor Play Mode for testing.

**RT-06 (Should)** Several worlds can be loaded at once as separate `WorldInstance` objects, with an optional coordinate offset (follows from PK-04).

**RT-07 (Must)** `PauseStreaming`, `ResumeStreaming`, `ForceRefresh`.

**RT-08 (Should)** **Teleport support:** `PrepareAsync(position, radius)` preloads the destination before the player moves, and the game controls any fade or loading screen.

**Streaming**

**RT-10 (Must)** Each chunk moves through the states *Unloaded → Queued → Loading → Ready → Active → Unloading*. Content is organised in layers: far terrain, terrain visual (LOD rings), terrain collision, foliage, placed-object visuals, placed-object colliders, spawned dynamics and elements.

**RT-11 (Must)** Each layer has its own radius, for example: far proxy 3 km, terrain visual 1.5 km, foliage 250 m, objects 400 m, collision 150 m. Defaults are tuned by the reference benchmark.

**RT-12 (Must)** **Readiness API:** `IsAreaReady(position, radius, flags)` for visuals, collision and objects; an awaitable `WaitUntilReadyAsync(...)`; and an `OnAreaReady` event. The collision guard (DY-05) and the player spawn flow use this.

**RT-13 (Must)** Main-thread streaming work is time-sliced to a configurable budget (default 2 ms per frame). Disk IO, decompression, mesh data preparation and collider data run on worker threads or jobs. At default settings on the reference PC, streaming causes no frame longer than 4 ms above baseline, and no steady-state GC allocation.

**RT-14 (Must)** Requests are prioritised nearest-first and view-direction-aware, obsolete requests are cancelled when the player moves, and the number of concurrent loads is configurable.

**RT-15 (Must)** The unload radius exceeds the load radius by a configurable hysteresis margin to avoid load/unload thrashing.

**RT-16 (Should)** **RAM cache:** recently unloaded chunk data is kept in memory up to a configurable budget (LRU) so that backtracking is instant. GPU resources exist only for active chunks.

**RT-17 (Must)** **Pooling** for GameObjects, meshes and colliders. Terrain, foliage and instanced content never use per-chunk Instantiate/Destroy of GameObject hierarchies. Only *GameObject*-mode objects are instantiated, from pools.

**RT-18 (Must)** Streaming behaves identically in Editor Play Mode and in builds.

**Settings**

**RT-40 (Must)** A `WorldSettings` asset holds defaults edited in the editor, with a runtime-mutable mirror at `world.Settings`. Changes apply live and raise `OnSettingsChanged`. Runtime-changeable: layer radii, hysteresis, LOD bias and distances multiplier, foliage density and draw distance, shadow distances, collision radius, streaming budget, concurrent loads, wind quality, light budget. Chunk size, resolution and LOD structure are bake-time settings and are documented as not runtime-changeable.

**RT-41 (Must)** **Quality presets** (Low, Medium, High, Ultra, custom) as assets, with `ApplyPreset(name)` and simple scalar helpers such as `Settings.ViewDistanceScale` for options menus.

**RT-42 (Should)** Settings serialise to and from JSON, with a PlayerPrefs helper.

**RT-43 (Should)** An optional **adaptive quality** controller scales radii and foliage density to hold a target frame time.

**Queries and events**

**RT-50 (Must)** Terrain queries: `GetApproximateHeight`, `TryRaycast` (physics where loaded, coarse data elsewhere), `GetSurfaceMaterial(RaycastHit)`, `TryGetGroundPosition(x, z, fromY)`, `IsPositionLoaded`, `GetChunkAt`, and chunk/world coordinate conversion.

**RT-51 (Must)** Object queries: `FindObjectsInRadius` for placed objects (answered from data, even if not currently instantiated), `QueryFoliage(position, radius, type)`, and `TryGetObject(guid)`.

**RT-52 (Must)** Events: world loaded/unloaded, chunk loaded/unloaded, area ready, settings changed, plus the zone and dynamic-object events defined earlier.

**RT-53 (Should)** **Debug tooling:** an in-game overlay and gizmos showing chunk states, loaded counts, triangles, instances, draw calls, memory and queue length, with optional console commands.

**State deltas**

**RT-60 (Must)** Runtime changes to non-terrain content are recorded as per-chunk deltas: hiding or removing placed objects and foliage instances by ID, and restoring them. Deltas are re-applied whenever a chunk reloads, so a chopped tree stays chopped. `World.State.Capture()` and `Restore()` produce a serialisable snapshot (DY-08). Terrain meshes are unaffected (CD-1).

**RT-61 (Should)** `World.Objects.SetEnabled(guid, bool)` toggles placed objects such as gates and doors.

**Acceptance criteria**

- A game scene with a player and UI loads the world with one `await` call, the player appears on solid ground with no fall-through, and a call to `Unload()` returns the game to its previous memory baseline.
- Walking at 8 m/s in a straight line for 5 km produces no frame spike greater than 4 ms attributable to streaming on the reference PC.
- Changing the foliage density multiplier at runtime updates the visible foliage within one second without a hitch.

### 4.12 Map and Minimap (MM)

Nice-to-have in the original concept; specified as **Should** and **Could** so it can be scheduled after the core.

**MM-01 (Should)** **Map Capture tool:** renders the world, or a chosen region, top-down and orthographically into texture(s). Settings: pixels per metre, style (*Shaded* with height tint and hillshade, *Material colours*, *Flat* for zone-based styling, or a custom material), optional contour lines, and tiled output with a mip chain for large worlds. **(Could)** Height-sliced captures for caves.

**MM-02 (Should)** A **Map Asset** stores the captured layers and the world-to-map coordinate transform, and references the marker types and the optional zone overlay.

**MM-03 (Should)** **Marker types** (`MapMarkerType` assets): icon, colour, label style, category, minimum and maximum zoom visibility, scale-with-zoom, clamp-to-edge and rotate-with-owner.

**MM-04 (Should)** **Authoring:** place markers, icons and text labels in the World Scene with a `MapMarker` component or in a Map editor window. Zone names can generate area labels automatically.

**MM-05 (Should)** **Zone overlay:** zones drawn as tinted polygons with labels, toggleable.

**MM-06 (Should)** **Runtime API:** `World.Map.AddMarker(type, position or transform, text)` returns a handle; `Remove`, `Move`, `SetVisible`, `SetDiscovered`; `WorldToMap` and `MapToWorld`; `GetMarkersInRect`; marker events.

**MM-07 (Should)** **Ready-made UI:** a UI Toolkit `MapView` control (pan, zoom, rotate, follow target, click-to-world position) and a minimap component (square or circular mask, north-up or rotating), plus a uGUI equivalent. Styling is customisable through USS or prefabs.

**MM-08 (Could)** Fog of war through a reveal-mask API (`Reveal(position, radius)`), included in the state snapshot.

**MM-09 (Could)** Multi-level maps for caves and floors, selected by height range.

**MM-10 (Could)** Marker clustering at low zoom levels.

**Acceptance criteria**

- A 4 × 4 km world captures at 1 pixel per metre in tiles in under 1 minute, and the map matches the terrain footprint to within one pixel.
- A marker added at runtime at a world position appears at the matching map position, follows its transform if one is given, and obeys zoom visibility rules.

### 4.13 Editor Experience (UX)

**UX-01 (Must)** **Native Unity 6 integration:** tools are EditorTools and Scene view Overlays (a toolbar overlay for tool selection, contextual overlays for brush and tool settings), inspectors use UI Toolkit, and defaults live in a *Project Settings* page and *Preferences*. Shortcuts use the Shortcut Manager, all edits use Unity Undo, and menus appear under `GameObject/World` and `Window/Low Poly Worldbuilder`.

**UX-02 (Must)** **Setup wizard:** create a world, pick a resolution preset, chunk size and starter terrain, and get a ready-to-sculpt World Scene in under one minute. A Quick Start sample scene is included.

**UX-03 (Must)** A **World window** with tabs: Overview (bounds, stats, bake status), Terrain, Materials, Foliage, Objects, Zones, Map, Bake and Debug. Every tool is also reachable from the Scene view overlay, so users rarely need to leave the Scene view.

**UX-04 (Must)** Scene view feedback: brush cursor, toggleable chunk grid, world bounds, a statistics HUD (triangles, instances, chunk memory), wind and zone gizmos, and a clear indicator while background remeshing is in progress.

**UX-05 (Must)** **Streaming Preview:** simulate runtime chunk loading around the Scene camera or a chosen transform, with the debug overlay showing chunk states, so the artist sees what the player will see. The editor view distance is configurable.

**UX-06 (Must)** Brush, tool and foliage settings are stored as presets and persist across sessions.

**UX-07 (Must)** **Documentation and samples:** tooltips on every setting, XML-documented public API, a manual with tutorials, and samples (demo world, player controller integration, streaming bootstrap, API usage scripts, a custom tool example).

**UX-08 (Should)** **World Validator:** detects and offers fixes for missing prefabs, objects far outside the world, floating or buried objects (PO-08), foliage density hot spots, chunks over triangle or instance budgets, non-readable meshes, and shaders incompatible with instancing or wind. Results are clickable and focus the Scene view.

**UX-09 (Should)** **Chunk Cost heatmap** overlay (triangles, instances, draw calls, memory, estimated frame cost) to find performance hot spots at a glance.

**UX-10 (Must)** **Modularity and extension API:** public interfaces for custom tools, brushes and brush modifiers, bake processors, foliage renderers, zone property types and map styles. Feature modules are separate assemblies where practical, and the Core assembly has no UI dependencies.

**UX-11 (Should)** The hierarchy stays tidy: system objects are grouped under the `World` root and hidden where possible, and placed objects can be displayed grouped by category.

**UX-12 (Should)** **Team workflow:** storage tiles minimise merge conflicts (DS-03), a dirty-tile indicator shows what changed, and a command-line bake supports CI.

**UX-13 (Must)** Unsaved world data is clearly indicated, Ctrl+S saves the scene and world data together, and entering Play Mode or a domain reload never loses edits.

**UX-14 (Should)** UI strings are centralised for future localisation (English at launch).

**Acceptance criteria**

- A new user completes setup, sculpts a hill, paints grass and presses Play with a player walking on it in under 10 minutes using only the Quick Start guide.
- Every tool and setting in the World window has a tooltip, and the public API has complete XML documentation (checked by CI).

## 5. Runtime API Overview

The API is the main integration surface for game developers. The following sketch is illustrative; exact names are finalised in Milestone 1 and then treated as a stable public surface.

**API principles**

- **API-01 (Must)** One entry point (`WorldManager`) returns a `WorldInstance`. All features hang off that instance as focused modules: `Terrain`, `Objects`, `Foliage`, `Zones`, `Wind`, `Dynamics`, `Map`, `Settings`, `State` and `Debug`.
- **API-02 (Must)** Asynchronous operations use Unity’s `Awaitable`, with coroutine and callback alternatives. Everything outside the documented thread-safe queries runs on the main thread.
- **API-03 (Must)** Events are exposed as plain C# events, with UnityEvent wrappers on the provided components.
- **API-04 (Should)** A zero-code `WorldBootstrap` component: drop it into a game scene, assign the World Asset and the player transform, and the world loads and streams.
- **API-05 (Must)** Semantic versioning, a documented stable public surface, and migration notes for breaking changes.

**Illustrative usage**

```csharp
// Load the world into the running game
WorldInstance world = await WorldManager.LoadAsync(worldAsset, new WorldLoadOptions {
    InterestSource = player.transform,
    ReadyRadius    = 150f,
    Preset         = QualityPreset.High,
    Progress       = new Progress<float>(p => loadingBar.value = p)
});

// Settings (also usable from an options menu)
world.Settings.FoliageDensity = 0.7f;
world.Settings.ApplyPreset(Medium);

// Queries
float h = world.Terrain.GetApproximateHeight(x, z);
if (world.Terrain.TryRaycast(ray, out WorldHit hit)) PlayFootstep(hit.SurfaceType);
float temp = world.Zones.GetProperty<float>(player.position, Temperature);
Vector3 wind = world.Wind.Sample(player.position);
var trees = world.Foliage.Query(player.position, 20f, treeType);

// Dynamic objects and interest sources
world.Dynamics.Register(enemy, UnloadPolicy.Freeze);
world.AddInterestSource(vehicle, vehicleProfile);
await world.WaitUntilReadyAsync(destination, 100f, ReadyFlags.Collision);

// State, map, and teardown
WorldStateSnapshot save = world.State.Capture();
world.Objects.SetEnabled(gateGuid, false);
MapMarkerHandle marker = world.Map.AddMarker(questType, npc.transform, Quest);
await world.UnloadAsync();
```

## 6. Non-Functional Requirements

### 6.1 Reference hardware and benchmark world

All performance targets are measured on the following reference setup. Targets are initial and are validated or adjusted in Milestone 0.

- **Reference PC:** 6-core desktop CPU (class of Ryzen 5 3600 or Core i5-10400), 16 GB RAM, GPU class of RTX 3060, NVMe SSD, 1080p.
- **Reference world:** 4 × 4 km, 2 m resolution, with mountains, cliffs, overhangs and at least 20 cave systems; 1.5 million foliage instances in total (500,000 visible at once); 20,000 placed objects; 40 zones; 200 dynamic objects.

### 6.2 Performance

- **NF-P01 (Must)** World system CPU cost on the main thread, steady state (no loading): at most 1.0 ms per frame. Streaming spikes follow RT-13.
- **NF-P02 (Must)** Rendering: at default radii, at most 1.5 million visible terrain triangles and at most 400 draw calls for the whole world (terrain, foliage, objects), with SRP Batcher and instancing.
- **NF-P03 (Must)** GPU cost of world rendering at most 8 ms at 1080p on the reference PC (including shadows), at default quality.
- **NF-P04 (Must)** Runtime memory for the world system at default radii: at most 1 GB RAM and 1.5 GB VRAM.
- **NF-P05 (Should)** Baked data for the reference world: at most 1 GB on disk, all LODs included, with per-chunk compression.
- **NF-P06 (Must)** Editor: at least 30 FPS (target 60) when navigating the full reference world in the Scene view, and editing responsiveness as defined in ST-19. Opening the World Scene takes at most 10 seconds.
- **NF-P07 (Must)** Load and unload: no memory leaks across repeated cycles (RT-03), and chunk loading never blocks the main thread beyond the budget (RT-13).
- **NF-P08 (Must)** Zero steady-state GC allocations in all per-frame runtime code.

### 6.3 Quality and robustness

- **NF-Q01 (Must)** Data integrity: all binary files are written atomically with checksums, the previous version is retained as a backup, and a failed write never corrupts existing data.
- **NF-Q02 (Must)** Deterministic results for baking and for seeded random operations (scatter, jitter, noise).
- **NF-Q03 (Must)** Graceful degradation: a missing or corrupt chunk file logs a clear error and skips the chunk rather than crashing the game.
- **NF-Q04 (Must)** Domain reload and Play Mode transitions are safe, with no lost state and no leaked native memory or jobs.
- **NF-Q05 (Must)** Clear, actionable error messages and warnings in the editor, with a link to the relevant documentation.

### 6.4 Compatibility

- **NF-C01 (Must)** Unity 6000.0 LTS and later 6000.x releases, URP 17 and later (Render Graph), Forward and Forward+ rendering.
- **NF-C02 (Must)** Editor on Windows, macOS (Apple Silicon and Intel) and Linux. Player on Windows, macOS and Linux.
- **NF-C03 (Should)** Current-generation consoles through standard Unity APIs only (no platform-specific code). Mobile and WebGL are not supported in v1.
- **NF-C04 (Must)** Graphics APIs: DirectX 11/12, Vulkan and Metal. Compute-based paths (GPU culling) are optional, with a CPU/jobs fallback.
- **NF-C05 (Must)** Mono and IL2CPP scripting backends, with Burst-compiled hot paths.

### 6.5 Testing and maintainability

- **NF-T01 (Must)** **EditMode tests:** field operations, meshing invariants (watertight, no degenerate triangles), serialisation and migration, brushes, and bake determinism.
- **NF-T02 (Must)** **PlayMode tests:** streaming, readiness API, collision guard, load/unload cycles, zones, dynamics and settings.
- **NF-T03 (Should)** **Property and fuzz tests:** thousands of random edits checked against invariants (surface is closed, foliage stays attached, undo restores data bit-exactly).
- **NF-T04 (Should)** Performance tests against the reference benchmark in CI, with regression thresholds, and screenshot-based visual regression for meshing and shading.
- **NF-T05 (Must)** Code standards: namespaces, assembly definitions, XML documentation on all public API, and analyser checks for allocations in hot paths.
- **NF-T06 (Should)** Test-only tooling dependencies (for example a performance-testing package) are allowed in the test assemblies, never in the shipped runtime.

## 7. Delivery Plan

The scope is large, so delivery is staged. Each milestone ends with a usable, demonstrable result and explicit exit criteria. Durations are intentionally omitted until Milestone 0 validates the technical approach.

### Milestone 0: Prototype and validation

- **Build:** sparse SDF brick storage, Surface Nets meshing, one volumetric brush with undo deltas, baked chunk streaming with LOD, collision cooking, and a minimal foliage instancing test.
- **Decide:** LOD seam technique (TC-11), collision LOD strategy, final default numbers for all budgets.
- **Exit criteria:** TR-02, ST-19, TC-11, RT-13 and FO-32 are demonstrated on a 4 × 4 km test world, and decisions D-1 to D-8 are confirmed or revised.

### Milestone 1: Core world and terrain editor

- **Scope:** World Asset and World Scene, setup wizard, shared brush system, core terraforming tools (ST-01 to ST-08, ST-16 to ST-22), basic material painting with cutaway view (MP-01 to MP-12, MP-20), collision, incremental bake pipeline, runtime load/unload/streaming core, settings API and presets, and the base editor UX.
- **Exit criteria:** a playable level with mountains, cliffs and a cave loads into a sample game scene through `LoadAsync`, streams at the reference budget, and unloads cleanly.

### Milestone 2: Content layers

- **Scope:** foliage (all Must items), wind, placed objects with all batch modes, terrain-following for foliage, distant terrain, LOD polish.
- **Exit criteria:** the reference benchmark runs at target (500,000 visible instances, 20,000 objects) on the reference PC.

### Milestone 3: Gameplay integration

- **Scope:** dynamic objects and interest sources, world elements, queries, state deltas and snapshots, zones and biomes, validator, debug tools, documentation and samples for all of the above.
- **Exit criteria:** the collision guard and unload policies pass automated stress tests, and the sample game demonstrates zones, dynamics and save/restore of world state.

### Milestone 4: Extras and release

- **Scope:** map and minimap, erosion and naturalize, rule-based material painting, path and ramp tool, primitive stamps, region operations, adaptive quality, console and mobile-readiness review, packaging, full documentation.
- **Exit criteria:** all Must and Should items meet their acceptance criteria, the full test suite passes in CI, and the package is ready for release.

### Priority summary

- **Must (core product):** volumetric terrain and meshing, resolution settings, brush system and core tools, undo, material palette and painting, foliage painting and rendering, wind, placed objects, dynamic objects, collision, bake pipeline, load/unload API, streaming, settings and presets, and editor integration.
- **Should:** advanced tools (erosion, terrace, path, stamps, region ops), rule-based painting, cave interior workflow extras, distant terrain, zones, light budget, validator, map capture and markers, adaptive quality, floating origin.
- **Could:** Unity Terrain import, 3D custom brushes and mesh stamps, fog of war, multi-level maps, interactive grass, simulation LOD.

## 8. Risks and Mitigations

- **R-01 Natural look from SDF edits.** Repeated edits can create spikes, thin shells or lumpy results. *Mitigation:* smooth blending (ST-16), automatic re-normalisation, cleanup operation, fuzz tests, early artist feedback in Milestone 0.
- **R-02 LOD seams and cracks on volumetric terrain.** Different LODs meeting at chunk borders are harder than with heightfields. *Mitigation:* choose the technique in Milestone 0 (stitching or skirts), automated crack detection in CI.
- **R-03 Editor performance at 4 km.** Memory and remeshing cost could cripple responsiveness. *Mitigation:* sparse bricks, dirty-region async remeshing, editor LODs through the production streaming system, strict budgets (ST-19, NF-P06).
- **R-04 Prefab streaming without Addressables.** Without a third-party or optional asset system, prefabs must be referenced directly, which keeps them resident in memory. *Mitigation:* decision D-4, an asset provider interface so Addressables can be plugged in by the game, and documented memory impact.
- **R-05 Collision cost.** Large MeshColliders are expensive to cook and hold. *Mitigation:* pre-cooked data at bake time, collision LOD, small collision radius, per-section colliders.
- **R-06 Foliage rendering on URP.** BatchRendererGroup is powerful but complex, and shader/SRP Batcher compatibility needs care. *Mitigation:* early prototype, fallback to `Graphics.RenderMeshInstanced` where needed, validator checks for incompatible shaders.
- **R-07 Unity 6 version drift.** Rendering and Editor APIs change between 6000.x releases. *Mitigation:* CI matrix across supported versions and use of stable public APIs only.
- **R-08 Lighting expectations.** Users may expect baked lightmaps for streamed content. *Mitigation:* decision D-7, clear documentation, Adaptive Probe Volume support.
- **R-09 Scope size.** The feature list is very large. *Mitigation:* MoSCoW priorities, staged milestones, modular architecture.
- **R-10 Version control size and conflicts.** Large binary data and teams. *Mitigation:* storage tiles (DS-03), dirty-tile indicators, Git LFS or equivalent recommended in the manual.
- **R-11 Large-world precision.** Floating-point precision degrades far from the origin. *Mitigation:* all systems origin-aware from the start (WA-09), documented limits.
- **R-12 Prefab instance overrides.** Faithfully reproducing arbitrary overrides at runtime is difficult. *Mitigation:* limited guaranteed scope (PO-09), override-aware generated prefabs as a Should.
- **R-13 Future demand for runtime deformation.** CD-1 excludes it. *Mitigation:* documented non-goal; the field-based architecture leaves room for an optional future module that ships field data.

## 9. Design Decisions, Assumptions and Open Questions

### 9.1 Proposed design decisions (confirm or override)

- **D-1 Terrain representation:** sparse narrow-band SDF in bricks, meshed with Surface Nets (section 3.2).
- **D-2 Allowed Unity first-party packages:** Burst, Mathematics, Collections, Jobs, URP, Shader Graph; AI Navigation optional (PK-02). Reading “no external package dependencies” as “no third-party dependencies”.
- **D-3 Foliage and instanced objects** render through BatchRendererGroup (or equivalent core API), not GameObjects.
- **D-4 Prefab loading:** default provider references prefabs directly through a registry asset (resident in memory). An `IWorldAssetProvider` interface lets the game plug in Addressables or custom bundles.
- **D-5 Data locations:** authoring data in `Assets/` (version-controlled); bake cache in `Library/`; build output in `StreamingAssets`.
- **D-6 Runtime container:** a dedicated additive scene created by the package.
- **D-7 Lighting:** realtime lights plus Adaptive Probe Volumes; no baked lightmaps for streamed content in v1.
- **D-8 Chunk model:** XZ columns with vertical sections, anchored at the world origin.
- **D-9 Placed objects** are stored as GameObjects by default, with optional data-instance storage for very high counts.
- **D-10 Platforms:** desktop as Must, consoles as Should, mobile and WebGL excluded from v1.
- **D-11 Wind:** a custom GPU wind system, because Unity’s built-in WindZone does not drive custom foliage shaders.
- **D-12 Material model:** palette with triplanar texturing and up to four blended materials per surface point, plus Hard-Edged mode.

### 9.2 Open questions for the product owner

Each question has a recommended default that the document already assumes.

1. **Distribution:** will this be an internal tool or an Asset Store product? *Default: internal first, with a public-ready package structure.*
2. **Water:** does the game need water or ocean support (for example a global water level affecting foliage and map)? *Default: out of scope, with a water-level hook.*
3. **Consoles:** is a console release planned? *Default: Should, no platform-specific code.*
4. **Team size:** will several people edit the world at the same time? *Default: one editor per storage tile at a time.*
5. **Prefab memory:** is it acceptable for all placed-object and foliage prefabs to stay resident in memory (D-4)? *Default: yes for v1, with the provider interface for later.*
6. **Lighting:** is realtime lighting plus Adaptive Probe Volumes acceptable (D-7)? *Default: yes.*
7. **Navigation:** does the game need per-chunk NavMesh streaming (TC-34)? *Default: optional Should.*
8. **Art style:** is the target look faceted flat shading, smooth shading, or both? *Default: all three shading styles supported (TC-04).*

### 9.3 Assumptions

- A-1 Physics uses Unity’s built-in 3D physics.
- A-2 The tool is used by one author at a time per storage tile.
- A-3 The UI language is English.
- A-4 Reference hardware and numeric budgets are as defined in section 6.1 and may be adjusted after Milestone 0.
- A-5 The game handles its own loading screens, save files, networking and character controller. The package provides hooks only.

## 10. Default Values Reference

Starting values for all main settings. All are adjustable, and numeric budgets are validated in Milestone 0.

- **Resolution (voxel size):** 2 m (*Low Poly* preset)
- **Authoring brick size:** 8³ voxels with separate distance and material channels (chosen by the T-02 benchmark at 1 m; see DECISIONS.md T02-1, T02-3)
- **Chunk size:** 64 m (range 16–512 m, multiple of voxel size)
- **Terrain LOD levels:** 4, each doubling the voxel size
- **Layer radii:** terrain visual 1.5 km, far proxy 3 km, foliage 250 m, objects 400 m, collision 150 m
- **Unload hysteresis:** 10% of the layer radius, minimum one chunk
- **Streaming time budget:** 2 ms per frame
- **Editor view distance:** 2 km
- **Undo depth:** 100 steps or 512 MB
- **Material palette size:** 32 entries, four blended per surface point
- **Coarse lookup cell size:** 4 m
- **Active wind zones:** 16
- **Storage tile size:** 256 × 256 m
- **Foliage density multiplier:** 1.0
- **Dynamic object chunk update interval:** 0.2 s
- **Foliage snap distance on terrain edit:** 2 m

## 11. Traceability to the Original Vision

Every item in the original concept maps to at least one requirement.

**User story**

- Adjustable resolution for different low poly styles: TC-02, TC-03, TC-04
- No Unity-terrain limitations (overhangs, caves, cliffs, unlimited height): TR-01, TC-01, ST-05 to ST-08, WA-06
- Responsive, intuitive editor that supports fast iteration: ST-19, ST-20, UX-01 to UX-06
- Smoothing, flattening, levelling, overhangs and caves that look natural: ST-01 to ST-11, ST-16
- Terrain paintable with materials: MP-01 to MP-31
- Foliage as prefabs, painted effortlessly: FO-01 to FO-16
- Individual prefab placement connected to the terrain: PO-01 to PO-11, CH-05

**Editor requirements**

- One world scene, expandable without fixed size: WA-02, WA-03
- Non-destructive chunk size changes: CH-02, WA-07
- Variable low poly resolution: TC-02
- Integration into Unity 6: UX-01
- Basic and advanced terraforming tools, default and custom brushes: BR-01 to BR-10, ST-01 to ST-15
- Performant and correct collision: TC-30 to TC-34
- Material palette and brush reuse: MP-01, BR-01
- Efficient painting of caves (x-ray mode): MP-20 to MP-23
- Performant foliage with randomness and variants: FO-02, FO-03, FO-31, FO-32
- Wind zones, not affecting everything: WI-01 to WI-09
- Static object placement belonging to the terrain: PO-01 to PO-10
- Non-terrain objects that move and must load/unload with the world: DY-01 to DY-10
- Lights, particles and post-processing volumes in the world: WE-01 to WE-08
- Biomes and zones with a runtime query API: ZN-01 to ZN-09
- No external dependencies: PK-02

**Runtime requirements**

- Load and unload the world from any game: RT-01 to RT-05
- Settings available in the editor and at runtime: RT-40 to RT-42, UX-01
- World broken into chunks at runtime: CH-01 to CH-05, RT-10
- Only content within a distance is rendered: RT-10, RT-11
- Combining meshes and runtime optimisation: PO-05, FO-31, TC-10 to TC-14, RT-17
- Rich centralised API: Section 5, RT-50 to RT-53, API-01 to API-05
- Map and minimap tools with runtime marker API: MM-01 to MM-10

## 12. Glossary

- **SDF (signed distance field):** a volume where each point stores its distance to the nearest surface, negative inside and positive outside. The surface is where the value crosses zero.
- **Voxel:** one sample cell of the field. Its size sets the terrain resolution.
- **Brick:** a fixed block of voxels (for example 32³), the unit of sparse storage and remeshing in the editor.
- **Surface Nets:** a meshing algorithm that turns the field into a smooth, regular-quality triangle surface.
- **Chunk:** a runtime XZ column of the world that is loaded and unloaded as a unit; divided vertically into sections.
- **Storage tile:** a file-level division of authoring data, independent of chunks.
- **Interest source:** any transform that causes the world around it to load (player, camera, vehicle).
- **Bake:** the process that converts authoring data into runtime chunk data.
- **Triplanar mapping:** texturing by projecting along three axes, so no UV unwrapping is needed.
- **BatchRendererGroup (BRG):** a Unity core API for submitting large numbers of instances for GPU rendering.
- **Adaptive Probe Volumes (APV):** Unity 6 URP indirect-lighting system with streaming support.
- **MoSCoW:** priority scheme: Must, Should, Could.
