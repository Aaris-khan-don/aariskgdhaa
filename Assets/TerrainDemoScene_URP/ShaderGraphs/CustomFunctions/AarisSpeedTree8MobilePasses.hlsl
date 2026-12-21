// Derived from Unity URP 17.3 SpeedTree8, copyright (c) Unity Technologies ApS.
// Unity Companion License: https://unity.com/legal/licenses/unity-companion-license
// Aaris modifications: mobile canopy and bark shading, root contact and Fast wind.
#ifndef UNIVERSAL_SPEEDTREE8_PASSES_INCLUDED
#define UNIVERSAL_SPEEDTREE8_PASSES_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferOutput.hlsl"
#include "Packages/com.unity.shadergraph/ShaderGraphLibrary/Nature/SpeedTreeCommon.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Nature/SpeedTreeUtility.hlsl"
#include "AarisFoliageCanopy.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

#if defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
// SpeedTree8 serializes this existing material property but URP 17.3 does not declare it.
// Use one coherent per-draw uniform so distant Fastest leaves skip camera-view ALU.
half _WindQuality;
#endif

#if !defined(EFFECT_BILLBOARD)
// Keep this available to shadow and depth variants without EFFECT_SUBSURFACE.
half _AarisLeafCoverage;
#endif
#if defined(EFFECT_BILLBOARD) && defined(AARIS_FAR_CANOPY)
    half4 _AarisMobileAtlasGain;
#endif

struct SpeedTreeVertexInput
{
    float4 vertex       : POSITION;
    float3 normal       : NORMAL;
    float4 tangent      : TANGENT;
    float4 texcoord     : TEXCOORD0;
    float4 texcoord1    : TEXCOORD1;
    float4 texcoord2    : TEXCOORD2;
    float4 texcoord3    : TEXCOORD3;
    float4 color        : COLOR;

    UNITY_VERTEX_INPUT_INSTANCE_ID
};

#if defined(ENABLE_WIND) && !defined(_WINDQUALITY_NONE)
    #include "AarisFoliageShock.hlsl"
#endif

// Keep the atlas coordinates at full precision through every pass.
// A 2K cutout can lose subtexel detail to a half-precision UV near 1.
struct SpeedTreeVertexOutput
{
    float2 uv                       : TEXCOORD0;
    half4 color                     : TEXCOORD1;

    half4 fogFactorAndVertexLight   : TEXCOORD2;    // x: fogFactor, yzw: vertex light

    #ifdef EFFECT_BUMP
        half4 normalWS              : TEXCOORD3;    // xyz: normal, w: viewDir.x
        half4 tangentWS             : TEXCOORD4;    // xyz: tangent, w: viewDir.y
        half4 bitangentWS           : TEXCOORD5;    // xyz: bitangent, w: viewDir.z
    #else
        half3 normalWS              : TEXCOORD3;
        half3 viewDirWS             : TEXCOORD4;
    #endif

    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        float4 shadowCoord          : TEXCOORD6;
    #endif

    float3 positionWS               : TEXCOORD7;
    DECLARE_LIGHTMAP_OR_SH(lightmapUV, vertexSH, 8);
    #ifdef USE_APV_PROBE_OCCLUSION
        float4 probeOcclusion       : TEXCOORD9;
    #endif
    float4 clipPos                  : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

struct SpeedTreeVertexDepthOutput
{
    float2 uv                       : TEXCOORD0;
    half4 color                     : TEXCOORD1;
    float4 clipPos                  : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

struct SpeedTreeVertexDepthNormalOutput
{
    float2 uv                       : TEXCOORD0;
    half4 color                     : TEXCOORD1;

    #ifdef EFFECT_BUMP
        half3 normalWS              : TEXCOORD2;
        half3 tangentWS             : TEXCOORD3;
        half3 bitangentWS           : TEXCOORD4;
    #else
        half3 normalWS              : TEXCOORD2;
    #endif

