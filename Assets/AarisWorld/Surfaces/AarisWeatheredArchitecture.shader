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
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 200
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _BumpScale;
            half _Smoothness;
            half _SpecularStrength;
            half _AmbientFloor;
            half _AlbedoSaturation;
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
            output.color = input.color;
            output.fog = ComputeFogFactor(p.positionCS.z);
            output.ambient = max(SampleSH(n.normalWS) * saturate(input.color.a), _AmbientFloor.xxx);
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
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            half4 ArchitectureFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                half3 n = ArchitectureNormal(input);
                half3 surface = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                // Painted plaster keeps the scanned wear/roughness while its
                // shared vertex pigment, rather than the scan's beige cast,
                // determines the facade colour. No extra texture lookup.
                half luminance = dot(surface, half3(0.2126h, 0.7152h, 0.0722h));
                half3 albedo = lerp(luminance.xxx, surface, _AlbedoSaturation) * _BaseColor.rgb * input.color.rgb;
                Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS), input.positionWS, half4(1,1,1,1));
                // Baked structural visibility confines direct-light leakage at
                // enclosed wall/ceiling joints when mobile shadow filtering spans
                // outside the shell. Exposed surfaces keep the realtime sunlight.
                // This is authored contact occlusion, not a directional-light bake.
                // Upward floors, stair treads and pitched roofs retain realtime sunlight.
                // Use the geometric normal so surface grain cannot move this guard.
                half upFacing = smoothstep(0.5h, 0.75h, normalize(input.normalWS).y);
                half contactVisibility = lerp(smoothstep(0.65h, 0.92h, saturate(input.color.a)), 1.0h, upFacing);
                half direct = saturate(dot(n, sun.direction)) * sun.distanceAttenuation * sun.shadowAttenuation * contactVisibility;
                half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 h = SafeNormalize(sun.direction + view);
                half shine = pow(saturate(dot(n, h)), lerp(12.0h, 64.0h, _Smoothness)) * _SpecularStrength * direct;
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
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            float4 ShadowVertex(Attributes input) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(input);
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
                return clip;
            }
            half4 ShadowFragment() : SV_Target { return 0; }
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
            #pragma multi_compile_instancing
            half4 DepthFragment(Varyings input) : SV_Target { return input.positionCS.z; }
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
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 NormalsFragment(Varyings input) : SV_Target
            {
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
