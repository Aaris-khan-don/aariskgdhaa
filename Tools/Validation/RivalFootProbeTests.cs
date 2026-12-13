using System;
using System.Reflection;

// Small Unity API test doubles. No assertions about actual physics or rendering.
internal struct Vector3
{
    internal float x, y, z;
    internal Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    internal static Vector3 up => new Vector3(0, 1, 0);
    internal static Vector3 down => new Vector3(0, -1, 0);
    public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator *(Vector3 a, float b) => new Vector3(a.x * b, a.y * b, a.z * b);
}
internal sealed class Transform
{
    internal Vector3 position;
    internal bool IsChildOf(Transform other) => ReferenceEquals(this, other);
}
internal sealed class GameObject { internal bool activeInHierarchy = true; }
internal class Collider { internal readonly Transform transform = new Transform(); }
internal sealed class CharacterController : Collider { internal bool enabled = true, isGrounded = true; }
internal struct RaycastHit { internal Collider collider; internal Vector3 normal, point; internal float distance; }
internal enum QueryTriggerInteraction { Ignore }
internal static class Time { internal static int frameCount; }
internal static class AarisRivalHitReceiver { internal static bool IsQueryReceiver(Collider collider) => false; }
internal static class Physics
{
    internal const int DefaultRaycastLayers = -5;
    internal static readonly Collider floor = new Collider();
    internal static readonly int[] counts = new int[100], lastFrame = new int[100], maxGap = new int[100];
    internal static int frame = -1, inFrame, total, returnedHits = 1;
    internal static int RaycastNonAlloc(Vector3 origin, Vector3 direction, RaycastHit[] hits,
        float distance, int mask, QueryTriggerInteraction trigger)
    {
        if (frame != Time.frameCount) { frame = Time.frameCount; inFrame = 0; }
        if (++inFrame > 3) throw new Exception("production dispatch exceeded three physical queries/frame");
        int slot = (int)origin.x / 4;
        if (counts[slot] != 0) maxGap[slot] = Math.Max(maxGap[slot], Time.frameCount - lastFrame[slot]);
        lastFrame[slot] = Time.frameCount; counts[slot]++; total++;
        if (returnedHits == 1)
            hits[0] = new RaycastHit { collider = floor, normal = Vector3.up,
                point = new Vector3(origin.x, 0, 0), distance = .45f };
        return returnedHits;
    }
    internal static void Reset()
    {
        Array.Clear(counts, 0, counts.Length); Array.Clear(lastFrame, 0, lastFrame.Length);
        Array.Clear(maxGap, 0, maxGap.Length); frame = -1; inFrame = total = 0; returnedHits = 1;
    }
}

/* PRODUCTION_QUEUE */

internal sealed class AarisOfflineBRDirector
{
    private const int RivalCount = 100;
    internal readonly AarisOfflineRival[] rivals = new AarisOfflineRival[RivalCount];
    internal readonly AarisRivalFootProbeQueue rivalFootProbeQueue = new AarisRivalFootProbeQueue(RivalCount);
    internal bool CanEngage = true;
    /* PRODUCTION_REQUEST */
}

internal sealed class AarisOfflineRival
{
    internal AarisOfflineBRDirector owner;
    internal bool isActiveAndEnabled = true, IsAlive = true, rivalPoseReady = true;
    internal bool detailedRenderingSuppressed, groundWindowVaultActive, rivalSupportValid;
    internal float rivalNextFootProbe;
    internal readonly GameObject visualRoot = new GameObject();
    internal readonly Transform rivalLeftFoot = new Transform(), rivalRightFoot = new Transform(), transform = new Transform();
    internal readonly CharacterController capsule = new CharacterController();
    internal readonly RaycastHit[] rivalFootHits = new RaycastHit[12];
    internal Vector3 rivalSupportPoint, rivalSupportNormal;
    internal readonly int slot;
    internal AarisOfflineRival(AarisOfflineBRDirector director, int index)
    {
        owner = director; slot = index; transform.position = new Vector3(index * 4, 0, 0);
        rivalNextFootProbe = (index % 7) * .016f;
    }
    internal void SubmitDue(float now)
    {
        // The production LateUpdate/foot-contact entry gates, before queuing.
        if (IsAlive && isActiveAndEnabled && rivalPoseReady && visualRoot.activeInHierarchy &&
            !detailedRenderingSuppressed && !groundWindowVaultActive && capsule.enabled && capsule.isGrounded &&
            now >= rivalNextFootProbe)
            owner.RequestRivalFootProbe(slot, this, now);
    }
    /* PRODUCTION_REFRESH */
}

