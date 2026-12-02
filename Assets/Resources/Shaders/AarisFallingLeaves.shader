Shader "Aaris/Nature/FallingLeaves"
{
    Properties
    {
        _BaseMap ("Authored leaf atlas", 2D) = "white" {}
        _Color ("Leaf tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha cutoff", Range(0.1,0.9)) = 0.20
        [HideInInspector] _LeafSlot ("Leaf slot", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout"
               "Queue"="AlphaTest" "IgnoreProjector"="True" }
        Cull Off
        ZWrite On
        ZTest LEqual

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling forcemaxcount:32
            #pragma vertex AarisLeafVert
            #pragma fragment AarisLeafFragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #include "AarisLeafMotion.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling forcemaxcount:32
            #pragma vertex AarisLeafVert
            #pragma fragment AarisLeafDepth
            #define AARIS_LEAF_DEPTH_PASS 1
            #include "AarisLeafMotion.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
