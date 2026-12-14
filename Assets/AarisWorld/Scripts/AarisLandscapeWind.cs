using System;
using UnityEngine;

namespace Aaris.MapReview
{
    // The listener and every vegetation pass sample the same two travelling
    // fronts. Integrating travel on fixed axes keeps a turn from sweeping
    // distant trees through an instant phase change.
    internal sealed class AarisLandscapeWind
    {
        private const double SlotsPerSecond = 0.1d; // 50 m per slot
        private const double SlotCount = 4096d;
        private const float InverseWavelength = 0.02f;
        private const float AuthoredWindMain = 0.22f;
        private const float StrengthChangePerSecond = 0.85f;
        private const double HeadingChangePerSecond = 0.45d;
        private const double FullTurn = 2d * Math.PI;
        private static readonly int ClockId = Shader.PropertyToID("_AarisLandscapeWindClock");
        private static readonly int TravelId = Shader.PropertyToID("_AarisWindTravel");
        private static readonly int DirectionId = Shader.PropertyToID("_WindDir");

        private readonly WindZone zone;
        private double xSlots, zSlots, leafCycles, canopyCycles, turnCycles, prevailingHeading;
        private Vector4 clock, travel;
        internal static AarisLandscapeWind Active { get; private set; }
        internal Vector3 Direction { get; private set; } = Vector3.forward;
        internal bool IsBlowing => clock.w > 0f;
        internal float Strength => clock.z;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Active = null;
            Shader.SetGlobalVector(ClockId, Vector4.zero);
            Shader.SetGlobalVector(TravelId, Vector4.zero);
            Shader.SetGlobalVector(DirectionId, Vector4.zero);
        }

        internal AarisLandscapeWind(WindZone zone) => this.zone = zone;

        internal void Enable()
        {
            Active = this;
            clock = travel = Vector4.zero;
            xSlots = 0.371d;
            zSlots = leafCycles = canopyCycles = turnCycles = 0d;
            Advance(0f);
        }

        internal void Disable()
        {
            if (Active == this) ResetStatics();
        }

        internal static float SafeStep(float dt) =>
            AarisLeafMotion.Finite(dt) ? Mathf.Clamp(dt, 0f, 1f / 12f) : 0f;

        internal void Advance(float dt)
        {
            if (Active != this) return;
            dt = SafeStep(dt);
            bool first = clock.w == 0f;
            if (!first && dt <= 0f) return;

            float authored = zone != null && zone.gameObject.activeInHierarchy ? zone.windMain : 0f;
            bool valid = AarisLeafMotion.Finite(authored);
            float target = valid ? Mathf.Clamp(authored / AuthoredWindMain, 0f, 2f) : 0f;
            float limit = dt * StrengthChangePerSecond;
            float strength = first || !valid ? target : clock.z + Mathf.Clamp(target - clock.z, -limit, limit);
            bool blowing = strength > 0.0001f;

            Vector3 forward = zone != null ? zone.transform.forward : Vector3.forward;
            float horizontal = forward.x * forward.x + forward.z * forward.z;
            double requested = AarisLeafMotion.Finite(horizontal) && horizontal > 0.0001f
                ? Math.Atan2(forward.x, forward.z) : 0d;
            if (first) prevailingHeading = requested;
            double previous = prevailingHeading;
            double headingDelta = Wrap(requested - previous + Math.PI, FullTurn) - Math.PI;
            double headingLimit = dt * HeadingChangePerSecond;
            double headingStep = Math.Max(-headingLimit, Math.Min(headingLimit, headingDelta));
            prevailingHeading = Wrap(previous + headingStep + Math.PI, FullTurn) - Math.PI;

            double speedScale = Mathf.Clamp(strength, 0.25f, 2f);
            if (blowing) turnCycles = Wrap(turnCycles + dt / 196d, 1d);
            double turn = turnCycles * FullTurn;
            double yaw = 0.63d * Math.Sin(turn) + 0.24d * Math.Sin(3d * turn);
            // Midpoint integration limits variation with display rate while
            // keeping authored horizontal heading as the prevailing wind.
            double middle = turn - (blowing ? dt * Math.PI / 196d : 0d);
            double middleYaw = 0.63d * Math.Sin(middle) + 0.24d * Math.Sin(3d * middle);
            Vector3 direction = Heading(prevailingHeading + yaw);
            if (blowing && dt > 0f)
            {
                Vector3 average = Heading(previous + headingStep * 0.5d + middleYaw);
                double step = dt * SlotsPerSecond * speedScale;
                xSlots = Wrap(xSlots + average.x * step, SlotCount);
                zSlots = Wrap(zSlots + average.z * step, SlotCount);
                canopyCycles = Wrap(canopyCycles + dt * (.15d + .15d * strength), 1d);
                leafCycles = Wrap(leafCycles + dt * (.56d + .48d * strength), 1d);
            }
            Direction = direction;
            travel = SplitTravel(xSlots, zSlots);
            clock = new Vector4((float)canopyCycles, (float)leafCycles, strength, blowing ? 1f : -1f);
            Shader.SetGlobalVector(ClockId, clock);
            Shader.SetGlobalVector(TravelId, travel);
            Shader.SetGlobalVector(DirectionId, new Vector4(direction.x, 0f, direction.z, 0f));
        }

