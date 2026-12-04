// Derived from Unity URP 17.3 Lit shader/input declarations.
// Copyright (c) Unity Technologies. Unity Companion License:
// https://unity.com/legal/licenses/unity-companion-license
// Vehicle-only extension; installed URP source hashes are recorded by apply_automotive.py.
#ifndef AARIS_AUTOMOTIVE_LIGHTING_INCLUDED
#define AARIS_AUTOMOTIVE_LIGHTING_INCLUDED
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

// Analytic sky/ground and horizon terms. They add ALU only: no reflection
// probe, scene colour, depth texture, extra pass or texture fetch.
half AarisAutomotiveHorizon(half distanceToHorizon, half roughness)
{
    half width = lerp(0.035h, 0.29h, roughness);
    half band = saturate(1.0h - distanceToHorizon / width);
    return band * band;
}

half4 AarisAutomotivePBR(InputData inputData, SurfaceData surfaceData, half paintMask)
{
#if defined(_AARIS_AUTOMOTIVE_FINISH) && !defined(DEBUG_DISPLAY)
    // A single normal-variance floor calms both metallic and coat lobes as
    // their highlights approach pixel size. It preserves close-up sharpness.
    float3 dx = ddx((float3)inputData.normalWS);
    float3 dy = ddy((float3)inputData.normalWS);
    float variance = min(0.10, max(0.0, (float)_AarisSpecularAA)
        * (dot(dx, dx) + dot(dy, dy)));
    half varianceRoughness = (half)sqrt(sqrt(max(variance, 0.0)));
    half baseRoughness = max(1.0h - surfaceData.smoothness,
        max(0.18h, varianceRoughness));
    surfaceData.smoothness = lerp(surfaceData.smoothness,
        1.0h - baseRoughness, paintMask);

    half noV = saturate(dot(inputData.normalWS, inputData.viewDirectionWS));
    half grazing = 1.0h - noV;
    half grazing2 = grazing * grazing;
    // Restrained cool grazing shift gives metallic pigment a real automotive
    // colour-flop without recolouring glass, tyres, trim or lamp surfaces.
    half flop = grazing2 * grazing * _AarisPaintMetallic * paintMask;
    surfaceData.albedo *= 1.0h + flop * half3(0.13h, 0.29h, 0.50h);
    // URP occlusion affects indirect light. A small direct cavity term keeps
    // existing atlas seams and panel gaps legible in flat mobile daylight.
    half cavity = saturate((1.0h - surfaceData.occlusion) * 1.5h) * paintMask;
    surfaceData.albedo *= 1.0h - 0.08h * cavity;
#endif

    // Stock URP direct lights, shadows, GI and the original environment path.
    // _CLEARCOAT/_CLEARCOATMAP are deliberately not shader variants here:
    // the analytic neutral top layer below needs no second environment lookup.
    half4 result = UniversalFragmentPBR(inputData, surfaceData);
#if defined(_AARIS_AUTOMOTIVE_FINISH) && !defined(DEBUG_DISPLAY) && !defined(_SPECULARHIGHLIGHTS_OFF) && !defined(_ENVIRONMENTREFLECTIONS_OFF)
    half fresnel5 = grazing2 * grazing2 * grazing;
    half coatFresnel = (0.04h + 0.96h * fresnel5)
        * saturate(_ClearCoatMask) * paintMask;
    // reflect(-V,N).y expanded to avoid constructing a full reflected vector.
    half reflectedY = 2.0h * noV * inputData.normalWS.y
        - inputData.viewDirectionWS.y;
    half sky = smoothstep(-0.25h, 0.34h, reflectedY);
    half3 environment = lerp(half3(0.024h, 0.027h, 0.030h),
        half3(0.22h, 0.28h, 0.36h), sky);
    half horizonDistance = abs(reflectedY - 0.065h);
    half coatRoughness = max(1.0h - _ClearCoatSmoothness,
        max(0.14h, varianceRoughness));
    half broadHorizon = AarisAutomotiveHorizon(horizonDistance, baseRoughness);
    half clearHorizon = AarisAutomotiveHorizon(horizonDistance, coatRoughness);
    half strength = max(_AarisReflectionStrength, 0.0h) * surfaceData.occlusion;
    half3 baseF0 = lerp(0.04h.xxx, surfaceData.albedo, surfaceData.metallic);
    half gloss = surfaceData.smoothness * surfaceData.smoothness;
    half3 underCoat = result.rgb
        + (environment + 0.30h * broadHorizon) * baseF0
        * (0.30h * gloss * strength * paintMask);
    result.rgb = underCoat * (1.0h - coatFresnel)
        + (environment + 0.56h * clearHorizon)
        * (strength * coatFresnel);

    // A gentle RGB-preserving soft knee prevents blown white bands while
    // retaining the sharp highlight that makes the clear coat read as glass.
    half peak = max(result.r, max(result.g, result.b));
    result.rgb *= rcp(1.0h + max(0.0h, peak - 0.90h)
        * (0.35h * paintMask));
#endif
    return result;
}
#endif
