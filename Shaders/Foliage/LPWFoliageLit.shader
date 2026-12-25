// Foliage shader (T-24, FO-31): URP Lit conventions, written for DOTS instancing so the BatchRendererGroup in
// Streaming.Instancing can draw it. Per-instance data: unity_ObjectToWorld and _LPWInstanceTint. Normals come from the
// object-to-world matrix (no inverse matrix is uploaded). Ambient light comes from _LPW_SH* globals set by the renderer,
// because BRG draws have no per-object probe data. Wind (T-27): Shaders/Include/LPWWind.hlsl moves vertices in every pass
// when _WindMode is not None (a uniform branch; types without wind skip the wind code). Ground colour (T-28, FO-35): with
// _GroundBlend above 0 the base of the mesh blends toward the palette colour of the ground material, whose index the
// renderer stores in the alpha of _LPWInstanceTint. _ALPHATEST_ON must stay multi_compile: only materials converted at
// runtime set it, so a build would strip a shader_feature and draw cutout foliage with a black background (T28-10).
Shader "Geoshift/FoliageLit"
{
    Properties
    {
        _BaseMap("Base Map", 2D) = "white" {}
        _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        _Smoothness("Smoothness", Range(0, 1)) = 0.1
        _Metallic("Metallic", Range(0, 1)) = 0
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha Clip", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
        [HideInInspector] _LPWInstanceTint("Instance Tint", Color) = (1, 1, 1, 1)
        [Header(Wind)]
        [Enum(None, 0, Grass, 1, Bush, 2, Tree, 3)] _WindMode("Wind Mode", Float) = 0
        [Enum(HeightAbovePivot, 0, VertexColor, 1)] _WindMask("Wind Mask", Float) = 0
        _WindHeight("Wind Mask Height", Float) = 1
        _WindResponse("Wind Response", Range(0, 2)) = 1
        [Header(Ground Colour)]
        _GroundBlend("Ground Blend", Range(0, 1)) = 0
        _GroundBlendTop("Ground Blend Top", Float) = 0.5
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        LOD 300
        Cull [_Cull]

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float4 _BaseColor;
            float _Smoothness;
            float _Metallic;
            float _Cutoff;
            float4 _LPWInstanceTint;
            float _WindMode;
            float _WindMask;
            float _WindHeight;
            float _WindResponse;
            float _GroundBlend;
            float _GroundBlendTop;
        CBUFFER_END

        #ifdef UNITY_DOTS_INSTANCING_ENABLED
        UNITY_DOTS_INSTANCING_START(MaterialPropertyMetadata)
            UNITY_DOTS_INSTANCED_PROP(float4, _LPWInstanceTint)
        UNITY_DOTS_INSTANCING_END(MaterialPropertyMetadata)
        #define _LPWInstanceTint UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _LPWInstanceTint)
        #endif

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);

        #include "../Include/LPWWind.hlsl"
        #include "../Include/LPWCommon.hlsl"

        // Ground colour of an instance (rgb) and its blend weight at this vertex (a): the palette top colour of the
        // ground material, times the mean of its albedo texture (the smallest mip).
        half4 LPW_FoliageGround(float3 positionOS, float groundIndex)
        {
            if (_GroundBlend <= 0.0)
                return half4(0, 0, 0, 0);
            float weight = _GroundBlend * (1.0 - smoothstep(0.0, max(_GroundBlendTop, 1e-3), positionOS.y));
            float4 top = LPW_PaletteParam(clamp(round(groundIndex), 0.0, LPW_PALETTE_SIZE - 1.0), 2);
            float3 color = top.rgb;
            if (top.a >= 0.0)
                color *= SAMPLE_TEXTURE2D_ARRAY_LOD(_LPW_AlbedoArray, sampler_LPW_AlbedoArray, float2(0.5, 0.5), top.a, 16).rgb;
            return half4(color, weight);
        }

        // World position of a vertex with the material's wind applied.
        float3 LPW_FoliageWindWS(float3 positionOS, float4 color)
        {
            float3 positionWS = TransformObjectToWorld(positionOS);
            if (_WindMode < 0.5)
                return positionWS;
            float3 pivotWS, upWS;
            LPW_WindPivot(pivotWS, upWS);
            float flex, phase;
            LPW_WindMask(positionOS, color, _WindMask, _WindHeight, pivotWS, flex, phase);
            return LPW_ApplyWind(positionWS, pivotWS, upWS, flex, phase, _WindMode, _WindResponse);
        }

        float4 _LPW_SHAr;
        float4 _LPW_SHAg;
        float4 _LPW_SHAb;
        float4 _LPW_SHBr;
        float4 _LPW_SHBg;
        float4 _LPW_SHBb;
        float4 _LPW_SHC;

        // World normal of an instance: M * (n / s^2) equals the inverse transpose for rotation-and-scale matrices.
        float3 LPW_FoliageNormalWS(float3 normalOS)
        {
            float3x3 m = (float3x3)GetObjectToWorldMatrix();
            float3 c0 = float3(m._m00, m._m10, m._m20);
            float3 c1 = float3(m._m01, m._m11, m._m21);
            float3 c2 = float3(m._m02, m._m12, m._m22);
            float3 scaleSq = max(float3(dot(c0, c0), dot(c1, c1), dot(c2, c2)), 1e-8);
            return normalize(mul(m, normalOS / scaleSq));
        }

        // Ambient light of the global probe (same maths as SampleSH9).
        half3 LPW_FoliageAmbient(float3 n)
        {
            float4 v = float4(n, 1.0);
            half3 x1 = half3(dot(_LPW_SHAr, v), dot(_LPW_SHAg, v), dot(_LPW_SHAb, v));
            half4 vB = n.xyzz * n.yzzx;
            half3 x2 = half3(dot(_LPW_SHBr, vB), dot(_LPW_SHBg, vB), dot(_LPW_SHBb, vB));
            half vC = n.x * n.x - n.y * n.y;
            half3 x3 = _LPW_SHC.rgb * vC;
            return max(half3(0, 0, 0), x1 + x2 + x3);
        }

        half4 LPW_FoliageAlbedo(float2 uv)
        {
            half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
        #if defined(_ALPHATEST_ON)
            clip(c.a - _Cutoff);
        #endif
            return c;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ DOTS_INSTANCING_ON
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _ALPHATEST_ON
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                half4 tint : TEXCOORD3;
                half3 ambient : TEXCOORD4;
                float fogFactor : TEXCOORD5;
                half4 ground : TEXCOORD6;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                float3 positionWS = LPW_FoliageWindWS(input.positionOS.xyz, input.color);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.positionWS = positionWS;
                output.normalWS = LPW_FoliageNormalWS(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.tint = (half4)_LPWInstanceTint;
                output.ground = LPW_FoliageGround(input.positionOS.xyz, _LPWInstanceTint.a);
                output.ambient = LPW_FoliageAmbient(output.normalWS);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                half4 albedo = LPW_FoliageAlbedo(input.uv);
                float3 normalWS = normalize(input.normalWS) * (frontFace ? 1.0 : -1.0);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
                inputData.bakedGI = input.ambient;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = lerp(albedo.rgb * input.tint.rgb, input.ground.rgb, input.ground.a);
                surface.metallic = _Metallic;
                surface.smoothness = _Smoothness;
                surface.occlusion = 1;
                surface.alpha = 1;

                half4 color = UniversalFragmentPBR(inputData, surface);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                color.a = 1;
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile _ DOTS_INSTANCING_ON
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _ALPHATEST_ON
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                float3 positionWS = LPW_FoliageWindWS(input.positionOS.xyz, input.color);
                float3 normalWS = LPW_FoliageNormalWS(input.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 ShadowFrag(Varyings input) : SV_Target
            {
                LPW_FoliageAlbedo(input.uv);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile _ DOTS_INSTANCING_ON
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _ALPHATEST_ON

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformWorldToHClip(LPW_FoliageWindWS(input.positionOS.xyz, input.color));
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half DepthFrag(Varyings input) : SV_Target
            {
                LPW_FoliageAlbedo(input.uv);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile _ DOTS_INSTANCING_ON
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _ALPHATEST_ON
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
            };

            Varyings DepthNormalsVert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformWorldToHClip(LPW_FoliageWindWS(input.positionOS.xyz, input.color));
                output.normalWS = LPW_FoliageNormalWS(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 DepthNormalsFrag(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                LPW_FoliageAlbedo(input.uv);
                float3 normalWS = normalize(input.normalWS) * (frontFace ? 1.0 : -1.0);
            #if defined(_GBUFFER_NORMALS_OCT)
                float2 octNormalWS = PackNormalOctQuadEncode(normalWS);
                float2 remappedOctNormalWS = saturate(octNormalWS * 0.5 + 0.5);
                return half4(PackFloat2To888(remappedOctNormalWS), 0.0);
            #else
                return half4(NormalizeNormalPerPixel(normalWS), 0.0);
            #endif
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
