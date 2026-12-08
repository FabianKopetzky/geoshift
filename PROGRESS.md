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
| T-13 | Material palette and triplanar terrain shader | Done | EditMode 192/192, PlayMode 30/30, 0 warnings. O-3 resolved: 2 materials per triangle, exact Hard-Edged (DECISIONS T13-1). Checker-textured wall and ceiling render without stretching; blend switch without remesh or rebuild (captures `Logs/LPW/Screens/T-13_*.png`). Manual: edit a palette and watch the scene view; SRP Batcher in the Frame Debugger |
| T-14 | Material paint tools | Done | EditMode 202/202, PlayMode 30/30, 0 warnings. Overhang: camera-facing paints front face and open ground only, All Surfaces reaches underside and hidden ground; fill thresholds and undo tested. 100 m dab 13.7 ms median on 4 × 4 km; whole-world fill 6.1 s (gate 10 s, `Docs/Benchmarks/T-14_Paint.md`). Manual: paint, fill and eyedropper in a world scene |

## Next session
**Start T-13 (Material palette and triplanar terrain shader; MP-01, MP-02, MP-03, TC-20, MP-31).** T-00 to T-12 are
approved (2026-12-08). Process change P-8: no demo scene; write a "How to use" paragraph in the CHANGELOG entry and get
gate evidence from tests (SRP Batcher and visual checks: describe the manual steps for the product owner).

1. **Read first:** the T-13 ticket, MP-01 to MP-04 and MP-31 in the Requirements Specification, DECISIONS T05-1
   (shader structure, provisional tint), T02-3 (material channels: MatA, MatB, Blend, Tint = 4 bytes, MP-31 holds),
   open issue **O-3**, and `Runtime/Terrain/Materials/PaletteBinder.cs`, `Shaders/Terrain/LPWTerrain.shader`,
   `Shaders/Include/LPWCommon.hlsl`, `Runtime/Terrain/Meshing/TerrainVertex.cs` (Position, packed Normal, packed
   `Materials` uint per vertex).
2. **Ask the product owner before coding** (AskUserQuestion), at least:
   - **O-3:** MP-03 says four blended materials per surface point; the voxel stores two (MatA, MatB, Blend). Proposal:
     keep two per voxel (the ticket reserves slots 3 and 4); across a triangle the three vertices can still show up to
     six materials in Blended mode, which covers the visual need. Confirm or ask for a different storage.
   - **Tint encoding** (ticket suggests 4-bit brightness + 4-bit hue shift; today 0 = neutral, 1 to 255 brightness).
     Note that `FieldConstants.NeutralTint` and existing sample data use the current meaning: a migration or keeping
     0 as neutral matters.
   - **Textured entries:** texture size for the `Texture2DArray` (all slices must share size and format: one fixed size
     such as 512 or 1024, resampled on import?), and whether normal/mask maps are needed now.
   - **Default palette:** which entries ship (today `PaletteBinder.FillTestPalette`: 0 default, 1 grass, 2 rock, ...).
     The cliff tool's `FaceMaterial` defaults to 2 (rock) and the T-11/T-12 samples rely on 1 = grass, 2 = rock: keep
     those indices.
   - **Blend mode scope:** `_LPW_BlendMode` world-level (on `WorldAsset`, set as a global) vs per renderer.
3. **Constraints to keep:** palette data only in **global** shader properties (SRP Batcher, T05-1); no keywords for
   runtime switches (style and blend mode are floats); `PaletteBinder` works in edit mode and at runtime (it is used by
   the T-04 to T-12 demos, so keep its current constructor working or update those samples); `WorldAsset` gets the
   palette reference (check the T-06 data migrator for a version bump if serialized data changes).
4. **Hard-Edged mode:** needs a flat-interpolated dominant material per triangle (`nointerpolation`); check what the
   vertex `Materials` packing offers and how Surface Nets vertices are shared between triangles (provoking vertex rules
   differ per API: the dominant pick may need to be per-vertex data that is consistent within a quad).
5. **Triplanar on cliffs and cave ceilings** must not stretch: weight by abs(normal)^sharpness, top/side variant
   chosen by the normal's Y with the blend angle (MP-02). Use the faceted normal for weights in Faceted style, or the
   triangle will show seams.
6. **Tests:** palette asset validation (32 entries max, array building with mixed solid/textured entries, format
   conversion), binder globals set (read back with `Shader.GetGlobalTexture`), tint encode/decode round trip, blend
   mode switch without material rebuild, existing PlayMode demo scenes still render (`DemoSceneSmokeTests`). The SRP
   Batcher check is manual (Frame Debugger), as in T-05.
7. Still open from before: stroke modes (BACKLOG BR-03), tile expansion UI (T07-3), the T-09 sample `.bak` files
   (never commit their untracked `.meta` files; stage with `git add -A -- . ':!Samples/Tickets/T-09'`).

## Handoff notes for the next agent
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
