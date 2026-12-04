Shader "Aaris/Mobile Vehicle Glazing"
{
    Properties
    {
        _TransmissionTint("Transmission tint", Vector) = (0.029,0.041,0.042,1)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-20" "RenderType" = "Transparent" }
        Pass
        {
            Name "Glazing"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Blend One OneMinusSrcAlpha
            Cull Back
            ZWrite Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _TransmissionTint;
            CBUFFER_END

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
                half width = 0.055h + gradient;
                half horizon = saturate(1.0h - abs(horizonY) / width);
                half sky = smoothstep(-0.18h, 0.44h, reflection.y);
                half3 reflected = lerp(half3(0.035h, 0.039h, 0.044h),
                    half3(0.34h, 0.42h, 0.49h), sky);
                reflected += half3(0.25h, 0.27h, 0.28h) * (horizon * horizon);

                // Single back-face-culled pane over the depth-tested cabin.
                // A dark smoked tint leaves the geometry visible head-on.
                float distanceSquared = dot(input.positionWS - _WorldSpaceCameraPos,
                    input.positionWS - _WorldSpaceCameraPos);
                half distanceTint = smoothstep(18.0 * 18.0, 35.0 * 35.0, distanceSquared);
                half tint = lerp(0.41h + 0.13h * edge2, 0.92h, distanceTint);
                half alpha = fresnel + (1.0h - fresnel) * tint;
                half3 premultiplied = fresnel * reflected
                    + (alpha - fresnel) * _TransmissionTint.rgb;
                // All terms above are premultiplied, including the fog contribution.
                return half4(MixFog(premultiplied / max(alpha, 0.01h), input.normalFog.w) * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
