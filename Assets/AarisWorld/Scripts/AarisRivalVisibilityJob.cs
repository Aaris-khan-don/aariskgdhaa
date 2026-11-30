#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace Aaris.MapReview
{
    // A results-only camera hint. Worker threads never touch actors, Unity
    // objects, receivers or physics; a real sight probe still runs on demand.
    internal sealed class AarisRivalVisibilityJob : IDisposable
    {
        private struct Candidate
        {
            public Vector3 position;
            public byte registered;
        }

        [BurstCompile]
        private struct CameraProbe : IJobParallelFor
        {
            [ReadOnly] public NativeArray<Candidate> candidates;
            [ReadOnly] public NativeArray<Plane> planes;
            [WriteOnly] public NativeArray<byte> visibility;
            public Vector3 player;
            public float rangeSquared;

            public void Execute(int index)
            {
                Candidate candidate = candidates[index];
                if (candidate.registered == 0 ||
                    (candidate.position - player).sqrMagnitude >= rangeSquared)
                {
                    visibility[index] = 0;
                    return;
                }

                Vector3 center = candidate.position;
                center.y += 0.95f;
                for (int i = 0; i < planes.Length; i++)
                {
                    Plane plane = planes[i];
                    float margin = i == 5 ? 2f : 1.2f;
                    if (Vector3.Dot(plane.normal, center) + plane.distance < -margin)
                    {
                        visibility[index] = 1;
                        return;
                    }
                }
                visibility[index] = 2;
            }
        }

        private NativeArray<Candidate> candidates;
        private NativeArray<Plane> planes;
        private NativeArray<byte> results;
        private JobHandle handle;
        internal bool Pending { get; private set; }

        internal AarisRivalVisibilityJob(int count)
        {
            candidates = new NativeArray<Candidate>(count, Allocator.Persistent);
            planes = new NativeArray<Plane>(6, Allocator.Persistent);
            results = new NativeArray<byte>(count, Allocator.Persistent);
        }

        internal void Schedule(Vector3[] positions, bool[] registered, Plane[] view,
            Vector3 player, float rangeSquared)
        {
            for (int i = 0; i < candidates.Length; i++)
                candidates[i] = new Candidate
                {
                    position = positions[i],
                    registered = registered[i] ? (byte)1 : (byte)0
                };
            for (int i = 0; i < planes.Length; i++) planes[i] = view[i];

            handle = new CameraProbe
            {
                candidates = candidates,
                planes = planes,
                visibility = results,
                player = player,
                rangeSquared = rangeSquared
            }.Schedule(candidates.Length, 32);
            Pending = true;
            JobHandle.ScheduleBatchedJobs();
        }

        internal bool TryComplete()
        {
            if (!Pending || !handle.IsCompleted) return false;
            handle.Complete();
            Pending = false;
            return true;
        }

        internal byte At(int slot) => results[slot];

        public void Dispose()
        {
            if (Pending) handle.Complete();
            Pending = false;
            results.Dispose();
            planes.Dispose();
            candidates.Dispose();
        }
    }
}
#endif
