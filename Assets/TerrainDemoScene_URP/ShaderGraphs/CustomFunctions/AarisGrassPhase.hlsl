#ifndef AARIS_GRASS_PHASE_INCLUDED
#define AARIS_GRASS_PHASE_INCLUDED

// Bounded canopy/leaf cycles, strength and signed runtime state.
// Zero state allows native Editor/material previews without a runtime owner.
float4 _AarisLandscapeWindClock;
float4 _AarisWindTravel; // X whole/fraction and Z whole/fraction
float4 _WindDir;

float AarisSmoothWindWave(float phase)
{
    float triangleValue = 1.0 - abs(2.0 * frac(phase) - 1.0);
    return triangleValue * triangleValue * (3.0 - 2.0 * triangleValue);
}

// Stable per-tree variation. Never rotate world coordinates with the wind.
float AarisLandscapePhase(float2 pivotXZ)
{
    return dot(pivotXZ, float2(0.011, 0.035));
}

// Scalar pulse shared with AarisLandscapeWind.Gust.
float AarisWindPulse(float coordinate, float2 travel)
{
    float localPhase = travel.y - coordinate * 0.02;
    float offset = floor(localPhase);
    float phase = localPhase - offset;
    float gust = 0.0;
    UNITY_BRANCH if (phase >= 0.14 && phase < 0.74)
    {
        float id = frac((travel.x + offset) * (1.0 / 4096.0)) * 4096.0;
        float seed = frac((id * 1597.0 + 3571.0) * (1.0 / 4096.0));
        UNITY_BRANCH if (seed >= 0.125)
        {
            float onset = 0.14 + 0.22 * frac(seed * 19.0);
            float life = (phase - onset) * (0.86 + 0.28 * frac(seed * 53.0));
            float pulse = saturate(min(life * 12.5, 1.60 - life * 5.0));
            gust = pulse * pulse * (3.0 - 2.0 * pulse) * (0.46 + 0.54 * seed);
        }
    }
    return gust;
}

float AarisLandscapeGust(float2 pivot, float timeSeconds)
{
    float gust = 0.0;
    UNITY_BRANCH if (_AarisLandscapeWindClock.w > 0.0)
    {
        float xWeight = _WindDir.x * _WindDir.x;
        gust = xWeight * AarisWindPulse(pivot.x, _AarisWindTravel.xy) +
            (1.0 - xWeight) * AarisWindPulse(pivot.y, _AarisWindTravel.zw);
    }
    else if (_AarisLandscapeWindClock.w == 0.0)
    {
        float step = timeSeconds * 0.1;
        gust = AarisWindPulse(pivot.y, float2(floor(step), frac(step)));
    }
    return gust;
}

float AarisWindDistanceFade(float distanceSq, float fullSq, float endSq)
{
    float fade = saturate((endSq - distanceSq) / (endSq - fullSq));
    return fade * fade * (3.0 - 2.0 * fade);
}

void AarisGrassPhase_float(float3 WindDirection, float3 PivotWS, float TimeSeconds,
    float Period, float Speed, float InstancePhase, float Distortion, float Ripple,
    out float Phase)
{
    float2 heading = WindDirection.xz;
    float2 crosswind = float2(-heading.y, heading.x);
    float2 scaledPivot = PivotWS.xz / max(Period, 4.0);
    float along = dot(scaledPivot, heading);
    float across = dot(scaledPivot, crosswind);
    float clock = _AarisLandscapeWindClock.w > 0.0 ? _AarisLandscapeWindClock.y :
        frac(TimeSeconds * (Speed / max(Period, 0.001)) * 0.11459156);
    float gust = abs(Speed) >= 0.0001 ? AarisLandscapeGust(PivotWS.xz, TimeSeconds) : 0.0;
    float flutter = AarisSmoothWindWave(along * 0.83 - clock
        + across * (0.14 + 0.09 * saturate(Distortion)) + InstancePhase * 0.37);
    float strength = _AarisLandscapeWindClock.w == 0.0 ? 1.0 : min(_AarisLandscapeWindClock.z, 1.0);
    Phase = strength * (0.11 + 0.58 * gust + (0.13 + 0.16 * saturate(Ripple)) * flutter);
}

#endif
