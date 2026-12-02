using System;
using UnityEngine;

namespace Aaris.MapReview
{
    // A single map clock supplies the tree/grass shader and the listener mix.
    // The world axis stays fixed, so a change in wind speed cannot teleport a gust.
    internal sealed class AarisLandscapeWind
    {
        private const double SlotsPerSecond = 0.1d; // 50 m slots at 5 m/s
        private const double SlotCount = 4096d;
        private const float MetresToPhase = 0.54513927f;
        private const float AuthoredWindMain = 0.22f;
        private static readonly int ClockId = Shader.PropertyToID("_AarisLandscapeWindClock");

        private readonly WindZone zone;
        private double gustSlots, leafCycles;
        private Vector4 clock;

        internal static AarisLandscapeWind Active { get; private set; }
        internal bool IsBlowing => clock.w > 0f;

        internal Vector3 Direction
        {
            get
            {
                Vector3 direction = zone != null ? zone.transform.forward : Vector3.forward;
                direction.y = 0f;
                return direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
            }
        }

        // Capture this once at leaf detachment. Replacing it with the current
        // wind in a position-times-age expression rewrites the leaf's history.
        internal Vector3 CarryVelocity(Vector3 position)
        {
            if (!IsBlowing || zone == null) return Vector3.zero;
            float strength = Mathf.Clamp(zone.windMain / AuthoredWindMain, 0f, 2f);
            return Direction * (strength * (0.35f + 1.4f * Sample(position)));
        }

        internal AarisLandscapeWind(WindZone zone)
        {
            this.zone = zone;
        }

        internal void Enable()
        {
            Active = this;
            clock = Vector4.zero;
            Advance(0f);
        }

        internal void Disable()
        {
            if (Active != this) return;
            Active = null;
            Shader.SetGlobalVector(ClockId, Vector4.zero);
        }

        internal void Advance(float dt)
        {
            if (Active != this) return;
            float strength = zone != null && zone.gameObject.activeInHierarchy
                ? zone.windMain : 0f;
            bool blowing = strength > 0.0001f;
            if (blowing && dt > 0f)
            {
                double speedScale = Mathf.Clamp(strength / AuthoredWindMain, 0.25f, 2f);
                gustSlots = (gustSlots + dt * SlotsPerSecond * speedScale) % SlotCount;
                leafCycles = (leafCycles + dt * 0.72d) % 1d;
            }

            // Keep the fractional clock separate from the slot. Even a long
            // session has the same phase precision as the first rendered frame.
            float slot = (float)Math.Floor(gustSlots);
            var next = new Vector4(slot, (float)(gustSlots - slot),
                (float)leafCycles, blowing ? 1f : -1f);
            if (clock.Equals(next)) return;
            clock = next;
            Shader.SetGlobalVector(ClockId, clock);
        }

        internal float Sample(Vector3 position)
        {
            return IsBlowing ? Gust(position.x, position.z, clock.x, clock.y) : 0f;
        }

        // Keep this in step with AarisLandscapeGust in AarisGrassPhase.hlsl.
        // The hash uses exactly representable integer and power-of-two float
        // arithmetic, including negative world positions and the clock wrap.
        internal static float Gust(float x, float z, float slot, float fraction)
        {
            float local = fraction - (x * 0.011f + z * 0.035f) * MetresToPhase;
            float offset = Mathf.Floor(local);
            float phase = local - offset;
            if (phase < 0.14f || phase >= 0.74f) return 0f;

            float id = Fraction((slot + offset) * (1f / 4096f)) * 4096f;
            float seed = Fraction((id * 1597f + 3571f) * (1f / 4096f));
            if (seed < 0.125f) return 0f;

            float onset = 0.14f + 0.22f * Fraction(seed * 19f);
            float life = (phase - onset) * (0.86f + 0.28f * Fraction(seed * 53f));
            float pulse = Mathf.Clamp01(Mathf.Min(life * 12.5f, 1.60f - life * 5f));
            return pulse * pulse * (3f - 2f * pulse) * (0.46f + 0.54f * seed);
        }

        private static float Fraction(float x) => x - Mathf.Floor(x);
    }
}
