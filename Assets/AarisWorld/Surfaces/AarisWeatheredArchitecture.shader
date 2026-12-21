Shader "Aaris/Mobile Weathered Architecture"
{
    Properties
    {
        [MainTexture] _BaseMap("Scanned surface", 2D) = "white" {}
        [MainColor] _BaseColor("Surface tint", Color) = (1,1,1,1)
        [Normal] _BumpMap("Surface normal", 2D) = "bump" {}
        _BumpScale("Normal strength", Range(0,1.5)) = 0.65
        _Smoothness("Broad highlight", Range(0,1)) = 0.12
        _SpecularStrength("Highlight strength", Range(0,0.15)) = 0.025
        _AmbientFloor("Minimum diffuse fill", Range(0,0.3)) = 0.09
        _AlbedoSaturation("Scanned pigment saturation", Range(0,1)) = 1
        _BaseWeathering("Audited wall base weathering", Range(0,.3)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 200
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #if defined(LOD_FADE_CROSSFADE)
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
        #endif
        // Match URP Lit's complementary coverage in every pass. The two
        // meshes keep their opaque lighting and authored material colors.
        void ArchitectureFade(float4 positionCS)
        {
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(positionCS);
            #endif
        }
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _BumpScale;
            half _Smoothness;
            half _SpecularStrength;
            half _AmbientFloor;
            half _AlbedoSaturation;
            half _BaseWeathering;
        CBUFFER_END
        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 tangentOS : TANGENT;
            float2 uv : TEXCOORD0;
            half4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            half4 tangentWS : TEXCOORD2;
            float2 uv : TEXCOORD3;
            half4 color : TEXCOORD4;
            half fog : TEXCOORD5;
            half3 ambient : TEXCOORD6;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };
        Varyings ArchitectureVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            VertexPositionInputs p = GetVertexPositionInputs(input.positionOS.xyz);
            VertexNormalInputs n = GetVertexNormalInputs(input.normalOS, input.tangentOS);
            output.positionCS = p.positionCS;
            output.positionWS = p.positionWS;
            output.normalWS = n.normalWS;
            output.tangentWS = half4(n.tangentWS, input.tangentOS.w * GetOddNegativeScale());
            output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
            half skyVisibility = saturate(input.color.a);
            // Keep a diffuse floor in deep rooms and let the existing baked
            // visibility raise it smoothly toward the scene's open-air fill.
            // Split cool skylight from warm ground bounce in the existing
            // vertex lighting. The authored room visibility still controls
            // how much of this reaches each wall, step and roof.
            half skyWeight = saturate(0.68h + 0.52h * n.normalWS.y);
            half3 fill = lerp(half3(1.09h, .96h, .84h), half3(.86h, .99h, 1.19h), skyWeight);
            half3 sky = max(SampleSH(n.normalWS) * fill, _AmbientFloor.xxx);
            half ambientVisibility = skyVisibility * (0.82h + 0.18h * skyVisibility);
            // Baked sky visibility also suppresses filtered sun leaks on
            // interior floors and steps. Upward surfaces keep a wider range
            // for real daylight reaching through an opening.
            half upFacing = saturate((n.normalWS.y - 0.5h) * 4.0h);
            half wallVisibility = smoothstep(0.58h, 0.87h, skyVisibility);
            half floorVisibility = smoothstep(0.32h, 0.76h, skyVisibility);

            // Broad reflected light lifts room walls and the tops of steps.
            // Downward faces retain shadow so the stairs read as separate planes.
            half shelter = saturate((1.0h - skyVisibility) * 3.25h);
            half bounceResponse = 1.58h + 0.93h * saturate(n.normalWS.y + 0.88h) + 2.24h * upFacing;
            half reflected = _AmbientFloor * bounceResponse * shelter * (0.83h + 0.18h * skyVisibility);
            output.ambient = max(lerp(_AmbientFloor.xxx, sky, ambientVisibility),
                reflected * half3(1.08h, 1.0h, 0.89h));
            output.color = half4(input.color.rgb, lerp(wallVisibility, floorVisibility, upFacing));
            output.fog = ComputeFogFactor(p.positionCS.z);
            return output;
        }
        half3 ArchitectureNormal(Varyings input)
        {
            half3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv), _BumpScale);
            half3 n = normalize(input.normalWS);
            half3 t = normalize(input.tangentWS.xyz);
            half3 b = cross(n, t) * input.tangentWS.w;
            return normalize(TransformTangentToWorld(normalTS, half3x3(t, b, n)));
        }
        ENDHLSL
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ArchitectureVertex
            #pragma fragment ArchitectureFragment
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            half4 ArchitectureFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ArchitectureFade(input.positionCS);
                half3 n = ArchitectureNormal(input);
                half3 surface = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                // Painted plaster keeps the scanned wear/roughness while its
                // shared vertex pigment, rather than the scan's beige cast,
                // determines the facade colour. No extra texture lookup.
                half luminance = dot(surface, half3(0.2126h, 0.7152h, 0.0722h));
                half3 albedo = lerp(luminance.xxx, surface, _AlbedoSaturation) * _BaseColor.rgb * input.color.rgb;
                // Only the audited shared Wall material opts in. Its raw UV0.y
                // is physical height above the authored house floor, including
                // in HLOD copies. Never infer this height from a combined mesh pivot.
                UNITY_BRANCH if (_BaseWeathering > 0.0h)
                {
                    float floorHeight = (input.uv.y - _BaseMap_ST.w) / max(_BaseMap_ST.y, 0.0001);
                    half verticalWall = saturate(1.0h - 4.0h * abs(input.normalWS.y));
                    half irregularHeight = (half)floorHeight + 0.18h * (luminance - 0.5h);
                    half dampBand = 1.0h - smoothstep(0.12h, 0.72h, irregularHeight);
                    // Existing visibility only attenuates sheltered wall pigment;
                    // it remains unchanged and is not an exterior/interior label.
                    half weather = _BaseWeathering * verticalWall * dampBand * input.color.a;
                    albedo *= 1.0h - weather * half3(0.72h, 0.87h, 1.0h);
                }
                Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS), input.positionWS, half4(1,1,1,1));
                half direct = saturate(dot(n, sun.direction)) * sun.distanceAttenuation *
                    sun.shadowAttenuation * input.color.a;
                half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 h = SafeNormalize(sun.direction + view);
                // Filter narrow highlights where the mapped normal changes
                // rapidly across a pixel. Keep the integrated highlight energy
                // close to the original on distant, oblique plaster and roofs.
                half3 dx = ddx(n), dy = ddy(n);
                half power = lerp(12.0h, 64.0h, _Smoothness);
                half filtered = rcp(1.0h + min(2.0h, .12h * power * (dot(dx, dx) + dot(dy, dy))));
                half shine = pow(saturate(dot(n, h)), power * filtered) * filtered * _SpecularStrength * direct;
                half3 color = albedo * (input.ambient + sun.color * direct) + shine * sun.color;
                return half4(MixFog(color, input.fog), 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Back ZWrite On ZTest LEqual ColorMask 0
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ShadowVertex
            #pragma fragment ShadowFragment
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            struct ShadowVaryings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            ShadowVaryings ShadowVertex(Attributes input)
            {
                ShadowVaryings output = (ShadowVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                float3 p = TransformObjectToWorld(input.positionOS.xyz);
                float3 n = TransformObjectToWorldNormal(input.normalOS);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 direction = normalize(_LightPosition - p);
                #else
                    float3 direction = _LightDirection;
                #endif
                float4 clip = TransformWorldToHClip(ApplyShadowBias(p, n, direction));
                #if UNITY_REVERSED_Z
                    clip.z = min(clip.z, UNITY_NEAR_CLIP_VALUE * clip.w);
                #else
                    clip.z = max(clip.z, UNITY_NEAR_CLIP_VALUE * clip.w);
                #endif
                output.positionCS = clip;
                return output;
            }
            half4 ShadowFragment(ShadowVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ArchitectureFade(input.positionCS);
                return 0;
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ArchitectureVertex
            #pragma fragment DepthFragment
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            half4 DepthFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ArchitectureFade(input.positionCS);
                return input.positionCS.z;
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ArchitectureVertex
            #pragma fragment NormalsFragment
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 NormalsFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ArchitectureFade(input.positionCS);
                half3 n = ArchitectureNormal(input);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(n);
                    return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0);
                #else
                    return half4(n, 0);
                #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
