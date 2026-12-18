using System;
using UnityEngine;

namespace Aaris.MapReview
{
    // CPU contact prediction and the vertex shader share the ballistic and
    // flutter terms. The integrated live-air displacement is uploaded per leaf.
    internal static class AarisLeafMotion
    {
        internal const int Capacity = 32;
        internal const float MaximumFlightTime = 40f;
        internal const float SettleSeconds = 0.30f;

        internal const float WindLeafSize = 0.195f;
        private const float MinimumSizeFactor = 0.89f;

        // Limit ambient shedding before querying the grid or planning a flight.
        // A sparse, tumbling card needs several pixels along its long edge.
        // Horizontal range lets overhead leaves enter the view as they fall.
        internal static float WindSourceRadius(float renderHeight, float verticalTangent)
        {
            const float minimumPixels = 5.5f;
            if (!Finite(renderHeight) || !Finite(verticalTangent) ||
                renderHeight <= 0f || verticalTangent <= 0f) return 10f;
            float pixelsAtOneMetre = WindLeafSize * MinimumSizeFactor * renderHeight / (2f * verticalTangent);
            return Mathf.Clamp(pixelsAtOneMetre / minimumPixels, 10f, 28f);
        }

        internal struct Flight
        {
            internal Vector3 origin, initialVelocity, terminalVelocity;
            internal Vector3 sourceNormal, contactPosition, contactNormal, flutterHeading;
            internal Vector4 uvRect;
            internal float drag, flutterAmplitude, flutterFrequency, seed;
            internal float size, aspect, contactTime, lifetime;
            internal bool touchesGround;
            internal float settleDrop;
        }

        internal static Flight Create(Vector3 origin, Vector3 initialVelocity,
            Vector3 terminalVelocity, Vector3 sourceNormal, Vector4 uvRect,
            uint seed, float size = 0.14f, Vector3? releaseDirection = null)
        {
            float variation = (seed & 0x00ffffffu) * (1f / 16777216f);
            int family = Mathf.Min(2, (int)(variation * 3f));
            // Related motion parameters describe a heavy, broad, or curled
            // leaf. Independent white-noise settings make the motion jittery.
            float fallScale = family == 0 ? 1.15f : family == 1 ? 0.80f : 0.95f;
            terminalVelocity.y = -Mathf.Clamp(Mathf.Abs(terminalVelocity.y) * fallScale, 0.40f, 2.2f);
            var flight = new Flight
            {
                origin = origin,
                initialVelocity = initialVelocity,
                terminalVelocity = terminalVelocity,
                sourceNormal = SafeNormal(sourceNormal),
                flutterHeading = HorizontalHeading(releaseDirection ?? terminalVelocity),
                contactNormal = Vector3.up,
                uvRect = uvRect,
                drag = 2.8f + variation * 1.2f,
                flutterAmplitude = family == 0 ? 0.06f + 0.04f * variation :
                    family == 1 ? 0.25f + 0.20f * variation : 0.10f + 0.12f * variation,
                // Cycles/second (the shared wave is not a radians API).
                // Keep the broad sway slow; fast motion belongs to blast tumble.
                flutterFrequency = 0.42f + 0.38f * variation,
                seed = variation,
                size = Mathf.Clamp(size * (MinimumSizeFactor + 0.31f * variation), 0.12f, 0.20f),
                aspect = family == 2 ? 0.48f + 0.15f * variation : 0.66f + 0.18f * variation,
                contactTime = MaximumFlightTime,
                lifetime = MaximumFlightTime + 3f
            };
            flight.contactPosition = EvaluateUnconstrained(in flight, flight.contactTime);
            return flight;
        }

        internal struct Carry
        {
            internal Vector3 offset, velocity;
        }

        // Exact solution of dv/dt = drag * (air - v) over one sample interval.
        // Position and velocity survive a retarget, including a reversal.
        internal static void Advect(ref Carry carry, Vector3 air, float drag, float dt)
        {
            if (!Finite(dt) || dt <= 0f || !Finite(drag) || drag <= 0f) return;
            if (!Finite(air)) air = Vector3.zero;
            float k = drag * dt;
            float response = k < 0.002f ? k * (1f - k * 0.5f) : 1f - Mathf.Exp(-k);
            Vector3 relative = carry.velocity - air;
            carry.offset += air * dt + relative * (response / drag);
            carry.velocity -= relative * response;
        }

