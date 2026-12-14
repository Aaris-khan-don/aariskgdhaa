using System;

// API doubles deliberately count/guard native access. Production guards are
// inserted by run_mobile_diagnostics_csharp.py before compilation.
enum ProfilerMarkerDataUnit { Bytes, Nanoseconds, Count }
struct ProfilerRecorder
{
    public bool Valid;
    public ProfilerMarkerDataUnit UnitType;
    public int Count;
    public long Value;
    public long LastValue
    {
        get
        {
            if (!Valid || Count == 0) throw new Exception("Invalid native sample read");
            return Value;
        }
    }
}

static class AarisMobileStreamingFrameGate
{
    public static int RetiredAdditiveSceneCount;
    public static bool Constrained;
    public static bool IsConstrainedDevice() => Constrained;
}

static class AarisAndroidMemoryPressure
{
    public static int Queries;
    public static bool Due, Pressure;
    public static bool TrySample(out bool pressure)
    {
        Queries++;
        pressure = Pressure;
        return Due;
    }
}

sealed class RuntimeFixture
{
    public bool proactiveAssetCleanupPending;
    public void Tick()
    {
        /* MEMORY_GUARD */
    }
    /* BYTE_READER */
}

static class MobileDiagnosticsTests
{
    private static int assertions;
    private static void Require(bool passed, string message)
    {
        assertions++;
        if (!passed) throw new Exception(message);
    }

