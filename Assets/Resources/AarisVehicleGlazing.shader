Shader "Aaris/Mobile Vehicle Glazing"
{
    Properties
    {
        _TransmissionTint("Opaque smoke tint", Vector) = (0.009,0.014,0.017,1)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" "RenderType" = "Opaque" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        // Retain the existing material property name and one identical layout
        // in the colour and depth passes. Exterior glass is deliberately opaque.
        CBUFFER_START(UnityPerMaterial)
            half4 _TransmissionTint;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Glazing"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Blend Off
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half4 normalFog : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.normalFog = half4(TransformObjectToWorldNormal(input.normalOS),
                    ComputeFogFactor(position.positionCS.z));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half3 normalWS = normalize(input.normalFog.xyz);
                half3 viewWS = (half3)GetWorldSpaceNormalizeViewDir(input.positionWS);
                half noV = saturate(dot(normalWS, viewWS));
                half edge = 1.0h - noV;
                half edge2 = edge * edge;
                half fresnel = 0.075h + 0.845h * edge2 * edge2 * edge;

                half3 reflection = reflect(-viewWS, normalWS);
                half horizonY = reflection.y - (0.04h + 0.06h * reflection.x);
                half gradient = min(0.16h, 0.75h * fwidth(horizonY));
                half width = 0.012h + gradient;
                half horizon = saturate(1.0h - abs(horizonY) / width);
                // Raked windscreens reflect high sky, well above the road
                // horizon. A single oblique cloud edge supplies controlled
                // contrast there without raising Fresnel or tinting the cabin.
                // Both transitions are derivative-filtered in reflection space.
                half sky = smoothstep(-0.12h, 0.18h, horizonY);
                half upperSky = reflection.x + 0.24h * reflection.y;
                half skyEdgeCenter = 0.748h;
                half skyEdgeWidth = 0.035h + min(0.10h, 0.75h * fwidth(upperSky));
                half skyEdge = smoothstep(skyEdgeCenter - skyEdgeWidth,
                    skyEdgeCenter + skyEdgeWidth, upperSky);
                half3 daylight = lerp(half3(0.54h, 0.67h, 0.82h),
                    half3(0.045h, 0.084h, 0.149h), skyEdge);
                // Keep the lower sky subdued so broad panes retain their smoke tint.
                half skyHeight = saturate(0.17h + reflection.y);
                daylight *= lerp(0.78h, 1.08h, skyHeight);
                half3 reflected = lerp(half3(0.012h, 0.016h, 0.021h), daylight, sky);
                reflected += half3(0.44h, 0.54h, 0.66h) * (horizon * horizon);

                // One depth-writing exterior pane. No scene-colour sample, second
                // pane, distance-dependent transparency or bright cabin bleed.
                // Back-face culling leaves the existing interior camera view open.
                half3 smoked = max(_TransmissionTint.rgb, 0.0h) * 0.45h;
                half3 glazed = lerp(smoked, reflected, fresnel);
                return half4(MixFog(glazed, input.normalFog.w), 1.0h);
            }
            ENDHLSL
        }

        // URP selects these only when its camera needs a depth or normal prepass.
        // They are not additional colour/glass layers and add no shadow pass.
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Blend Off
            ZWrite On
            ZTest LEqual
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthVertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing

            struct DepthAttributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct DepthVaryings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            DepthVaryings DepthVertex(DepthAttributes input)
            {
                DepthVaryings output = (DepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = GetVertexPositionInputs(input.positionOS.xyz).positionCS;
                return output;
            }

            half DepthFragment(DepthVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }
            Blend Off
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            // URP owns world-normal normalization and optional octahedral packing.
            // No alpha clip, normal-map sample or separate glazing plane is used.
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }
    }
}