        // Only the visible part of an already-resolved rival shot may shed leaves.
        // Clip both ends: its first gameplay hit remains an absolute endpoint.
        internal static bool ClipRivalSegment(Vector3 start, Vector3 end, Vector3 camera,
            out Vector3 clipped, out Vector3 direction, out float span)
        {
            const float radius = 16f;
            clipped = direction = Vector3.zero;
            span = 0f;
            if (!Finite(start) || !Finite(end) || !Finite(camera)) return false;
            Vector3 ray = end - start;
            float length = ray.magnitude;
            if (!Finite(length) || length < 1f) return false;
            direction = ray / length;
            Vector3 toCamera = camera - start;
            float along = Vector3.Dot(toCamera, direction);
            Vector3 lateral = toCamera - direction * along;
            float chordSquared = radius * radius - lateral.sqrMagnitude;
            if (!Finite(chordSquared) || chordSquared <= 0f) return false;
            float chord = Mathf.Sqrt(chordSquared);
            float first = Mathf.Max(0f, along - chord);
            float last = Mathf.Min(length - 0.10f, along + chord);
            span = last - first;
            if (span < 1f) return false;
            clipped = start + direction * first;
            return true;
        }

        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);

        internal static Vector3 SafeNormal(Vector3 value)
        {
            float squared = value.sqrMagnitude;
            return Finite(value) && squared > 0.00001f && Finite(squared)
                ? value / Mathf.Sqrt(squared) : Vector3.up;
        }

        internal static bool Valid(in Flight flight)
        {
            Vector4 uv = flight.uvRect;
            return Finite(flight.origin) && Finite(flight.initialVelocity) &&
                Finite(flight.terminalVelocity) && Finite(flight.sourceNormal) &&
                Finite(flight.contactPosition) && Finite(flight.contactNormal) &&
                Finite(flight.flutterHeading) && flight.flutterHeading.y == 0f &&
                Mathf.Abs(flight.flutterHeading.sqrMagnitude - 1f) < 0.0001f &&
                flight.origin.sqrMagnitude <= 1e12f && flight.contactPosition.sqrMagnitude <= 1e12f &&
                flight.initialVelocity.sqrMagnitude <= 4096f && flight.terminalVelocity.sqrMagnitude <= 256f &&
                Finite(flight.drag) && flight.drag >= 0.1f && flight.drag <= 12f &&
                Finite(flight.seed) && flight.seed >= 0f && flight.seed < 1f &&
                Finite(flight.flutterAmplitude) && flight.flutterAmplitude >= 0f && flight.flutterAmplitude <= 0.6f &&
                Finite(flight.flutterFrequency) && flight.flutterFrequency >= 0f && flight.flutterFrequency <= 4f &&
                Finite(flight.size) && flight.size >= 0.01f && flight.size <= 0.5f &&
                Finite(flight.aspect) && flight.aspect >= 0.1f && flight.aspect <= 3f &&
                Finite(flight.contactTime) && flight.contactTime > 0f && flight.contactTime <= MaximumFlightTime &&
                Finite(flight.settleDrop) && flight.settleDrop >= 0f && flight.settleDrop <= 0.04f &&
                Finite(flight.lifetime) && flight.lifetime > flight.contactTime && flight.lifetime <= MaximumFlightTime + 12f &&
                Finite(uv.x) && Finite(uv.y) && Finite(uv.z) && Finite(uv.w) &&
                uv.x >= 0f && uv.y >= 0f && uv.z > 0f && uv.w > 0f &&
                uv.x + uv.z <= 1.00001f && uv.y + uv.w <= 1.00001f;
        }

        // These exact scalar operations are duplicated in AarisLeafMotion.hlsl.
        // The smooth triangle has continuous first derivative at its shoulders.
        internal static float Wave(float cycles)
        {
            float phase = cycles - Mathf.Floor(cycles);
            float triangle = 1f - Mathf.Abs(2f * phase - 1f);
            return 2f * triangle * triangle * (3f - 2f * triangle) - 1f;
        }

        private static Vector3 HorizontalHeading(Vector3 direction)
        {
            direction.y = 0f;
            float squared = direction.sqrMagnitude;
            return Finite(squared) && squared > 0.00001f ? direction / Mathf.Sqrt(squared) : Vector3.right;
        }

        internal static Vector3 EvaluateUnconstrained(in Flight flight, float age)
        {
            float t = Mathf.Max(0f, age);
            float d = t / (1f + flight.drag * t);
            Vector3 position = flight.origin + flight.terminalVelocity * t +
                (flight.initialVelocity - flight.terminalVelocity) * d;
            // Holding this local swing plane across a wind turn preserves position.
            // The integrated carry follows the changing air independently.
            Vector3 along = flight.flutterHeading;
            var across = new Vector3(-along.z, 0f, along.x);
            float t2 = t * t;
            float attack = t2 / (t2 + 0.1225f);
            float phase = flight.seed * 7.23f;
            float sway = Wave(t * flight.flutterFrequency + phase);
            float drift = Wave(t * (flight.flutterFrequency * 0.73f) + phase * 1.71f);
            return position + (across * sway + along * (0.25f * drift)) *
                (flight.flutterAmplitude * attack);
        }

