# Shaders

URP shaders and HLSL includes. `Include/` holds shared code: `LPWCommon.hlsl` (T-05) and the wind (T-27).

## Wind (T-27)
- `Include/LPWWind.hlsl`: `LPW_ApplyWind(positionWS, pivotWS, upWS, flex, phase, mode, response)` moves a vertex by the
  wind the `WindSystem` writes as global shader data (time, quality, global wind, 16 zones, the `_LPW_WindNoise` gust
  texture). Helpers: `LPW_WindPivot` (instance origin and up from the object matrix), `LPW_WindMask`, and
  `LPW_WindVector` (the same formula as `WindSystem.Sample` on the CPU).
- Modes: 1 Grass (bends from the base), 2 Bush (sway and leaf flutter), 3 Tree (slow sway, branch and leaf flutter).
- Vertex mask convention: vertex colour **R = flexibility** (0 rigid, 1 free), **G = phase** (0 to 1). Without a painted
  mask, flexibility is the height above the pivot divided by the mesh top, and the phase comes from the position.
- `Include/LPW Wind.shadersubgraph`: Shader Graph subgraph for custom shaders. Inputs: Wind Mode, Wind Mask (0 height,
  1 vertex colour), Wind Height (mesh top in metres), Wind Response. Output: object-space position for the Vertex
  Position block.
- `Foliage/LPWFoliageLit.shader` calls it in every pass when the material's *Wind Mode* is not None.
