// Editor-only overlay for tool previews (T-11 FieldPreviewLayer): flat colour shaded by the normal, alpha blended,
// depth test chosen per draw so hidden parts can be drawn faintly through the terrain.
Shader "Hidden/LowPolyWorldbuilder/PreviewOverlay"
{
    Properties
    {
        _Color ("Color", Color) = (0.3, 0.8, 1, 0.5)
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("ZTest", Float) = 4
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest [_ZTest]
            Cull Off
            Offset -1, -1

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _Color;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 normal : TEXCOORD0;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            float4 frag (v2f i, fixed facing : VFACE) : SV_Target
            {
                float3 n = normalize(i.normal) * (facing > 0 ? 1 : -1);
                float light = 0.55 + 0.45 * saturate(dot(n, normalize(float3(0.3, 0.8, -0.4))));
                return float4(_Color.rgb * light, _Color.a);
            }
            ENDCG
        }
    }
}