        internal static Vector3 Evaluate(in Flight flight, float age)
        {
            if (age >= flight.contactTime) return flight.contactPosition;
            return EvaluateUnconstrained(in flight, age);
        }

        internal static float MaxHorizontalDeviation(in Flight flight) => flight.flutterAmplitude * 1.031f;

        internal static float CardRadius(in Flight flight) =>
            0.5f * flight.size * Mathf.Sqrt(1f + flight.aspect * flight.aspect);

        // Exact only for a horizontal contact plane: flutter has no Y term.
        // Runtime terrain/obstacle planning must still find the first crossing.
        internal static bool TryFlatContactTime(in Flight flight, float groundY, out float time)
        {
            time = 0f;
            double h = (double)flight.origin.y - groundY;
            double s = -(double)flight.terminalVelocity.y;
            double k = flight.drag;
            if (h <= 0d || s <= 0d || k <= 0d || !Finite(groundY)) return false;
            double j = flight.initialVelocity.y + s;
            double a = k * s;
            double b = s - j - k * h;
            double root = Math.Sqrt(b * b + 4d * a * h);
            // Avoid cancellation for both signs of b.
            double result = b >= 0d ? 2d * h / (root + b) : (root - b) / (2d * a);
            if (double.IsNaN(result) || double.IsInfinity(result) || result <= 0d || result > MaximumFlightTime)
                return false;
            time = (float)result;
            return true;
        }

        private static Vector3 Unfluttered(in Flight flight, float t)
        {
            return flight.origin + flight.terminalVelocity * t +
                (flight.initialVelocity - flight.terminalVelocity) * (t / (1f + flight.drag * t));
        }

        private static Bounds SegmentBounds(in Flight flight, float start, float end)
        {
            // Rational drag can overshoot a changing-sign terminal velocity.
            // Include analytic extrema, not only the launch/landing endpoints.
            var bounds = new Bounds(Unfluttered(in flight, start), Vector3.zero);
            bounds.Encapsulate(Unfluttered(in flight, end));
            bounds.Encapsulate(flight.contactPosition);
            for (int axis = 0; axis < 3; axis++)
            {
                float terminal = flight.terminalVelocity[axis];
                float delta = flight.initialVelocity[axis] - terminal;
                if (Mathf.Abs(terminal) < 0.00001f || delta * terminal >= 0f) continue;
                float ratio = -delta / terminal;
                if (ratio <= 1f) continue;
                float t = (Mathf.Sqrt(ratio) - 1f) / flight.drag;
                if (t <= start || t >= end) continue;
                bounds.Encapsulate(Unfluttered(in flight, t));
            }
            float radius = CardRadius(in flight) + 0.025f;
            float horizontal = MaxHorizontalDeviation(in flight) + radius;
            bounds.Expand(new Vector3(horizontal * 2f, radius * 2f, horizontal * 2f));
            return bounds;
        }

