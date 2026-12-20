using UnityEngine;

namespace Aaris.MapReview
{
    // Three visual events, shared by all native tree passes and the leaf release
    // planner. Damage remains owned by the grenade. A full event pool declines
    // a cosmetic event instead of replacing a bend which is still returning.
    internal static class AarisFoliageReactions
    {
        internal const int Capacity = 3;
        internal const float WaveSpeed = 35f;
        internal const float NearRadius = 3f;
        internal const float ResponseDuration = 1.12f;
        private const float MaximumAngle = 0.052f;
        private static readonly int CountId = Shader.PropertyToID("_AarisFoliageShockCount");
        private static readonly int OriginsId = Shader.PropertyToID("_AarisFoliageShockOrigins");
        private static readonly int AgesId = Shader.PropertyToID("_AarisFoliageShockAges");
        private static readonly Vector4[] origins = new Vector4[Capacity];
        private static readonly Vector4[] ages = new Vector4[Capacity];
        private static readonly double[] starts = new double[Capacity];
        private static readonly bool[] occupied = new bool[Capacity];
        private static Object owner;
        private static int sequence;
        private static bool published;
        private static readonly Vector4[] visibleOrigins = new Vector4[Capacity];
        private static readonly Vector4[] visibleAges = new Vector4[Capacity];
        internal static double Now { get; private set; }
        internal static bool IsActive => owner != null;

        internal static void Enable(Object source)
        {
            if (owner != null && owner != source) return;
            owner = source;
            Now = 0d;
            sequence = 0;
            Clear();
        }

        internal static void Disable(Object source)
        {
            if (owner != source) return;
            Clear();
            owner = null;
        }

        private static void Clear()
        {
            for (int i = 0; i < Capacity; i++)
            {
                occupied[i] = false;
                origins[i] = ages[i] = visibleOrigins[i] = visibleAges[i] = Vector4.zero;
            }
            Shader.SetGlobalInt(CountId, 0);
            Shader.SetGlobalVectorArray(OriginsId, visibleOrigins);
            Shader.SetGlobalVectorArray(AgesId, visibleAges);
            published = false;
        }

        // One gameplay event supplies sound, tree motion and leaf release. The
        // fixed cosmetic budget cannot consume the damage or the sound.
        internal static void NotifyExplosion(Vector3 position, float radius)
        {
            AarisAudioDirector.GrenadeExplosion(position);
            if (AddExplosion(position, radius) >= 0)
                AarisFallingLeaves.Explosion(position, radius, 10);
        }

        internal static void NotifyVehicleExplosion(Vector3 position, float radius)
        {
            AarisAudioDirector.VehicleExplosion(position);
            if (AddExplosion(position, radius) >= 0)
                AarisFallingLeaves.Explosion(position, radius, 10);
        }

        internal static int AddExplosion(Vector3 position, float radius)
        {
            if (owner == null || !Finite(position) || !Finite(radius) || radius <= 0f) return -1;
            radius = Mathf.Clamp(radius, 1f, 24f);
            Camera camera = Camera.main;
            if (camera != null && (camera.transform.position - position).sqrMagnitude >
                (radius + 75f) * (radius + 75f)) return -1;
            double now = Now;
            for (int i = 0; i < Capacity; i++)
            {
                if (occupied[i] && now - starts[i] <= ResponseDuration + origins[i].w / WaveSpeed) continue;
                origins[i] = new Vector4(position.x, position.y, position.z, radius);
                starts[i] = now;
                occupied[i] = true;
                sequence = sequence == int.MaxValue ? 1 : sequence + 1;
                Publish();
                return sequence;
            }
            return -1;
        }

        internal static void Advance(float dt)
        {
            if (owner == null) return;
            float step = AarisLandscapeWind.SafeStep(dt);
            if (step <= 0f) return;
            Now += step;
            Publish();
        }

        private static void Publish()
        {
            double now = Now;
            int active = 0;
            for (int i = 0; i < Capacity; i++)
            {
                if (!occupied[i]) continue;
                float age = (float)(now - starts[i]);
                if (age < 0f || age > ResponseDuration + origins[i].w / WaveSpeed)
                {
                    occupied[i] = false;
                    ages[i] = Vector4.zero;
                    continue;
                }
                ages[i] = new Vector4(age, 1f, 0f, 0f);
                visibleOrigins[active] = origins[i];
                visibleAges[active] = ages[i];
                active++;
            }
            if (active == 0 && !published) return;
            // Compact only the display copies. The CPU retains stable event slots.
            Shader.SetGlobalVectorArray(OriginsId, visibleOrigins);
            Shader.SetGlobalVectorArray(AgesId, visibleAges);
            Shader.SetGlobalInt(CountId, active);
            published = active > 0;
        }

