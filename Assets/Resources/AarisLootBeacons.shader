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

            struct Varyings { float4 positionCS : SV_POSITION; half3 uv : TEXCOORD0; };
            Varyings Vert(float3 positionOS : POSITION, float3 offset : TEXCOORD0)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(positionOS);
                // Crate beams pulse continuously without polling sixteen
                // Transforms. A spent marker stays short and motionless.
                float pulse = offset.z > 0.0 ? 1.0 + .06 * sin(_Time.y * 2.8) : 1.0;
                positionWS += UNITY_MATRIX_V[0].xyz * (offset.x * pulse);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.uv = half3(sign(offset.x), offset.y,
                    offset.z > 0.0 ? .46h : (offset.z < 0.0 ? .22h : 1.0h));
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                half core = saturate(1.0h - abs(input.uv.x));
                half glow = input.uv.z * (1.0h - input.uv.y) * (0.24h + 0.68h * core);
                return half4(lerp(half3(.19h,.68h,.95h), half3(.81h,.97h,1.0h), core * core), glow);
            }
            ENDHLSL
        }
    }
}
