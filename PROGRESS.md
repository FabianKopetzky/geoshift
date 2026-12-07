# Progress

Status per ticket. "Done" means the agent's review gate passed; "Approved" means the product owner reviewed it.

| Ticket | Title | Status | Notes |
|---|---|---|---|
| T-00 | Project skeleton and conventions | Approved | EditMode 15/15, PlayMode 2/2, 0 warnings |
| T-01 | Core primitives | Approved | EditMode 56/56, PlayMode 2/2, 0 warnings |
| T-02 | Sparse terrain field | Approved | Revised for 1 m: 8³ bricks, split channels, implicit ground, 719 MB for 4 × 4 km |
| T-03 | Surface Nets mesher | Approved | EditMode 82/82, PlayMode 6/6, 0 warnings, 0.11 ms per dense 8³ brick |
| T-04 | Field mesh view and incremental remeshing | Done, awaiting review | EditMode 89/89, PlayMode 8/8, 0 warnings, carve demo 6.5 ms/frame |
| T-05 | Terrain shader v1 (URP) | Done, awaiting review | EditMode 93/93, PlayMode 9/9, 0 warnings. Manual: Frame Debugger (SRP Batcher), Forward and Forward+ renderers, shadows |
| T-06 | World asset and data store | Done, awaiting review | EditMode 104/104, PlayMode 10/10, 0 warnings. Gate: hash identical across a real domain reload, crash keeps the old file, the dummy migrator runs |
| T-07 | World scene, editor world view and setup wizard | Done, awaiting review | EditMode 109/109, PlayMode 11/11, 0 warnings. Manual: run the wizard, toggle grid/bounds overlay, enter Play Mode |
| T-08 | Brush engine and field picking | Not started | |

## Next session
1. Start T-08 (brush engine and field picking). Afterwards add the scene view tile expansion UI (BACKLOG, T07-3).
2. The extent model is complete (T06-2, T07-2, T07-3); edits must stay inside the extent (ST-22 revised).

## Handoff notes for the next agent
- The product owner approved T-00 to T-03 and later said "see everything so far as approved, continue". T-04 to
  T-07 are "Done, awaiting review"; T-07 has manual gate checks (wizard, overlay toggles, Play Mode) for the user.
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
