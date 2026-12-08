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
| T-12 | Cliff tool | Not started | |

## Next session
1. **Start T-12 (Cliff tool, ST-07)** in a fresh session (the previous agent stopped at T-11 approval because its
   context was full). Before coding, read ST-07 and ask the product owner about open points, as done for T-10/T-11
   (answers then go into DECISIONS.md). Likely questions: how the line or curve is drawn (click nodes like the tunnel
   path, or drag), which side the cliff faces, and whether "strata/ledges" means horizontal steps or noise bands.
2. Reuse from T-11: `Editor.Tools.PathEditor` for the line or curve (nodes, handles, insert, delete, `Version`),
   `FieldPreviewLayer` for the live preview (it previews any `IFieldOp`; caves use an Intersect mode, a cliff likely
   wants the carved or added result instead, decide and record it), `SculptTool.ApplyAsUndoStep` for the commit,
   and the Tunnel mode of `CaveTool` as the template for the click, preview, Enter/Esc flow and the overlay section.
3. A new op needs `RegisterGenericJobType` lines (`PrepareJob<T>`, `FieldOpJob<T>`) in `FieldOpRunner.cs`; every op
   passes `TopologyGuard` automatically. Add a fuzz test (finite, watertight) like `TerraformOpTests`/`CaveToolTests`.
4. Demo: add `Build("T-12", ...)` lines to `TicketDemoSceneBuilder.BuildAll`; after building, restore older ticket
   folders with `git checkout -- Samples/Tickets/T-00 ... T-11`. Copy captures to `Samples/Tickets/T-12/Screenshots~/`.
5. Still open: stroke modes (BACKLOG BR-03), tile expansion UI (T07-3), the T-09 sample `.bak` files (product owner
   has not decided; never commit the untracked `.bak.meta` files, stage with `git add -A -- . ':!Samples/Tickets/T-09'`).

## Handoff notes for the next agent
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
- The product owner approved T-00 to T-11 (2026-12-08). Next ticket: T-10. Default German keyboard note: `[`/`]`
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
