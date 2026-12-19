// Wind for Geoshift shaders (T-27, WI-02 to WI-04). Include it after URP's Core.hlsl.
//
// The wind is global shader data written by LowPolyWorldbuilder.Wind.WindSystem.Upload: time, quality, global wind, up to
// 16 zones and a tileable gust noise texture. Any material that calls LPW_ApplyWind (or the "LPW Wind" Shader Graph
// subgraph) reacts to it. The formulas mirror WindSystem.StateAt / WindSystem.Sample on the CPU: keep them in step.
//
// Vertex mask convention: vertex colour R = flexibility (0 rigid, 1 free), G = phase (0 to 1). Meshes without a painted
// mask derive flexibility from the height above the pivot (0 at the pivot, 1 at the top) and the phase from the pivot.
//
// Modes: 1 Grass (bends from the base, strongest at the tip), 2 Bush (whole-plant sway plus leaf flutter), 3 Tree (slow
// trunk sway, branch and leaf flutter). 0 (None) is never animated.
#ifndef LPW_WIND_INCLUDED
#define LPW_WIND_INCLUDED

#define LPW_WIND_MAX_ZONES 16
#define LPW_WIND_ZONE_VECTORS 5

// x time (s), y quality (0 Off, 1 Low, 2 Medium, 3 High), z 1 / gust noise size (1/m), w gust pulses per second
float4 _LPW_WindParams;
// xyz global direction * strength, w gust speed (m/s)
float4 _LPW_WindGlobal0;
// x turbulence, y gust, z simplify distance (m), w active zone count
float4 _LPW_WindGlobal1;
// xz: the floating origin (T-43) wrapped to one gust noise tile, so the gusts stay fixed to the world
float4 _LPW_WindOrigin;
// Per zone: (centre, shape) (half extents, falloff) (direction * strength, blend) (inverse rotation) (speed, turbulence, gust, 0)
float4 _LPW_WindZones[LPW_WIND_MAX_ZONES * LPW_WIND_ZONE_VECTORS];
TEXTURE2D(_LPW_WindNoise);
SAMPLER(sampler_LPW_WindNoise);

struct LPWWindState
{
    float3 vec;
    float speed;
    float turbulence;
    float gust;
};

