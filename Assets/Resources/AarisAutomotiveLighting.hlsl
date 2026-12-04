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

half4 AarisAutomotivePBR(InputData inputData, SurfaceData surfaceData, half paintMask, half lensMask)
{
#if defined(_AARIS_AUTOMOTIVE_FINISH) && !defined(DEBUG_DISPLAY)
    // Surface setup raises only the verified mode2 unpainted metal swatches
    // above this range. Reuse that response without another mask sample or
    // interpolator. Dedicated paint and optical/cabin coverage are excluded.
    half bareMetal = 0.0h;
#if defined(_METALLICSPECGLOSSMAP) && !defined(_SPECULAR_SETUP)
    if (_AarisPaintMaskMode >= 1.5h && _AarisPaintMaskMode < 2.5h)
        bareMetal = smoothstep(0.55h, 0.85h, surfaceData.metallic)
            * saturate(1.0h - paintMask - lensMask);
#endif
    // A single normal-variance floor calms both metallic and coat lobes as
    // their highlights approach pixel size. It preserves close-up sharpness.
    float3 dx = ddx((float3)inputData.normalWS);
    float3 dy = ddy((float3)inputData.normalWS);
    float variance = min(0.10, max(0.0, (float)_AarisSpecularAA)
        * (dot(dx, dx) + dot(dy, dy)));
    half varianceRoughness = (half)sqrt(sqrt(max(variance, 0.0)));
    half baseRoughness = max(1.0h - surfaceData.smoothness,
        max(lerp(0.18h, 0.10h, lensMask), varianceRoughness));
    surfaceData.smoothness = lerp(surfaceData.smoothness,
        1.0h - baseRoughness, saturate(paintMask + lensMask + bareMetal));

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
        * saturate(_ClearCoatMask * paintMask + 0.95h * lensMask);
    // A fixed world-space studio gradient is cheaper than a probe and keeps the
    // reflection stable as the car moves. A slight lateral slope prevents the
    // horizon from closing into a circular white contour across broad bonnets.
    half3 reflected = reflect(-inputData.viewDirectionWS, inputData.normalWS);
    half sky = smoothstep(-0.25h, 0.36h, reflected.y);
    half sideSweep = smoothstep(-0.72h, 0.62h, reflected.x);
    half3 environment = lerp(half3(0.026h, 0.024h, 0.022h),
        half3(0.19h, 0.26h, 0.35h), sky);
    environment *= lerp(0.88h, 1.06h, sideSweep);
    half horizonHeight = 0.045h + 0.065h * reflected.x;
    half horizonDistance = abs(reflected.y - horizonHeight);
    half coatRoughness = max(1.0h - lerp(_ClearCoatSmoothness, 0.92h, lensMask),
        max(lerp(0.14h, 0.08h, lensMask), varianceRoughness));
    half broadHorizon = AarisAutomotiveHorizon(horizonDistance, baseRoughness);
    half clearHorizon = AarisAutomotiveHorizon(horizonDistance, coatRoughness);
    half3 horizonTint = lerp(half3(0.34h, 0.38h, 0.43h),
        half3(0.46h, 0.52h, 0.58h), sideSweep);
    half strength = max(_AarisReflectionStrength, 0.0h) * surfaceData.occlusion;
    half3 baseF0 = lerp(0.04h.xxx, surfaceData.albedo, surfaceData.metallic);
    half gloss = surfaceData.smoothness * surfaceData.smoothness;
    half3 underCoat = result.rgb
        + (environment + broadHorizon * horizonTint) * baseF0
        * (0.23h * gloss * strength * paintMask);
    // Bare metal needs a directional environment even in probe-free scenes.
    // This conservative radiance floor does not add a second environment on
    // top of an already brighter URP reflection or direct highlight.
    half3 metalEnvironment = (environment + broadHorizon * horizonTint)
        * baseF0 * (0.60h * gloss * strength);
    underCoat = lerp(underCoat, max(underCoat, metalEnvironment), bareMetal);
    // Lens-only contrast: dark optical field, sharp neutral reflection. The
    // existing normal-variance floor still filters tiny curved projectors.
    half3 coatEnvironment = lerp(environment + clearHorizon * horizonTint,
        environment * 0.70h + clearHorizon * horizonTint * 1.60h, lensMask);
    result.rgb = underCoat * (1.0h - coatFresnel)
        + coatEnvironment * (0.82h * strength * coatFresnel);

    // A gentle RGB-preserving soft knee prevents blown white bands while
    // retaining the sharp highlight that makes the clear coat read as glass.
    half peak = max(result.r, max(result.g, result.b));
    result.rgb *= rcp(1.0h + max(0.0h, peak - 0.90h)
        * (0.35h * paintMask));
#endif
    return result;
}
#endif
