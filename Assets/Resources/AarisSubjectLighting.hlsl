#ifndef AARIS_SUBJECT_LIGHTING_INCLUDED
#define AARIS_SUBJECT_LIGHTING_INCLUDED
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
// One bounded contribution BEFORE fog. Existing BRDF, normals, shadows and
// GI stay intact. No additional texture sample, light, probe or color pass.
half4 AarisSubjectPBR(InputData inputData, SurfaceData surfaceData)
{
    half4 result = UniversalFragmentPBR(inputData, surfaceData);
#if !defined(_SURFACE_TYPE_TRANSPARENT) && !defined(DEBUG_DISPLAY)
    half rim = 1.0h - saturate(dot(inputData.normalWS, inputData.viewDirectionWS));
    rim *= rim;
    half metal = saturate(surfaceData.metallic);
    half smoothness = saturate(surfaceData.smoothness);
    half headroom = saturate(1.0h - max(result.r, max(result.g, result.b)) * 0.65h);
    half up = saturate(inputData.normalWS.y * 0.5h + 0.5h);
    half3 fill = surfaceData.albedo * (0.085h + 0.052h * up + 0.22h * rim) * (1.0h - 0.45h * metal);
#if !defined(_ENVIRONMENTREFLECTIONS_OFF) && !defined(_SPECULARHIGHLIGHTS_OFF)
    half3 reflected = reflect(-inputData.viewDirectionWS, inputData.normalWS);
    half skyHeight = saturate(reflected.y * (0.57h + 1.30h * smoothness) + 0.5h);
    half3 sky = lerp(half3(0.17h,0.18h,0.16h), half3(0.56h,0.69h,0.86h), skyHeight);
    half horizon = saturate(1.0h - abs(reflected.y - 0.16h) * (2.20h + 0.75h * smoothness));
    horizon *= horizon;
    half3 f0 = lerp(half3(0.04h,0.04h,0.04h), surfaceData.albedo, metal);
    // Smooth dielectric surfaces retain an independent Fresnel edge;
    // a dark painted gun/vehicle no longer loses all silhouette in shade.
    half gloss = smoothness * smoothness;
    half coat = saturate(_ClearCoatMask * _ClearCoatSmoothness);
    half skyLobe = gloss * (0.035h + 0.19h * horizon + 0.12h * rim);
    // Clearcoat has a stronger, pale grazing and horizon response. It is
    // independent of the base pigment and uses the same reflected direction.
    half coatLobe = coat * (0.028h + 0.32h * horizon + 0.18h * rim);
    fill += sky * (f0 * (0.35h + 0.50h * horizon) * smoothness
        + skyLobe + coatLobe + 0.035h * rim);
#endif
#if defined(_AARIS_WEAPON_FINISH)
    // A soft sky bounce exposes dark steel and polymer in shadow. Keep
    // the fill below direct highlights and retain the authored surface maps.
    // Held and ground meshes use the same finish and shader pass.
    half lit = dot(result.rgb, half3(0.2126h, 0.7152h, 0.0722h));
    half shadow = saturate(1.0h - 4.5h * lit);
    half bounceShape = (0.46h + 0.48h * up + 0.20h * rim) * (0.68h + 0.32h * metal);
    half3 bounce = surfaceData.albedo * (0.12h + 0.17h * up)
        + half3(0.013h, 0.016h, 0.020h) * bounceShape;
    // Use the existing normals and view vector to pick up narrow, pale steel
    // edges. The smoothness and metallic masks keep the grip and stock matte.
    half edge = rim * rim * metal * smoothness * (0.20h + 0.80h * smoothness);
    half3 machinedEdge = half3(0.060h, 0.076h, 0.098h) * edge;
    result.rgb += (fill * 0.31h + bounce * shadow + machinedEdge)
        * headroom * surfaceData.occlusion;
#else
    result.rgb += fill * headroom * surfaceData.occlusion;
#endif
#endif
    return result;
}
#endif
