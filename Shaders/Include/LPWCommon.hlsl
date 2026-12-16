// Geoshift: shared shader code (vertex material decode, palette lookup, triplanar sampling, shading
// normals). Reused by the terrain shader and later by foliage and object shaders.
#ifndef LPW_COMMON_INCLUDED
#define LPW_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

// ---------------------------------------------------------------------------------------------------------------------
// Globals set by Terrain.Materials.PaletteBinder (T-13). Globals keep the SRP Batcher valid for every terrain renderer.
//
// _LPW_PaletteParams: RGBA float, 32 columns (one per material index) x 5 rows:
//   row 0: side colour (linear rgb), side albedo slice (-1 = none)
//   row 1: side 1/scale, side sharpness, side normal slice, side mask slice
//   row 2: top colour, top albedo slice          (equal to rows 0 and 1 when the entry has no top surface)
//   row 3: top 1/scale, top sharpness, top normal slice, top mask slice
//   row 4: top weight smoothstep start and end over normal.y, has top (0/1), normal strength
// ---------------------------------------------------------------------------------------------------------------------
TEXTURE2D(_LPW_PaletteParams);
TEXTURE2D_ARRAY(_LPW_AlbedoArray);
SAMPLER(sampler_LPW_AlbedoArray);
TEXTURE2D_ARRAY(_LPW_NormalArray);
SAMPLER(sampler_LPW_NormalArray);
TEXTURE2D_ARRAY(_LPW_MaskArray);
SAMPLER(sampler_LPW_MaskArray);
float _LPW_BlendMode; // 0 Blended, 1 Hard-Edged (Terrain.Materials.MaterialBlendMode)
float4 _LPW_BlendNoise; // x: border noise strength (0 off), y: 1 / noise scale in metres (T-42 follow-up)
float _LPW_HideTint;  // editor isolation toggle (T-15): 1 shows materials without tint; unset (0) in players

// Editor cutaway (T-15, MP-20). The LPW_EDITOR_CLIP keyword is only enabled by the editor's section view and its
// variants are stripped from player builds (Editor.Painting.ClipVariantStripper), so players pay nothing.
#if defined(LPW_EDITOR_CLIP)
float4 _LPW_ClipPlane;   // xyz normal, w offset: dot(n, p) + w > 0 is removed
float4x4 _LPW_ClipBox;   // world to box space; the box is [-1, 1]^3
float4 _LPW_ClipParams;  // x: mode (0 off, 1 plane, 2 box: outside removed), y: 1 = flipped

void LPW_ApplyClip(float3 positionWS)
{
    float removed;
    if (_LPW_ClipParams.x < 0.5)
    {
        return;
    }

    if (_LPW_ClipParams.x < 1.5)
    {
        removed = dot(_LPW_ClipPlane.xyz, positionWS) + _LPW_ClipPlane.w;
    }
    else
    {
        float3 p = abs(mul(_LPW_ClipBox, float4(positionWS, 1.0)).xyz);
        removed = max(p.x, max(p.y, p.z)) - 1.0;
    }

    clip(_LPW_ClipParams.y > 0.5 ? removed : -removed);
}
#else
#define LPW_ApplyClip(positionWS)
#endif

#define LPW_PALETTE_SIZE 32.0
#define LPW_SHADING_FACETED 0
#define LPW_SHADING_SMOOTH 1
#define LPW_SHADING_HYBRID 2
#define LPW_SHADING_ROCKY 3

// Tint encoding (Terrain.Materials.TintCode): high nibble hue (0 none, 1..15), low nibble signed brightness step.
#define LPW_TINT_BRIGHTNESS_STEP 0.07
#define LPW_TINT_HUE_STRENGTH 0.35

// Material data decoded per vertex from TerrainVertex.Materials (vertex colour: MatA | flag, MatB, Blend, Tint).
// The mesher keeps material indices constant across each triangle (DECISIONS.md T13-1); only blend and tint vary.
struct LPWVertexMaterials
{
    float3 ids;   // MatA, MatB, dominant flag (1: MatA is the triangle's dominant material)
    float blend;  // weight of MatB
    float3 tint;  // multiplicative tint colour
    float matC;    // third material of seam triangles (T-42 follow-up)
    float weightC; // its weight; MatA gets 1 - blend - weightC
};

float3 LPW_HueColor(float hue)
{
    float h = (hue - 1.0) / 15.0;
    return saturate(abs(fmod(h * 6.0 + float3(0.0, 4.0, 2.0), 6.0) - 3.0) - 1.0);
}

