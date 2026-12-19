#ifndef AARIS_PSEUDO_SUBSURFACE_INCLUDED
#define AARIS_PSEUDO_SUBSURFACE_INCLUDED

// These graph inputs are normalised distance/height weights. Make the
// nonnegative domain explicit for both native shader compiler precisions.
void AarisDetailPositivePower_float(float A, float B, out float Out)
{
    Out = pow(abs(A), B);
}

void AarisDetailPositivePower_half(half A, half B, out half Out)
{
    Out = pow(abs(A), B);
}

void AarisPackDetailGround_float(float3 TerrainColor, float3 RestPositionOS,
    float GroundHeight, out float4 Out)
{
    Out = float4(TerrainColor, saturate(RestPositionOS.y / max(GroundHeight, 0.05)));
}

// Carry rest height with the existing vertex-sampled soil colour. AO and
// root tint stay anchored while wind and contact move the drawn vertex.
void AarisDetailGround_half(half3 LeafColor, half4 TerrainColorAndHeight, half DistanceFade,
    half InstanceSeed, half4 Profile, out half3 Out, out half3 TransmissionColor, out half Height01)
{
    Height01 = TerrainColorAndHeight.w;
    half3 terrainColor = TerrainColorAndHeight.rgb;
    half fade = saturate(DistanceFade);
    // Ordinary grass uses the neutral canopy profile. Keep that dominant
    // detail draw out of shrub-only chroma ALU; Profile is uniform per
    // instanced material, so this branch does not diverge within a draw.
    half3 localColor = LeafColor * Profile.w;
    UNITY_BRANCH if (Profile.x > 0.0h)
    {
        half profileStrength = saturate(Profile.x);
        half variation = (saturate(InstanceSeed) - 0.5h) * profileStrength;
        // TerrainColor is already sampled for this instance at its world
        // location. Reuse it as a broad site signal with no new sampler.
        half siteLuma = dot(terrainColor, half3(0.25h, 0.55h, 0.20h));
        half siteWarmth = terrainColor.r - terrainColor.b;
        half macroTone = clamp((siteLuma - 0.45h) * 0.65h + siteWarmth * 0.35h,
                               -0.35h, 0.35h) * profileStrength;
        // Rest-height is already packed with the terrain sample. Reuse it as
        // a tiny vertical exposure cue: upper shrub leaves skew sun-warm while
        // the lower canopy stays deeper green. Neutral grass never enters here.
        half canopyExposure = (Height01 - 0.5h) * profileStrength;
        localColor *= 1.0h
            + variation * half3(0.10h, 0.07h, -0.05h)
            + macroTone * half3(0.055h, 0.045h, -0.030h)
            + canopyExposure * half3(0.040h, 0.028h, -0.018h);
    }
    else
    {
        // These materials share a 1 m falloff, but the shortest painted
        // blades end at 26 cm. Avoid shading their entire length as roots.
        Height01 = saturate(Height01 * 1.9h);
        // Lift live, olive blade pigments in linear light. Preserve straw
        // and the ochre seed heads in the same atlases. No added emission.
        half live = saturate(0.94h + 18.0h * (localColor.g - localColor.r));
        localColor *= 1.0h + live * half3(-0.24h, 0.42h, 0.16h);
        localColor.b += live * 0.065h * localColor.g;
    }
    half contact = saturate(1.0h - 2.0h * Height01);
    half rootBlend = 0.38h * contact * contact * (3.0h - 2.0h * contact);
    half3 rootedColor = lerp(localColor, terrainColor * half3(0.88h, 0.83h, 0.75h), rootBlend);
    Out = lerp(rootedColor, terrainColor, fade);
    // Suppress artificial emission near soil and far silhouettes. Existing
    // thickness, AO and normal textures continue to define the detail.
    half heightMask = Height01 * Height01 * (3.0h - 2.0h * Height01);
    TransmissionColor = Out * (0.20h + 0.80h * heightMask) *
        (1.0h - 0.75h * fade);
}

void AarisDetailKeepCanopyNormal_half(bool FrontFace, half4 Profile, out bool Out)
{
    // Both grass and shrubs now have an outward vertex frame. The two
    // graph branches share this choice for normal maps and transmission.
    // Flipping the back face here would aim the new frame into the soil.
    Out = true;
}

// Bounded, warm transmission from the scene's existing directional light.
// URP Lit handles real direct-light shadows; this inexpensive approximate
// lobe must not imply an independent realtime shadow sample or self-glow.
void PseudoSubsurface_half(float3 WorldPosition, half3 WorldNormal, half3 SSRadius,
                           half ShadowResponse, out half3 ssAmount)
{
    half3 result = 0.0h;
#ifndef SHADERGRAPH_PREVIEW
    // Far detail cards keep normal URP Lit, but skip this additive illusion.
    float3 cameraDelta = WorldPosition - GetCameraPositionWS();
    float distanceSq = dot(cameraDelta, cameraDelta);
    UNITY_BRANCH if (distanceSq < 8100.0)
    {
        // Full fake transmission through 45 m, smoothly gone by 90 m.
        half illusionFade = (half)saturate((8100.0 - distanceSq) * 0.00016460905);
        illusionFade = illusionFade * illusionFade * (3.0h - 2.0h * illusionFade);
        Light mainLight = GetMainLight();
        half3 color = mainLight.color * saturate(mainLight.distanceAttenuation);
        half3 ambient = max(half3(unity_SHAr.w, unity_SHAg.w, unity_SHAb.w), 0.0h);
        half3 n = SafeNormalize(WorldNormal);
        // Authored SSS values range from 0.5 to 4, not just 0 to 1.
        half radius = saturate(0.25h * SSRadius.x);
        half ndl = dot(n, mainLight.direction);
        half back = saturate((radius - ndl) / (1.0h + radius));
        half wrapped = back * back * (3.0h - 2.0h * back);
        half edge = 1.0h - saturate(abs(ndl));
        half rim = edge * edge;
        half up = saturate(n.y * 0.5h + 0.5h);
        half skyFill = 0.035h + 0.020h * up;
        half3 hemiFill = lerp(half3(1.035h, 0.99h, 0.92h),
                              half3(0.94h, 1.0h, 1.06h), up);
        half transmission = (0.14h + 0.23h * radius) * wrapped
            + 0.10h * rim * (0.35h + 0.65h * back);
        half3 warmSun = half3(1.04h, 1.0h, 0.86h);
        half response = 1.0h - 0.20h * saturate(ShadowResponse);
        result = max(0.0h, color * response * transmission * warmSun
            + ambient * skyFill * hemiFill) * illusionFade;
    }
#endif
    ssAmount = result;
}

#endif
