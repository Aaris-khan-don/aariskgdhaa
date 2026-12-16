Shader "Aaris/Mobile Grounded Surface"
{
    Properties
    {
        [MainTexture] _BaseMap("Existing surface grain", 2D) = "white" {}
        [MainColor] _BaseColor("Surface tint", Color) = (1,1,1,1)
        _DustWidth("Verge transition in metres", Range(0.05,1.5)) = 0.65
        _EdgeBlend("Ground pigment at edge", Range(0,1)) = 0.78
        _WheelWear("Subtle wheel wear", Range(0,0.2)) = 0.065
        _SurfaceVariation("Broad surface variation", Range(0,0.2)) = 0.06
        _Smoothness("Surface smoothness", Range(0,1)) = 0.15
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 150
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        // Rough, non-metallic roads use the sky fallback on mobile. Keep
        // the sun highlight, normal lighting and shadow attenuation without
        // a per-pixel reflection probe fetch or probe blending.
        #if defined(SHADER_API_MOBILE)
            #define _ENVIRONMENTREFLECTIONS_OFF 1
        #endif
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _DustWidth, _EdgeBlend, _WheelWear, _SurfaceVariation;
            half _Cull, _Smoothness;
        CBUFFER_END
        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
            // Authored once: normalized cross/length coordinates and widths in metres.
            // Zero width means an ordinary unannotated surface, such as the runway.
            float4 surface : TEXCOORD1;
            half4 ground : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            float2 uv : TEXCOORD2;
            float4 surface : TEXCOORD3;
            half4 ground : TEXCOORD4;
            half4 ambientAndVariation : TEXCOORD5;
            half fog : TEXCOORD6;
            half3 vertexLight : TEXCOORD7;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };
        // Broad, world-stable variation is vertex work, with no extra texture read.
        float GroundHash(float2 p)
        {
            float3 q = frac(float3(p.xyx) * 0.1031);
            q += dot(q, q.yzx + 33.33);
            return frac((q.x + q.y) * q.z);
        }
        float GroundPatch(float2 p)
        {
            float2 cell = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(GroundHash(cell), GroundHash(cell + float2(1,0)), f.x),
                lerp(GroundHash(cell + float2(0,1)), GroundHash(cell + 1.0), f.x), f.y);
        }
        Varyings GroundVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
            output.positionCS = position.positionCS;
            output.positionWS = position.positionWS;
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
            output.surface = input.surface;
            output.ground = input.ground;
            half3 sky = max(SampleSH(output.normalWS), 0.045h);
            sky *= lerp(half3(1.0h, 1.0h, 1.0h), half3(.90h, .99h, 1.13h), saturate(output.normalWS.y));
            output.ambientAndVariation = half4(sky,
                1.0h + (GroundPatch(position.positionWS.xz * 0.035) * 2.0h - 1.0h) * _SurfaceVariation);
            output.fog = ComputeFogFactor(position.positionCS.z);
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                output.vertexLight = VertexLighting(position.positionWS, output.normalWS);
            #endif
            return output;
        }
        ENDHLSL
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull] ZWrite On
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex GroundVertex
            #pragma fragment GroundFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            half4 GroundFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                half3 grain = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                half3 albedo = grain * _BaseColor.rgb * input.ambientAndVariation.a;
                half annotated = step(0.01, input.surface.z);
                float u = saturate(input.surface.x);
                float v = saturate(input.surface.y);
                float2 edges = min(float2(u, v), 1.0 - float2(u, v)) * input.surface.zw;
                float edgeMetres = min(edges.x, edges.y);
                float2 footprint = fwidth(input.surface.xy) * input.surface.zw;
                // Grain breaks the verge boundary up without a decal or alpha overdraw.
                half grainBreakup = saturate(dot(grain, half3(0.2126h,0.7152h,0.0722h)) * 1.7h);
                float edgeWidth = max(0.05, _DustWidth * (0.78 + 0.44 * grainBreakup));
                // At grazing angles a narrow dusty shoulder can disappear
                // between two pixels. Filter along its own axis, so a long
                // view down the road cannot blur both sides across a lane.
                float pixel = edges.x < edges.y ? footprint.x : footprint.y;
                float feather = max(.44 * edgeWidth, .5 * pixel);
                half dust = (1.0h - smoothstep(.56 * edgeWidth - feather,
                    .56 * edgeWidth + feather, edgeMetres)) * annotated;
                float trackMetres = min(min(abs(u - 0.18), abs(u - 0.32)),
                    min(abs(u - 0.68), abs(u - 0.82))) * input.surface.z;
                // Differentiate the continuous cross-road coordinate. The
                // folded nearest-track distance can have zero derivative when
                // adjacent pixels straddle a mark, causing distant flicker.
                float trackAa = max(0.035, footprint.x);
                half tracks = (1.0h - smoothstep(0.07, 0.17 + trackAa, trackMetres)) *
                    min(1.0, 0.17 / trackAa);
                half worn = tracks * _WheelWear * annotated * (0.65h + 0.35h * grainBreakup);
                albedo *= 1.0h - worn;
                // Carry fine aggregate into the soil blend up close. The
                // texture mip and screen footprint remove it in the distance.
                half relief = (grainBreakup - .5h) * .18h * saturate(1.0h - (half)pixel);
                albedo = lerp(albedo, input.ground.rgb * (1.0h + relief), dust * _EdgeBlend);
                half3 normal = NormalizeNormalPerPixel(input.normalWS);
                InputData lighting = (InputData)0;
                lighting.positionWS = input.positionWS;
                lighting.positionCS = input.positionCS;
                lighting.normalWS = normal;
                lighting.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                lighting.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                lighting.bakedGI = input.ambientAndVariation.rgb;
                lighting.vertexLighting = input.vertexLight;
                lighting.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                lighting.shadowMask = half4(1,1,1,1);
                SurfaceData surface = (SurfaceData)0;
                surface.albedo = albedo;
                surface.specular = half3(0.04h,0.04h,0.04h);
                // The compacted strips catch the sun a little earlier than
                // loose verge dust. Reuse the filtered colour masks so the
                // highlight fades with the mark at sub-pixel distances.
                surface.smoothness = saturate(_Smoothness * (1.0h - 0.55h * dust) + worn * .85h);
                surface.normalTS = half3(0,0,1);
                surface.occlusion = 1;
                surface.alpha = 1;
                half3 colour = UniversalFragmentPBR(lighting, surface).rgb;
                return half4(MixFog(colour, input.fog), 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_Cull] ZWrite On ZTest LEqual ColorMask 0
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex GroundShadowVertex
            #pragma fragment GroundShadowFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            float4 GroundShadowVertex(Attributes input) : SV_POSITION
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
                return ApplyShadowClamping(clip);
            }
            half4 GroundShadowFragment() : SV_Target { return 0; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull [_Cull] ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex GroundDepthVertex
            #pragma fragment GroundDepthFragment
            #pragma multi_compile_instancing
            float4 GroundDepthVertex(Attributes input) : SV_POSITION
            { UNITY_SETUP_INSTANCE_ID(input); return TransformObjectToHClip(input.positionOS.xyz); }
            half4 GroundDepthFragment(float4 positionCS : SV_POSITION) : SV_Target { return positionCS.z; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull [_Cull] ZWrite On
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex GroundNormalsVertex
            #pragma fragment GroundNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            struct NormalVaryings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            NormalVaryings GroundNormalsVertex(Attributes input)
            {
                NormalVaryings output = (NormalVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }
            half4 GroundNormalsFragment(NormalVaryings input) : SV_Target
            {
                half3 normal = NormalizeNormalPerPixel(input.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(normal);
                    return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0);
                #else
                    return half4(normal, 0);
                #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
