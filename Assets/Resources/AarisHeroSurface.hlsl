#ifndef AARIS_HERO_SURFACE_INCLUDED
#define AARIS_HERO_SURFACE_INCLUDED

#if defined(_AARIS_HERO_FACE)
// The face atlas reserves a bottom strip for the eyes. Its upper strip
// contains the scanned skin, with authored stubble and a short scalp pattern.
half3 AarisHeroFaceMasks(float2 uv, half3 albedo)
{
    half eye = step(uv.x, 0.29) * step(uv.y, 0.245);
    half face = step(0.25, uv.y);
    half luma = dot(albedo, half3(0.2126h, 0.7152h, 0.0722h));
    half facialHair = 1.0h - smoothstep(0.037h, 0.17h, luma);
    half hair = face * max(facialHair, smoothstep(0.88h, 0.94h, uv.y));
    return half3(face * (1.0h - hair), eye, hair);
}

void AarisHeroFaceSurface(half3 masks, inout SurfaceData surface)
{
    // The scan's normal map separates glints on smoother skin from diffuse
    // pores and stubble. Keep the broad skin lobe matte in direct sunlight.
    half poreSlope = saturate(dot(surface.normalTS.xy, surface.normalTS.xy) * 4.0h);
    half skinSmoothness = lerp(0.31h, 0.20h, poreSlope);
    surface.smoothness = lerp(surface.smoothness, skinSmoothness, masks.x);
    surface.smoothness = lerp(surface.smoothness, 0.47h, masks.y);
    surface.smoothness = lerp(surface.smoothness, 0.31h, masks.z);
    // The imported eye patch photographed its sclera as tan-grey. Correct
    // only that atlas region, retaining the pupil and fine iris texture.
    // Warm off-white remains below pure white so daylight does not flatten it.
    half eyeLuma = dot(surface.albedo, half3(.2126h, .7152h, .0722h));
    half sclera = smoothstep(.065h, .23h, eyeLuma);
    half3 iris = surface.albedo * half3(1.10h, .87h, .71h);
    half3 white = half3(.64h, .61h, .55h) * (.92h + .08h * saturate(eyeLuma * 2.0h));
    surface.albedo = lerp(surface.albedo, lerp(iris, white, sclera), masks.y);
    // Suppress the eye atlas's baked broad normal bump; the fitted ocular
    // surface provides the curvature and its highlight remains small.
    surface.normalTS = normalize(lerp(surface.normalTS, half3(0,0,1), masks.y * .92h));
}

void AarisHeroFaceSurface(float2 atlasUV, half3 masks, inout SurfaceData surface)
{
    AarisHeroFaceSurface(masks, surface);
    // Millimetre-scaled iris UVs also describe the fitted aperture. A small
    // upper-lid and corner occlusion places the lit eye inside its socket;
    // the centre remains clear and the photographic iris is untouched.
    half2 aperture = (atlasUV - float2(.14258, .12109)) / float2(.078, .027);
    half edge = smoothstep(.56h, 1.0h, dot(aperture, aperture));
    half upper = smoothstep(.05h, .95h, aperture.y);
    half socket = (1.0h - .18h * edge) * (1.0h - .22h * upper);
    surface.occlusion *= lerp(1.0h, socket, masks.y);
}
#endif

#if defined(_AARIS_HERO_GEAR)
void AarisHeroGearSurface(float2 uv, inout SurfaceData surface)
{
    half2 normalXY = surface.normalTS.xy;
    half slope = saturate(dot(normalXY, normalXY) * 1.17h);
    half fabric = saturate((0.40h - surface.smoothness) * 3.6h)
        * (1.0h - saturate(surface.metallic * 1.8h));
    // Use the authored fold normal as a cavity proxy. Direct diffuse and the
    // native shadows still carry the large folds, seams and plates.
    half cavity = 1.0h - slope * (0.16h + 0.14h * fabric);
    surface.occlusion *= cavity;
    surface.albedo *= lerp(0.91h, 1.0h, cavity);

    // A derivative-filtered weave. It fades before the UV frequency aliases,
    // uses no additional texture fetch, and leaves the metal and plates smooth.
    float2 warp = uv * float2(168.0, 194.0);
    float2 footprint = fwidth(warp);
    half resolved = 1.0h - smoothstep(0.20, 0.70, max(footprint.x, footprint.y));
    half2 thread = abs(frac(warp) * 2.0 - 1.0) - 0.5;
    surface.normalTS.xy += half2(thread.y, thread.x) * (0.12h * fabric * resolved);
}
#endif

