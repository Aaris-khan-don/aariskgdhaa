#!/usr/bin/env python3
"""Compile and run the production deferred collider release coroutine with Mono.

No Unity engine/device is simulated: the harness proves method control flow,
native-claim counts, and preserved collision behavior under deterministic stubs.
"""
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "Assets/AarisWorld/Scripts/AarisNearbyColliders.cs").read_text(encoding="utf-8")


def extract_method(signature):
    start = SOURCE.index(signature)
    brace = SOURCE.index("{", start)
    depth = 0
    for i in range(brace, len(SOURCE)):
        if SOURCE[i] == "{":
            depth += 1
        elif SOURCE[i] == "}":
            depth -= 1
            if depth == 0:
                return SOURCE[start:i + 1]
    raise AssertionError("Source method had no closing brace")


HARNESS = r"""using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float xx,float yy,float zz) { x=xx;y=yy;z=zz; }
    }
    public struct Bounds
    {
        public Vector3 center, extents;
    }
    public class Transform { public Vector3 position; }
    public class Collider
    {
        private bool state = true;
        public static int enabledReads;
        public bool enabled
        {
            get { enabledReads++; return state; }
            set { state = value; }
        }
    }
    public static class Mathf
    {
        public static float Max(float a,float b) { return Math.Max(a,b); }
        public static float Clamp(float v,float a,float b) { return Math.Min(b,Math.Max(a,v)); }
    }
    public static class Time
    {
        public static double realtimeSinceStartupAsDouble { get { return 0d; } }
    }
}
namespace Aaris.MapReview
{
    internal static class AarisMobileStreamingFrameGate
    {
        internal static int claims;
        internal static bool LateFrameBusy;
        public static void ReservePhysicsStreamingFrame() { claims++; }
    }

    internal sealed class ReleaseFixture
    {
        private readonly List<int> pendingColliderRelease = new List<int>();
        private readonly List<int> active = new List<int>();
        private readonly bool[] colliderReleaseQueued;
        private readonly bool[] disabledByStreaming;
        private readonly bool[] vehicleSupportPinned;
        private readonly Collider[] obstacles;
        private readonly int[] wanted;
        private readonly Bounds[] worldBounds;
        private Transform target = new Transform();
        private int colliderReleaseCursor;
        private int query = 1;
        private float activationDistance = 55f;
        private object deferredColliderRelease = new object();
        private const float ColliderReleaseMargin = 6f;
        private const int AndroidReleaseUpdatesPerFrame = 12;
        private const int AndroidReleaseClockCheckInterval = 4;
        private const double AndroidReleaseFrameBudgetSeconds = .001;

        public ReleaseFixture(int n, int actualRetirements)
        {
            colliderReleaseQueued = new bool[n];
            disabledByStreaming = new bool[n];
            vehicleSupportPinned = new bool[n];
            obstacles = new Collider[n];
            wanted = new int[n];
            worldBounds = new Bounds[n];
            for (int i=0; i<n; i++)
            {
                pendingColliderRelease.Add(i);
                colliderReleaseQueued[i] = true;
                obstacles[i] = new Collider();
                wanted[i] = i < actualRetirements ? 0 : query;
                worldBounds[i] = new Bounds { center = new Vector3(300f,0f,0f) };
            }
        }
        // Controlled ownership input only: real bounds, execution order and
        // native wheel/bridge contact are covered by the Unity residency QA.
        private bool IsVehicleSupportPinned(int index) => vehicleSupportPinned[index];

        __PRODUCTION_METHOD__

        private int DisabledCount()
        {
            int count=0;
            for (int i = 0; i < obstacles.Length; i++)
            {
                bool disabled = !obstacles[i].enabled;
                Assert(disabledByStreaming[i] == disabled,
                    "only actual streaming retirements should become inactive cover");
                if (disabled) count++;
            }
            return count;
        }
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        private static void CheckReacquiredQueueNoClaims()
        {
            var fixture = new ReleaseFixture(21, 0);
            var work=fixture.ReleaseDistantAcrossFrames();
            AarisMobileStreamingFrameGate.claims=0;
            Assert(work.MoveNext(), "initial coroutine yield missing");
            Assert(AarisMobileStreamingFrameGate.claims==0, "claimed before native work");
            Assert(work.MoveNext(), "first queued retirement budget yield missing");
            Assert(AarisMobileStreamingFrameGate.claims==0, "stale queue stole admission");
            Assert(fixture.DisabledCount()==0, "reentered collider disabled");
            Assert(!work.MoveNext(), "unexpected extra batch");
            Assert(fixture.DisabledCount()==0 &&
                   AarisMobileStreamingFrameGate.claims==0,
                   "no-op batch should not reserve");
        }
        private static void CheckReacquiredReads()
        {
            // Count production calls only. DisabledCount also reads enabled.
            foreach (int departures in new int[] { 0, 2, 12 })
            {
                var fixture = new ReleaseFixture(12, departures);
                var work = fixture.ReleaseDistantAcrossFrames();
                Collider.enabledReads = 0;
                Assert(work.MoveNext() && work.MoveNext() && !work.MoveNext(),
                    "changed the twelve-entry budget");
                Console.WriteLine("departures={0} enabledReads={1}", departures, Collider.enabledReads);
                Assert(Collider.enabledReads == departures,
                    "expected " + departures + " enabled reads, observed " + Collider.enabledReads);
                Assert(fixture.DisabledCount() == departures, "wrong retirement count");
            }
            var pending = new ReleaseFixture(96, 96);
            var release = pending.ReleaseDistantAcrossFrames();
            Assert(release.MoveNext() && release.MoveNext(), "missing first batch");
            // Simulate rivals reclaiming half the queue while the worker sleeps.
            for (int slot = 0; slot < 100; slot++)
                pending.RetainForNextRefresh(12 + slot % 48);
            Collider.enabledReads = 0;
            while (release.MoveNext()) { }
            Assert(Collider.enabledReads == 36, "read pinned walls after resuming");
            Assert(pending.DisabledCount() == 48 && pending.active.Count == 48,
                "support or retirement lost across queue compaction");
            for (int i = 0; i < 96; i++)
                Assert(!pending.colliderReleaseQueued[i] &&
                    pending.obstacles[i].enabled == (i >= 12 && i < 60),
                    "stale release left incorrect queue or collider state");
        }
        private static void CheckRealTwoFrames()
        {
            var fixture = new ReleaseFixture(20, 20);
            var work=fixture.ReleaseDistantAcrossFrames();
            AarisMobileStreamingFrameGate.claims=0;
            Assert(work.MoveNext(), "initial yield missing");
            Assert(AarisMobileStreamingFrameGate.claims==0,"claim before work");
            Assert(work.MoveNext(),"expected first twelve batch");
            Assert(fixture.DisabledCount()==12, "first frame must retire exactly 12");
            Assert(AarisMobileStreamingFrameGate.claims==1, "one claim per actual frame");
            Assert(!work.MoveNext(),"second batch must finish");
            Assert(fixture.DisabledCount()==20, "remaining colliders not released");
            Assert(AarisMobileStreamingFrameGate.claims==2, "second frame must claim once");
        }
        private static void CheckMixedNoopAndReal()
        {
            var fixture = new ReleaseFixture(12, 2);
            var work=fixture.ReleaseDistantAcrossFrames();
            AarisMobileStreamingFrameGate.claims=0;
            Assert(work.MoveNext(), "initial yield missing");
            Assert(work.MoveNext(), "first budget yield missing");
            Assert(fixture.DisabledCount()==2, "must release only two eligible entries");
            Assert(AarisMobileStreamingFrameGate.claims==1,
                   "real physics batch should claim once");
            Assert(!work.MoveNext(), "extra work after queue drained");
            Assert(AarisMobileStreamingFrameGate.claims==1, "extra no-op claimed frame");
        }
        private static void CheckVehicleSupportSurvivesStaleQueue()
        {
            var fixture = new ReleaseFixture(1, 1);
            fixture.vehicleSupportPinned[0] = true;
            var work = fixture.ReleaseDistantAcrossFrames();
            AarisMobileStreamingFrameGate.claims = 0;
            Assert(work.MoveNext(), "initial pinned release yield missing");
            Assert(!work.MoveNext(), "single pinned queue should drain");
            Assert(fixture.DisabledCount() == 0 &&
                   AarisMobileStreamingFrameGate.claims == 0,
                   "live vehicle support must survive a stale release without claiming a frame");
            Assert(fixture.pendingColliderRelease.Count == 0 &&
                   !fixture.colliderReleaseQueued[0],
                   "skipped pin must not leave a stale queue ownership bit");

            // A later spatial refresh requeues the no-longer-pinned solid.
            // Do not expect a drained stale coroutine to invent new work.
            fixture.vehicleSupportPinned[0] = false;
            Assert(fixture.active.Count == 1 && fixture.active[0] == 0, "lost pin ownership");
            fixture.query++;
            fixture.pendingColliderRelease.AddRange(fixture.active);
            fixture.active.Clear();
            fixture.colliderReleaseQueued[0] = true;
            work = fixture.ReleaseDistantAcrossFrames();
            Assert(work.MoveNext(), "released pin must use normal retirement pacing");
            Assert(!work.MoveNext(), "released pin queue should drain");
            Assert(fixture.DisabledCount() == 1 &&
                   AarisMobileStreamingFrameGate.claims == 1,
                   "released vehicle support must retire once and reserve its native frame");
        }
        private static void CheckPinAcquiredBetweenReleaseBatches()
        {
            var fixture = new ReleaseFixture(20, 20);
            var work = fixture.ReleaseDistantAcrossFrames();
            AarisMobileStreamingFrameGate.claims = 0;
            Assert(work.MoveNext(), "initial multi-batch yield missing");
            Assert(work.MoveNext(), "first retirement batch yield missing");
            Assert(fixture.DisabledCount() == 12 &&
                   AarisMobileStreamingFrameGate.claims == 1,
                   "first ordinary batch must retire normally before pin acquisition");
            for (int i = 12; i < 20; i++) fixture.vehicleSupportPinned[i] = true;
            Assert(!work.MoveNext(), "second pinned batch should drain");
            Assert(fixture.DisabledCount() == 12 &&
                   AarisMobileStreamingFrameGate.claims == 1,
                   "new support ownership must be rechecked after coroutine yield");
        }
        private static void CheckReturnBetweenSpatialRefreshes()
        {
            // A 3 m refresh near the edge queues the wall at 62 m. The
            // player moves back 2 m before the coroutine resumes. This is
            // below the travel trigger, so no grid refresh has reacquired it.
            var fixture = new ReleaseFixture(1, 1);
            fixture.worldBounds[0] = new Bounds { center = new Vector3(72,200,0), extents = new Vector3(10,1,4) };
            AarisMobileStreamingFrameGate.claims = 0;
            for (int pass = 0; pass < 3000; pass++)
            {
                var work = fixture.ReleaseDistantAcrossFrames();
                Assert(work.MoveNext(), "missing defer");
                fixture.target.position = new Vector3(2,0,0);
                Assert(!work.MoveNext(), "one-item queue must drain");
                Assert(fixture.DisabledCount() == 0, "re-entered wall was disabled");
                Assert(fixture.active.Count == 1 && fixture.active[0] == 0,
                    "retained wall lost from future refreshes");
                // Only tracked walls are considered when moving away again.
                fixture.target.position = new Vector3(0,0,0);
                fixture.query++;
                fixture.pendingColliderRelease.AddRange(fixture.active);
                fixture.colliderReleaseQueued[0] = true;
                fixture.active.Clear();
            }
            Assert(AarisMobileStreamingFrameGate.claims == 0, "retention stole a native frame");
            var final = fixture.ReleaseDistantAcrossFrames();
            Assert(final.MoveNext() && !final.MoveNext() && fixture.DisabledCount() == 1,
                "the next real departure must retire the wall");
            Assert(fixture.active.Count == 0 && AarisMobileStreamingFrameGate.claims == 1,
                "departure must release ownership exactly once");
        }
        private static void CheckContendedRelease()
        {
            AarisMobileStreamingFrameGate.claims = 0;
            AarisMobileStreamingFrameGate.LateFrameBusy = true;
            var f = new ReleaseFixture(20, 20);
            var work = f.ReleaseDistantAcrossFrames();
            Assert(work.MoveNext(), "initial yield");
            Assert(work.MoveNext() && f.colliderReleaseQueued[0] && f.colliderReleaseCursor == 0,
                "late work lost queue ownership");
            f.vehicleSupportPinned[0] = true;
            f.wanted[1] = f.query;
            f.worldBounds[2] = new Bounds { center = new Vector3(62,0,0) };
            f.target.position = new Vector3(2,0,0);
            Assert(work.MoveNext() && f.colliderReleaseCursor == 3 && f.DisabledCount() == 0 &&
                AarisMobileStreamingFrameGate.claims == 0, "lost updated residency during delay");
            Assert(work.MoveNext() && f.DisabledCount() == 4 &&
                AarisMobileStreamingFrameGate.claims == 1, "busy progress slice");
            Assert(work.MoveNext() && f.DisabledCount() == 4, "did not space busy slices");
            AarisMobileStreamingFrameGate.LateFrameBusy = false;
            Assert(work.MoveNext() && f.DisabledCount() == 16, "normal budget did not return");
            Assert(!work.MoveNext() && f.DisabledCount() == 17 && f.active.Count == 2,
                "busy queue dropped retained walls");

            f = new ReleaseFixture(96, 96);
            work = f.ReleaseDistantAcrossFrames();
            AarisMobileStreamingFrameGate.LateFrameBusy = true;
            Assert(work.MoveNext(), "initial yield");
            for (int frame = 1; frame <= 72; frame++)
                Assert(work.MoveNext() && f.DisabledCount() == 4 * (frame / 3),
                    "sustained pressure starved or stacked releases");
            Assert(!work.MoveNext() && f.pendingColliderRelease.Count == 0, "busy drain");
            AarisMobileStreamingFrameGate.LateFrameBusy = false;
        }
        private static void CheckContinuousQueue()
        {
            var fixture = new ReleaseFixture(96, 96);
            var work = fixture.ReleaseDistantAcrossFrames();
            Assert(work.MoveNext(), "initial yield missing");
            for (int pass = 0; pass < 3000; pass++)
            {
                Assert(work.MoveNext(), "worker lost its backlog");
                Assert(fixture.pendingColliderRelease.Count <= 192,
                    "processed queue history grew with match time");
                for (int j = 0; j < 12; j++)
                {
                    int i = (12 * pass + j) % 96;
                    Assert(!fixture.obstacles[i].enabled && !fixture.colliderReleaseQueued[i],
                        "deferred FIFO skipped or duplicated an entry");
                    fixture.obstacles[i].enabled = true;
                    fixture.disabledByStreaming[i] = false;
                    fixture.pendingColliderRelease.Add(i);
                    fixture.colliderReleaseQueued[i] = true;
                }
            }
            while (work.MoveNext()) { }
            Assert(fixture.DisabledCount() == 96 && fixture.pendingColliderRelease.Count == 0,
                "last batch was not drained");
        }
        private static void CheckRepeatedSupportPins()
        {
            var fixture = new ReleaseFixture(96, 96);
            var release = fixture.ReleaseDistantAcrossFrames();
            Assert(release.MoveNext(), "initial deferred frame");
            for (int tick = 0; tick < 300; tick++)
                for (int slot = 0; slot < 100; slot++)
                    fixture.RetainForNextRefresh(slot % 48);
            Assert(fixture.active.Count == 48, "multiple pins duplicated active entries");
            for (int i = 0; i < 48; i++)
                Assert(fixture.wanted[i] == fixture.query, "pin must own this query");
            while (release.MoveNext()) { }
            Assert(fixture.DisabledCount() == 48, "stale work retired pinned cover");
            fixture.active.Clear();
            fixture.query++;
            fixture.RetainForNextRefresh(4);
            Assert(fixture.active.Count == 1, "new query must accept a new pin");
        }
        public static void Main()
        {
            CheckReacquiredReads();
            CheckContendedRelease();
            CheckRepeatedSupportPins();
            CheckContinuousQueue();
            CheckReturnBetweenSpatialRefreshes();
            CheckReacquiredQueueNoClaims();
            CheckRealTwoFrames();
            CheckMixedNoopAndReal();
            CheckVehicleSupportSurvivesStaleQueue();
            CheckPinAcquiredBetweenReleaseBatches();
            Console.WriteLine("AARIS_COLLIDER_RELEASE_PRODUCTION_CSHARP_PASS");
        }
    }
}
""".replace("__PRODUCTION_METHOD__", extract_method(
    "private static void HorizontalOffset(") + "\n" + extract_method(
    "private void RetainForNextRefresh(int i)") + "\n" + extract_method(
    "private IEnumerator ReleaseDistantAcrossFrames()"))


def main():
    mcs, mono = shutil.which("mcs"), shutil.which("mono")
    if not mcs or not mono:
        raise SystemExit("Requires mono-mcs / mono runtime to compile source")
    with tempfile.TemporaryDirectory(prefix="aaris-collider-release-csharp-",
                                     dir="/tmp") as d:
        source = Path(d) / "ReleaseFixture.cs"
        exe = Path(d) / "ReleaseFixture.exe"
        source.write_text(HARNESS, encoding="utf-8")
        subprocess.run([mcs, "-langversion:latest", "-out:" + str(exe), str(source)],
                       check=True, timeout=45)
        result = subprocess.run([mono, str(exe)], check=True, stdout=subprocess.PIPE,
                                text=True, timeout=20)
        assert "AARIS_COLLIDER_RELEASE_PRODUCTION_CSHARP_PASS" in result.stdout
        print(result.stdout.strip())


if __name__ == "__main__":
    main()