    float4 clipPos                  : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

struct SpeedTreeDepthNormalFragmentInput
{
    SpeedTreeVertexDepthNormalOutput interpolated;
#ifdef EFFECT_BACKSIDE_NORMALS
    FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC;
#endif
};

struct SpeedTreeFragmentInput
{
    SpeedTreeVertexOutput interpolated;
#ifdef EFFECT_BACKSIDE_NORMALS
    FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC;
#endif
};

#if defined(ENABLE_WIND) && (!defined(_WINDQUALITY_NONE) || defined(EFFECT_BILLBOARD))
#include "AarisGrassPhase.hlsl"

// Terrain draws can omit SpeedTree's native wind buffer. Mesh heights are
// in object space, so all LODs and both bark and leaves share the same scale.
float _AarisInverseTreeHeight;
// Silhouette only. A single low-frequency wave follows the same clock,
// heading and anchored trunk as the close mesh. No STWind buffer is
// available for the six static billboard variants.
// The same flex multiplier on both sides of the mesh/impostor blend.
float AarisCrownFlex(float inverseHeight)
{
    return 1.04 + 0.15 * saturate((0.07 - inverseHeight) * 30.0);
}

// Reduce silhouette motion as individual branches become subpixel.
// Keep the same envelope on both sides of the mesh-to-atlas handoff.
static const float AarisCrownEndSq = 160.0 * 160.0;

float2 AarisFarCrown(float y, float inverseHeight, float2 heading, float2 pivot,
    float distanceSq, float strength)
{
    // Both call sites already reject out-of-range vertices and roots.
    // Keep the divide well-defined on backends that flatten those branches.
    float h = saturate((y * inverseHeight - 0.15) * (1.0 / 0.85));
    float phase = _AarisLandscapeWindClock.x + AarisLandscapePhase(pivot) * 0.23;
    float wave = AarisSmoothWindWave(phase - h * 0.16);
    float side = 2.0 * wave - 1.0;
    heading += float2(-heading.y, heading.x) * (0.18 * side);
    float fade = AarisWindDistanceFade(distanceSq, 72.0 * 72.0, AarisCrownEndSq);
    strength *= AarisCrownFlex(inverseHeight);
    return heading * ((0.002 + 0.013 * wave + 0.006 * side) * strength * fade *
        (h * h * h * (4.0 - 3.0 * h)) / max(inverseHeight, 0.00001));
}
#endif

#if defined(ENABLE_WIND) && !defined(_WINDQUALITY_NONE)
float AarisWindInverseHeight()
{
    return _ST_WindGlobal.z > 0.00001 ? _ST_WindGlobal.z : _AarisInverseTreeHeight;
}

// All normal-quality LODs deform the same neutral axis. Shorten its
// vertical projection by the integral of half the squared slope so the
// curve keeps its length to second order. Cross-sections tilt with the axis.
void AarisCoherentTreeSway(inout SpeedTreeVertexInput input, inout float3 positionOS,
    float3 windOS, float height01, float gust, float phase, float strength)
{
    float inverseHeight = AarisWindInverseHeight();
    float h = saturate((height01 - 0.15) * (1.0 / 0.85));
    UNITY_BRANCH if (inverseHeight <= 0.00001 || strength <= 0.0 || h <= 0.0)
        return;

    float h2 = h * h;
    float localWave = AarisSmoothWindWave(phase - h * 0.16);
    // Let long, sparsely branched trunks spring slightly past neutral.
    // Travel scales with height, so tall tips move farther than low branches.
    float sway = strength * (0.002 + 0.0135 * gust + 0.013 * localWave);
    sway += strength * (0.006 * (2.0 * localWave - 1.0) * (1.0 - gust));
    sway *= AarisCrownFlex(inverseHeight);
    float2 heading = windOS.xz;
    heading += float2(-heading.y, heading.x) * (0.18 * (2.0 * localWave - 1.0));
    float2 slope = heading * (sway * (12.0 / 0.85) * h2 * (1.0 - h));
    float shrink = dot(heading, heading) * (72.0 / 0.85) * sway * sway *
        (h2 * h2 * h) * (0.2 - h / 3.0 + h2 / 7.0) / inverseHeight;
    positionOS.y -= shrink + dot(positionOS.xz, slope);
    positionOS.xz += heading * (sway * h2 * h * (4.0 - 3.0 * h) / inverseHeight);

    input.normal += float3(slope.x * input.normal.y, -dot(input.normal.xz, slope), slope.y * input.normal.y);
    #if defined(EFFECT_BUMP)
        input.tangent.xyz += float3(slope.x * input.tangent.y, -dot(input.tangent.xz, slope), slope.y * input.tangent.y);
    #endif
}

#if defined(_WINDQUALITY_FAST) && !defined(EFFECT_BILLBOARD)
float2 AarisFastLeafWind(float weight, float3 anchorOS, bool leafTwo, float distanceSq, float gust,
    float leafCycle, float fieldPhase)
{
    // Fade independent tip motion before the cutout gaps shrink to a pixel.
    // The shared branch/trunk wave continues past this band in every pass.
    const float fullFlutterDistanceSq = 9.0 * 9.0;
    const float endFlutterDistanceSq = 32.0 * 32.0;
    float2 response = float2(0.0, 0.0);
    UNITY_BRANCH if (distanceSq < endFlutterDistanceSq)
    {
        float fade = AarisWindDistanceFade(distanceSq, fullFlutterDistanceSq, endFlutterDistanceSq);
        fade *= fade;
        // Each authored card retains its hinge and phase. Never use a native
        // per-tree ripple clock for the custom flutter: it may change with LOD.
        float rippleAmplitude = leafTwo ? _ST_WindLeaf2Ripple.y : _ST_WindLeaf1Ripple.y;
        // Reuse the already-computed landscape phase for stable per-tree
        // variation. Identical cloned meshes no longer flutter in lockstep.
        // Adjacent sprays catch the same wave. Keep the spatial phase fixed
        // while the camera moves, even as the amplitude changes.
        float leafPhase = leafCycle + dot(anchorOS, float3(0.10, 0.16, 0.13))
            + fieldPhase * 1.618 + (leafTwo ? 0.08 : 0.0) - 0.24 * saturate(anchorOS.y * AarisWindInverseHeight());
        float flutter = 2.0 * AarisSmoothWindWave(leafPhase) - 1.0;
        // A signed mid-slope shoulder comes from the same wave. It is zero at
        // extrema and centre, adding organic acceleration without another wave.
        float shoulder = flutter * (1.0 - abs(flutter));
        // Some mobile variants have zero native ripple even while the shared
        // wind is active. Keep tip motion independent of that native minimum.
        // Lift partially weighted tips without moving a zero-weight hinge.
        // The gain fades with distance and leaves the maximum angle unchanged.
        weight += 0.65 * fade * weight * (1.0 - weight);
        float bend = clamp(abs(rippleAmplitude) * 5.0, 0.12, 0.18) * weight * fade;
        float angle = bend * gust * (0.23 + 0.77 * flutter + 0.05 * shoulder);
        // Opposite authored leaf groups reuse the same single-wave shoulder.
        float twist = (leafTwo ? -1.0 : 1.0) *
            (angle * 0.11 + bend * gust * shoulder * 0.035);
        response = float2(angle, twist);
    }
    return response;
}
#endif

#if !defined(EFFECT_BILLBOARD) && !defined(_WINDQUALITY_BETTER) && !defined(_WINDQUALITY_BEST) && !defined(_WINDQUALITY_PALM)
void AarisBendLeafSpray(inout SpeedTreeVertexInput input, inout float3 positionOS,
    float3 windOS, bool leafTwo, float distanceSq, float gust, float cycle, float fieldPhase)
{
    // Keep the branch response on both 3D wind tiers. Smaller trees can
    // already be on Fastest when the player is only 20 m away.
    const float endSpraySq = 44.0 * 44.0;
    UNITY_BRANCH if (distanceSq >= endSpraySq || input.texcoord3.x <= 0.0 || gust <= 0.0)
        return;

    float3 anchorOS = float3(input.texcoord1.zw, input.texcoord2.w);
    float weight = saturate(input.texcoord3.x);
    float reach = weight * (2.0 - weight);
    float envelope = AarisWindDistanceFade(distanceSq, 18.0 * 18.0, endSpraySq);
    // Use the wrapped crown clock. The phase is fixed to
    // neighbouring hinges, so changing distance never retimes the gust.
    float phase = cycle + fieldPhase * 0.23
        - dot(anchorOS, float3(0.046, 0.071, 0.038));
    float spring = 2.0 * AarisSmoothWindWave(phase) - 1.0;
    float load = reach * envelope * gust;
    float angle = load * (0.020 + 0.070 * spring);
    float twist = load * (0.018 * (1.0 - spring * spring)) * (leafTwo ? -1.0 : 1.0);

    #if defined(_WINDQUALITY_FAST)
        float leafCycle = _AarisLandscapeWindClock.w > 0.0 ?
            _AarisLandscapeWindClock.y : frac(_Time.y * 1.04);
        // Let the tips relax when the supporting twig bends into the wind.
        float2 flutter = AarisFastLeafWind(weight, anchorOS, leafTwo, distanceSq, gust,
            leafCycle, fieldPhase);
        angle += flutter.x * (0.72 - 0.12 * spring);
        twist += flutter.y;
    #endif
    angle = clamp(angle, -0.18, 0.18);
    float3 rotation = float3(windOS.z, 0.0, -windOS.x) * angle;
    rotation += windOS * twist;

    // The linear tangent alone lengthened a tip by 1.6% on a strong
    // gust. Retain the second rotation term on close sprays. No sin/cos,
    // texture read or per-tree state; the anchor stays exactly fixed.
    float3 tilt = cross(rotation, positionOS - anchorOS);
    positionOS += tilt + 0.5 * cross(rotation, tilt);
    input.normal += cross(rotation, input.normal);
    #if defined(EFFECT_BUMP)
        input.tangent.xyz += cross(rotation, input.tangent.xyz);
    #endif
}
#endif
#endif

#if !defined(EFFECT_BILLBOARD)
void AarisShapeTreeRoot(inout SpeedTreeVertexInput input, float geometryType)
{
    float3 root = input.vertex.xyz;
    UNITY_BRANCH if (geometryType > GEOM_TYPE_BRANCH || root.y >= 0.90)
        return;

    // Fan the existing low trunk ring into buttresses. Dark bark and the
    // baked terrain cover meet on the slope with no new card or draw.
    float2 radial = root.xz;
    float2 axisDistance = abs(radial);
    float radius = max(axisDistance.x, axisDistance.y);
    UNITY_BRANCH if (radius >= 0.65)
        return;
    // Focus the flare on the central trunk. Cap the movement on each local
    // axis to limit changes near leaf anchors and the existing collider.
    float shaft = saturate((0.65 - radius) * 5.555556);
    shaft = shaft * shaft * (3.0 - 2.0 * shaft);
    float invRadius = rcp(max(radius, 0.01));
    float ridge = min(axisDistance.x, axisDistance.y) * invRadius;
    float taper = saturate(1.0 - root.y * 1.111111);
    float contact = taper * taper;
    float spread = 0.12 + 0.24 * ridge * ridge;
    root.xz += radial * (min(spread * contact, 0.078 * invRadius) * shaft);
    root.y -= 0.092 * contact * shaft;
    input.vertex.xyz = root;
}

// Break up flat rows of fixed leaf cards using their authored attachment
// points. The limited curl leaves each hinge pinned and runs in every pass
// that consumes the rest pose, including shadows and depth. Camera-facing
// needles, the branches they hang from, and the distant atlas keep their pose.
void AarisPitchLeafCard(inout SpeedTreeVertexInput input, bool alternate)
{
    float3 anchor = float3(input.texcoord1.zw, input.texcoord2.w);
    // Fill short sprays more than long boughs. The added length is
    // 0.14*r/(1+r*r), at most 7 cm in local space, zero at the joint.
    float3 offset = input.vertex.xyz - anchor;
    input.vertex.xyz += offset * (0.14 / (1.0 + dot(offset, offset)));
    float2 fromHinge = input.vertex.xz - anchor.xz;
    float phase = frac(dot(anchor, float3(0.17, 0.29, 0.41)));
    float2 tilt = float2((phase - 0.5) * 0.32, alternate ? -0.12 : 0.12);
    float curl = 0.085 + 0.065 * phase;
    float loft = dot(fromHinge, tilt) - curl * dot(fromHinge, fromHinge);
    const float maxLoft = 0.20;
    input.vertex.y += clamp(loft, -maxLoft, maxLoft);
    float2 slope = (tilt - 2.0 * curl * fromHinge) * step(abs(loft), maxLoft);
    input.normal.xz -= input.normal.y * slope;
    #if defined(EFFECT_BUMP)
        input.tangent.y += dot(input.tangent.xz, slope);
    #endif
}
#endif

void InitializeData(inout SpeedTreeVertexInput input, float lodValue)
{
#if !defined(EFFECT_BILLBOARD)
    #if defined(LOD_FADE_PERCENTAGE)
    UNITY_BRANCH if (unity_LODFade.w <= 1.0)
        input.vertex.xyz = lerp(input.vertex.xyz, input.texcoord2.xyz, lodValue);
    #endif

    // geometry type
    float geometryType = (int) (input.texcoord3.w + 0.25);
    bool leafTwo = false;
    if (geometryType > GEOM_TYPE_FACINGLEAF)
    {
        geometryType -= 2;
        leafTwo = true;
    }
    // Preserve thin sprays in the filtered atlas without stretching the
    // mesh or moving its baked hinges. Apply before the colour, depth and
    // shadow paths split. Bark, fronds and the billboard retain their mask.
    if (geometryType > GEOM_TYPE_FROND)
        input.color.a *= _AarisLeafCoverage;
    AarisShapeTreeRoot(input, geometryType);
    UNITY_BRANCH if (geometryType > GEOM_TYPE_FROND && geometryType < GEOM_TYPE_FACINGLEAF)
        AarisPitchLeafCard(input, leafTwo);

    // leaf facing
    if (geometryType == GEOM_TYPE_FACINGLEAF)
    {
        float3 anchor = float3(input.texcoord1.zw, input.texcoord2.w);
        input.vertex.xyz = DoLeafFacing(input.vertex.xyz, anchor);
    }
#endif

    #if defined(ENABLE_WIND) && !defined(_WINDQUALITY_NONE)
        float height01 = input.vertex.y * AarisWindInverseHeight();
        AarisApplyFoliageShock(input, height01);

        float3 windWS = _AarisLandscapeWindClock.w > 0.0 ? _WindDir.xyz : _ST_WindVector.xyz;
        float windStrength = _AarisLandscapeWindClock.w == 0.0 ? 1.0 : min(_AarisLandscapeWindClock.z, 1.35);
        if (windStrength > 0.0 && dot(windWS, windWS) > 0.0000001 && height01 > 0.15)
        {
            float3 treePos = float3(UNITY_MATRIX_M[0].w, UNITY_MATRIX_M[1].w, UNITY_MATRIX_M[2].w);
            #if !defined(_WINDQUALITY_BETTER) && !defined(_WINDQUALITY_BEST) && !defined(_WINDQUALITY_PALM)
                float3 cameraOffset = treePos - GetCameraPositionWS();
                float distanceSq = dot(cameraOffset, cameraOffset);
                #if defined(SHADER_API_MOBILE)
                    const float fullSwayDistanceSq = 60.0 * 60.0;
                    const float endSwayDistanceSq = 85.0 * 85.0;
                #else
                    const float fullSwayDistanceSq = 85.0 * 85.0;
                    const float endSwayDistanceSq = 150.0 * 150.0;
                #endif
                // The most common distant tree path has no deformation beyond
                // the last crown band. Skip its object-space wind transform.
                float windLimitSq = _AarisLandscapeWindClock.w > 0.0 ? AarisCrownEndSq : endSwayDistanceSq;
                UNITY_BRANCH if (distanceSq < windLimitSq)
            #endif
            {
                float3 rotatedWindVector = mul(windWS, (float3x3)UNITY_MATRIX_M);
                float windLengthSq = dot(rotatedWindVector.xz, rotatedWindVector.xz);
                if (windLengthSq > 0.0000001)
                {
                    rotatedWindVector = float3(rotatedWindVector.x, 0.0, rotatedWindVector.z) * rsqrt(windLengthSq);
                    float3 windyPosition = input.vertex.xyz;

                    #if !defined(_WINDQUALITY_BETTER) && !defined(_WINDQUALITY_BEST) && !defined(_WINDQUALITY_PALM)
                        // The full gust/normal pass still ends at 85 m on mobile.
                        // Cross-fade just the horizontal offset to a cheap crown.
                        UNITY_BRANCH if (distanceSq > fullSwayDistanceSq && distanceSq < AarisCrownEndSq &&
                            _AarisLandscapeWindClock.w > 0.0)
                        {
                            float farWeight = 1.0 - AarisWindDistanceFade(distanceSq, fullSwayDistanceSq, endSwayDistanceSq);
                            windyPosition.xz += AarisFarCrown(input.vertex.y, AarisWindInverseHeight(),
                                rotatedWindVector.xz, treePos.xz, distanceSq, windStrength * farWeight);
                        }
                        if (distanceSq < endSwayDistanceSq)
                        {
                            float gust = AarisLandscapeGust(treePos.xz, _Time.y);
                            float fieldPhase = AarisLandscapePhase(treePos.xz);
                            float cycle = _AarisLandscapeWindClock.w > 0.0 ?
                                _AarisLandscapeWindClock.x : frac(_Time.y * 0.30);
                            float swayFade = AarisWindDistanceFade(distanceSq, fullSwayDistanceSq, endSwayDistanceSq);
                            #if !defined(EFFECT_BILLBOARD)
                                if (geometryType > GEOM_TYPE_FROND)
                                    AarisBendLeafSpray(input, windyPosition, rotatedWindVector, leafTwo,
                                        distanceSq, (0.62 + 0.38 * gust) * min(windStrength, 1.0),
                                        cycle, fieldPhase);
                            #endif
                            AarisCoherentTreeSway(input, windyPosition, rotatedWindVector, height01,
                                gust, cycle + fieldPhase * 0.23, windStrength * swayFade);
                        }
                    #else
                        #if !defined(EFFECT_BILLBOARD)
                            #if defined(_WINDQUALITY_BETTER) || defined(_WINDQUALITY_BEST)
                                if (geometryType > GEOM_TYPE_FROND)
                                {
                                    float3 anchor = float3(input.texcoord1.zw, input.texcoord2.w);
                                    #if defined(_WINDQUALITY_BEST)
                                        const bool bestWind = true;
                                    #else
                                        const bool bestWind = false;
                                    #endif
                                    windyPosition = anchor + LeafWind(bestWind, leafTwo, windyPosition - anchor,
                                        input.normal, input.texcoord3.x, float3(0,0,0), input.texcoord3.y,
                                        input.texcoord3.z, anchor.x + anchor.y, rotatedWindVector);
                                }
                                const bool palmWind = false;
                            #else
                                const bool palmWind = true;
                                if (geometryType == GEOM_TYPE_FROND)
                                    windyPosition = RippleFrond(windyPosition, input.normal, input.texcoord.x,
                                        input.texcoord.y, input.texcoord3.x, input.texcoord3.y, input.texcoord3.z);
                            #endif
                            float3 branchAnchor = mul(_ST_WindBranchAnchor.xyz, (float3x3)UNITY_MATRIX_M);
                            branchAnchor *= rsqrt(max(dot(branchAnchor, branchAnchor), 0.0000001)) * _ST_WindBranchAnchor.w;
                            windyPosition = BranchWind(palmWind, windyPosition, treePos,
                                float4(input.texcoord.zw, 0, 0), rotatedWindVector, branchAnchor);
                        #endif
                        float globalWindTime = _ST_WindGlobal.x;
                        #if defined(EFFECT_BILLBOARD) && defined(UNITY_INSTANCING_ENABLED)
                            globalWindTime += UNITY_ACCESS_INSTANCED_PROP(STWind, _GlobalWindTime);
                        #endif
                        windyPosition = GlobalWind(windyPosition, treePos, true, rotatedWindVector, globalWindTime);
                        float rootFade = smoothstep(0.15, 0.26, height01);
                        windyPosition = lerp(input.vertex.xyz, windyPosition, rootFade);
                    #endif
                    input.vertex.xyz = windyPosition;
                }
            }
        }
    #endif

    #if defined(EFFECT_BILLBOARD)
        float3 treePos = float3(UNITY_MATRIX_M[0].w, UNITY_MATRIX_M[1].w, UNITY_MATRIX_M[2].w);
        float3 toCameraWS = GetCameraPositionWS() - treePos;
        // crossfade faces
        bool topDown = (input.texcoord.z > 0.5);
        // A perspective tree uses its own eye ray, an orthographic one the
        // parallel camera ray. Taking the maximum of both draws extra cards
        // toward the edges of the screen and changes the tree during a pan.
        float3 viewRayWS = IsPerspectiveProjection() ? toCameraWS : -GetViewForwardDir();
        float3 cameraDir = AarisUnitOr(TransformWorldToObjectDir(viewRayWS, false), float3(0.0, 0.0, 1.0));
        float viewDot = dot(cameraDir, input.normal);
        // Each of the eight side views has a separate opposite atlas card.
        // An even power would bring a negative facing back to full opacity.
        // The single horizontal cap still needs both sides during descent.
        viewDot = topDown ? viewDot : saturate(viewDot);
        viewDot *= viewDot;
        // The nearest of eight views is within 22.5 degrees. Keep full
        // coverage through 30 degrees, then ease out the redundant shoulder
        // by 45 degrees. Add elevation back so looking down does not thin
        // the dominant view or open a gap below the horizontal cap.
        float verticalSq = cameraDir.y * cameraDir.y;
        float sideFade = saturate(4.0 * (viewDot + verticalSq) - 2.0);
        // At intermediate elevations the fourth power thins the dominant
        // side before the cap has filled in. Support only the nearest two
        // sides (within 45 degrees of azimuth). The weight vanishes for
        // a horizontal view, the opposite cards and a vertical descent.
        float aligned = saturate(4.0 * (viewDot - 0.5 * (1.0 - verticalSq)));
        float elevation = saturate(5.0 * (verticalSq - 0.0625));
        float overlap = aligned * elevation;
        // cos²(22.5°) is .85355. Preserve the entire dominant side,
        // including both faces at a seam. Only taper the *other* side,
        // returning to the full overlap as the eye rises above the crown.
        float redundant = saturate((0.83 * (1.0 - verticalSq) - viewDot) * 8.0);
        viewDot *= viewDot;
        // At eye level the nearly edge-on horizontal cap used to pass
        // the cutout on its own (0.38 > 0.3333). Fade in its support as
        // elevation rises, reaching full coverage at 30 degrees.
        float capFade = saturate(4.0 * verticalSq);
        viewDot += topDown ? 0.38 * capFade : 0.18 * sideFade + 0.31 * overlap;
        viewDot *= topDown ? 1.0 : 1.0 - redundant * (1.0 - elevation);

        // The eye ray is independent of wind. Reject hidden atlas
        // directions before their crown wave and normal reconstruction.
        UNITY_BRANCH if (viewDot < 0.3333)
        {
            input.vertex.xyz = float3(0, 0, 0);
            input.color.a = 0.0;
            return;
        }

        #if defined(ENABLE_WIND) && defined(_WINDQUALITY_NONE)
            // Reuse the existing faces in every pass. The top-down cap
            // follows the side faces, so the crown cannot open at a seam.
            float crownDistanceSq = dot(toCameraWS, toCameraWS);
            UNITY_BRANCH if (_AarisLandscapeWindClock.w > 0.0 && crownDistanceSq < AarisCrownEndSq &&
                input.vertex.y * _AarisInverseTreeHeight > 0.15)
            {
                float2 direction = mul(_WindDir.xyz, (float3x3)UNITY_MATRIX_M).xz;
                direction *= rsqrt(max(0.0000001, dot(direction, direction)));
                input.vertex.xz += AarisFarCrown(input.vertex.y, _AarisInverseTreeHeight, direction,
                    treePos.xz, crownDistanceSq, min(_AarisLandscapeWindClock.z, 1.35));
            }
        #endif

        input.color = float4(1, 1, 1, clamp(viewDot, 0, 1));

        // adjust lighting on billboards to prevent seams between the different faces
        float3 billboardNormal;
        if (topDown)
        {
            billboardNormal = input.normal + cameraDir;
        }
        else
        {
            half3 binormal = cross(input.normal, input.tangent.xyz) * input.tangent.w;
            float3 right = cross(cameraDir, binormal);
            billboardNormal = cross(binormal, right);
        }
        input.normal = AarisUnitOr(billboardNormal, input.normal);
    #endif
}

// Keep leaf lighting tied to the authored SpeedTree anchor, not the
// fluttering vertex position. The same geometry type and anchor are present
// across the three native 3D LODs. Bark/caps and billboard normals are untouched.
#if defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
void AarisTreeCanopyFrame(inout SpeedTreeVertexInput input)
{
    int geometry = (int)(input.texcoord3.w + 0.25);
    if (geometry > GEOM_TYPE_FACINGLEAF)
        geometry -= 2;
    if (geometry <= GEOM_TYPE_FROND)
        return;

    // Fastest is the shader's default wind variant (no declared wind-quality
    // keyword). It is bound only to the authored distant 3D leaf materials.
    // Keep a soft hemispherical frame there without rebuilding an ellipsoid.
    #if !defined(_WINDQUALITY_NONE) && !defined(_WINDQUALITY_FAST) && \
        !defined(_WINDQUALITY_BETTER) && !defined(_WINDQUALITY_BEST) && \
        !defined(_WINDQUALITY_PALM)
        input.normal = AarisUnitOr(lerp(input.normal, float3(0.0, 1.0, 0.0), 0.62),
            float3(0.0, 1.0, 0.0));
        #if defined(EFFECT_BUMP)
            input.tangent.xyz = AarisCanopyTangentOS(input.tangent.xyz, input.normal);
        #endif
        return;
    #endif

    float3 anchor = float3(input.texcoord1.zw, input.texcoord2.w);
    float3 gradient = float3(anchor.x, max(0.12, abs(anchor.y) * 0.08), anchor.z);
    #if defined(ENABLE_WIND) && !defined(_WINDQUALITY_NONE)
        // Native inverse mesh height is independent of instance scale/LOD.
        // A short, broad cypress gets a rounder crown than a tall pine.
        float inverseHeight = _ST_WindGlobal.z;
        if (inverseHeight > 0.00001)
            gradient.y = (anchor.y - 0.60 / inverseHeight) *
                (0.72 * saturate(7.0 * inverseHeight));
    #endif
    gradient.y = max(gradient.y, -0.55 * max(abs(gradient.x), abs(gradient.z)));
    input.normal = AarisVolumeNormalOS(input.normal, gradient, 0.72);
    #if defined(EFFECT_BUMP)
        input.tangent.xyz = AarisCanopyTangentOS(input.tangent.xyz, input.normal);
    #endif
}
#endif

void AarisInitializeLitGeometry(inout SpeedTreeVertexInput input)
{
    #if defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD) && defined(_WINDQUALITY_FAST)
        // Fast flutter must rotate the final canopy frame with the card.
        AarisTreeCanopyFrame(input);
    #endif
    InitializeData(input, unity_LODFade.x);
    #if defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD) && !defined(_WINDQUALITY_FAST)
        // Unity's higher wind tiers use the original normal to move vertices.
        AarisTreeCanopyFrame(input);
    #endif
}

#if !defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
float AarisBarkRestHeightWS(float3 positionOS)
{
    return max(dot(UNITY_MATRIX_M[1].xyz, positionOS), 0.0);
}

half AarisBarkRootContact(float heightWS)
{
    half contact = (half)saturate(1.0 - heightWS * 0.76923077);
    return contact * contact * (3.0h - 2.0h * contact);
}

half AarisBarkCanopyAO(float heightOS, float heightWS)
{
    float normalizedHeight = heightWS * 0.14;
    #if defined(ENABLE_WIND) && !defined(_WINDQUALITY_NONE)
        UNITY_BRANCH if (_ST_WindGlobal.z > 0.00001)
            normalizedHeight = heightOS * _ST_WindGlobal.z;
    #endif
    // Bake a soft, broad canopy shadow into the existing bark AO channel.
    return 1.0h - 0.18h * (half)smoothstep(0.25, 0.70, normalizedHeight);
}

#if defined(EFFECT_BUMP)
half3 AarisBarkRelief(half3 normalTS, half rootContact)
{
    normalTS.xy *= half2(1.50h, 1.30h) - 0.20h * rootContact;
    return normalTS;
}
#endif
#endif

SpeedTreeVertexOutput SpeedTree8Vert(SpeedTreeVertexInput input)
{
    SpeedTreeVertexOutput output = (SpeedTreeVertexOutput)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    #if !defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
        // Read the same rest pose in Forward, GBuffer and DepthNormals.
        float barkHeightWS = AarisBarkRestHeightWS(input.vertex.xyz);
        half barkAO = AarisBarkCanopyAO(input.vertex.y, barkHeightWS);
    #endif

    AarisInitializeLitGeometry(input);

    output.uv = input.texcoord.xy;
    output.color = input.color;

    #if defined(EFFECT_BILLBOARD)
        // InitializeData collapsed every corner of the rejected atlas face.
        // Keep its pivot position and skip the remaining lighting inputs.
        UNITY_BRANCH if (input.color.a == 0.0)
        {
            output.clipPos = TransformObjectToHClip(input.vertex.xyz);
            return output;
        }
    #endif

    // The canopy and its atlas share the same per-instance hue and forest
    // palette. The blue channel carries either that palette or bark contact.
    #if defined(EFFECT_HUE_VARIATION) || defined(EFFECT_SUBSURFACE)
        float2 treePivotXZ = float2(UNITY_MATRIX_M[0].w, UNITY_MATRIX_M[2].w);
        float seed = frac(dot(treePivotXZ, float2(0.1031, 0.11369)));
        float hueVariationAmount = frac(seed * (seed + 17.17));
        #if defined(EFFECT_HUE_VARIATION)
            output.color.g = (half)saturate(hueVariationAmount * _HueVariationColor.a);
        #endif
    #endif

    #if defined(EFFECT_SUBSURFACE)
        float forestTone = hueVariationAmount * 0.62 + AarisForestMacroTone(treePivotXZ) * 0.38;
        // Fastest distant mesh variants and billboards use the same mean.
        #if !defined(EFFECT_BILLBOARD) && (defined(_WINDQUALITY_NONE) || defined(_WINDQUALITY_FAST) || \
            defined(_WINDQUALITY_BETTER) || defined(_WINDQUALITY_BEST) || defined(_WINDQUALITY_PALM))
            float3 leafAnchorOS = float3(input.texcoord1.zw, input.texcoord2.w);
            float leafSeed = frac(seed + dot(leafAnchorOS, float3(0.173, 0.117, 0.137)));
            float leafTone = frac(leafSeed * (leafSeed + 17.17));
            float crownExposure = 0.5;
            #if defined(ENABLE_WIND) && !defined(_WINDQUALITY_NONE)
                UNITY_BRANCH if (_ST_WindGlobal.z > 0.00001)
                    crownExposure = saturate(leafAnchorOS.y * _ST_WindGlobal.z);
            #endif
            float2 eyeOffset = treePivotXZ - GetCameraPositionWS().xz;
            float stayNear = 1.0 - smoothstep(35.0 * 35.0, 75.0 * 75.0, dot(eyeOffset, eyeOffset));
            forestTone += ((leafTone - 0.5) * 0.48 + (crownExposure - 0.5) * 0.44) * stayNear;
        #endif
        output.color.b = (half)saturate(forestTone);
    #elif !defined(EFFECT_BILLBOARD)
        output.color.b = AarisBarkRootContact(barkHeightWS);
        output.color.r *= barkAO;
    #endif

