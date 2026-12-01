Shader "Aaris/Daylight Panorama"
{
    Properties
    {
        [NoScaleOffset] _MainTex("Daylight Panorama", 2D) = "black" {}
        _Exposure("Exposure", Range(0.5, 1.5)) = 1
    }

    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex SkyVertex
            #pragma fragment SkyFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                half _Exposure;
            CBUFFER_END

            struct SkyVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
            };

            SkyVaryings SkyVertex(float4 positionOS : POSITION)
            {
                SkyVaryings output;
                output.positionCS = TransformObjectToHClip(positionOS.xyz);
                output.direction = positionOS.xyz;
                return output;
            }

            half4 SkyFragment(SkyVaryings input) : SV_Target
            {
                float3 direction = normalize(input.direction);
                float2 uv = float2(0.5 - atan2(direction.z, direction.x) * INV_TWO_PI,
                                   0.5 + asin(clamp(direction.y, -1.0, 1.0)) * INV_PI);

                // A step across the wrapped longitude is still a small pixel
                // footprint. Keep mip selection continuous at that boundary.
                float2 dx = ddx(uv);
                float2 dy = ddy(uv);
                dx.x -= round(dx.x);
                dy.x -= round(dy.x);
                half3 sky = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, uv, dx, dy).rgb;
                return half4(sky * _Exposure, 1.0);
            }
            ENDHLSL
        }
    }
}
