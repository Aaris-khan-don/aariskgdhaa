#ifndef AARIS_GRASS_PHASE_INCLUDED
#define AARIS_GRASS_PHASE_INCLUDED

// Whole 50 m slot, fractional travel, bounded leaf phase, signed wind state.
// A zero state is the standalone Editor/material-preview fallback.
float4 _AarisLandscapeWindClock;

float AarisSmoothWindWave(float phase)
{
    float triangleValue = 1.0 - abs(2.0 * frac(phase) - 1.0);
    return triangleValue * triangleValue * (3.0 - 2.0 * triangleValue);
}

// DaylightWind in the native scene points along +Z. The low-frequency
// weather envelope is shared by all materials and trees; species retain
// their authored heading, wavelength and speed for the finer local ripple.
// Full precision and a continuous render clock avoid phase stepping on GLES.
float AarisLandscapePhase(float2 pivotXZ)
{
    return dot(pivotXZ, float2(0.011, 0.035));
}

float2 AarisLandscapeTravel(float timeSeconds)
{
    float2 position = _AarisLandscapeWindClock.xy;
    UNITY_BRANCH if (_AarisLandscapeWindClock.w == 0.0)
    {
        float travel = timeSeconds * 0.1;
        float slot = floor(travel);
        position = float2(slot, travel - slot);
    }
    return position;
}

// The same pulse as AarisLandscapeWind.Gust. Take the early-out for calm
// space before evaluating the slot hash. The envelope and its derivative
// reach zero inside each slot, independently of the neighbouring slot.
float AarisLandscapeGust(float fieldPhase, float2 travel)
{
    float localPhase = travel.y - fieldPhase * 0.54513927;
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

float AarisWindDistanceFade(float distanceSq, float fullSq, float endSq)
{
    float fade = saturate((endSq - distanceSq) / (endSq - fullSq));
    return fade * fade * (3.0 - 2.0 * fade);
}

// Wind supplies a unit heading and Speed scaled by Period.
void AarisGrassPhase_float(float3 WindDirection, float3 PivotWS, float TimeSeconds,
    float Period, float Speed, float InstancePhase, float Distortion, float Ripple,
    out float Phase)
{
    float2 heading = WindDirection.xz;
    float2 crosswind = float2(-heading.y, heading.x);
    float2 scaledPivot = PivotWS.xz / max(Period, 4.0);
    float along = dot(scaledPivot, heading);
    float across = dot(scaledPivot, crosswind);
    float clock = TimeSeconds * (Speed / max(Period, 0.001)) * 0.15915494;

    // Freeze the weather phase for an explicitly zero-speed material.
    // Otherwise, neighboring species share a slowly travelling gust.
    float2 travel = 0.0;
    UNITY_BRANCH if (abs(Speed) >= 0.0001)
        travel = AarisLandscapeTravel(TimeSeconds);
    float gust = _AarisLandscapeWindClock.w < 0.0 ? 0.0 :
        AarisLandscapeGust(AarisLandscapePhase(PivotWS.xz), travel);
    float flutter = AarisSmoothWindWave(along * 0.83 - clock * 0.72
        + across * (0.14 + 0.09 * saturate(Distortion)) + InstancePhase * 0.37);
    Phase = 0.11 + 0.58 * gust + (0.13 + 0.16 * saturate(Ripple)) * flutter;
}

#endif