    VertexPositionInputs vertexInput = GetVertexPositionInputs(input.vertex.xyz);
    half3 normalWS = TransformObjectToWorldNormal(input.normal);

    #if defined(AARIS_VERTEX_SKY)
        // Additional lights are disabled for this variant. Carry the
        // hemisphere in their existing interpolator instead.
        half3 vertexLight = SampleSH(normalWS);
    #else
        half3 vertexLight = VertexLighting(vertexInput.positionWS, normalWS);
    #endif
    half fogFactor = 0.0;
    #if !defined(_FOG_FRAGMENT)
    fogFactor = ComputeFogFactor(vertexInput.positionCS.z);
    #endif
    output.fogFactorAndVertexLight = half4(fogFactor, vertexLight);

    float3 viewDirWS = GetWorldSpaceNormalizeViewDir(vertexInput.positionWS);

    #ifdef EFFECT_BUMP
        real sign = input.tangent.w * GetOddNegativeScale();
        output.normalWS.xyz = normalWS;
        output.tangentWS.xyz = TransformObjectToWorldDir(input.tangent.xyz);
        output.bitangentWS.xyz = cross(output.normalWS.xyz, output.tangentWS.xyz) * sign;

        // View dir packed in w.
        output.normalWS.w = viewDirWS.x;
        output.tangentWS.w = viewDirWS.y;
        output.bitangentWS.w = viewDirWS.z;
    #else
        output.normalWS = normalWS;
        output.viewDirWS = viewDirWS;
    #endif