        internal static Bounds ConservativeBounds(in Flight flight)
        {
            Bounds bounds = SegmentBounds(in flight, 0f, flight.contactTime);
            Bounds settling = SegmentBounds(in flight,
                Mathf.Max(0f, flight.contactTime - SettleSeconds), flight.contactTime);
            Vector3 normal = SafeNormal(flight.contactNormal);
            // The final card-plane correction can move a corner outside the
            // unprojected path AABB. Project the final segment's eight corners;
            // a linear projection's extrema lie at those corners.
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? settling.min.x : settling.max.x,
                    (i & 2) == 0 ? settling.min.y : settling.max.y,
                    (i & 4) == 0 ? settling.min.z : settling.max.z);
                float below = Vector3.Dot(corner - flight.contactPosition, normal);
                if (below < 0f) bounds.Encapsulate(corner - normal * below);
            }
            return bounds;
        }

        // Nine style arrays and one independently updated flight array.
        // SetVectorArray capacity is established at full size on the first upload.
        internal sealed class Buffer
        {
            private static readonly int OriginId = Shader.PropertyToID("_LeafOrigin");
            private static readonly int InitialId = Shader.PropertyToID("_LeafInitial");
            private static readonly int TerminalId = Shader.PropertyToID("_LeafTerminal");
            private static readonly int ContactId = Shader.PropertyToID("_LeafContact");
            private static readonly int NormalId = Shader.PropertyToID("_LeafNormal");
            private static readonly int MotionId = Shader.PropertyToID("_LeafMotion");
            private static readonly int UvId = Shader.PropertyToID("_LeafUV");
            private static readonly int LaunchId = Shader.PropertyToID("_LeafLaunch");
            private static readonly int HeadingId = Shader.PropertyToID("_LeafHeading");
            private static readonly int CarryId = Shader.PropertyToID("_LeafCarry");
            private readonly Vector4[] origins = new Vector4[Capacity];
            private readonly Vector4[] initials = new Vector4[Capacity];
            private readonly Vector4[] terminals = new Vector4[Capacity];
            private readonly Vector4[] contacts = new Vector4[Capacity];
            private readonly Vector4[] normals = new Vector4[Capacity];
            private readonly Vector4[] motions = new Vector4[Capacity];
            private readonly Vector4[] uvs = new Vector4[Capacity];
            private readonly Vector4[] launches = new Vector4[Capacity];
            private readonly Vector4[] headings = new Vector4[Capacity];
            private readonly Vector4[] carries = new Vector4[Capacity];
            private bool carryDirty = true;
            private bool contactDirty = true;
            private bool poseDirty = true;
            private bool styleDirty = true;

            internal bool Set(int slot, in Flight flight, float settleStart)
            {
                if ((uint)slot >= Capacity) throw new ArgumentOutOfRangeException(nameof(slot));
                if (!Valid(in flight) || !Finite(settleStart))
                {
                    Clear(slot);
                    return false;
                }
                Vector3 normal = SafeNormal(flight.contactNormal);
                Vector3 sourceNormal = SafeNormal(flight.sourceNormal);
                // A landing reuses the same flight. Avoid resending each
                // immutable 32-slot array when only the contact pose changed.
                Vector4 initial = new Vector4(flight.initialVelocity.x, flight.initialVelocity.y, flight.initialVelocity.z, flight.drag);
                Vector4 motion = new Vector4(flight.seed, flight.flutterAmplitude, flight.flutterFrequency, flight.aspect);
                Vector4 heading = new Vector4(flight.flutterHeading.x, 0f, flight.flutterHeading.z, 0f);
                if (!initials[slot].Equals(initial) || !motions[slot].Equals(motion) ||
                    !uvs[slot].Equals(flight.uvRect) || !headings[slot].Equals(heading))
                {
                    initials[slot] = initial;
                    motions[slot] = motion;
                    uvs[slot] = flight.uvRect;
                    headings[slot] = heading;
                    styleDirty = true;
                }
                origins[slot] = new Vector4(flight.origin.x, flight.origin.y, flight.origin.z, settleStart);
                terminals[slot] = new Vector4(flight.terminalVelocity.x, flight.terminalVelocity.y, flight.terminalVelocity.z, flight.contactTime);
                contacts[slot] = new Vector4(flight.contactPosition.x, flight.contactPosition.y, flight.contactPosition.z, flight.lifetime);
                normals[slot] = new Vector4(normal.x, normal.y, normal.z, flight.size);
                launches[slot] = new Vector4(sourceNormal.x, sourceNormal.y, sourceNormal.z, flight.touchesGround ? 1f + flight.settleDrop : 0f);
                poseDirty = contactDirty = true;
                return true;
            }

            internal void Clear(int slot)
            {
                if ((uint)slot >= Capacity) throw new ArgumentOutOfRangeException(nameof(slot));
                // Lifetime zero clips the entire card. Set replaces every style
                // field on reuse, so retiring a leaf need only clear its live data.
                if (contacts[slot].w != 0f)
                {
                    contacts[slot] = Vector4.zero;
                    contactDirty = true;
                }
                SetCarry(slot, Vector3.zero, 0f);
            }

            internal void SetCarry(int slot, Vector3 offset, float age)
            {
                if (!Finite(offset) || !Finite(age)) return;
                Vector4 next = new Vector4(offset.x, offset.y, offset.z, age);
                if (carries[slot].Equals(next)) return;
                carries[slot] = next;
                carryDirty = true;
            }

            internal bool Upload(Material material)
            {
                if (material == null || (!styleDirty && !poseDirty && !contactDirty && !carryDirty)) return false;
                if (carryDirty)
                {
                    material.SetVectorArray(CarryId, carries);
                    carryDirty = false;
                }
                if (contactDirty)
                {
                    material.SetVectorArray(ContactId, contacts);
                    contactDirty = false;
                }
                if (poseDirty)
                {
                    material.SetVectorArray(OriginId, origins);
                    material.SetVectorArray(TerminalId, terminals);
                    material.SetVectorArray(NormalId, normals);
                    material.SetVectorArray(LaunchId, launches);
                    poseDirty = false;
                }
                if (styleDirty)
                {
                    material.SetVectorArray(InitialId, initials);
                    material.SetVectorArray(MotionId, motions);
                    material.SetVectorArray(UvId, uvs);
                    material.SetVectorArray(HeadingId, headings);
                    styleDirty = false;
                }
                return true;
            }
        }
    }
}