#if defined(_AARIS_HERO_FACE)
half4 AarisHeroEyeLighting(InputData input, SurfaceData surface)
{
    half3 normal = NormalizeNormalPerPixel(input.normalWS);
    half3 view = SafeNormalize(input.viewDirectionWS);
    Light sun = GetMainLight(input.shadowCoord);
    half facingSun = saturate(dot(normal, sun.direction));
    half lightVisibility = sun.shadowAttenuation * sun.distanceAttenuation;
    // The iris/sclera retain photographic diffuse detail. A reflected sky
    // horizon across the entire pupil reads as chrome at mobile resolution.
    half3 irradiance = max(input.bakedGI, half3(.025h,.025h,.025h)) +
        sun.color * facingSun * lightVisibility;
    half facingView = saturate(dot(normal, view));
    half irisDepth = .65h + .35h * facingView;
    half3 colour = surface.albedo * irradiance * surface.occlusion * irisDepth;
    half reflection = saturate(dot(normal, SafeNormalize(view + sun.direction)));
    half pinpoint = reflection * reflection; // x^2
    pinpoint *= pinpoint; // x^4
    pinpoint *= pinpoint; // x^8
    pinpoint *= pinpoint; // x^16
    pinpoint *= pinpoint; // x^32
    pinpoint *= pinpoint; // x^64
    pinpoint *= pinpoint; // x^128
    pinpoint *= pinpoint; // x^256
    pinpoint *= pinpoint; // x^512
    // A bounded small corneal catchlight supplies wetness without the broad
    // environment reflection or the previous additional x^64 white overlay.
    colour += min(sun.color, half3(2,2,2)) *
        (pinpoint * .12h * facingSun * lightVisibility * surface.occlusion);
    return half4(colour, 1.0h);
}
#endif

half4 AarisHeroPBR(InputData input, SurfaceData surface, half3 masks)
{
    // Keep one explicitly initialized return path. Some GL/GLES shader
    // compilers flag a divergent early return as potentially uninitialized.
    half4 result = half4(0, 0, 0, 1);
#if defined(_AARIS_HERO_FACE)
    if (masks.y > .5h)
        result = AarisHeroEyeLighting(input, surface);
    else
#endif
    {
    result = UniversalFragmentPBR(input, surface);
#if !defined(DEBUG_DISPLAY)
    // The standard pass already owns the diffuse/specular shadow map sample.
    // The hero's small fill terms use its light direction and a bounded
    // luminance proxy from shaded output, with no second shadow lookup.
    Light sun = GetMainLight();
    half3 normal = input.normalWS;
    half3 view = input.viewDirectionWS;
    half facingSun = dot(normal, sun.direction);
    half luma = dot(result.rgb, half3(0.2126h, 0.7152h, 0.0722h));
    half visibleLight = saturate(0.14h + luma * 2.75h);
    half headroom = saturate(1.0h - max(result.r, max(result.g, result.b)) * 0.75h);
    half edge = 1.0h - saturate(dot(normal, view));
    half rim = edge * edge * edge * saturate(0.08h + facingSun * 1.2h);
    half3 diffuseFill = surface.albedo * (0.055h + 0.075h * max(normal.y, 0.0h));
    half3 direct = sun.color * (rim * 0.082h) * (surface.albedo + 0.12h);
#if defined(_AARIS_HERO_FACE)
    half wrap = saturate(0.27h + facingSun * 0.78h) - saturate(facingSun) * 0.54h;
    half thinEdge = edge * edge * saturate(1.0h - abs(facingSun) * 1.45h);
    half skinWarmth = masks.x * (wrap * 0.22h + thinEdge * 0.08h);
    direct += sun.color * surface.albedo * half3(1.0h, 0.43h, 0.23h) * skinWarmth;

    half3 halfDirection = SafeNormalize(view + sun.direction);
    half reflection = saturate(dot(normal, halfDirection));
    half broad = reflection * reflection;
    broad *= broad;   // x^4
    broad *= broad;   // x^8

    // Root-to-tip response for the hair/stubble atlas, using the tangent
    // reconstructed by the existing normal-mapped URP interpolator.
#if defined(_NORMALMAP)
    half sideAngle = dot(input.tangentToWorld[0], halfDirection);
    half strand = saturate(1.0h - sideAngle * sideAngle * 1.75h);
    strand *= strand;
    strand *= strand;
    direct += sun.color * (0.043h * masks.z * strand * broad);
#endif
#endif
    result.rgb += (diffuseFill + direct * visibleLight) * surface.occlusion * headroom;
#endif
    }
    return result;
}
#endif