    output.positionWS = vertexInput.positionWS;

    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        output.shadowCoord = GetShadowCoord(vertexInput);
    #endif

    output.clipPos = vertexInput.positionCS;

    OUTPUT_SH4(vertexInput.positionWS, normalWS, viewDirWS, output.vertexSH, output.probeOcclusion);

    return output;
}

SpeedTreeVertexDepthOutput SpeedTree8VertDepth(SpeedTreeVertexInput input)
{
    SpeedTreeVertexDepthOutput output = (SpeedTreeVertexDepthOutput)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    // handle speedtree wind and lod
    InitializeData(input, unity_LODFade.x);
    output.uv = input.texcoord.xy;
    output.color = input.color;

    VertexPositionInputs vertexInput = GetVertexPositionInputs(input.vertex.xyz);

#ifdef SHADOW_CASTER
    half3 normalWS = TransformObjectToWorldNormal(input.normal);

#if _CASTING_PUNCTUAL_LIGHT_SHADOW
    float3 lightDirectionWS = normalize(_LightPosition - vertexInput.positionWS);
#else
    float3 lightDirectionWS = _LightDirection;
#endif

    float4 positionCS = TransformWorldToHClip(ApplyShadowBias(vertexInput.positionWS, normalWS, lightDirectionWS));
    output.clipPos = positionCS;
#else
    output.clipPos = vertexInput.positionCS;
#endif

    return output;
}

void InitializeInputData(SpeedTreeFragmentInput input, half3 normalTS, out InputData inputData)
{
    inputData = (InputData)0;

    inputData.positionWS = input.interpolated.positionWS.xyz;
    inputData.positionCS = input.interpolated.clipPos;

#ifdef EFFECT_BUMP
    inputData.normalWS = TransformTangentToWorld(normalTS, half3x3(input.interpolated.tangentWS.xyz, input.interpolated.bitangentWS.xyz, input.interpolated.normalWS.xyz));
    inputData.normalWS = NormalizeNormalPerPixel(inputData.normalWS);
    inputData.viewDirectionWS = half3(input.interpolated.normalWS.w, input.interpolated.tangentWS.w, input.interpolated.bitangentWS.w);
#else
    inputData.normalWS = NormalizeNormalPerPixel(input.interpolated.normalWS * normalTS.z);
    inputData.viewDirectionWS = input.interpolated.viewDirWS;
#endif

    inputData.viewDirectionWS = SafeNormalize(inputData.viewDirectionWS);

    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        inputData.shadowCoord = input.interpolated.shadowCoord;
    #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
        inputData.shadowCoord = TransformWorldToShadowCoord(inputData.positionWS);
    #else
        inputData.shadowCoord = float4(0, 0, 0, 0);
    #endif

    inputData.fogCoord = InitializeInputDataFog(float4(input.interpolated.positionWS, 1.0), input.interpolated.fogFactorAndVertexLight.x);
    inputData.vertexLighting = input.interpolated.fogFactorAndVertexLight.yzw;
    inputData.shadowMask = half4(1, 1, 1, 1);
#if !defined(LIGHTMAP_ON) && (defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2))
    inputData.bakedGI = SAMPLE_GI(input.interpolated.vertexSH,
        GetAbsolutePositionWS(inputData.positionWS),
        inputData.normalWS,
        inputData.viewDirectionWS,
        inputData.positionCS.xy,
        input.interpolated.probeOcclusion,
        inputData.shadowMask);
#else
    inputData.bakedGI = SAMPLE_GI(NOT_USED, input.interpolated.vertexSH, inputData.normalWS);
#endif

    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.interpolated.clipPos);