float3 LPW_WindRotate(float4 q, float3 v)
{
    float3 t = 2.0 * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

float LPW_WindFalloff(float distance, float falloff)
{
    if (distance <= 0.0)
        return 1.0;
    if (falloff <= 0.0)
        return 0.0;
    float w = saturate(1.0 - distance / falloff);
    return w * w * (3.0 - 2.0 * w);
}

// The global wind with the active zones applied (WindSystem.StateAt).
LPWWindState LPW_WindStateAt(float3 positionWS)
{
    LPWWindState s;
    s.vec = _LPW_WindGlobal0.xyz;
    s.speed = _LPW_WindGlobal0.w;
    s.turbulence = _LPW_WindGlobal1.x;
    s.gust = _LPW_WindGlobal1.y;
    int count = (int)_LPW_WindGlobal1.w;
    for (int i = 0; i < count; i++)
    {
        int b = i * LPW_WIND_ZONE_VECTORS;
        float4 z0 = _LPW_WindZones[b];
        float4 z1 = _LPW_WindZones[b + 1];
        float4 z2 = _LPW_WindZones[b + 2];
        float4 z4 = _LPW_WindZones[b + 4];
        float w;
        if (z0.w > 1.5) // global
        {
            w = 1.0;
        }
        else if (z0.w > 0.5) // sphere
        {
            w = LPW_WindFalloff(length(positionWS - z0.xyz) - z1.x, z1.w);
        }
        else // box
        {
            float3 q = abs(LPW_WindRotate(_LPW_WindZones[b + 3], positionWS - z0.xyz)) - z1.xyz;
            w = LPW_WindFalloff(length(max(q, 0.0)), z1.w);
        }

        if (w <= 0.0)
            continue;
        s.speed = lerp(s.speed, z4.x, w);
        if (z2.w > 0.5) // override
        {
            s.vec = lerp(s.vec, z2.xyz, w);
            s.turbulence = lerp(s.turbulence, z4.y, w);
            s.gust = lerp(s.gust, z4.z, w);
        }
        else
        {
            s.vec += z2.xyz * w;
            s.turbulence += z4.y * w;
            s.gust += z4.z * w;
        }
    }

    return s;
}

// The wind vector at a position (WindSystem.Sample). Without detail the gust noise is replaced by its mean (Low quality and
// beyond the simplify distance).
float3 LPW_WindVector(float3 positionWS, float time, bool detail)
{
    LPWWindState s = LPW_WindStateAt(positionWS);
    float strength = length(s.vec);
    if (strength < 1e-6)
        return 0;
    float2 dir = dot(s.vec.xz, s.vec.xz) > 1e-12 ? normalize(s.vec.xz) : float2(1, 0);
    float n = 0.5;
    float n2 = 0.5;
    if (detail)
    {
        float2 uv = (positionWS.xz + _LPW_WindOrigin.xz - dir * (s.speed * time)) * _LPW_WindParams.z;
        n = SAMPLE_TEXTURE2D_LOD(_LPW_WindNoise, sampler_LPW_WindNoise, uv, 0).r;
        n2 = SAMPLE_TEXTURE2D_LOD(_LPW_WindNoise, sampler_LPW_WindNoise, uv * 3.0 + 0.37, 0).r;
    }

    float pulse = 0.5 + 0.5 * sin(6.2831853 * (_LPW_WindParams.w * time + n));
    float gust = max(0.0, 1.0 + s.gust * (4.0 * n * pulse - 1.0));
    float3 side = float3(-dir.y, 0, dir.x);
    return s.vec * gust + side * ((n2 * 2.0 - 1.0) * s.turbulence * strength);
}

// A 0..1 phase from the instance position, for meshes without a painted phase.
float LPW_WindPhase(float3 pivotWS)
{
    return frac(sin(dot(pivotWS.xz, float2(12.9898, 78.233))) * 43758.5453);
}

// Displaces a vertex by the wind. pivotWS and upWS are the instance origin and up axis; flex and phase come from the
// vertex mask; mode is 1 Grass, 2 Bush, 3 Tree; response scales the motion. Returns the new world position.
float3 LPW_ApplyWind(float3 positionWS, float3 pivotWS, float3 upWS, float flex, float phase, float mode, float response)
{
    float quality = _LPW_WindParams.y;
    if (quality < 0.5 || mode < 0.5 || flex <= 0.0)
        return positionWS;

    float time = _LPW_WindParams.x;
    bool near = distance(pivotWS, _WorldSpaceCameraPos) < _LPW_WindGlobal1.z;
    float3 wind = LPW_WindVector(pivotWS, time, quality > 1.5 && near) * response;
    float h = max(dot(positionWS - pivotWS, upWS), 0.0);
    float ph = phase * 6.2831853;

    // Main sway: an angle-like bend, so the tip of a tall plant moves more than the tip of a short one.
    float k = mode < 1.5 ? 0.35 : (mode < 2.5 ? 0.12 : 0.04);
    float rate = mode < 1.5 ? 2.6 : (mode < 2.5 ? 1.9 : 0.9);
    float3 offset = wind * (k * flex * h * (1.0 + 0.15 * sin(time * rate + ph)));

    // Leaf and branch flutter (High quality, near the camera).
    if (mode > 1.5 && quality > 2.5 && near)
    {
        float3 f = float3(sin(time * 7.3 + ph + positionWS.x * 1.7), sin(time * 9.1 + ph * 1.3 + positionWS.y * 1.3),
                          sin(time * 8.2 + ph * 0.7 + positionWS.z * 1.9));
        offset += f * ((mode < 2.5 ? 0.05 : 0.035) * length(wind) * flex * flex);
    }

    // Keep the plant's length roughly: a bent tip also sinks.
    float sink = min(dot(offset, offset) / (2.0 * max(h, 0.05)), h * 0.5);
    return positionWS + offset - upWS * sink;
}

// Instance origin and up axis from the object-to-world matrix (works with BatchRendererGroup and MeshRenderers).
void LPW_WindPivot(out float3 pivotWS, out float3 upWS)
{
    float4x4 m = GetObjectToWorldMatrix();
    pivotWS = float3(m._m03, m._m13, m._m23);
    float3 up = float3(m._m01, m._m11, m._m21);
    upWS = dot(up, up) > 1e-12 ? normalize(up) : float3(0, 1, 0);
}

// Flexibility and phase: painted vertex colours (maskSource 1) or height above the pivot (maskSource 0, height = mesh top).
void LPW_WindMask(float3 positionOS, float4 color, float maskSource, float height, float3 pivotWS, out float flex, out float phase)
{
    if (maskSource > 0.5)
    {
        flex = color.r;
        phase = color.g;
    }
    else
    {
        flex = saturate(positionOS.y / max(height, 1e-3));
        phase = LPW_WindPhase(pivotWS);
    }
}

// Shader Graph Custom Function entry ("LPW Wind" subgraph): object-space position in, object-space position out.
void LPW_Wind_float(float3 PositionOS, float4 VertexColor, float Mode, float MaskSource, float Height, float Response, out float3 Out)
{
    float3 pivotWS, upWS;
    LPW_WindPivot(pivotWS, upWS);
    float flex, phase;
    LPW_WindMask(PositionOS, VertexColor, MaskSource, Height, pivotWS, flex, phase);
    float3 positionWS = TransformObjectToWorld(PositionOS);
    float3 moved = LPW_ApplyWind(positionWS, pivotWS, upWS, flex, phase, Mode, Response);
    Out = mul(GetWorldToObjectMatrix(), float4(moved, 1.0)).xyz;
}

void LPW_Wind_half(float3 PositionOS, float4 VertexColor, float Mode, float MaskSource, float Height, float Response, out float3 Out)
{
    LPW_Wind_float(PositionOS, VertexColor, Mode, MaskSource, Height, Response, Out);
}

#endif
