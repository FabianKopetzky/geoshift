// Low Poly Worldbuilder: shared shader code (vertex material decode, palette lookup, shading normals).
// Reused by the terrain shader (T-05) and later by foliage and object shaders.
#ifndef LPW_COMMON_INCLUDED
#define LPW_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

// Global palette: 32 x 1 texels, one colour per material index (set by Terrain.Materials.PaletteBinder).
TEXTURE2D(_LPW_PaletteTex);
SAMPLER(sampler_LPW_PaletteTex);

#define LPW_PALETTE_SIZE 32.0

#define LPW_SHADING_FACETED 0
#define LPW_SHADING_SMOOTH 1
#define LPW_SHADING_HYBRID 2

// Material data carried in the vertex colour (TerrainVertex.Materials): MatA, MatB, Blend, Tint as unorm8.
struct LPWMaterialData
{
    float matA;
    float matB;
    float blend;
    float tint;
};

LPWMaterialData LPW_DecodeMaterials(float4 vertexColor)
{
    float4 bytes = round(vertexColor * 255.0);
    LPWMaterialData data;
    data.matA = bytes.r;
    data.matB = bytes.g;
    data.blend = vertexColor.b;
    data.tint = bytes.a;
    return data;
}

float3 LPW_PaletteColor(float index)
{
    float u = (fmod(index, LPW_PALETTE_SIZE) + 0.5) / LPW_PALETTE_SIZE;
    return SAMPLE_TEXTURE2D_LOD(_LPW_PaletteTex, sampler_LPW_PaletteTex, float2(u, 0.5), 0).rgb;
}

// Provisional tint (the full encoding arrives in T-13): 0 is neutral, 1..255 scale brightness from 0.6 to 1.4.
float3 LPW_ApplyTint(float3 color, float tint)
{
    float factor = tint < 0.5 ? 1.0 : lerp(0.6, 1.4, (tint - 1.0) / 254.0);
    return color * factor;
}

float3 LPW_Albedo(LPWMaterialData data)
{
    float3 a = LPW_PaletteColor(data.matA);
    float3 b = LPW_PaletteColor(data.matB);
    return LPW_ApplyTint(lerp(a, b, data.blend), data.tint);
}

// Flat face normal from screen-space derivatives of the world position, oriented like the interpolated normal.
float3 LPW_FacetNormal(float3 positionWS, float3 smoothNormalWS)
{
    float3 n = normalize(cross(ddy(positionWS), ddx(positionWS)));
    return dot(n, smoothNormalWS) < 0.0 ? -n : n;
}

// Shading normal for a style (TC-04). Hybrid: faceted where the face bends away from the smooth normal by more than
// the threshold angle (crisp edges, ridges, cliffs), smooth where the surface is gently curved.
float3 LPW_ShadingNormal(float3 positionWS, float3 smoothNormalWS, float style, float hybridCos)
{
    float3 smoothN = normalize(smoothNormalWS);
    float3 facetN = LPW_FacetNormal(positionWS, smoothN);
    if (style < 0.5)
    {
        return facetN;
    }

    if (style < 1.5)
    {
        return smoothN;
    }

    return dot(facetN, smoothN) < hybridCos ? facetN : smoothN;
}

#endif