float3 LPW_TintMultiplier(float code)
{
    float hue = floor(code / 16.0);
    float brightness = code - hue * 16.0;
    brightness = brightness >= 8.0 ? brightness - 16.0 : brightness;
    float3 color = hue < 0.5 ? float3(1.0, 1.0, 1.0) : lerp(float3(1.0, 1.0, 1.0), LPW_HueColor(hue), LPW_TINT_HUE_STRENGTH);
    return color * (1.0 + brightness * LPW_TINT_BRIGHTNESS_STEP);
}

LPWVertexMaterials LPW_DecodeVertexMaterials(float4 vertexColor)
{
    float4 bytes = round(vertexColor * 255.0);
    float flag = bytes.r >= 128.0 ? 1.0 : 0.0;
    LPWVertexMaterials data;
    data.ids = float3(fmod(bytes.r - flag * 128.0, LPW_PALETTE_SIZE), fmod(bytes.g, LPW_PALETTE_SIZE), flag);
    data.blend = vertexColor.b;
    data.tint = lerp(LPW_TintMultiplier(bytes.a), float3(1.0, 1.0, 1.0), saturate(_LPW_HideTint));
    data.matC = data.ids.x;
    data.weightC = 0.0;
    return data;
}

// With the second material word (TEXCOORD1: MatC, weight of MatC) of seam triangles.
LPWVertexMaterials LPW_DecodeVertexMaterials3(float4 vertexColor, float4 materials2)
{
    LPWVertexMaterials data = LPW_DecodeVertexMaterials(vertexColor);
    float weight = materials2.y;
    data.matC = weight > 0.0 ? fmod(round(materials2.x * 255.0), LPW_PALETTE_SIZE) : data.ids.x;
    data.weightC = weight;
    return data;
}

float4 LPW_PaletteParam(float index, int row)
{
    return LOAD_TEXTURE2D(_LPW_PaletteParams, int2((int)index, row));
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
    // Rocky (3) is flat shaded too: its facets come from the chiseled mesh (RockFacets).
    if (style < 0.5 || style > 2.5)
    {
        return facetN;
    }

    if (style < 1.5)
    {
        return smoothN;
    }

    return dot(facetN, smoothN) < hybridCos ? facetN : smoothN;
}

// ---------------------------------------------------------------------------------------------------------------------
// Triplanar surface sampling (MP-02, TC-20). Projections are weighted by abs(normal)^sharpness of the shading normal,
// so vertical cliffs and cave ceilings never stretch. Explicit gradients keep the branches on material data safe.
// ---------------------------------------------------------------------------------------------------------------------
struct LPWTriplanarInput
{
    float3 positionWS;
    float3 normalWS;   // shading normal (faceted in Faceted style)
    float3 dpdx;       // ddx(positionWS)
    float3 dpdy;       // ddy(positionWS)
};

struct LPWSurface
{
    float3 albedo;
    float3 normalWS;
    float metallic;
    float occlusion;
    float smoothness;
};

float3 LPW_TriplanarWeights(float3 n, float sharpness)
{
    float3 w = pow(abs(n), sharpness);
    return w / max(dot(w, float3(1.0, 1.0, 1.0)), 1e-5);
}

float4 LPW_SampleArray(TEXTURE2D_ARRAY_PARAM(tex, samp), float slice, LPWTriplanarInput t, float invScale, float3 w)
{
    float3 p = t.positionWS * invScale;
    float3 dx = t.dpdx * invScale;
    float3 dy = t.dpdy * invScale;
    float4 x = SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, p.zy, slice, dx.zy, dy.zy);
    float4 y = SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, p.xz, slice, dx.xz, dy.xz);
    float4 z = SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, p.xy, slice, dx.xy, dy.xy);
    return x * w.x + y * w.y + z * w.z;
}

float3 LPW_UnpackArrayNormal(float4 packed, float strength)
{
    // Handles normal-map imports (AG or RG) and plain RGB normal textures alike.
    packed.a *= packed.r;
    float3 n;
    n.xy = (packed.ag * 2.0 - 1.0) * strength;
    n.z = sqrt(max(1.0 - saturate(dot(n.xy, n.xy)), 1e-4));
    return n;
}

