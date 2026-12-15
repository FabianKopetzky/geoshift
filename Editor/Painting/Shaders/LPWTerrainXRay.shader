// Low Poly Worldbuilder x-ray terrain view (T-15, MP-21). Editor only: it lives in an Editor folder, so it never ships.
// Front and back faces are drawn with a screen-space dither (opaque, depth-writing, no sorting) shifted per depth band,
// so interior surfaces such as cave walls show through the terrain. Back faces (seen from inside the rock) are tinted cool to tell them apart.
Shader "Hidden/LowPolyWorldbuilder/TerrainXRay"
{
    Properties
    {
        _Opacity("Opacity", Range(0.05, 1)) = 0.4
        _BackFaceTint("Back Face Tint", Color) = (0.55, 0.7, 1, 1)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "XRay"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ LPW_EDITOR_CLIP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../../../Shaders/Include/LPWCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Opacity;
                float4 _BackFaceTint;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
                float4 materials2 : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                nointerpolation float3 materialIds : TEXCOORD2;
                float4 blendTint : TEXCOORD3;
                nointerpolation float matC : TEXCOORD6;
                float weightC : TEXCOORD7;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                LPWVertexMaterials materials = LPW_DecodeVertexMaterials3(input.color, input.materials2);
                output.matC = materials.matC;
                output.weightC = materials.weightC;
                output.materialIds = materials.ids;
                output.blendTint = float4(materials.blend, materials.tint);
                return output;
            }

            // 4 x 4 Bayer matrix, thresholds in (0, 1).
            float LPW_Bayer4(uint2 p)
            {
                const float m[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
                return (m[(p.y & 3) * 4 + (p.x & 3)] + 0.5) / 16.0;
            }

            half4 Frag(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                LPW_ApplyClip(input.positionWS);
                // Back faces get a slightly lower coverage so near front surfaces stay readable. The dither pattern is
                // shifted per 3 m depth band and per face side: surfaces stacked behind each other keep different
                // pixels, so the ones behind show through the gaps of the ones in front.
                float coverage = frontFace ? _Opacity : _Opacity * 0.8;
                uint band = (uint)max(0.0, floor(LinearEyeDepth(input.positionCS.z, _ZBufferParams) / 3.0));
                uint hash = band * 2654435761u;
                uint2 shift = uint2(hash >> 11, hash >> 19) & 3u;
                shift ^= frontFace ? uint2(0u, 0u) : uint2(2u, 1u);
                clip(coverage - LPW_Bayer4((uint2)input.positionCS.xy + shift));

                float3 normalWS = normalize(cross(ddy(input.positionWS), ddx(input.positionWS)));
                if (dot(normalWS, input.normalWS) < 0.0)
                {
                    normalWS = -normalWS;
                }

                normalWS = frontFace ? normalWS : -normalWS;
                LPWVertexMaterials materials;
                materials.ids = input.materialIds;
                materials.blend = input.blendTint.x;
                materials.tint = input.blendTint.yzw;
                materials.matC = input.matC;
                materials.weightC = input.weightC;
                LPWTriplanarInput triplanar;
                triplanar.positionWS = input.positionWS;
                triplanar.normalWS = normalWS;
                triplanar.dpdx = ddx(input.positionWS);
                triplanar.dpdy = ddy(input.positionWS);
                LPWSurface surface = LPW_TerrainSurface(materials, triplanar, 0.0);

                Light light = GetMainLight();
                float lambert = saturate(dot(surface.normalWS, light.direction)) * 0.6 + 0.4;
                float3 color = surface.albedo * lambert;
                color *= frontFace ? float3(1.0, 1.0, 1.0) : _BackFaceTint.rgb;
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
