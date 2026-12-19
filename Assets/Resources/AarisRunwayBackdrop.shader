Shader "Aaris/Lobby/Runway"
{
    Properties
    {
        _MainTex ("Hangar", 2D) = "white" {}
        _Foot ("Foot position, aspect and scale", Vector) = (.5,.12,2,1)
        _Boots ("Projected left and right boot centres", Vector) = (-1,-1,-1,-1)
    }
    SubShader
    {
        // Draw behind the opaque character after the primed depth pass.
        // An opaque forward-only backdrop fails the renderer's Equal test.
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-100" "RenderType"="Transparent" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            ZTest LEqual
            Cull Off
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 2.0
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _Foot;
                float4 _Boots;
            CBUFFER_END

            struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float2 frame : TEXCOORD1; float4 soles : TEXCOORD2; };
            Varyings Vert(float3 position : POSITION, float2 uv : TEXCOORD0)
            {
                Varyings o;
                o.position = TransformObjectToHClip(position);
                o.uv = TRANSFORM_TEX(uv, _MainTex);
                o.frame = uv;
                float2 radius = float2(12 * _Foot.z, 44) * _Foot.w;
                o.soles = (uv.xyxy - _Boots) * radius.xyxy;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half3 sky = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).rgb;
                // Ground the actor without another render target or shadow map.
                float2 p = (i.frame - _Foot.xy) * float2(_Foot.z, 1) * _Foot.w;
                float2 cast = (p - float2(.06, -.02)) * float2(2.7, 15);
                half shadow = saturate(1 - min(dot(i.soles.xy, i.soles.xy), dot(i.soles.zw, i.soles.zw)));
                half penumbra = saturate(1 - dot(cast, cast));
                float2 edge = i.frame * 2 - 1;
                half shade = 1 - .32h * saturate(dot(edge, edge) * .64h)
                    - .42h * saturate(1 - 4 * i.frame.y);
                sky *= shade * (1 - .93h * shadow) * (1 - .72h * penumbra * penumbra);
                return half4(sky, 1);
            }
            ENDHLSL
        }
    }
}
