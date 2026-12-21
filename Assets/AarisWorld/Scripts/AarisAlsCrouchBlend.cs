using UnityEngine;

namespace Aaris.MapReview
{
    // Crouch animation blend adapted from ALS-Unity (MIT)
    // https://github.com/schyro/ALS-Unity
    // Source: Assets/ALS/Scripts/Runtime/ALSCharacterAnimation.cs,
    //         Assets/ALS/Scripts/Runtime/ALSMath.cs
    // Copyright (c) 2026 Serkan Yalnız. See Docs/ThirdParty/ALS_Unity_MIT_LICENSE.txt.
    //
    // Use ALS's separate crouch idle/move states and direction interpolation,
    // without replacing this game's single CharacterController or foot solver.
    internal static class AarisAlsCrouchBlend
    {
        internal const float StanceBlendSeconds = 0.25f;
        internal const float NominalForwardMetresPerSecond = 0.72f;
        internal const float DirectionInterpSpeed = 10f;

        // ALSMath.InterpTo (MIT), used for gradual crouch-idle/move weights.
        internal static float InterpTo(float current, float target, float deltaTime, float speed)
        {
            if (!float.IsFinite(target)) return float.IsFinite(current) ? current : 0f;
            if (!float.IsFinite(current) || !float.IsFinite(speed) || speed <= 0f) return target;
            if (!float.IsFinite(deltaTime) || deltaTime <= 0f) return current;
            float dist = target - current;
            if (dist * dist < 1e-8f) return target;
            // Retain the authored 60 Hz response. A missed frame advances the
            // same blend as several short frames instead of snapping at 100 ms.
            const float referenceHz = 60f;
            float remaining = 1f - Mathf.Clamp01(speed / referenceHz);
            if (remaining == 1f)
            {
                // A very small speed rounded away during subtraction. Use
                // the exponential limit, preserving even sub-epsilon steps.
                double elapsed = (double)speed * deltaTime;
                double step = elapsed < 1e-7 ? elapsed : 1d - System.Math.Exp(-elapsed);
                return step >= 1d ? target : (float)(current + ((double)target - current) * step);
            }
            float weight = 1f - Mathf.Pow(remaining, deltaTime * referenceHz);
            if (weight >= 1f) return target;
            if (float.IsInfinity(dist))
                return (float)(current + ((double)target - current) * weight);
            return current + dist * weight;
        }

        internal static float MovingWeight(float previous, float horizontalSpeed, float deltaTime)
        {
            if (!float.IsFinite(horizontalSpeed)) return float.IsFinite(previous) ? previous : 0f;
            float target = Mathf.InverseLerp(0.06f, NominalForwardMetresPerSecond,
                Mathf.Max(0f, horizontalSpeed));
            return InterpTo(previous, target, deltaTime, DirectionInterpSpeed);
        }
    }
}