    #if defined(DEBUG_DISPLAY) && !defined(LIGHTMAP_ON)
    inputData.vertexSH = input.interpolated.vertexSH;
    #if defined(USE_APV_PROBE_OCCLUSION)
    inputData.probeOcclusion = input.interpolated.probeOcclusion;
    #endif
    #endif

    #if defined(_NORMALMAP)
    inputData.tangentToWorld = half3x3(input.interpolated.tangentWS.xyz, input.interpolated.bitangentWS.xyz, input.interpolated.normalWS.xyz);
    #endif
}

// Vertex AO and atlas AO can both describe the same cavity. Approximate a
// second bounce there using only light already provided by the environment.
// Unit visibility keeps its value and slope, and no light is emitted at night.
half AarisTreeIndirectVisibility(half occlusion, half bounce)
{
    half cavity = 1.0h - occlusion;
    return occlusion + bounce * cavity * cavity;
}

#if defined(EFFECT_SUBSURFACE)
half AarisLeafIndirectVisibility(half occlusion)
{
    return AarisTreeIndirectVisibility(occlusion, 0.26h);
}

// One bounded sun-angle lobe for every leaf LOD. Wind quality is vertex-only,
// so fragment lighting must not branch on it. Reuse N.L for the golden edge.
half3 AarisLeafSun(half3 normalWS, half3 viewDirectionWS, Light light, half occlusion, half coverage)
{
    half ndl = dot(normalWS, light.direction);
    half back = saturate(0.5h - 0.5h * ndl);
    half back2 = back * back;
    half rim = 1.0h - saturate(abs(ndl));
    half sunEdge = 0.047h * rim * rim * (0.35h + 0.65h * back);
    // The distant mesh and billboard share the same cheap, shadowed lobe.
    half transmit = 0.253h * back2 + 0.008h * back;
    #if !defined(EFFECT_BILLBOARD) && !defined(AARIS_FAR_CANOPY)
        UNITY_BRANCH if (_WindQuality >= 1.5h)
        {
            half viewBack = saturate(-dot(viewDirectionWS, light.direction));
            // Concentrate transmission around the actual sun direction.
            // The former 78% view-independent floor lit thick, front-viewed
            // cards almost as strongly as backlit leaves and flattened crowns.
            // Retain a small broad lobe, with the same peak and no new sample.
            half viewLobe = 0.50h + 0.50h * viewBack * viewBack * viewBack;
            half viewRim = 1.0h - saturate(abs(dot(normalWS, viewDirectionWS)));
            // Surviving antialiased texels already carry coverage. Bias the
            // thin edge without expanding the cutout or resampling the atlas.
            half thinEdge = saturate((0.94h - coverage) * 1.65h);
            half viewEdge = max(viewRim * viewRim, thinEdge);
            transmit = 0.33h * back2 * viewLobe
                + 0.048h * viewEdge * back * (0.65h + 0.35h * viewBack);
        }
    #endif
    half visibility = saturate(light.distanceAttenuation) * light.shadowAttenuation;
    // The directional light and the atlas already carry the warm component.
    half3 warmSunTint = half3(.925h, 1.02h, .985h);
    // Reuse authored canopy AO as thickness: dark inner clusters transmit
    // less than exposed tips. Keep the same exposed-leaf peak and a bounded
    // floor so coarse LODs cannot collapse to black silhouettes.
    return light.color * warmSunTint * ((transmit + sunEdge) * visibility * (0.38h + 0.62h * occlusion));
}

half3 AarisLeafTransmissionColor(half3 albedo)
{
    half3 leafColor = albedo * _SubsurfaceColor.rgb;
    #if defined(EFFECT_BILLBOARD)
        // The atlas also contains branches. Suppress transmission on its
        // brown texels using the albedo already sampled for regular lighting.
        leafColor *= saturate(0.62h + 7.0h * (albedo.g - albedo.r));
    #endif
    return leafColor;
}

half3 AarisLeafSky(half3 normalWS, half3 bakedGI, half occlusion)
{
    half up = saturate(normalWS.y * 0.5h + 0.5h);
    half3 hemiTint = lerp(half3(1.095h, 1.05h, 0.98h),
                          half3(0.93h, 1.0h, 1.07h), up);
    half hemiStrength = 0.17h + 0.07h * up;
    return bakedGI * hemiTint * (_SubsurfaceIndirect * hemiStrength * occlusion);
}

#if !defined(GBUFFER)
// Match URP 17.3's PBR light accumulation. The leaf lobe shares the main
// Light already carrying the shadow, AO and cookie used by the lit surface.
half4 AarisForwardLeafPBR(InputData inputData, SurfaceData surfaceData, half coverage)
{
    #if defined(_SPECULARHIGHLIGHTS_OFF)
        const bool specularHighlightsOff = true;
    #else
        const bool specularHighlightsOff = false;
    #endif

    BRDFData brdfData;
    InitializeBRDFData(surfaceData, brdfData);

    #if defined(DEBUG_DISPLAY)
        half4 debugColor;
        if (CanDebugOverrideOutputColor(inputData, surfaceData, brdfData, debugColor))
            return debugColor;
    #endif

    BRDFData clearCoat = CreateClearCoatBRDFData(surfaceData, brdfData);
    half4 shadowMask = CalculateShadowMask(inputData);
    // Let URP apply screen-space contact occlusion after the canopy response.
    // Keep the original thickness signal for transmission of direct sunlight.
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData.normalizedScreenSpaceUV,
        AarisLeafIndirectVisibility(surfaceData.occlusion));
    uint meshRenderingLayers = GetMeshRenderingLayer();
    Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);
    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI);

    LightingData lighting = CreateLightingData(inputData, surfaceData);
    lighting.giColor = GlobalIllumination(brdfData, clearCoat, surfaceData.clearCoatMask,
        inputData.bakedGI, aoFactor.indirectAmbientOcclusion, inputData.positionWS,
        inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);

    half3 leafColor = AarisLeafTransmissionColor(surfaceData.albedo);
    lighting.giColor += leafColor * AarisLeafSky(inputData.normalWS, inputData.bakedGI, aoFactor.indirectAmbientOcclusion);
    #if defined(_LIGHT_LAYERS)
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
    #endif
    {
        lighting.mainLightColor = LightingPhysicallyBased(brdfData, clearCoat, mainLight,
            inputData.normalWS, inputData.viewDirectionWS, surfaceData.clearCoatMask, specularHighlightsOff);
        lighting.mainLightColor += leafColor * AarisLeafSun(inputData.normalWS, inputData.viewDirectionWS, mainLight, surfaceData.occlusion, coverage);
    }

    #if defined(_ADDITIONAL_LIGHTS)
        #if USE_CLUSTER_LIGHT_LOOP
        [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
        {
            CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
            Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
            #if defined(_LIGHT_LAYERS)
            if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
            #endif
                lighting.additionalLightsColor += LightingPhysicallyBased(brdfData, clearCoat, light,
                    inputData.normalWS, inputData.viewDirectionWS, surfaceData.clearCoatMask, specularHighlightsOff);
        }
        #endif

        uint pixelLightCount = GetAdditionalLightsCount();
        LIGHT_LOOP_BEGIN(pixelLightCount)
            Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
            #if defined(_LIGHT_LAYERS)
            if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
            #endif
                lighting.additionalLightsColor += LightingPhysicallyBased(brdfData, clearCoat, light,
                    inputData.normalWS, inputData.viewDirectionWS, surfaceData.clearCoatMask, specularHighlightsOff);
        LIGHT_LOOP_END
    #endif

    #if defined(_ADDITIONAL_LIGHTS_VERTEX)
        lighting.vertexLightingColor += inputData.vertexLighting * brdfData.diffuse;
    #endif

    half4 color = CalculateFinalColor(lighting, surfaceData.alpha);
    #if REAL_IS_HALF
        color = min(color, HALF_MAX);
    #endif
    return color;
}
#endif
#endif

