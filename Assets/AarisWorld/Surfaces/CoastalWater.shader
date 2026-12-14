Shader "Aaris/URP Coastal Water"
{
    Properties
    {
        _BaseColor("Water", Color) = (0.03, 0.22, 0.28, 1)
        _Smoothness("Smoothness", Range(0, 1)) = 0.82
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry-10" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float _Smoothness;
        CBUFFER_END
        struct WaterAttributes { float4 positionOS : POSITION; };
        struct WaterVaryings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half fogFactor : TEXCOORD1;
            half3 normalWS : TEXCOORD2;
        };
        static const float2 WaveAlong = float2(0.039, 0.023);
        static const float2 WaveAcross = float2(-0.034, 0.053);
        // Shared displacement keeps the depth and color passes in exactly the same place.
        float3 WaterPositionWS(float3 positionOS)
        {
            float3 p = TransformObjectToWorld(positionOS);
            p.y += 0.10 * sin(dot(p.xz, WaveAlong) + _Time.y * 0.6)
                 + 0.06 * sin(dot(p.xz, WaveAcross) - _Time.y * 0.45);
            return p;
        }
        half3 WaterNormalWS(float3 p)
        {
            float2 slope = 0.10 * WaveAlong * cos(dot(p.xz, WaveAlong) + _Time.y * 0.6)
                         + 0.06 * WaveAcross * cos(dot(p.xz, WaveAcross) - _Time.y * 0.45);
            return normalize(float3(-slope.x, 1, -slope.y));
        }
        WaterVaryings WaterVertex(WaterAttributes input)
        {
            WaterVaryings output;
            output.positionWS = WaterPositionWS(input.positionOS.xyz);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.fogFactor = ComputeFogFactor(output.positionCS.z);
            output.normalWS = WaterNormalWS(output.positionWS);
            return output;
        }
        ENDHLSL
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WaterVertex
            #pragma fragment WaterDepthFragment
            half4 WaterDepthFragment(WaterVaryings input) : SV_TARGET { return 0; }
            ENDHLSL
        }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WaterVertex
            #pragma fragment WaterFragment
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #define _SPECULAR_SETUP 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceData.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            half4 WaterFragment(WaterVaryings input) : SV_TARGET
            {
                InputData lighting = (InputData)0;
                lighting.positionWS = input.positionWS;
                lighting.positionCS = input.positionCS;
                lighting.normalWS = normalize(input.normalWS);
                lighting.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                lighting.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                lighting.fogCoord = input.fogFactor;
                lighting.bakedGI = max(SampleSH(lighting.normalWS), half3(0, 0, 0));
                lighting.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                lighting.shadowMask = half4(1, 1, 1, 1);
                SurfaceData water = (SurfaceData)0;
                water.albedo = _BaseColor.rgb;
                water.specular = half3(0.02, 0.02, 0.02);
                // Break up mirror-like bands where the waves cross. The
                // interpolated normal already carries both ripple slopes.
                half roughRipples = saturate(110.0h * (abs(input.normalWS.x) + abs(input.normalWS.z)));
                water.smoothness = saturate(_Smoothness - .10h * roughRipples);
                water.normalTS = half3(0, 0, 1);
                water.occlusion = 1;
                water.alpha = 1;
                // Native URP BRDF supplies direct sun, ambient SH and sky reflections.
                half4 result = UniversalFragmentPBR(lighting, water);
                return half4(MixFog(result.rgb, input.fogFactor), 1);
            }
            ENDHLSL
        }
    }
}
