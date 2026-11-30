Shader "Aaris/Hero Opaque Hair"
{
    Properties
    {
        [MainTexture] _BaseMap("Base", 2D) = "white" {}
        [MainColor] _BaseColor("Hair colour", Color) = (.047,.029,.018,1)
        _Smoothness("Smoothness", Range(0,1)) = .22
        _Metallic("Metallic", Range(0,1)) = 0
        _Cutoff("Cutoff", Range(0,1)) = .5
        _Cull("Cull", Float) = 2
        _Surface("Surface", Float) = 0
        _AlphaClip("Alpha Clip", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "UniversalMaterialType"="Lit" }
        LOD 200
        Pass
        {
            Name "HairForward"
            Tags { "LightMode"="UniversalForwardOnly" }
            ZWrite On
            Cull Back
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex HairVertex
            #pragma fragment HairFragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Smoothness;
                half _Metallic;
                half _Cutoff;
                half _Cull;
                half _Surface;
                half _AlphaClip;
            CBUFFER_END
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
                half3 tangentWS : TEXCOORD2;
                float2 uv : TEXCOORD3;
                half4 colorFog : TEXCOORD4;
#if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 screenShadowCoord : TEXCOORD5;
#endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varyings HairVertex(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);
                o.positionCS=p.positionCS;
                o.positionWS=p.positionWS;
                o.normalWS=TransformObjectToWorldNormal(v.normalOS);
                o.tangentWS=TransformObjectToWorldDir(v.tangentOS.xyz);
                o.uv=v.uv;
                o.colorFog=half4(v.color.rgb,ComputeFogFactor(p.positionCS.z));
#if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                o.screenShadowCoord=ComputeScreenPos(p.positionCS);
#endif
                return o;
            }
            half4 HairFragment(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 n=NormalizeNormalPerPixel(i.normalWS);
                half3 t=SafeNormalize(i.tangentWS-n*dot(i.tangentWS,n));
                float frequency=i.uv.x*4.3+i.uv.y*.7;
                half resolved=1.0h-smoothstep(.25,.75,fwidth(frequency));
                half fibreWave=sin(frequency*6.2831853);
                half fibreSlope=cos(frequency*6.2831853);
                // Small strand-normal relief breaks the smooth waxy bands.
                // Filter it with screen derivatives before it can sparkle.
                half3 across=SafeNormalize(cross(t,n));
                n=SafeNormalize(n+across*(fibreSlope*.11h*resolved));
                half3 view=GetWorldSpaceNormalizeViewDir(i.positionWS);
#if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light sun=GetMainLight(i.screenShadowCoord);
#else
                Light sun=GetMainLight(TransformWorldToShadowCoord(i.positionWS));
#endif
                half nl=saturate(dot(n,sun.direction));
                half3 h=SafeNormalize(view+sun.direction);
                half strands=1.0h+fibreWave*.06h*resolved;
                half3 albedo=_BaseColor.rgb*i.colorFog.rgb*strands;
                half3 colour=albedo*(max(SampleSH(n),.035h)+sun.color*nl*sun.shadowAttenuation);
                // A bounded strand lobe follows the authored lock tangent. The
                // strand frequency fades at distance; opaque depth writes avoid
                // alpha-card sorting, overdraw and sparkling thin highlights.
                half th=dot(t,h);
                half strandLobe=saturate(1.0h-th*th);
                strandLobe*=strandLobe;
                strandLobe*=strandLobe;
                strandLobe*=strandLobe;
                strandLobe*=strandLobe;
                half nh=saturate(dot(n,h));
                half broad=nh*nh; broad*=broad; broad*=broad;
                half light=nl*sun.shadowAttenuation;
                colour+=sun.color*(strandLobe*broad*.014h+broad*broad*.003h)*light;
                return half4(MixFog(colour,i.colorFog.a),1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/SHADOWCASTER"
        UsePass "Universal Render Pipeline/Lit/DEPTHONLY"
        UsePass "Universal Render Pipeline/Lit/DEPTHNORMALS"
    }
    FallBack Off
}
