using System;
using UnityEngine;

namespace Aaris.MapReview
{
    public enum AarisTacticalSoundKind : byte { Footstep, Gunfire, Vehicle }

    public struct AarisTacticalSoundEvent
    {
        public Vector3 Position;
        public float ExpiresAt, Range;
        public int SourceId;
        public AarisTacticalSoundKind Kind;
    }

    /// <summary>
    /// Bounded auditory memory, not enemy tracking. Positions change only when
    /// a real producer reports another sound; visibility never reveals actors.
    /// The queue and caller-owned output are allocated once with the match.
    /// </summary>
    internal sealed class AarisTacticalSoundQueue
    {
        internal const int Capacity = 24;
        private readonly AarisTacticalSoundEvent[] entries = new AarisTacticalSoundEvent[Capacity];
        // Independent, newest-first shortlist for the two direction labels.
        // Nearby footsteps can fill every radar slot during a firefight.
        private readonly AarisTacticalSoundEvent[] shots = new AarisTacticalSoundEvent[4];
        internal int ShotSlots => shots.Length;
        internal AarisTacticalSoundEvent ShotAt(int index) => shots[index];

        private void RememberShot(AarisTacticalSoundEvent shot)
        {
            int index = 0;
            while (index < shots.Length - 1 && shots[index].SourceId != shot.SourceId) index++;
            for (; index > 0; index--) shots[index] = shots[index - 1];
            shots[0] = shot;
        }

        // Only the prefix written in this CopyVisible call is read. Recompute
        // for the current listener each time, including after a restart.
        private readonly float[] visibleScores = new float[Capacity];
        private int cursor, count;
        internal int Count => count;

        internal static float AudibleRange(AarisTacticalSoundKind kind) =>
            kind == AarisTacticalSoundKind.Footstep ? 35f :
            kind == AarisTacticalSoundKind.Gunfire ? 180f : 90f;

        internal static float Lifetime(AarisTacticalSoundKind kind) =>
            kind == AarisTacticalSoundKind.Footstep ? .85f :
            kind == AarisTacticalSoundKind.Gunfire ? 1.35f : .8f;

        internal bool TryPush(AarisTacticalSoundKind kind, Vector3 position,
            Vector3 listener, int sourceId, bool isLocal, float now)
        {
            if (isLocal || (uint)kind > (uint)AarisTacticalSoundKind.Vehicle ||
                !Finite(position) || !Finite(listener) || !Finite(now) || now < 0f) return false;
            float range = AudibleRange(kind);
            if ((position - listener).sqrMagnitude > range * range) return false;
            if (kind == AarisTacticalSoundKind.Gunfire && sourceId > 0)
                RememberShot(Make(kind, position, sourceId, now, range));
            int free = -1, weakestSlot = cursor;
            float weakestScore = float.PositiveInfinity;
            for (int offset = 0; offset < Capacity; offset++)
            {
                int i = (cursor + offset) % Capacity;
                AarisTacticalSoundEvent item = entries[i];
                if (item.ExpiresAt <= now)
                {
                    if (item.ExpiresAt != 0f) { entries[i] = default; count--; }
                    if (free < 0) free = i;
                    continue;
                }
                // Repeated shots/steps from one source refresh one glyph.
                // Legacy callers without identity merge only a tiny local area.
                bool sameSource = sourceId != 0 ? item.SourceId == sourceId :
                    item.SourceId == 0 && (item.Position - position).sqrMagnitude <= 9f;
                if (item.Kind == kind && sameSource)
                {
                    entries[i] = Make(kind, position, sourceId, now, range);
                    return true;
                }
                // Refresh duplicate sources even when space is available.
                // Only a full ring needs to choose an eviction candidate.
                if (count < Capacity) continue;
                float score = Score(item, (item.Position - listener).sqrMagnitude) +
                    .15f * (item.ExpiresAt - now) / Lifetime(item.Kind);
                if (score >= weakestScore) continue;
                weakestScore = score;
                weakestSlot = i;
            }
            // Under a burst, preserve near threats even when far engines or
            // sustained gunfire would have overwritten them in FIFO order.
            // A full ring must also compare the incoming cue. Replacing its
            // weakest entry unconditionally can erase a close footstep when
            // all remembered sources are more salient than this new sound.
            AarisTacticalSoundEvent incoming = Make(kind, position, sourceId, now, range);
            if (free < 0 && Score(incoming, (position - listener).sqrMagnitude) +
                .15f * (incoming.ExpiresAt - now) / Lifetime(kind) < weakestScore) return false;
            int slot = free >= 0 ? free : weakestSlot;
            if (entries[slot].ExpiresAt == 0f) count++;
            entries[slot] = incoming;
            cursor = (slot + 1) % Capacity;
            return true;
        }

        private static AarisTacticalSoundEvent Make(AarisTacticalSoundKind kind,
            Vector3 position, int source, float now, float range) => new AarisTacticalSoundEvent
        { Kind = kind, Position = position, SourceId = source, Range = range, ExpiresAt = now + Lifetime(kind) };

        // Highest-salience cues win the fixed display budget. No array sort,
        // comparator delegate, list, LINQ, world search or per-update strings.
        internal int CopyVisible(Vector3 listener, float now, AarisTacticalSoundEvent[] output,
            bool includeGunfire = true)
        {
            if (output == null || !Finite(listener) || !Finite(now)) return 0;
            int used = 0;
            for (int i = 0; i < Capacity; i++)
            {
                AarisTacticalSoundEvent item = entries[i];
                if (item.ExpiresAt == 0f) continue;
                if (now >= item.ExpiresAt)
                { entries[i] = default; count--; continue; }
                // The compact radar has separate bearings for shots. Skip them
                // before ranking so they cannot evict a drawable step or engine.
                if (!includeGunfire && item.Kind == AarisTacticalSoundKind.Gunfire) continue;
                float distanceSquared = (item.Position - listener).sqrMagnitude;
                if (distanceSquared > item.Range * item.Range) continue;
                float priority = Score(item, distanceSquared);
                int insert = used;
                while (insert > 0 && priority > visibleScores[insert - 1]) insert--;
                if (insert >= output.Length) continue;
                int last = Mathf.Min(used, output.Length - 1);
                for (int move = last; move > insert; move--)
                {
                    output[move] = output[move - 1];
                    visibleScores[move] = visibleScores[move - 1];
                }
                visibleScores[insert] = priority;
                output[insert] = item;
                used = Mathf.Min(used + 1, output.Length);
            }
            for (int i = used; i < output.Length; i++) output[i] = default;
            return used;
        }

        private static float Score(AarisTacticalSoundEvent item, float distanceSquared) =>
            (item.Kind == AarisTacticalSoundKind.Footstep ? 1.30f :
             item.Kind == AarisTacticalSoundKind.Gunfire ? 1.15f : 1f) -
            distanceSquared / (item.Range * item.Range);

        internal void ResetForNewMatch()
        {
            Array.Clear(entries, 0, entries.Length);
            Array.Clear(shots, 0, shots.Length);
            cursor = count = 0;
        }

        internal static bool Finite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
