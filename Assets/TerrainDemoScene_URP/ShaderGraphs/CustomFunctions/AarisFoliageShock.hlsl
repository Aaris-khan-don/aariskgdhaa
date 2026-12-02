#ifndef AARIS_FOLIAGE_SHOCK_INCLUDED
#define AARIS_FOLIAGE_SHOCK_INCLUDED

int _AarisFoliageShockCount;
float4 _AarisFoliageShockOrigins[2]; // xyz origin, w radius
float4 _AarisFoliageShockAges[2];    // x event age, y occupied

// Keep shoulders/constants matched to AarisFoliageReactions.Response.
float AarisShockResponse(float age)
{
    if (age < 0.0 || age >= 1.12) return 0.0;
    float start, duration, from, to;
    if (age < 0.16)
    { start = 0.0; duration = 0.16; from = 0.0; to = 1.0; }
    else if (age < 0.72)
    { start = 0.16; duration = 0.56; from = 1.0; to = -0.12; }
    else
    { start = 0.72; duration = 0.40; from = -0.12; to = 0.0; }
    float u = saturate((age - start) / duration);
    return from + (to - from) * (u * u * (3.0 - 2.0 * u));
}

float3 AarisShockRotate(float3 value, float3 axis, float sine, float cosine)
{
    return value * cosine + cross(axis, value) * sine + axis * (dot(axis, value) * (1.0 - cosine));
}

void AarisApplyFoliageShock(inout SpeedTreeVertexInput input)
{
    // The common idle path performs no event loop, transforms or trig.
    UNITY_BRANCH if (_AarisFoliageShockCount <= 0) return;
    float3 root = GetObjectToWorldMatrix()._m03_m13_m23;
    float3 cameraDelta = root - GetCameraPositionWS();
    float cameraDistanceSq = dot(cameraDelta, cameraDelta);
    UNITY_BRANCH if (cameraDistanceSq > 75.0 * 75.0) return;
    bool affected = false;
    [unroll] for (int candidate = 0; candidate < 2; candidate++)
    {
        float3 delta = root - _AarisFoliageShockOrigins[candidate].xyz;
        float radius = _AarisFoliageShockOrigins[candidate].w;
        affected = affected || (_AarisFoliageShockAges[candidate].y > 0.0 && radius > 0.0 &&
            dot(delta, delta) < radius * radius);
    }
    UNITY_BRANCH if (!affected) return;
    float cameraFade = saturate((75.0 * 75.0 - cameraDistanceSq) / (75.0 * 75.0 - 50.0 * 50.0));
    cameraFade = cameraFade * cameraFade * (3.0 - 2.0 * cameraFade);

    float3 originalWorld = TransformObjectToWorld(input.vertex.xyz);
    float3 world = originalWorld;
    float3 normal = TransformObjectToWorldNormal(input.normal);
    #if defined(EFFECT_BUMP)
        float3 tangent = TransformObjectToWorldDir(input.tangent.xyz);
    #endif
    [unroll] for (int i = 0; i < 2; i++)
    {
        UNITY_BRANCH if (_AarisFoliageShockAges[i].y <= 0.0) continue;
        float4 eventData = _AarisFoliageShockOrigins[i];
        float3 away = root - eventData.xyz;
        float distance = length(away);
        UNITY_BRANCH if (distance >= eventData.w || eventData.w <= 0.0) continue;
        float age = _AarisFoliageShockAges[i].x - max(0.0, distance - 3.0) / 35.0;
        UNITY_BRANCH if (age < 0.0 || age >= 1.12) continue;
        float exposure = saturate(1.0 - distance / eventData.w);
        // Every event evaluates the same original point/mask. Its displacement
        // adds independently, matching the CPU's CurrentMotion release pose.
        float3 relative = originalWorld - root;
        float mask = saturate((relative.y - 0.3) / 3.7);
        float angle = AarisShockResponse(age) * 0.052 * exposure * exposure * mask * cameraFade;
        float2 horizontal = away.xz;
        float lengthSq = dot(horizontal, horizontal);
        horizontal = lengthSq < 0.0001 ? float2(0.0, 1.0) : horizontal * rsqrt(max(lengthSq, 0.0001));
        float3 axis = float3(horizontal.y, 0.0, -horizontal.x);
        float sine, cosine;
        sincos(angle, sine, cosine);
        world += AarisShockRotate(relative, axis, sine, cosine) - relative;
        normal = AarisShockRotate(normal, axis, sine, cosine);
        #if defined(EFFECT_BUMP)
            tangent = AarisShockRotate(tangent, axis, sine, cosine);
        #endif
    }
    input.vertex.xyz = TransformWorldToObject(world);
    input.normal = normalize(mul(normal, (float3x3)GetObjectToWorldMatrix()));
    #if defined(EFFECT_BUMP)
        input.tangent.xyz = TransformWorldToObjectDir(tangent);
    #endif
}
#endif