float3 LPW_SampleNormalTriplanar(float slice, LPWTriplanarInput t, float invScale, float3 w, float strength)
{
    float3 p = t.positionWS * invScale;
    float3 dx = t.dpdx * invScale;
    float3 dy = t.dpdy * invScale;
    float3 n = t.normalWS;
    float3 tx = LPW_UnpackArrayNormal(SAMPLE_TEXTURE2D_ARRAY_GRAD(_LPW_NormalArray, sampler_LPW_NormalArray, p.zy, slice, dx.zy, dy.zy), strength);
    float3 ty = LPW_UnpackArrayNormal(SAMPLE_TEXTURE2D_ARRAY_GRAD(_LPW_NormalArray, sampler_LPW_NormalArray, p.xz, slice, dx.xz, dy.xz), strength);
    float3 tz = LPW_UnpackArrayNormal(SAMPLE_TEXTURE2D_ARRAY_GRAD(_LPW_NormalArray, sampler_LPW_NormalArray, p.xy, slice, dx.xy, dy.xy), strength);

    // Whiteout blend per projection, then swizzle back to world space (axis signs restore the facing).
    float3 absN = abs(n);
    float3 axisSign = step(0.0, n) * 2.0 - 1.0;
    tx = float3(tx.xy + n.zy, absN.x * tx.z);
    ty = float3(ty.xy + n.xz, absN.y * ty.z);
    tz = float3(tz.xy + n.xy, absN.z * tz.z);
    tx.z *= axisSign.x;
    ty.z *= axisSign.y;
    tz.z *= axisSign.z;
    return normalize(tx.zyx * w.x + ty.xzy * w.y + tz.xyz * w.z);
}

// One surface (side: row 0, top: row 2) of a palette entry.
LPWSurface LPW_SampleSurfaceRows(float index, int row, LPWTriplanarInput t, float defaultSmoothness, float normalStrength)
{
    float4 p0 = LPW_PaletteParam(index, row);
    float4 p1 = LPW_PaletteParam(index, row + 1);
    float3 w = LPW_TriplanarWeights(t.normalWS, p1.y);

    LPWSurface s;
    s.albedo = p0.rgb;
    s.normalWS = t.normalWS;
    s.metallic = 0.0;
    s.occlusion = 1.0;
    s.smoothness = defaultSmoothness;

    if (p0.a >= 0.0)
    {
        s.albedo *= LPW_SampleArray(TEXTURE2D_ARRAY_ARGS(_LPW_AlbedoArray, sampler_LPW_AlbedoArray), p0.a, t, p1.x, w).rgb;
    }

    if (p1.z >= 0.0)
    {
        s.normalWS = LPW_SampleNormalTriplanar(p1.z, t, p1.x, w, normalStrength);
    }

    if (p1.w >= 0.0)
    {
        float4 mask = LPW_SampleArray(TEXTURE2D_ARRAY_ARGS(_LPW_MaskArray, sampler_LPW_MaskArray), p1.w, t, p1.x, w);
        s.metallic = mask.r;
        s.occlusion = mask.g;
        s.smoothness = mask.a;
    }

    return s;
}

LPWSurface LPW_LerpSurface(LPWSurface a, LPWSurface b, float t)
{
    LPWSurface s;
    s.albedo = lerp(a.albedo, b.albedo, t);
    s.normalWS = normalize(lerp(a.normalWS, b.normalWS, t));
    s.metallic = lerp(a.metallic, b.metallic, t);
    s.occlusion = lerp(a.occlusion, b.occlusion, t);
    s.smoothness = lerp(a.smoothness, b.smoothness, t);
    return s;
}

// A palette entry with its top/side variants (MP-02).
LPWSurface LPW_SampleEntry(float index, LPWTriplanarInput t, float defaultSmoothness)
{
    float4 p4 = LPW_PaletteParam(index, 4);
    LPWSurface side = LPW_SampleSurfaceRows(index, 0, t, defaultSmoothness, p4.w);
    if (p4.z < 0.5)
    {
        return side;
    }

    float topWeight = smoothstep(p4.x, p4.y, t.normalWS.y);
    if (topWeight <= 0.0)
    {
        return side;
    }

    LPWSurface top = LPW_SampleSurfaceRows(index, 2, t, defaultSmoothness, p4.w);
    return LPW_LerpSurface(side, top, topWeight);
}

// The surface of a fragment: two materials blended (Blended) or the triangle's dominant one (Hard-Edged), then tinted.
// Smooth 3D value noise in [0, 1] (border shaping; no texture needed).
float LPW_Hash31(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return frac((p.x + p.y) * p.z);
}

float LPW_ValueNoise(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = LPW_Hash31(i), n100 = LPW_Hash31(i + float3(1, 0, 0)), n010 = LPW_Hash31(i + float3(0, 1, 0)), n110 = LPW_Hash31(i + float3(1, 1, 0));
    float n001 = LPW_Hash31(i + float3(0, 0, 1)), n101 = LPW_Hash31(i + float3(1, 0, 1)), n011 = LPW_Hash31(i + float3(0, 1, 1)), n111 = LPW_Hash31(i + float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y), lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
}