#ifdef GBUFFER
GBufferFragOutput SpeedTree8Frag(SpeedTreeFragmentInput input)
#else
half4 SpeedTree8Frag(SpeedTreeFragmentInput input) : SV_Target
#endif
{
    UNITY_SETUP_INSTANCE_ID(input.interpolated);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input.interpolated);

    float2 uv = input.interpolated.uv;
    half4 diffuse = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_MainTex, sampler_MainTex)) * _Color;

    half alpha = diffuse.a * input.interpolated.color.a;
    alpha = AlphaDiscard(alpha, 0.3333);

    #ifdef LOD_FADE_CROSSFADE
        LODFadeCrossFade(input.interpolated.clipPos);
    #endif

    half3 albedo = diffuse.rgb;
    half3 emission = 0;
    half metallic = 0;
    half smoothness = 0;
    half occlusion = 0;
    half3 specular = 0;

    // hue variation
    #ifdef EFFECT_HUE_VARIATION
        half3 shiftedColor = lerp(albedo, _HueVariationColor.rgb, input.interpolated.color.g);

        // preserve vibrance
        half maxBase = max(albedo.r, max(albedo.g, albedo.b));
        half newMaxBase = max(shiftedColor.r, max(shiftedColor.g, shiftedColor.b));
        // Near-black cutout texels can otherwise produce 0 / 0 (NaN).
        // Preserve the authored hue response with one cheap safe denominator;
        // no new samples, interpolators, shader variants or passes.
        maxBase /= max(newMaxBase, 0.0001h);
        maxBase = maxBase * 0.5h + 0.5h;
        shiftedColor.rgb *= maxBase;

        albedo = saturate(shiftedColor);
    #endif

    #if defined(EFFECT_SUBSURFACE)
        half leafDetail = input.interpolated.color.b - 0.5h;
        // Olive atlases, especially pine needles, have almost no blue.
        // Retain local light/dark detail and add a little of the green
        // reflectance to blue so sunlit needles do not turn chartreuse.
        half3 canopy = albedo * half3(.422h + leafDetail * 0.173h,
                                      1.365h + leafDetail * .120h,
                                      1.27h - leafDetail * .105h);
        canopy.b += .084h * canopy.g;
        #if defined(EFFECT_BILLBOARD)
            // Only the atlas contains both crown and trunk. Leave brown
            // stem texels alone using the colour we already fetched.
            half foliage = saturate(.90h + 12.0h * (albedo.g - .94h * albedo.r));
            #if defined(AARIS_FAR_CANOPY) && defined(EFFECT_BILLBOARD)
                // Match the mobile mesh without changing the bark mask, cutout,
                // ambient reflection or the full material lighting path.
                canopy *= _AarisMobileAtlasGain.rgb;
            #endif
            albedo = lerp(albedo, canopy, foliage);
        #else
            // The mesh uses separate bark and leaf materials. Bring
            // olive needles closer to the green of the matching atlas
            // without saturating the cooler foliage or tinting bark.
            half olive = saturate(8.0h * (albedo.r - 0.8h * albedo.g));
            albedo = canopy * (1.0h + olive * half3(-.14h, .09h, .04h));
        #endif
    #endif

    #if !defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
        half rootContact = saturate(input.interpolated.color.b);
    #endif