        internal static float TravelDelay(Vector3 root, Vector3 blast)
        {
            return Mathf.Max(0f, Vector3.Distance(root, blast) - NearRadius) / WaveSpeed;
        }

        // Signed, piecewise cubic response. Both position and velocity are
        // continuous at its three shoulders; a returning branch has negative
        // velocity. This is an authored response, not a fluid/pressure solver.
        internal static float Response(float localAge, out float velocity)
        {
            velocity = 0f;
            if (localAge < 0f || localAge >= ResponseDuration) return 0f;
            float start, duration, from, to;
            if (localAge < 0.16f)
            { start = 0f; duration = 0.16f; from = 0f; to = 1f; }
            else if (localAge < 0.72f)
            { start = 0.16f; duration = 0.56f; from = 1f; to = -0.12f; }
            else
            { start = 0.72f; duration = 0.40f; from = -0.12f; to = 0f; }
            float u = Mathf.Clamp01((localAge - start) / duration);
            velocity = (to - from) * (6f * u * (1f - u)) / duration;
            return from + (to - from) * (u * u * (3f - 2f * u));
        }

        private static bool Pose(Vector3 point, Vector3 root, float height, Vector3 blast, float radius,
            float eventAge, out Vector3 relative, out Vector3 axis, out float angle, out float speed)
        {
            relative = point - root;
            axis = Vector3.right;
            angle = speed = 0f;
            if (!Finite(point) || !Finite(root) || !Finite(blast) || !Finite(radius) ||
                !Finite(eventAge) || !Finite(height) || radius <= 0f || height <= 0f) return false;
            Vector3 away = root - blast;
            float distance = away.magnitude;
            if (distance >= radius) return false;
            float response = Response(eventAge - Mathf.Max(0f, distance - NearRadius) / WaveSpeed,
                out float responseSpeed);
            float exposure = Mathf.Clamp01(1f - distance / radius);
            exposure *= exposure;
            float mask = Mathf.Clamp01((relative.y / height - 0.15f) / 0.50f);
            mask = mask * mask * (3f - 2f * mask);
            away.y = 0f;
            if (away.sqrMagnitude < 0.0001f) away = Vector3.forward;
            else away.Normalize();
            axis = new Vector3(away.z, 0f, -away.x);
            float scale = MaximumAngle * exposure * mask;
            angle = response * scale;
            speed = responseSpeed * scale;
            return true;
        }

        private static Vector3 Rotate(Vector3 value, Vector3 axis, float angle)
        {
            float s = Mathf.Sin(angle), c = Mathf.Cos(angle);
            return value * c + Vector3.Cross(axis, value) * s + axis * (Vector3.Dot(axis, value) * (1f - c));
        }

        internal static Vector3 Displacement(Vector3 point, Vector3 root, float height,
            Vector3 blast, float radius, float eventAge)
        {
            return Pose(point, root, height, blast, radius, eventAge, out Vector3 relative,
                out Vector3 axis, out float angle, out _) ? Rotate(relative, axis, angle) - relative : Vector3.zero;
        }

        internal static Vector3 Velocity(Vector3 point, Vector3 root, float height,
            Vector3 blast, float radius, float eventAge)
        {
            return Pose(point, root, height, blast, radius, eventAge, out Vector3 relative,
                out Vector3 axis, out float angle, out float speed)
                ? Vector3.Cross(axis, Rotate(relative, axis, angle)) * speed : Vector3.zero;
        }

        // Absolute current point and velocity at a baked source anchor. Each
        // event samples the ORIGINAL point, exactly like the shared tree pass;
        // a second explosion cannot change the first event's bend mask/pivot.
        // Leaf queries are limited to 50 m, where the shader camera fade is 1.
        internal static void CurrentMotion(Vector3 point, Vector3 root, float height,
            out Vector3 position, out Vector3 velocity)
        {
            position = point;
            velocity = Vector3.zero;
            if (owner == null || !Finite(point) || !Finite(root)) return;
            double now = Now;
            for (int i = 0; i < Capacity; i++)
            {
                if (!occupied[i]) continue;
                Vector4 blast = origins[i];
                float age = (float)(now - starts[i]);
                if (!Pose(point, root, height, new Vector3(blast.x, blast.y, blast.z), blast.w,
                    age, out Vector3 relative, out Vector3 axis, out float angle, out float speed))
                    continue;
                Vector3 rotated = Rotate(relative, axis, angle);
                position += rotated - relative;
                velocity += Vector3.Cross(axis, rotated) * speed;
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