        private static Vector3 Heading(double yaw) =>
            new Vector3((float)Math.Sin(yaw), 0f, (float)Math.Cos(yaw));

        private static double Wrap(double value, double period) => value - Math.Floor(value / period) * period;

        private static Vector4 SplitTravel(double x, double z)
        {
            float xWhole = (float)Math.Floor(x), zWhole = (float)Math.Floor(z);
            return new Vector4(xWhole, (float)(x - xWhole), zWhole, (float)(z - zWhole));
        }

        internal Vector3 CarryVelocity(Vector3 position)
        {
            if (!IsBlowing) return Vector3.zero;
            return Direction * Mathf.Min(1.65f, Strength * (0.35f + 1.4f * Sample(position)));
        }

        internal float Sample(Vector3 position) =>
            IsBlowing && AarisLeafMotion.Finite(position) ? BlendGust(position, Direction, travel) : 0f;

        // Shared canopy-axis approximation for a baked hinge. The original
        // tree mesh still supplies fine card flutter and exact object scale.
        internal Vector3 CanopyDisplacement(Vector3 point, Vector3 root, float height)
        {
            if (!IsBlowing || !AarisLeafMotion.Finite(height) || height < 0.01f) return Vector3.zero;
            Vector3 relative = point - root;
            float h = Mathf.Clamp01((relative.y / height - 0.15f) / 0.85f);
            if (h <= 0f) return Vector3.zero;
            float field = root.x * 0.011f + root.z * 0.035f;
            float wave = 0.5f + 0.5f * AarisLeafMotion.Wave(clock.x + field * 0.23f - h * 0.16f);
            float gust = Sample(root);
            float sway = Mathf.Min(Strength, 1.35f) * (0.002f + 0.0135f * gust + 0.013f * wave +
                0.006f * (2f * wave - 1f) * (1f - gust));
            // Keep the release point on the same moving branch as the vertex shader.
            sway *= 1.04f + 0.15f * Mathf.Clamp01((0.07f - 1f / height) * 30f);
            Vector3 crosswind = new Vector3(-Direction.z, 0f, Direction.x);
            Vector3 heading = Direction + crosswind * (0.18f * (2f * wave - 1f));
            float h2 = h * h;
            Vector3 slope = heading * (sway * (12f / 0.85f) * h2 * (1f - h));
            float shorten = heading.sqrMagnitude * (72f / 0.85f) * sway * sway *
                (h2 * h2 * h) * (0.2f - h / 3f + h2 / 7f) * height;
            Vector3 move = heading * (sway * h2 * h * (4f - 3f * h) * height);
            move.y = -shorten - Vector3.Dot(relative, slope);
            return move;
        }

        internal static float BlendGust(Vector3 position, Vector3 direction, Vector4 fronts)
        {
            float xWeight = direction.x * direction.x;
            return xWeight * Gust(position.x, fronts.x, fronts.y) +
                (1f - xWeight) * Gust(position.z, fronts.z, fronts.w);
        }

        // Keep this in step with AarisWindPulse in AarisGrassPhase.hlsl.
        // The pulse returns to zero before the hash/slot changes.
        internal static float Gust(float coordinate, float slot, float fraction)
        {
            float local = fraction - coordinate * InverseWavelength;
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
