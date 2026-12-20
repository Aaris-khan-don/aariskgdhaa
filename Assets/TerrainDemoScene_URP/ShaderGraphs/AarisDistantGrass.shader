Shader "Aaris/Distant Grass"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry+30" }
        Cull Off
        ZWrite On
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float _AarisGrassInvRangeSq;
        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 crownOS : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        // Depth priming and forward shading must agree down to the same
        // vertex position. Anchor each clump to a fixed, painted world root.
        float4 BladePosition(Attributes input, out float3 root)
        {
            UNITY_SETUP_INSTANCE_ID(input);
            root = float3(UNITY_MATRIX_M[0].w, UNITY_MATRIX_M[1].w, UNITY_MATRIX_M[2].w);
            float3 offset = _WorldSpaceCameraPos.xyz - root;
            float d2 = dot(offset, offset);
            // Complement of the native clump envelope, including scoped views.
            float nearFade = smoothstep(0.25, 1.0, d2 * _AarisGrassInvRangeSq);
            float farFade = 1.0 - smoothstep(50.0 * 50.0, 72.0 * 72.0, d2);
            float3 blade = UNITY_MATRIX_M[0].z != 0.0 ? input.crownOS : input.positionOS;
            // A shrinking clump loses width and height together. Bring its
            // replacement in slightly faster to keep coverage even midway.
            float weight = nearFade * (2.0 - nearFade) * farFade;
            blade.y *= weight;
            blade.xz *= weight * (2.0 - weight);
            return TransformObjectToHClip(blade);
        }
        ENDHLSL

        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 tint : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                float3 root;
                o.positionCS = BladePosition(input, root);
                // Static variation in world space. No camera-facing rotation,
                // lighting texture, cutout, blending or extra shadow caster.
                half variation = frac(dot(root.xz, float2(.1749, .3571)));
                // Match the orientation codes in Fill. Material and rest
                // height stay independent of distance and camera rotation.
                bool bush = UNITY_MATRIX_M[0].z != 0.0;
                half dry = UNITY_MATRIX_M[0].x + UNITY_MATRIX_M[0].z < 0.0 ? 1.0h : 0.0h;
                half3 baseLeaf = lerp(half3(.037, .071, .015), half3(.085, .062, .025), dry);
                half3 tip = lerp(half3(.19, .255, .062), half3(.39, .30, .115), dry);
                half height = bush ? input.crownOS.y : input.positionOS.y;
                half3 leaf = lerp(baseLeaf, tip, saturate(height + .06h));
                if (bush && UNITY_MATRIX_M[0].x != 0.0)
                    leaf = lerp(half3(.027, .015, .009), half3(.19, .085, .037), height);
                Light sun = GetMainLight();
                half3 light = SampleSH(half3(0, 1, 0)) + sun.color * saturate(sun.direction.y) * .61h;
                half3 colour = leaf * (.83h + .32h * variation) * light;
                o.tint = MixFog(colour, ComputeFogFactor(o.positionCS.z));
                return o;
            }

            half4 Frag(Varyings input) : SV_Target { return half4(input.tint, 1); }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode"="DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            float4 DepthVert(Attributes input) : SV_POSITION
            {
                float3 root;
                return BladePosition(input, root);
            }
            half DepthFrag(float4 positionCS : SV_POSITION) : SV_Target { return positionCS.z; }
            ENDHLSL
        }
    }
}
