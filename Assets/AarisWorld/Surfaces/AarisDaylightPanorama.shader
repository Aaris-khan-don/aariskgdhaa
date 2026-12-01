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
                float4 _MainTex_TexelSize;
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
                // The outer 32 columns on both sides of the 4K source copy
                // the opposite edge, so the filter can cross the seam in a mip.
                const float padding = 1.0 / 128.0;
                const float longitudeSpan = 1.0 - 2.0 * padding;
                float longitude = frac(0.5 - atan2(direction.z, direction.x) * INV_TWO_PI);
                float latitude = 0.5 + asin(clamp(direction.y, -1.0, 1.0)) * INV_PI;
                float2 uv = float2(padding + longitudeSpan * longitude, latitude);

                // Differentiate the continuous direction instead of the
                // wrapped longitude so adjacent quads select the same mip.
                float longitudeScale = longitudeSpan * INV_TWO_PI / max(dot(direction.xz, direction.xz), 1e-5);
                float2 longitudeTangent = direction.zx * float2(1.0, -1.0) * longitudeScale;
                float latitudeScale = INV_PI * rsqrt(max(1.0 - direction.y * direction.y, 1e-5));
                float3 dirX = ddx(direction);
                float3 dirY = ddy(direction);
                float2 dx = float2(dot(longitudeTangent, dirX.xz), latitudeScale * dirX.y)
                            * _MainTex_TexelSize.zw;
                float2 dy = float2(dot(longitudeTangent, dirY.xz), latitudeScale * dirY.y)
                            * _MainTex_TexelSize.zw;
                // Select a trilinear mip from the larger pixel footprint.
                // This keeps the sampler independent of the wrapped UV.
                float mip = 0.5 * log2(max(1.0, max(dot(dx, dx), dot(dy, dy))));
                half3 sky = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, mip).rgb;
                return half4(sky * _Exposure, 1.0);
            }
            ENDHLSL
        }
    }
}