internal static class FairnessTests
{
    private static readonly FieldInfo inspected = typeof(AarisRivalFootProbeQueue).GetField("inspected", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo pending = typeof(AarisRivalFootProbeQueue).GetField("count", BindingFlags.NonPublic | BindingFlags.Instance);
    private static void Require(bool result, string message) { if (!result) throw new Exception(message); }
    private static AarisOfflineBRDirector Roster(int count)
    {
        var director = new AarisOfflineBRDirector();
        for (int i = 0; i < count; i++) director.rivals[i] = new AarisOfflineRival(director, i);
        return director;
    }
    private static void NextFrame() { Time.frameCount++; }
    private static void Step(AarisOfflineBRDirector d, int count, float now, bool reversed)
    {
        NextFrame();
        for (int n = 0; n < count; n++)
        {
            int index = reversed ? count - n - 1 : n;
            AarisOfflineRival bot = d.rivals[index];
            if (bot != null) bot.SubmitDue(now);
        }
    }
    private static void FairRoster(int fps, int count, bool reversed)
    {
        Physics.Reset(); var d = Roster(count);
        int frames = fps * 180;
        for (int f = 0; f < frames; f++)
        {
            Step(d, count, f / (float)fps, reversed && (f / 11 % 2 == 1));
            Require((int)inspected.GetValue(d.rivalFootProbeQueue) <= 12, "stale inspection cap exceeded");
            Require((int)pending.GetValue(d.rivalFootProbeQueue) <= count, "duplicate/full queue invariant violated");
        }
        int minimum = int.MaxValue, maximum = 0, largestGap = 0;
        int gapBound = (int)Math.Ceiling(count / 3.0) + (int)Math.Ceiling(.12 * fps) + 6;
        for (int i = 0; i < count; i++)
        {
            minimum = Math.Min(minimum, Physics.counts[i]); maximum = Math.Max(maximum, Physics.counts[i]);
            largestGap = Math.Max(largestGap, Physics.maxGap[i]);
            Require(Physics.counts[i] >= frames / gapBound - 2, "visible rival starved");
            Require(Physics.maxGap[i] <= gapBound, "due rival exceeded FIFO service latency bound");
        }
        Console.WriteLine("PASS fairness fps=" + fps + " count=" + count + " changingOrder=" + reversed +
            " min=" + minimum + " max=" + maximum + " maxGapFrames=" + largestGap);
    }
    private static void DuplicateAndBoundaries()
    {
        var q = new AarisRivalFootProbeQueue(100); NextFrame();
        q.Enqueue(-1); q.Enqueue(100); q.Enqueue(int.MinValue); q.Enqueue(int.MaxValue);
        for (int i = 0; i < 100; i++) for (int copy = 0; copy < 100; copy++) q.Enqueue(i);
        int next = 0;
        while (next < 100)
        {
            NextFrame(); int served = 0;
            while (q.TryTake(Time.frameCount, out int slot))
            {
                Require(slot == next++, "duplicate suppression/FIFO order failed");
                served++; q.RecordProbe();
            }
            Require(served <= 3, "queue did not enforce three-query budget");
        }
        NextFrame(); Require(!q.TryTake(Time.frameCount, out _), "queue retained duplicate request");
        Console.WriteLine("PASS duplicates, invalid slots and full-capacity wrap");
    }
    private static void StaleAndReentry()
    {
        Physics.Reset(); var d = Roster(100); Step(d, 100, 1f, false);
        for (int i = 3; i < 99; i++)
        {
            switch (i % 9)
            {
                case 0: d.rivals[i].isActiveAndEnabled = false; break;
                case 1: d.rivals[i].IsAlive = false; break;
                case 2: d.rivals[i].visualRoot.activeInHierarchy = false; break;
                case 3: d.rivals[i].capsule.isGrounded = false; break;
                case 4: d.rivals[i].groundWindowVaultActive = true; break;
                case 5: d.rivals[i].rivalPoseReady = false; break;
                case 6: d.rivals[i].capsule.enabled = false; break;
                case 7: d.rivals[i] = null; break;
                case 8: d.rivals[i].detailedRenderingSuppressed = true; break;
            }
        }
        for (int frame = 0; frame < 15; frame++)
        {
            Step(d, 100, 2f + frame / 30f, false);
            Require((int)inspected.GetValue(d.rivalFootProbeQueue) <= 12, "hidden queue caused unbounded cleanup");
        }
        Require(Physics.counts[99] > 0, "trailing live actor blocked by dead/disabled/hidden queue");
        for (int i = 3; i < 99; i++) Require(Physics.counts[i] == 0, "ineligible queued actor cast physics ray");
        AarisOfflineRival obsolete = d.rivals[3];
        d.rivals[3] = new AarisOfflineRival(d, 3);
        NextFrame(); d.RequestRivalFootProbe(3, obsolete, 3f);
        Require(Physics.counts[3] == 0, "old owner could enqueue replacement slot");
        for (int i = 3; i < 99; i++) d.rivals[i] = new AarisOfflineRival(d, i);
        for (int frame = 0; frame < 100; frame++) Step(d, 100, 4f + frame / 30f, false);
        for (int i = 0; i < 100; i++) Require(Physics.counts[i] > 0, "reentered/replaced rival never reacquired support");
        Console.WriteLine("PASS hidden, airborne, disabled, dead, destroyed and reentered slots");
    }
    private static void RestartAndSaturation()
    {
        Physics.Reset(); var old = Roster(100); Step(old, 100, 1f, false);
        var fresh = Roster(100);
        for (int i = 0; i < 100; i++) fresh.rivals[i].SubmitDue(1f);
        Require(Physics.inFrame == 3, "same-frame restart exceeded global query ceiling");
        for (int match = 0; match < 4; match++)
        {
            fresh = Roster(100);
            int before = Physics.total;
            for (int frame = 0; frame < 100; frame++) Step(fresh, 100, 1f + frame / 30f, false);
            Require(Physics.total - before == 300, "restart did not retain bounded live progress");
        }
        fresh = Roster(16); Physics.returnedHits = 12;
        for (int frame = 0; frame < 60; frame++) Step(fresh, 16, 1f + frame / 30f, false);
        for (int i = 0; i < 16; i++) Require(!fresh.rivals[i].rivalSupportValid, "saturated query falsely accepted floor");
        Physics.returnedHits = 0;
        for (int frame = 0; frame < 60; frame++) Step(fresh, 16, 4f + frame / 30f, false);
        for (int i = 0; i < 16; i++) Require(!fresh.rivals[i].rivalSupportValid, "empty query retained stale floor");
        Console.WriteLine("PASS three restarts, same-frame global cap, saturated/empty physics results");
    }
    private static void NoSteadyStateAllocation()
    {
        Physics.Reset(); var d = Roster(100);
        for (int f = 0; f < 300; f++) Step(d, 100, f / 30f, false);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 300; f < 30000; f++) Step(d, 100, f / 30f, (f % 11) == 0);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(bytes == 0, "queue/dispatch/eligibility path allocated managed memory");
        Console.WriteLine("PASS allocation: 29,700 crowded frames, " + bytes + " managed bytes");
    }
    internal static void Main()
    {
        DuplicateAndBoundaries();
        foreach (int fps in new[] { 15, 30, 60 }) foreach (int count in new[] { 3, 10, 16, 25, 100 })
        { FairRoster(fps, count, false); FairRoster(fps, count, true); }
        StaleAndReentry(); RestartAndSaturation(); NoSteadyStateAllocation();
        Console.WriteLine("AARIS_FAIR_FOOT_QUERY_SCHEDULER_PASS");
    }
}
