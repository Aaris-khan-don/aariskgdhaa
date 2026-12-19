#ifndef AARIS_LEAF_MOTION_INCLUDED
#define AARIS_LEAF_MOTION_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#if !defined(AARIS_LEAF_DEPTH_PASS)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#endif

#define AARIS_LEAF_CAPACITY 32

TEXTURE2D(_BaseMap);
SAMPLER(sampler_BaseMap);

CBUFFER_START(UnityPerMaterial)
    half4 _Color;
    half _Cutoff;
    float4 _LeafOrigin[AARIS_LEAF_CAPACITY];
    float4 _LeafInitial[AARIS_LEAF_CAPACITY];
    float4 _LeafTerminal[AARIS_LEAF_CAPACITY];
    float4 _LeafContact[AARIS_LEAF_CAPACITY];
    float4 _LeafNormal[AARIS_LEAF_CAPACITY];
    float4 _LeafMotion[AARIS_LEAF_CAPACITY];
    float4 _LeafUV[AARIS_LEAF_CAPACITY];
    float4 _LeafLaunch[AARIS_LEAF_CAPACITY];
    float4 _LeafHeading[AARIS_LEAF_CAPACITY];
    float4 _LeafCarry[AARIS_LEAF_CAPACITY];
CBUFFER_END

struct AarisLeafAttributes
{
    float3 positionOS : POSITION;
    float2 uv : TEXCOORD0;
    float slot : TEXCOORD1;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct AarisLeafVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv : TEXCOORD0;
    half fade : TEXCOORD1;
    UNITY_VERTEX_OUTPUT_STEREO
#if !defined(AARIS_LEAF_DEPTH_PASS)
    half3 normalWS : TEXCOORD2;
    half2 fogAndTone : TEXCOORD3;
    float4 shadowCoord : TEXCOORD4;
#endif
};

// Keep these position operations in step with AarisLeafMotion.cs.
float AarisLeafWave(float cycles)
{
    float waveTriangle = 1.0 - abs(2.0 * frac(cycles) - 1.0);
    return 2.0 * waveTriangle * waveTriangle * (3.0 - 2.0 * waveTriangle) - 1.0;
}

float3 AarisLeafPosition(float3 origin, float3 initial, float3 terminal,
    float drag, float4 motion, float3 along, float t)
{
    float d = t / (1.0 + drag * t);
    float3 position = origin + terminal * t + (initial - terminal) * d;
    float3 across = float3(-along.z, 0.0, along.x);
    float t2 = t * t;
    float attack = t2 / (t2 + 0.1225);
    float phase = motion.x * 7.23;
    float sway = AarisLeafWave(t * motion.z + phase);
    float drift = AarisLeafWave(t * (motion.z * 0.73) + phase * 1.71);
    return position + (across * sway + along * (0.25 * drift)) * (motion.y * attack);
}

float3 AarisLeafSafeNormal(float3 value)
{
    float squared = dot(value, value);
    return squared > 0.00001 ? value * rsqrt(squared) : float3(0, 1, 0);
}

float3 AarisLeafRotate(float3 value, float4 q)
{
    return value + 2.0 * cross(q.xyz, cross(q.xyz, value) + q.w * value);
}

