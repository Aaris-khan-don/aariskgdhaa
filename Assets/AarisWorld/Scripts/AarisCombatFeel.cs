using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Allocation-free presentation math. Gameplay damage, spread, ammo and
    /// cadence remain in the weapon; these profiles only shape its feedback.
    /// </summary>
    internal static class AarisCombatFeel
    {
        internal const float DamageNumberSeconds = .78f;

        // The third-person camera can see a fighter standing between the
        // lens and the shooter. The barrel must never turn back to hit them.
        // Use the view heading, not the hips, which lag during a quick flick.
        internal static bool InFrontOfShooter(Vector3 view, Vector3 fromShooter) =>
            view.x * fromShooter.x + view.z * fromShooter.z > 0f;

        // A five-degree hip cone alone admits a body 13 m to the side at
        // 150 m. Keep generous close-range thumb assistance, but bound how
        // far off the sight ray a non-direct distant shot can be corrected.
        internal static bool WithinAssistRadius(float squared, float along) =>
            squared - along * along <= 1.6f * 1.6f;

        internal static Color DamageNumberColor(bool headshot, float damage)
        {
            if (headshot) return new Color(1f, .08f, .065f, 1f);
            return damage >= 60f ? new Color(1f, .9f, .38f, 1f) :
                new Color(1f, .98f, .9f, 1f);
        }

        // Animate a fixed-size, prewarmed glyph mesh. Changing font sizes on
        // a critical hit would rasterize another dynamic-font atlas entry.
        internal static float DamageNumberScale(float age, bool headshot)
        {
            float pop = age < .065f
                ? Mathf.Lerp(.78f, 1.16f, Mathf.Clamp01(age / .065f))
                : Mathf.Lerp(1.16f, 1f, Mathf.Clamp01((age - .065f) / .12f));
            return pop * (headshot ? 1.38f : 1f);
        }

        internal static float DamageNumberAlpha(float age) =>
            1f - Mathf.Clamp01((age - .46f) / (DamageNumberSeconds - .46f));

        internal readonly struct Profile
        {
            internal readonly float cameraRecovery, pitchRise, yawScale;
            internal readonly float viewKickDegrees, viewKickMetres, viewRecovery, crosshairKick;
            internal readonly int patternOffset;

            internal Profile(float recovery, float rise, float yaw, int phase,
                float angle, float distance, float viewRate, float bloom)
            {
                cameraRecovery = recovery;
                pitchRise = rise;
                yawScale = yaw;
                patternOffset = phase;
                viewKickDegrees = angle;
                viewKickMetres = distance;
                viewRecovery = viewRate;
                crosshairKick = bloom;
            }
        }

        // Initialized once while weapons are configured, never during a burst.
        private static readonly float[] YawPattern =
            { .35f, .70f, .28f, -.25f, -.65f, -.32f, .18f, -.18f };

        internal static Profile Resolve(AarisWeaponSpec spec)
        {
            // The authored battle rifle shares category AR for existing audio
            // and inventory behavior. Its ID gives it a distinct feedback feel.
            if (spec != null && spec.id == "BattleRifle")
                return new Profile(17.5f, .20f, .30f, 2, 1.65f, .023f, 23f, 4.5f);
            switch (spec != null ? spec.category : "")
            {
                case "SMG": return new Profile(24f, .10f, .22f, 0, .72f, .009f, 36f, 2.3f);
                case "Sniper": return new Profile(13f, .06f, .12f, 4, 2.8f, .038f, 18f, 7f);
                case "DMR": return new Profile(17f, .12f, .18f, 6, 1.55f, .023f, 25f, 4f);
                case "Shotgun": return new Profile(14.5f, .05f, .16f, 3, 2.5f, .036f, 20f, 8f);
                case "Pistol": return new Profile(22f, .10f, .20f, 1, 1.15f, .014f, 31f, 3.1f);
                default: return new Profile(20f, .16f, .25f, 0, 1.15f, .016f, 29f, 3.2f);
            }
        }

        internal static Vector2 RecoilKick(Profile profile, float pitch, int shotIndex)
        {
            int index = Mathf.Max(0, shotIndex);
            float climb = 1f + profile.pitchRise * Mathf.Min(index, 5) / 5f;
            return new Vector2(pitch * climb,
                pitch * profile.yawScale * YawPattern[(index + profile.patternOffset) & 7]);
        }

        // Exact critically damped solution toward zero. Unlike explicit Euler,
        // it remains stable at low FPS; a paused update leaves both values intact.
        internal static void StepSpring(ref float value, ref float velocity,
            float recovery, float deltaTime)
        {
            if (deltaTime <= 0f) return;
            float omega = Mathf.Max(.01f, recovery);
            float decay = Mathf.Exp(-omega * deltaTime);
            float tangent = velocity + omega * value;
            value = (value + tangent * deltaTime) * decay;
            velocity = (velocity - omega * tangent * deltaTime) * decay;
            if (Mathf.Abs(value) < .00001f && Mathf.Abs(velocity) < .0001f)
                value = velocity = 0f;
        }

        internal static float AimFov(float baseFov, AarisWeaponSpec spec)
        {
            float baseline = Mathf.Clamp(baseFov, 10f, 120f);
            if (spec == null) return baseline;
            if (spec.scopePower < 2)
                return Mathf.Clamp(spec.adsFov, 8f, baseline);
            return 2f * Mathf.Atan(Mathf.Tan(baseline * .5f * Mathf.Deg2Rad) /
                spec.scopePower) * Mathf.Rad2Deg;
        }

        // Projected size varies as 1/tan(FOV/2). Damping the log of that
        // ratio keeps the same perceptual response on a 2x and a 6x lens
        // and in both directions. The closed form also handles uneven frames.
        internal static float AdvanceLens(float current, float target, bool aiming, float dt,
            ref float velocity)
        {
            if (dt <= 0f) return current;
            float goal = Mathf.Tan(target * (.5f * Mathf.Deg2Rad));
            float offset = Mathf.Log(Mathf.Tan(current * (.5f * Mathf.Deg2Rad)) / goal);
            float response = aiming ? 27f : 24f;
            // A release mid-zoom must not continue zooming in. When switching
            // to a closer tier, bound inherited speed to avoid an overshoot.
            float limit = response * Mathf.Abs(offset);
            velocity = velocity * offset > 0f ? 0f : Mathf.Clamp(velocity, -limit, limit);
            StepSpring(ref offset, ref velocity, response, dt);
            if (Mathf.Abs(offset) < .0008f)
            {
                velocity = 0f;
                return target;
            }
            return 2f * Mathf.Rad2Deg * Mathf.Atan(goal * Mathf.Exp(offset));
        }

        internal static float HipGap(float baseGap, float stanceScale,
            float planarSpeed, float movingSpeed, bool airborne, float bloom)
        {
            float motion = Mathf.Clamp01(planarSpeed / Mathf.Max(.1f, movingSpeed));
            return baseGap * Mathf.Clamp(stanceScale, .4f, 1f) + motion * 10f +
                (airborne ? 9f : 0f) + Mathf.Clamp(bloom, 0f, 20f);
        }
    }
}
