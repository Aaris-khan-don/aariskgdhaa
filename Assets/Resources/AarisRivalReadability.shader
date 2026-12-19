Shader "Aaris/Rival Distant Readability"
{
    Properties
    {
        _BaseColor("Authored olive", Color) = (0.35,0.41,0.33,1)
        [PerRendererData] _OutfitTint("Fabric tint", Vector) = (1,1,1,1)
        _RimStrength("Silhouette contrast", Range(0,0.2)) = 0.10
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half _RimStrength;
        CBUFFER_END
        UNITY_INSTANCING_BUFFER_START(RivalPerInstance)
            UNITY_DEFINE_INSTANCED_PROP(float4, _OutfitTint)
        UNITY_INSTANCING_BUFFER_END(RivalPerInstance)

        // All passes must use identical positions for URP depth priming's
        // equality test. Keep the silhouette identical in all three passes.
        float4 RivalPositionCS(float3 positionOS)
        {
            return TransformWorldToHClip(TransformObjectToWorld(positionOS));
        }
        ENDHLSL
        Pass
        {
            Name "RivalForward"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 tint : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; half3 light : TEXCOORD0; half fog : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                half3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                half3 view = GetWorldSpaceNormalizeViewDir(positionWS);
                Light sun = GetMainLight();
                half diffuse = saturate(dot(normalWS, sun.direction));
                half rim = 1.0h - saturate(dot(normalWS, view));
                rim *= rim;
                // Lighting is evaluated once per vertex on the shared humanoid
                // with a baked clothing palette, no textures, shadow sampling or extra colour pass.
                // Blue vertex pigment identifies fabric. Preserve skin and
                // dark straps while separating shoulders against the ground.
                half fabric = saturate((input.tint.b - input.tint.r) * 2.65h);
                half3 palette = UNITY_ACCESS_INSTANCED_PROP(RivalPerInstance, _OutfitTint).rgb;
                half3 pigment = input.tint.rgb * lerp(half3(1,1,1), palette, fabric);
                half3 sky = half3(.11h, .15h, .20h) * rim * saturate(.65h + normalWS.y);
                // Warm ground bounce against cool skylight keeps the distant
                // rig shaded consistently with the near character and terrain.
                half3 bounce = lerp(half3(1.08h,.96h,.86h), half3(.94h,1.03h,1.13h),
                    saturate(normalWS.y * .5h + .5h));
                half3 indirect = max(SampleSH(normalWS), half3(.22h,.22h,.22h)) * bounce;
                // Vertex occlusion only attenuates fill light. Retain direct
                // sun and the existing silhouette at grazing angles.
                output.positionCS = RivalPositionCS(input.positionOS.xyz);
                // On a sub-pixel shoulder, averaging olive with the grass
                // erased the torso. Keep a sand-coloured shoulder and helmet
                // above a charcoal vest. Use sole-relative height, so zoom
                // doesn't recolour the same rival. White-base flight gear
                // bypasses the gradient. Lighting, depth and fog still apply.
                half rangeFade = (half)saturate((output.positionCS.w - 72.0) / 108.0);
                half contrast = rangeFade * saturate((1.0h - _BaseColor.r) * 1.6h);
                half y = (half)input.positionOS.y;
                half shoulder = saturate((y - 1.32h) * 9.0h);
                half3 canvas = half3(.84h, .67h, .425h) * lerp(half3(1,1,1), palette, .35h * fabric);
                half3 fatigues = pigment * half3(.021h, .028h, .038h);
                half3 paint = lerp(_BaseColor.rgb * pigment, lerp(fatigues, canvas, shoulder), contrast);
                output.light = paint * (indirect * input.tint.a + sky +
                    sun.color * sun.distanceAttenuation * (diffuse * .58h + rim * _RimStrength));
                output.fog = ComputeFogFactor(output.positionCS.z);
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return half4(MixFog(input.light, input.fog), _BaseColor.a);
            }
            ENDHLSL
        }
        // The previous stock URP Unlit material also supplied these prepasses.
        // URP only requests them when its existing depth/SSAO settings need
        // them. Omitting depth makes opaque actors invisible under priming.
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma target 3.0
            #pragma multi_compile_instancing
            struct DepthAttributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct DepthVaryings { float4 positionCS : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };
            DepthVaryings DepthVert(DepthAttributes input)
            {
                DepthVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = RivalPositionCS(input.positionOS.xyz);
                return output;
            }
            half4 DepthFrag(DepthVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return 0;
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormalsOnly"
            Tags { "LightMode"="DepthNormalsOnly" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex NormalsVert
            #pragma fragment NormalsFrag
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
            struct NormalsAttributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct NormalsVaryings { float4 positionCS : SV_POSITION; half3 normalWS : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            NormalsVaryings NormalsVert(NormalsAttributes input)
            {
                NormalsVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = RivalPositionCS(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }
            half4 NormalsFrag(NormalsVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 normalWS = normalize(input.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(normalWS);
                    return half4(PackFloat2To888(saturate(oct * .5 + .5)), 0);
                #else
                    return half4(normalWS, 0);
                #endif
            }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Unlit"
}
