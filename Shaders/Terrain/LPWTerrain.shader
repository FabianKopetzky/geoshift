// Geoshift terrain shader (T-05, T-13): URP, palette materials from the vertex colour with triplanar
// texturing from global texture arrays, top/side variants, Blended or Hard-Edged material blending (global
// _LPW_BlendMode) and a selectable shading style (Faceted, Smooth, Hybrid, Rocky) as a material property, so every
// switch is instant (Rocky shades flat; its chiseled facets come from the mesher, which remeshes). T-15: the editor
// cutaway (LPW_EDITOR_CLIP, stripped from builds) discards fragments beyond the section plane or box; shadows are not clipped, so the cave keeps its lighting. T-19: _LPW_LodFade dithers
// two terrain LODs into each other while a chunk switches level (set per renderer only during the fade). T-20: the
// LPW_FAR_TERRAIN variant draws the distant terrain proxy: lowered by _LPW_FarDrop and clipped where the chunk mask
// _LPW_FarMask says nearer terrain is shown, with a small depth offset. T-43: _LPW_Origin (floating origin) keeps
// texturing, noise and the far mask in world coordinates while positions are relative to the shifted origin.
Shader "Geoshift/Terrain"
{
    Properties
    {
        [Enum(Faceted, 0, Smooth, 1, Hybrid, 2, Rocky, 3)] _ShadingStyle("Shading Style", Float) = 0
        _HybridAngle("Hybrid Angle (degrees)", Range(1, 60)) = 12
        _Smoothness("Smoothness", Range(0, 1)) = 0.1
        _ColorMultiplier("Color Multiplier", Color) = (1, 1, 1, 1)
        [HideInInspector] _LPW_LodFade("LOD Fade", Float) = 0
        [HideInInspector] _LPW_FarDrop("Far Drop", Float) = 0
        [HideInInspector] _LPW_FarMaskInfo("Far Mask Info", Vector) = (0, 0, 0, 0)
        [HideInInspector] _LPW_DepthOffset("Depth Offset", Float) = 0
        [HideInInspector] _LPW_FarCenter("Far Center", Vector) = (0, 0, 0, 0)
        [HideInInspector] _LPW_FarMask("Far Mask", 2D) = "black" {}
        [HideInInspector] _LPW_Origin("Floating Origin", Vector) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "../Include/LPWCommon.hlsl"

        // One constant buffer per material for the SRP Batcher; identical in every pass.
        CBUFFER_START(UnityPerMaterial)
            float _ShadingStyle;
            float _HybridAngle;
            float _Smoothness;
            float4 _ColorMultiplier;
            float _LPW_LodFade; // T-19 cross-fade, set per renderer while fading: 0 off, f > 0 fading in, -f fading out
            float _LPW_FarDrop; // T-20 distant terrain: metres the proxy is lowered
            float4 _LPW_FarMaskInfo; // T-20: 1 / chunk size, mask size - 1 (a power of two minus one), full-drop distance, 1 / fade length
            float _LPW_DepthOffset;
            float4 _LPW_FarCenter; // T-20: xz of the interest source the loaded area is centred on (world coordinates)
            float4 _LPW_Origin; // T-43: world position of Unity's origin (floating origin); texturing and masks use world coordinates
        CBUFFER_END

        TEXTURE2D(_LPW_FarMask); // T-20: 1 where a chunk shows nearer terrain (toroidal, indexed by chunk coordinate)

        // T-20: the distant terrain proxy sits slightly below the real surface, so where it meets loaded chunks the step
        // goes down and the chunks' skirts hide it.
        float3 LPW_FarVertex(float3 positionWS)
        {
        #if defined(LPW_FAR_TERRAIN)
            // Full drop where loaded chunks can be, none far beyond, so the distant silhouette keeps its true height.
            float distance = length(positionWS.xz + _LPW_Origin.xz - _LPW_FarCenter.xy);
            positionWS.y -= _LPW_FarDrop * saturate(1.0 - (distance - _LPW_FarMaskInfo.z) * _LPW_FarMaskInfo.w);
        #endif
            return positionWS;
        }

        // T-20: the proxy is not drawn over chunks that show nearer terrain.
        void LPW_ApplyFarMask(float3 positionWS)
        {
        #if defined(LPW_FAR_TERRAIN)
            int2 chunk = (int2)floor((positionWS.xz + _LPW_Origin.xz) * _LPW_FarMaskInfo.x) & (int)_LPW_FarMaskInfo.y;
            clip(0.5 - LOAD_TEXTURE2D(_LPW_FarMask, chunk).r);
        #endif
        }

        float LPW_HybridCos()
        {
            return cos(radians(_HybridAngle));
        }

        // Dithered LOD cross-fade (TC-12): the incoming level keeps the pixels whose dither value is below f, the outgoing
        // one the rest, so every pixel is drawn by exactly one level.
        void LPW_ApplyLodFade(float2 pixel)
        {
            float fade = _LPW_LodFade;
            if (fade == 0.0)
            {
                return;
            }

            float dither = frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))));
            clip(fade > 0.0 ? fade - dither - 1e-4 : dither + fade);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Offset [_LPW_DepthOffset], [_LPW_DepthOffset]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile_fragment _ DEBUG_DISPLAY
            #pragma multi_compile_fog
            #pragma multi_compile_fragment _ LPW_EDITOR_CLIP
            #pragma multi_compile_local _ LPW_FAR_TERRAIN

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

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
                // Material indices are constant across each triangle (DECISIONS.md T13-1): no interpolation needed.
                nointerpolation float3 materialIds : TEXCOORD2;
                float4 blendTint : TEXCOORD3; // blend of MatB, tint colour
                nointerpolation float matC : TEXCOORD6;
                float weightC : TEXCOORD7;
                float fogFactor : TEXCOORD4;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 positionWS = LPW_FarVertex(TransformObjectToWorld(input.positionOS.xyz));
                output.positionCS = TransformWorldToHClip(positionWS);
                output.positionWS = positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                LPWVertexMaterials materials = LPW_DecodeVertexMaterials3(input.color, input.materials2);
                output.matC = materials.matC;
                output.weightC = materials.weightC;
                output.materialIds = materials.ids;
                output.blendTint = float4(materials.blend, materials.tint);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                LPW_ApplyClip(input.positionWS);
                LPW_ApplyLodFade(input.positionCS.xy);
                LPW_ApplyFarMask(input.positionWS);
                float3 normalWS = LPW_ShadingNormal(input.positionWS, input.normalWS, _ShadingStyle, LPW_HybridCos());
                LPWVertexMaterials materials;
                materials.ids = input.materialIds;
                materials.blend = input.blendTint.x;
                materials.tint = input.blendTint.yzw;
                materials.matC = input.matC;
                materials.weightC = input.weightC;

                LPWTriplanarInput triplanar;
                triplanar.positionWS = input.positionWS + _LPW_Origin.xyz; // textures and noise stay fixed to the world (T-43)
                triplanar.normalWS = normalWS;
                triplanar.dpdx = ddx(input.positionWS);
                triplanar.dpdy = ddy(input.positionWS);
                LPWSurface terrain = LPW_TerrainSurface(materials, triplanar, _Smoothness);
                normalWS = terrain.normalWS;

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
                inputData.bakedGI = SampleSH(normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = terrain.albedo * _ColorMultiplier.rgb;
                surface.metallic = terrain.metallic;
                surface.specular = 0;
                surface.smoothness = terrain.smoothness;
                surface.occlusion = terrain.occlusion;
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
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            float4 ShadowVert(Attributes input) : SV_POSITION
            {
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                return ApplyShadowClamping(positionCS);
            }

            half4 ShadowFrag(float4 positionCS : SV_POSITION) : SV_Target
            {
                LPW_ApplyLodFade(positionCS.xy);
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
            Offset [_LPW_DepthOffset], [_LPW_DepthOffset]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_fragment _ LPW_EDITOR_CLIP
            #pragma multi_compile_local _ LPW_FAR_TERRAIN

            struct DepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            DepthVaryings DepthVert(float4 positionOS : POSITION)
            {
                DepthVaryings output;
                output.positionWS = LPW_FarVertex(TransformObjectToWorld(positionOS.xyz));
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            half DepthFrag(DepthVaryings input) : SV_Target
            {
                LPW_ApplyClip(input.positionWS);
                LPW_ApplyLodFade(input.positionCS.xy);
                LPW_ApplyFarMask(input.positionWS);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Offset [_LPW_DepthOffset], [_LPW_DepthOffset]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_fragment _ LPW_EDITOR_CLIP
            #pragma multi_compile_local _ LPW_FAR_TERRAIN

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
            };

            Varyings DepthNormalsVert(Attributes input)
            {
                Varyings output;
                output.positionWS = LPW_FarVertex(TransformObjectToWorld(input.positionOS.xyz));
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 DepthNormalsFrag(Varyings input) : SV_Target
            {
                LPW_ApplyClip(input.positionWS);
                LPW_ApplyLodFade(input.positionCS.xy);
                LPW_ApplyFarMask(input.positionWS);
                float3 normalWS = LPW_ShadingNormal(input.positionWS, input.normalWS, _ShadingStyle, LPW_HybridCos());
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
