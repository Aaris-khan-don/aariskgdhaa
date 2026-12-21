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
        float4 _AarisGrassFarFade; // start squared, reciprocal squared-distance span
        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 crownOS : TEXCOORD0;
            float3 stemAndRank : TEXCOORD1;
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
            float t = saturate((d2 - _AarisGrassFarFade.x) * _AarisGrassFarFade.y);
            float farFade = 1.0 - t * t * (3.0 - 2.0 * t);
            float3 blade = UNITY_MATRIX_M[0].z != 0.0 ? input.crownOS : input.positionOS;
            // Bare twigs have a narrow foot and splayed tips. Retain
            // height without drawing a closed crown across the dry stems.
            if (UNITY_MATRIX_M[0].z < 0.0)
            {
                // Offset the two sides of each stem inward. Use the
                // original radial spread for the tips and flowing gaps.
                blade.xz = input.positionOS.xz * .48 +
                    blade.xz * (input.positionOS.y > 0.0 ? .22 : -.31);
                blade.y = input.positionOS.y;
            }
            // Retire individual triangles in a repeatable order over the
            // handoff. The three vertices share a rank and a vertical line.
            // At zero width even an oblique view sees no surface. Never
            // animate blade height, use screen-space noise or alpha discard.
            float weight = nearFade * (2.0 - nearFade) * farFade;
            float seed = frac(dot(root.xz, float2(.1749, .3571)));
            float rank = frac(input.stemAndRank.z + seed);
            float width = saturate(weight * 4.0 - rank * 3.0);
            float2 stem = input.stemAndRank.xy;
            if (UNITY_MATRIX_M[0].z != 0.0) stem *= 0.48;
            blade.xz = lerp(stem, blade.xz, width);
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
                // Use the original plant family throughout the handoff.
                // Lighting and fog still come from the current scene.
                half dry = UNITY_MATRIX_M[0].x + UNITY_MATRIX_M[0].z < 0.0 ? 1.0h : 0.0h;
                half3 baseLeaf = lerp(half3(.045, .083, .033), half3(.079, .059, .032), dry);
                half3 tip = lerp(half3(.214, .289, .120), half3(.368, .29, .139), dry);
                half height = bush ? input.crownOS.y : input.positionOS.y;
                half3 leaf = lerp(baseLeaf, tip, saturate(height + .06h));
                if (bush)
                {
                    leaf = lerp(half3(.030, .038, .021), half3(.142, .176, .081), height);
                    if (UNITY_MATRIX_M[0].z < 0.0)
                        leaf = lerp(half3(.026, .021, .021), half3(.105, .082, .073), height);
                    else if (UNITY_MATRIX_M[0].x > 0.0)
                        leaf = lerp(half3(.023, .016, .012), half3(.154, .083, .052), height);
                    else if (UNITY_MATRIX_M[0].x < 0.0)
                        leaf = lerp(half3(.023, .023, .017), half3(.096, .096, .062), height);
                }
                Light sun = GetMainLight();
                // The sides of a round crown still receive a low sun.
                // Keep the direct term zero when the sun is below the horizon.
                half up = saturate(sun.direction.y);
                half grazing = 1.0h - up;
                half direct = bush ? .46h * (1.0h - grazing * grazing * grazing) : .61h * up;
                half3 light = SampleSH(half3(0, 1, 0)) + sun.color * direct;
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