#if defined(AARIS_FAR_CANOPY)
    // One colour/coverage lookup for distant mesh leaves and the last atlas.
    // Preserve the same leaf transmission, colour grading, ambient occlusion,
    // shadow coordinates and fog as the detailed material. The simple path
    // needs no tangent-space normal, packed surface map or PBR evaluation.
    half3 n = NormalizeNormalPerPixel(input.interpolated.normalWS.xyz);
    half3 sky = input.interpolated.fogFactorAndVertexLight.yzw;
    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        float4 shadow = input.interpolated.shadowCoord;
    #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
        float4 shadow = TransformWorldToShadowCoord(input.interpolated.positionWS);
    #else
        float4 shadow = 0;
    #endif
    Light sun = GetMainLight(shadow);
    half direct = saturate(dot(n, sun.direction));
    #if defined(EFFECT_BILLBOARD)
        // Average the rounded crown's lit and shaded sides so a rotating
        // card never goes flat black at grazing incidence.
        direct = lerp(direct, saturate(0.25h + 0.35h * sun.direction.y), 0.40h);
    #endif
    half ao = saturate(input.interpolated.color.r * 0.93h);
    half indirect = AarisLeafIndirectVisibility(ao);
    half3 sunlight = sun.color * (direct * sun.distanceAttenuation * sun.shadowAttenuation);
    half3 transmission = AarisLeafSun(n, half3(0, 0, 0), sun, ao, diffuse.a) +
        AarisLeafSky(n, sky, indirect);
    half3 lit = (0.96h * albedo) * (sky * indirect + sunlight) +
        AarisLeafTransmissionColor(albedo) * transmission;
    // Keep the mobile environment reflection without a probe or packed
    // surface lookup. At smoothness .20 the two-sided leaf cards average
    // (1 + 1/15) / 2 for (1 - saturate(N.V))^4 over projected area.
    // (.04 + .20 * 8/15) / (1 + .8^4) = .104. The atlas represents that
    // same canopy, so its reflection must not follow the rotating quad.
    lit += _GlossyEnvironmentColor.rgb * (0.104h * indirect);
    half fog = InitializeInputDataFog(float4(input.interpolated.positionWS, 1.0),
        input.interpolated.fogFactorAndVertexLight.x);
    return half4(MixFog(lit, fog), OutputAlpha(alpha, _Surface));