// Shapes the interpolated blend weight: world-space noise moves the border, a contrast narrows the mixed band, so
// borders follow irregular natural lines instead of the triangle-shaped linear ramps of the mesh.
float LPW_ShapeBlend(float blend, float3 positionWS)
{
    float amount = _LPW_BlendNoise.x;
    if (amount <= 0.0)
    {
        return blend;
    }

    float3 p = positionWS * _LPW_BlendNoise.y;
    float n = LPW_ValueNoise(p) * 0.65 + LPW_ValueNoise(p * 2.7 + 17.0) * 0.35;
    float shifted = blend + (n - 0.5) * amount * 0.9;
    float width = lerp(0.5, 0.12, amount); // half width of the mixed band
    return smoothstep(0.5 - width, 0.5 + width, shifted);
}

LPWSurface LPW_TerrainSurface(LPWVertexMaterials m, LPWTriplanarInput t, float defaultSmoothness)
{
    float matA = m.ids.x;
    float matB = m.ids.y;
    float blend = m.blend;
    if (_LPW_BlendMode > 0.5)
    {
        // Flagged triangles carry their dominant material in A; others have one blend value at all corners.
        matA = (m.ids.z > 0.5 || blend < 0.5) ? matA : matB;
        blend = 0.0;
    }

    // One blend for every triangle (T-42 follow-up): weights per material, merged when two slots hold the same
    // material, then shaped by noise keyed by the material id. The result depends only on the (material, weight) pairs,
    // never on their slot order, so neighbouring triangles agree along their shared edges and no triangle outlines show.
    float matC = m.matC;
    float3 w = float3(max(1.0 - blend - m.weightC, 0.0), blend, _LPW_BlendMode > 0.5 ? 0.0 : m.weightC);
    if (matB == matA)
    {
        w.x += w.y;
        w.y = 0.0;
    }

    if (matC == matA)
    {
        w.x += w.z;
        w.z = 0.0;
    }
    else if (matC == matB)
    {
        w.y += w.z;
        w.z = 0.0;
    }

    float amount = _LPW_BlendMode > 0.5 ? 0.0 : _LPW_BlendNoise.x;
    if (amount > 0.0 && (w.y > 0.0 || w.z > 0.0))
    {
        float3 p = t.positionWS * _LPW_BlendNoise.y;
        float3 ids = float3(matA, matB, matC);
        float3 n;
        n.x = LPW_ValueNoise(p + ids.x * float3(7.31, 3.17, 5.71)) * 0.65 + LPW_ValueNoise(p * 2.7 + ids.x * 11.3) * 0.35;
        n.y = LPW_ValueNoise(p + ids.y * float3(7.31, 3.17, 5.71)) * 0.65 + LPW_ValueNoise(p * 2.7 + ids.y * 11.3) * 0.35;
        n.z = LPW_ValueNoise(p + ids.z * float3(7.31, 3.17, 5.71)) * 0.65 + LPW_ValueNoise(p * 2.7 + ids.z * 11.3) * 0.35;
        // Noise fades in with the weight, so a material at zero weight (an edge it does not reach) never appears.
        float3 s3 = w + (n - 0.5) * amount * 0.9 * saturate(w * 8.0);
        float top = max(s3.x, max(s3.y, s3.z));
        float band = lerp(0.5, 0.1, amount);
        w = max(s3 - (top - band), 0.0) * step(1e-4, w);
    }

    w /= max(dot(w, float3(1.0, 1.0, 1.0)), 1e-5);
    LPWSurface s = LPW_SampleEntry(matA, t, defaultSmoothness);
    if (w.y > 0.002 || w.z > 0.002)
    {
        // Colours mix in a perceptual (gamma 2) space: a linear-light mix of a dark and a light material looks much
        // lighter than either half way, which made blended borders glow.
        float3 g = sqrt(max(s.albedo, 0.0)) * w.x;
        float3 nrm = s.normalWS * w.x;
        float3 mos = float3(s.metallic, s.occlusion, s.smoothness) * w.x;
        if (w.y > 0.002)
        {
            LPWSurface b = LPW_SampleEntry(matB, t, defaultSmoothness);
            g += sqrt(max(b.albedo, 0.0)) * w.y;
            nrm += b.normalWS * w.y;
            mos += float3(b.metallic, b.occlusion, b.smoothness) * w.y;
        }

        if (w.z > 0.002)
        {
            LPWSurface c = LPW_SampleEntry(matC, t, defaultSmoothness);
            g += sqrt(max(c.albedo, 0.0)) * w.z;
            nrm += c.normalWS * w.z;
            mos += float3(c.metallic, c.occlusion, c.smoothness) * w.z;
        }

        float total = max(w.x + (w.y > 0.002 ? w.y : 0.0) + (w.z > 0.002 ? w.z : 0.0), 1e-5);
        g /= total;
        s.albedo = g * g;
        s.normalWS = normalize(nrm);
        mos /= total;
        s.metallic = mos.x;
        s.occlusion = mos.y;
        s.smoothness = mos.z;
    }

    s.albedo *= m.tint;
    return s;
}

#endif
