Shader "Aaris/TacticalAirdropSmoke"
{
    Properties { _Color ("Smoke", Color) = (0.72, 0.055, 0.025, 0.56) }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "SupplySmoke"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
            CBUFFER_END
            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half fog : TEXCOORD1; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 origin = TransformObjectToWorld(float3(0,0,0));
                float3 right = normalize(float3(UNITY_MATRIX_V._m00, 0, UNITY_MATRIX_V._m02) + float3(.0001,0,0));
                float sway = sin(input.uv.y * 5.0 - _Time.y * .65) * input.uv.y * 2.0;
                float3 position = origin + float3(0,input.positionOS.y,0) + right * (input.positionOS.x + sway);
                output.positionCS = TransformWorldToHClip(position);
                output.uv = input.uv;
                output.fog = ComputeFogFactor(output.positionCS.z);
                return output;
            }
            half SoftPuff(half2 uv, half age, half offset)
            {
                half2 distance = (uv - half2(.5h + offset * age, .10h + age * .66h)) *
                    half2(3.8h - age, 9.5h - age * 2.0h);
                half mask = saturate(1.0h - dot(distance, distance));
                return mask * mask * (1.0h - age);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half edge = saturate(1.0h - abs(input.uv.x * 2.0h - 1.0h));
                half height = saturate(input.uv.y * 10.0h) * saturate((1.0h - input.uv.y) * 3.0h);
                // Two repeating soft puffs share the ribbon's one blended
                // surface. Both reuse the same texels and depth test.
                half age = frac(_Time.y * .47);
                half puff = SoftPuff(input.uv, age, -.11h) +
                    SoftPuff(input.uv, frac(age + .5h), .14h);
                half alpha = _Color.a * edge * height * saturate(edge * .70h + puff * .40h);
                return half4(MixFog(_Color.rgb, input.fog), alpha);
            }
            ENDHLSL
        }
    }
}
