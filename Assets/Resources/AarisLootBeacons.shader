Shader "Aaris/Loot Beacons"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "LootGlow"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Varyings { float4 positionCS : SV_POSITION; half2 uv : TEXCOORD0; };
            Varyings Vert(float3 positionOS : POSITION, float2 offset : TEXCOORD0)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(positionOS);
                positionWS += UNITY_MATRIX_V[0].xyz * offset.x;
                output.positionCS = TransformWorldToHClip(positionWS);
                output.uv = half2(sign(offset.x), offset.y);
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                half core = saturate(1.0h - abs(input.uv.x));
                half glow = (1.0h - input.uv.y) * (0.24h + 0.68h * core);
                return half4(lerp(half3(.19h,.68h,.95h), half3(.81h,.97h,1.0h), core * core), glow);
            }
            ENDHLSL
        }
    }
}