#else
    // normal
    #ifdef EFFECT_BUMP
        half3 normalTs = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap));
        #if defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
            normalTs.xy *= 0.74h; // Preserve leaf texture detail without plastic card highlights.
        #elif !defined(EFFECT_BILLBOARD)
            normalTs = AarisBarkRelief(normalTs, rootContact);
        #endif
    #else
        half3 normalTs = half3(0, 0, 1);
    #endif

    // flip normal on backsides
    #if defined(EFFECT_BACKSIDE_NORMALS) && (!defined(EFFECT_SUBSURFACE) || defined(EFFECT_BILLBOARD))
        normalTs.z = IS_FRONT_VFACE(input.facing, normalTs.z, -normalTs.z);
    #endif

    // adjust billboard normals to improve GI and matching
    #ifdef EFFECT_BILLBOARD
        // Doubling the slope amplified subpixel highlights on the atlas.
        normalTs.z *= 0.8h;
        normalTs = normalize(normalTs);
    #endif

    // extra
    #if defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD) && !defined(EFFECT_BUMP) && defined(EFFECT_EXTRA_TEX)
        // The distant 3D leaf materials use vertex normals. Retain their
        // baked vertex occlusion and the average roughness of the six
        // packed maps without fetching subpixel specular detail.
        smoothness = 0.20h;
        occlusion = 0.93h * input.interpolated.color.r;
    #elif defined(EFFECT_EXTRA_TEX)
        half4 extra = tex2D(_ExtraTex, uv);
        smoothness = extra.r;
        metallic = extra.g;
        occlusion = extra.b * input.interpolated.color.r;
    #else
        smoothness = _Glossiness;
        metallic = _Metallic;
        occlusion = input.interpolated.color.r;
    #endif

    #if !defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
        // Pigment picks out damp bark crevices with the existing packed AO.
        // Preserve dry, rough ridges farther from the soil.
        half moss = rootContact * saturate(1.25h - occlusion);
        albedo *= 1.0h - rootContact * half3(0.13h, 0.12h, 0.16h)
            - moss * half3(0.12h, 0.025h, 0.17h);
        occlusion *= 1.0h - 0.20h * rootContact;
        smoothness *= 0.80h - 0.12h * rootContact;
    #endif
    #if defined(EFFECT_SUBSURFACE)
        // Leaves are dielectric. Keep wet/waxy highlights bounded by the
        // existing roughness texture instead of reflecting like bright plastic.
        metallic = 0.0h;
        smoothness = min(smoothness, 0.48h);
    #endif
    occlusion = saturate(occlusion);
    #if !defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
        // Leave the trunk grounded where it meets the soil.
        occlusion = AarisTreeIndirectVisibility(occlusion, 0.18h - 0.12h * rootContact);
    #endif
    InputData inputData;
    InitializeInputData(input, normalTs, inputData);
    SETUP_DEBUG_TEXTURE_DATA(inputData, input.interpolated.uv);

#if defined(GBUFFER)
    // Reuse the deferred GI light for sun transmission, too.
    Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
    // in LitForwardPass GlobalIllumination (and temporarily LightingPhysicallyBased) are called inside UniversalFragmentPBR
    // in Deferred rendering we store the sum of these values (and of emission as well) in the GBuffer
    BRDFData brdfData;
    InitializeBRDFData(albedo, metallic, specular, smoothness, alpha, brdfData);

    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI, inputData.shadowMask);
    #if defined(EFFECT_SUBSURFACE)
        half3 transmittedSun = AarisLeafSun(inputData.normalWS, inputData.viewDirectionWS, mainLight, occlusion, diffuse.a);
        occlusion = AarisLeafIndirectVisibility(occlusion);
        emission = AarisLeafTransmissionColor(albedo) *
            (transmittedSun + AarisLeafSky(inputData.normalWS, inputData.bakedGI, occlusion));
    #endif
    half3 color = GlobalIllumination(brdfData, (BRDFData)0, 0, inputData.bakedGI, occlusion, inputData.positionWS,
                                     inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);

    return PackGBuffersBRDFData(brdfData, inputData, smoothness, emission + color, occlusion);

#else
    SurfaceData surfaceData;

    surfaceData.albedo = albedo;
    surfaceData.specular = specular;
    surfaceData.metallic = metallic;
    surfaceData.smoothness = smoothness;
    surfaceData.normalTS = normalTs;
    surfaceData.emission = emission;
    surfaceData.occlusion = occlusion;
    surfaceData.alpha = alpha;
    surfaceData.clearCoatMask = 0;
    surfaceData.clearCoatSmoothness = 1;

#if defined(DEBUG_DISPLAY)
    inputData.uv = uv;
#endif

    #if defined(EFFECT_SUBSURFACE)
        half4 color = AarisForwardLeafPBR(inputData, surfaceData, diffuse.a);
    #else
        half4 color = UniversalFragmentPBR(inputData, surfaceData);
    #endif

    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    color.a = OutputAlpha(color.a, _Surface);

    return color;

#endif
#endif // AARIS_FAR_CANOPY
}

half4 SpeedTree8FragDepth(SpeedTreeVertexDepthOutput input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    float2 uv = input.uv;
    half4 diffuse = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_MainTex, sampler_MainTex)) * _Color;

    half alpha = diffuse.a * input.color.a;
    AlphaDiscard(alpha, 0.3333);

    #ifdef LOD_FADE_CROSSFADE
        LODFadeCrossFade(input.clipPos);
    #endif

    #if defined(SCENESELECTIONPASS)
        // We use depth prepass for scene selection in the editor, this code allow to output the outline correctly
        return half4(_ObjectId, _PassValue, 1.0, 1.0);
    #else
        return half4(input.clipPos.z, 0, 0, 0);
    #endif
}

SpeedTreeVertexDepthNormalOutput SpeedTree8VertDepthNormal(SpeedTreeVertexInput input)
{
    SpeedTreeVertexDepthNormalOutput output = (SpeedTreeVertexDepthNormalOutput)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    #if !defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
        half rootContact = AarisBarkRootContact(AarisBarkRestHeightWS(input.vertex.xyz));
    #endif
    AarisInitializeLitGeometry(input);
    output.uv = input.texcoord.xy;
    output.color = input.color;

    #if defined(EFFECT_BILLBOARD)
        // InitializeData collapsed every corner of the rejected atlas face.
        // Keep its pivot position and skip the remaining lighting inputs.
        UNITY_BRANCH if (input.color.a == 0.0)
        {
            output.clipPos = TransformObjectToHClip(input.vertex.xyz);
            return output;
        }
    #endif
    #if !defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
        output.color.b = rootContact;
    #endif

    VertexPositionInputs vertexInput = GetVertexPositionInputs(input.vertex.xyz);
    half3 normalWS = TransformObjectToWorldNormal(input.normal);
    #ifdef EFFECT_BUMP
        real sign = input.tangent.w * GetOddNegativeScale();
        output.normalWS.xyz = normalWS;
        output.tangentWS.xyz = TransformObjectToWorldDir(input.tangent.xyz);
        output.bitangentWS.xyz = cross(output.normalWS.xyz, output.tangentWS.xyz) * sign;
    #else
        output.normalWS = normalWS;
    #endif

    output.clipPos = vertexInput.positionCS;
    return output;
}

half4 SpeedTree8FragDepthNormal(SpeedTreeDepthNormalFragmentInput input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input.interpolated);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input.interpolated);

    float2 uv = input.interpolated.uv;
    half4 diffuse = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_MainTex, sampler_MainTex)) * _Color;

    half alpha = diffuse.a * input.interpolated.color.a;
    AlphaDiscard(alpha, 0.3333);

    #ifdef LOD_FADE_CROSSFADE
        LODFadeCrossFade(input.interpolated.clipPos);
    #endif

    // normal
    #if defined(EFFECT_BUMP)
        half3 normalTs = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap));
        #if defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BILLBOARD)
            normalTs.xy *= 0.74h;
        #elif !defined(EFFECT_BILLBOARD)
            half rootContact = saturate(input.interpolated.color.b);
            normalTs = AarisBarkRelief(normalTs, rootContact);
        #endif
    #else
        half3 normalTs = half3(0, 0, 1);
    #endif

    // Same two-sided canopy basis as ForwardLit; non-leaf cards still flip.
    #if defined(EFFECT_BACKSIDE_NORMALS) && (!defined(EFFECT_SUBSURFACE) || defined(EFFECT_BILLBOARD))
        normalTs.z = IS_FRONT_VFACE(input.facing, normalTs.z, -normalTs.z);
    #endif

    // adjust billboard normals to improve GI and matching
    #if defined(EFFECT_BILLBOARD)
        // Doubling the slope amplified subpixel highlights on the atlas.
        normalTs.z *= 0.8h;
        normalTs = normalize(normalTs);
    #endif

    #if defined(EFFECT_BUMP)
        float3 normalWS = TransformTangentToWorld(normalTs, half3x3(input.interpolated.tangentWS.xyz, input.interpolated.bitangentWS.xyz, input.interpolated.normalWS.xyz));
        return half4(NormalizeNormalPerPixel(normalWS), 0.0h);
    #else
        return half4(NormalizeNormalPerPixel(input.interpolated.normalWS * normalTs.z), 0.0h);
    #endif
}

#endif