    /* PRESSURE */
    private static void TestWorldPressure()
    {
        var p = new Pressure();
        for (int i = 0; i < 300; i++) p.Observe(i % 60 == 0 ? .75f : 1f / 30f);
        Require(!p.Heavy, "Isolated loading stalls should not remove shadows");
        p.ResetWindow();
        for (int i = 0; i < 11; i++) p.Observe(.1f);
        Require(!p.Heavy, "One bad window should not change the world");
        p.ResetWindow();
        for (int i = 0; i < 10; i++) p.Observe(.1f);
        Require(!p.Heavy, "Resume must discard pre-pause history");
        for (int i = 0; i < 13; i++) p.Observe(1f / 9f);
        Require(p.Heavy, "Sustained 9-10 FPS must release the shadow pass");
        Require(!p.Severe, "Do not resize with the first shadow change");
        for (int i = 0; i < 24; i++) p.Observe(.1f);
        Require(p.Severe && p.Heavy, "Sustained 10 FPS did not reduce pixel load");
        p.Observe(float.NaN);
        Require(p.Severe, "Bad timing must not reset the active tier");
        for (int i = 0; i < 240; i++) p.Observe(1f / 30f);
        Require(!p.Severe, "Restore clarity before extending the draw range");
        Require(p.Heavy, "Brief recovery should not cause quality oscillation");
        for (int i = 0; i < 100; i++) p.Observe(1f / 30f);
        Require(!p.Heavy, "Stable 30 FPS should restore nearby shadows");
        for (int i = 0; i < 120; i++) p.Observe(.05f);
        Require(p.Heavy && !p.Severe, "20 FPS must trim clutter without resizing the world");
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100000; i++) p.Observe(i % 10 == 0 ? .05f : .033f);
        Require(GC.GetAllocatedBytesForCurrentThread() == start, "Pressure sampling allocated");
    }

    /* INTERVAL */
    private static void TestWholeInterval()
    {
        var history = new FrameInterval();
        history.Reset(8);
        // Only the first two seconds hitch. All these misses have already
        // left the 180-frame adaptation ring by the time of the report.
        for (int i = 0; i < 30; i++) history.Add(.0731f);
        for (int i = 0; i < 400; i++) history.Add(1f / 30);
        var first = history.Finish(10);
        Require(first.frames == 430 && first.over50Ms == 30 && first.over100Ms == 0, "early stalls");
        Require(first.collections == 2 && first.seconds > 15.5 && first.seconds < 15.6, "interval totals");
        Require(first.p50Ms == 33.5f && first.p95Ms >= 73.09f && first.p99Ms <= 73.25f, "nearest ranks");
        Require(history.Finish(10).frames == 0, "no duplicate samples");
        for (int i = 0; i < 99; i++) history.Add(.01f);
        history.Add(2.75f);
        var second = history.Finish(10);
        Require(second.frames == 100 && second.collections == 0 && second.p99Ms == 10.25f, "rank boundary");
        Require(second.atLeastOneSecond == 1 && second.maxMs == 2750f, "exact long stall");
        history.Add(3f);
        history.Reset(20);
        history.Add(float.NaN); history.Add(float.PositiveInfinity); history.Add(-.1f); history.Add(0f);
        history.Add(1f);
        var afterPause = history.Finish(21);
        Require(afterPause.frames == 1 && afterPause.p50Ms == 1000f &&
            afterPause.maxMs == 1000f && afterPause.collections == 1, "resume boundary");
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = 0;
        for (int i = 0; i < 120; i++)
        {
            for (int frame = 0; frame < 900; frame++) history.Add(1f / 60);
            count += history.Finish(21).frames;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(count == 108000 && allocated == 0, "30 minute loop allocations: " + allocated);
    }

    public static void Main()
    {
        TestWorldPressure();
        TestWholeInterval();
        var runtime = new RuntimeFixture();
        AarisMobileStreamingFrameGate.Constrained = true;
        AarisAndroidMemoryPressure.Due = true;
        AarisAndroidMemoryPressure.Pressure = true;
        // Cold start and arbitrarily long stationary play have no retired
        // scene assets: not even one Android memory-query call is useful.
        for (int i = 0; i < 1000; i++) runtime.Tick();
        Require(AarisAndroidMemoryPressure.Queries == 0, "No retirement must issue zero memory queries");
        Require(!runtime.proactiveAssetCleanupPending, "No retirement cannot request proactive cleanup");

        AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount = 1;
        runtime.Tick();
        Require(AarisAndroidMemoryPressure.Queries == 1, "First actual retirement must query memory pressure");
        Require(runtime.proactiveAssetCleanupPending, "Pressure plus retired scene must request cleanup");
        AarisAndroidMemoryPressure.Due = false;
        AarisAndroidMemoryPressure.Pressure = false;
        runtime.Tick();
        Require(runtime.proactiveAssetCleanupPending, "No fresh sample must preserve the pending decision");
        AarisAndroidMemoryPressure.Due = true;
        runtime.Tick();
        Require(!runtime.proactiveAssetCleanupPending, "Fresh recovery signal must cancel proactive cleanup");

        int queries = AarisAndroidMemoryPressure.Queries;
        AarisMobileStreamingFrameGate.Constrained = false;
        runtime.Tick();
        Require(AarisAndroidMemoryPressure.Queries == queries, "Unconstrained devices must not gain new memory polls");
        AarisMobileStreamingFrameGate.Constrained = true;
        AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount = 0;
        runtime.Tick();
        Require(AarisAndroidMemoryPressure.Queries == queries, "Clearing reclamation debt must stop queries again");

        Require(RuntimeFixture.ReadGcAllocatedBytes(default(ProfilerRecorder)) == -1L,
            "Missing counter must stay unavailable");
        var counter = new ProfilerRecorder { Valid = true, UnitType = ProfilerMarkerDataUnit.Bytes };
        Require(RuntimeFixture.ReadGcAllocatedBytes(counter) == -1L,
            "No completed sample must stay unavailable");
        counter.Count = 1;
        Require(RuntimeFixture.ReadGcAllocatedBytes(counter) == 0L,
            "Valid measured zero allocations must remain zero");
        counter.Value = 65536L;
        Require(RuntimeFixture.ReadGcAllocatedBytes(counter) == 65536L,
            "Measured allocation bytes must retain their exact value");
        counter.UnitType = ProfilerMarkerDataUnit.Nanoseconds;
        Require(RuntimeFixture.ReadGcAllocatedBytes(counter) == -1L,
            "Timing units cannot be misreported as bytes");
        counter.UnitType = ProfilerMarkerDataUnit.Count;
        Require(RuntimeFixture.ReadGcAllocatedBytes(counter) == -1L,
            "Allocation event counts cannot be misreported as bytes");
        counter.UnitType = ProfilerMarkerDataUnit.Bytes;
        counter.Value = -4L;
        Require(RuntimeFixture.ReadGcAllocatedBytes(counter) == -1L,
            "Negative counter data must stay unavailable");
        Console.WriteLine("MOBILE_DIAGNOSTICS_CSHARP_PASS assertions=" + assertions);
    }
}