void AarisLeafFrame(float3 sourceNormal, float3 groundNormal, float3 relativeVelocity,
    float drag, float4 motion, float t, float settle, out float3 right, out float3 up,
    out float3 normal)
{
    normal = AarisLeafSafeNormal(sourceNormal);
    float3 reference = abs(normal.y) < 0.95 ? float3(0, 1, 0) : float3(1, 0, 0);
    right = AarisLeafSafeNormal(cross(reference, normal));
    up = cross(normal, right);

    float seed = motion.x;
    float spinSign = seed < 0.5 ? -1.0 : 1.0;
    float impulse = saturate(dot(relativeVelocity, relativeVelocity) * (1.0 / 64.0));
    float dragCurve = t / (1.0 + drag * t);
    float t2 = t * t;
    float attack = t2 / (t2 + 0.1225);
    float yaw = spinSign * (0.35 + seed * 0.7) * t + spinSign * impulse * 8.0 * dragCurve;
    float tumbleRate = seed >= (2.0 / 3.0) ? spinSign * 1.8 : 0.0;
    float pitch = tumbleRate * t + attack * 0.65 *
        AarisLeafWave(t * motion.z + seed * 7.23) + spinSign * impulse * 5.0 * dragCurve;
    float sy, cy, sp, cp;
    sincos(yaw, sy, cy);
    sincos(pitch, sp, cp);
    float3 yawRight = right * cy + up * sy;
    float3 yawUp = up * cy - right * sy;
    right = yawRight;
    up = yawUp * cp + normal * sp;
    normal = normal * cp - yawUp * sp;

    // A normalized quaternion, not a lerp of possibly opposite normals/cards.
    // The explicit antipodal axis keeps every intermediate frame finite.
    groundNormal = AarisLeafSafeNormal(groundNormal);
    float cosine = clamp(dot(normal, groundNormal), -1.0, 1.0);
    float4 rotation = float4(cross(normal, groundNormal), 1.0 + cosine);
    if (cosine < -0.9999) rotation = float4(right, 0.0);
    rotation *= rsqrt(max(dot(rotation, rotation), 0.00001));
    rotation.xyz *= settle;
    rotation.w = lerp(1.0, rotation.w, settle);
    rotation *= rsqrt(max(dot(rotation, rotation), 0.00001));
    right = AarisLeafRotate(right, rotation);
    up = AarisLeafRotate(up, rotation);
    normal = AarisLeafRotate(normal, rotation);
}

