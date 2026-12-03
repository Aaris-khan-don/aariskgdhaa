// Derived from Unity URP 17.3 Lit shader/input declarations.
// Copyright (c) Unity Technologies. Unity Companion License:
// https://unity.com/legal/licenses/unity-companion-license
// Vehicle-only extension; installed URP source hashes are recorded by apply_automotive.py.
#ifndef AARIS_AUTOMOTIVE_LIGHTING_INCLUDED
#define AARIS_AUTOMOTIVE_LIGHTING_INCLUDED
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

// A bounded sky/ground approximation. It does not reflect nearby objects,
// introduce probes, or sample an additional texture.
half3 AarisAutomotiveEnvironment(float reflectedY, float roughness)
{
    half sky = smoothstep(-0.22, 0.28, reflectedY);
    half3 environment = lerp(half3(0.025h, 0.028h, 0.032h),
                             half3(0.18h, 0.23h, 0.29h), sky);
    float width = lerp(0.045, 0.28, saturate(roughness));
    half horizon = saturate(1.0 - abs(reflectedY - 0.07) / width);
    horizon *= horizon;
    return environment + half3(0.42h, 0.43h, 0.44h) * horizon;
}

half4 AarisAutomotivePBR(InputData inputData, SurfaceData surfaceData, half paintMask)
{
    float coatRoughness = max(1.0 - (float)_ClearCoatSmoothness, 0.14);
#if defined(_AARIS_AUTOMOTIVE_FINISH) && !defined(DEBUG_DISPLAY)
    // Filter GGX alpha squared using derivatives of the resolved shading normal.
    // Evaluate derivatives before any varying coverage branch. Filtering is
    // applied to paint only; it adds ALU, not a normal/depth texture sample.
    float3 normalDx = ddx((float3)inputData.normalWS);
    float3 normalDy = ddy((float3)inputData.normalWS);
    float variance = min(0.10, max(0.0, (float)_AarisSpecularAA)
        * (dot(normalDx, normalDx) + dot(normalDy, normalDy)));
    float roughness = max(1.0 - (float)surfaceData.smoothness, 0.18);
    float alpha = roughness * roughness;
    float filteredRoughness = sqrt(sqrt(saturate(alpha * alpha + variance)));
    surfaceData.smoothness = lerp(surfaceData.smoothness,
        (half)(1.0 - filteredRoughness), paintMask);
    float coatAlpha = coatRoughness * coatRoughness;
    coatRoughness = sqrt(sqrt(saturate(coatAlpha * coatAlpha + variance)));
#endif

    // Stock URP direct lights, shadows, GI and the original environment path.
    // _CLEARCOAT/_CLEARCOATMAP are deliberately not shader variants here:
    // the analytic neutral top layer below needs no second environment lookup.
    half4 result = UniversalFragmentPBR(inputData, surfaceData);
#if defined(_AARIS_AUTOMOTIVE_FINISH) && !defined(DEBUG_DISPLAY) && !defined(_SPECULARHIGHLIGHTS_OFF) && !defined(_ENVIRONMENTREFLECTIONS_OFF)
    half noV = saturate(dot(inputData.normalWS, inputData.viewDirectionWS));
    half grazing = 1.0h - noV;
    half grazing2 = grazing * grazing;
    half fresnel5 = grazing2 * grazing2 * grazing;
    half coatFresnel = (0.04h + 0.96h * fresnel5)
        * saturate(_ClearCoatMask) * paintMask;
    half3 reflected = reflect(-inputData.viewDirectionWS, inputData.normalWS);
    half strength = max(_AarisReflectionStrength, 0.0h) * surfaceData.occlusion;
    half3 baseF0 = lerp(0.04h.xxx, surfaceData.albedo, surfaceData.metallic);
    half gloss = surfaceData.smoothness * surfaceData.smoothness;
    half3 baseEnvironment = AarisAutomotiveEnvironment(reflected.y,
        1.0h - surfaceData.smoothness);
    half3 coatEnvironment = AarisAutomotiveEnvironment(reflected.y, coatRoughness);
    half3 underCoat = result.rgb + baseEnvironment * baseF0
        * (0.35h * gloss * strength * paintMask);
    // Neutral Fresnel reflection attenuates the layer beneath it; there is
    // no diffuse rim glow or camera-dependent recolouring of the pigment.
    result.rgb = underCoat * (1.0h - coatFresnel)
        + coatEnvironment * (strength * coatFresnel);
#endif
    return result;
}
#endif
