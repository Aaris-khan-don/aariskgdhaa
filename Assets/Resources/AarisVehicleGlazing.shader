Shader "Aaris/Mobile Vehicle Glazing"
{
    Properties
    {
        _TransmissionTint("Transmission tint", Vector) = (0.009,0.014,0.017,1)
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
                half width = 0.025h + gradient;
                half horizon = saturate(1.0h - abs(horizonY) / width);
                // A bright horizon grades into blue overhead. Near-normal views
                // still transmit the cabin through the existing Fresnel term.
                half sky = smoothstep(-0.12h, 0.18h, horizonY);
                half3 daylight = lerp(half3(0.45h, 0.53h, 0.59h),
                    half3(0.13h, 0.25h, 0.39h), saturate(reflection.y));
                // Windscreens typically reflect overhead sky while side panes
                // pick up the horizon. An elongated patch of bright sky gives
                // curved overhead-facing glass a directional reflection too.
                // Squared chord distance stays continuous across azimuth zero.
                half2 skyDelta = reflection.xz - half2(-0.24h, 0.37h);
                half across = skyDelta.x + 0.45h * skyDelta.y;
                half along = skyDelta.y - 0.45h * skyDelta.x;
                half brightSky = saturate(1.0h - 4.2h * across * across
                    - 0.72h * along * along);
                daylight += half3(1.02h, 1.09h, 1.16h)
                    * (brightSky * brightSky * saturate(reflection.y));
                half3 reflected = lerp(half3(0.012h, 0.016h, 0.021h), daylight, sky);
                reflected += half3(0.60h, 0.68h, 0.75h) * (horizon * horizon);

                // Single back-face-culled pane over the depth-tested cabin.
                // A dark smoked tint leaves the geometry visible head-on.
                float distanceSquared = dot(input.positionWS - _WorldSpaceCameraPos,
                    input.positionWS - _WorldSpaceCameraPos);
                half distanceTint = smoothstep(18.0 * 18.0, 35.0 * 35.0, distanceSquared);
                half tint = lerp(0.62h + 0.08h * edge2, 0.92h, distanceTint);
                half alpha = fresnel + (1.0h - fresnel) * tint;
                half3 premultiplied = fresnel * reflected
                    + (alpha - fresnel) * (_TransmissionTint.rgb * 0.45h);
                // All terms above are premultiplied, including the fog contribution.
                return half4(MixFog(premultiplied / max(alpha, 0.01h), input.normalFog.w) * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