AarisLeafVaryings AarisLeafVert(AarisLeafAttributes input)
{
    AarisLeafVaryings output = (AarisLeafVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    int slot = clamp((int)(input.slot + 0.5),
        0, AARIS_LEAF_CAPACITY - 1);
    float4 contact = _LeafContact[slot];
    float4 carry = _LeafCarry[slot];
    float age = carry.w;
    UNITY_BRANCH if (contact.w <= 0.0 || age < 0.0 || age >= contact.w)
    {
        // All four vertices share one finite point outside the clip volume.
        output.positionCS = float4(2.0, 2.0, 0.0, 1.0);
        return output;
    }

    float4 origin = _LeafOrigin[slot];
    float4 initial = _LeafInitial[slot];
    float4 terminal = _LeafTerminal[slot];
    float4 ground = _LeafNormal[slot];
    float4 motion = _LeafMotion[slot];
    float t = min(age, terminal.w);
    float3 center = age >= terminal.w ? contact.xyz :
        AarisLeafPosition(origin.xyz, initial.xyz, terminal.xyz, initial.w, motion, _LeafHeading[slot].xyz, t) + carry.xyz;
    // Test the visible card, including the taper at release and retirement.
    // A five-pixel long edge can still be a thin spray only a pixel wide.
    // Estimate the face-on area before the tumble so an edge-on turn cannot
    // repeatedly switch the leaf on and off. Contact uses its real size.
    float3 cameraDelta = GetCameraPositionWS() - center;
    float distanceSq = dot(cameraDelta, cameraDelta);
    float nearFade = smoothstep(0.64, 3.06, distanceSq);
    float endFade = smoothstep(0.0, 0.74, contact.w - age);
    float visibleSize = ground.w * nearFade * lerp(0.3, 1.0, endFade);
    float pixelsAtOneMetre = 0.5 * _ScaledScreenParams.y * abs(UNITY_MATRIX_P._m11) * visibleSize;
    float projectionSq = pixelsAtOneMetre * pixelsAtOneMetre;
    float footprintSq = projectionSq / max(lerp(distanceSq, 1.0, unity_OrthoParams.w), 0.01);
    float resolved = smoothstep(12.0, 24.0, footprintSq * motion.w);
    UNITY_BRANCH if (resolved <= 0.0)
    {
        output.positionCS = float4(2.0, 2.0, 0.0, 1.0);
        return output;
    }

    float4 launch = _LeafLaunch[slot];
    float flattenedAt = max(terminal.w, origin.w + 0.23);
    float settle = saturate(launch.w) * smoothstep(origin.w, flattenedAt, age);
    float3 right, up, normal;
    AarisLeafFrame(launch.xyz, ground.xyz, initial.xyz - terminal.xyz,
        initial.w, motion, t, settle, right, up, normal);
    float2 local = input.positionOS.xy * visibleSize;
    local.x *= motion.w;
    // Keep the card rigid while its lowest corner meets the verified tangent
    // plane. Once contact arrests the tumble, the normal blends to the slope.
    if (launch.w > 0.0)
    {
        float extent = abs(dot(right, ground.xyz)) * (0.5 * ground.w * motion.w) +
            abs(dot(up, ground.xyz)) * (0.5 * ground.w);
        float clearance = dot(center - contact.xyz, ground.xyz);
        center += ground.xyz * max(0.0, extent - clearance);
        // The CPU certifies the swept path above the surface. Once contact has
        // arrested tumble, close only the measured gap above the footprint.
        center.y -= (launch.w - 1.0) * smoothstep(flattenedAt, flattenedAt + 0.30, age);
    }
    float3 positionWS = center + right * local.x + up * local.y;

    output.positionCS = TransformWorldToHClip(positionWS);
    output.uv = _LeafUV[slot].xy + input.uv * _LeafUV[slot].zw;
    // Both passes erode the same authored silhouette as the leaf fades.
    output.fade = (half)(smoothstep(0.0, 0.08, age) * endFade * nearFade * resolved);
#if !defined(AARIS_LEAF_DEPTH_PASS)
    output.normalWS = (half3)normal;
    output.fogAndTone = half2(ComputeFogFactor(output.positionCS.z), 0.94 + motion.x * 0.10);
    VertexPositionInputs positions = (VertexPositionInputs)0;
    positions.positionWS = positionWS;
    positions.positionCS = output.positionCS;
    output.shadowCoord = GetShadowCoord(positions);
#endif
    return output;
}

half4 AarisLeafTexture(AarisLeafVaryings input)
{
    // The 512px atlas contains separate 64px tiles. A sparse needle spray
    // covers as little as 4% of its tile. Once the card is only a few pixels
    // across, the usual 0.20 cutout can discard the entire visible leaf.
    // Limit filtering to the tile, keep the authored gaps and compensate for
    // lost coverage as the projected footprint grows. One read in each pass.
    float2 footprint = fwidth(input.uv) * 512.0;
    float span = max(footprint.x, footprint.y);
    float mip = min(2.5, log2(max(1.0, span)));
    half4 texel = SAMPLE_TEXTURE2D_LOD(_BaseMap, sampler_BaseMap, input.uv, mip);
    half cutoff = _Cutoff * lerp(0.48h, 0.07h, saturate((span - 1.0) * 0.2));
    // A noise mask left disconnected dots on the smallest moving cards.
    // Fade the filtered coverage itself, preserving the full-size cutout.
    texel.a *= input.fade;
    clip(texel.a - cutoff);
    return texel;
}

#if defined(AARIS_LEAF_DEPTH_PASS)
half4 AarisLeafDepth(AarisLeafVaryings input) : SV_Target
{
    AarisLeafTexture(input);
    return 0;
}
#else
half4 AarisLeafFragment(AarisLeafVaryings input,
    FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
{
    half4 texel = AarisLeafTexture(input);
    half side = IS_FRONT_VFACE(frontFace, 1.0h, -1.0h);
    half3 normal = normalize(input.normalWS) * side;
    Light mainLight = GetMainLight(input.shadowCoord);
    half visibility = mainLight.distanceAttenuation * mainLight.shadowAttenuation;
    half wrapped = saturate(dot(normal, mainLight.direction) * 0.5h + 0.5h);
    half transmission = saturate(dot(-normal, mainLight.direction)) * 0.12h;
    // Detached leaves stay in the canopy palette with warmer, aging tips.
    half3 albedo = texel.rgb * _Color.rgb * input.fogAndTone.y * half3(0.66h, 1.15h, 1.17h);
    albedo.b += 0.075h * albedo.g;
    half3 ambient = max(SampleSH(normal), 0.0h);
    half3 color = albedo * (ambient + mainLight.color * visibility * (wrapped + transmission));
    color = MixFog(color, input.fogAndTone.x);
    return half4(color, 1.0h);
}
#endif
#endif
