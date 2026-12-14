using System;
using Pressure = AarisMobileWorldBudget.Pressure;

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

// Real pressure, tier and adaptive scale code against controlled pipeline
// properties. No renderer, GPU or device timings are simulated by these types.
static class Mathf
{
    public static float Min(float x, float y) => Math.Min(x, y);
    public static float Max(float x, float y) => Math.Max(x, y);
    public static float Clamp(float value, float low, float high) => Min(high, Max(low, value));
    public static float Abs(float value) => Math.Abs(value);
    public static bool Approximately(float x, float y) => Abs(x - y) < .000001f;
}
sealed class Terrain
{
    public float treeDistance, detailObjectDistance, basemapDistance, heightmapPixelError;
}
sealed class UniversalRenderPipelineAsset { public float renderScale = 1f, shadowDistance = 70f; }
static class QualitySettings { public static float lodBias = 1f; }
internal sealed class AarisMobileWorldBudget { /* WORLD_BUDGET */ }

static class MobileDiagnosticsTests
{
    private static int assertions;
    private static void Require(bool passed, string message)
    {
        assertions++;
        if (!passed) throw new Exception(message);
    }

    private sealed class ResolutionFixture
    {
        private static class Application { internal const int targetFrameRate = 30; }
        private static class AarisAndroidThermalGovernor
        {
            internal static bool ModerateThermalPressure => false;
            internal static bool SuspendSpeculativePrefetch => false;
        }
        private sealed class Sample
        {
            internal int gpuTimingSamples = 8, cpuLimitedSamples = 1, gpuLimitedSamples = 7;
            internal float p75FrameMs = 44f, p95FrameMs = 50f, p99FrameMs = 55f, meanGpuFrameMs = 42f;
            internal float renderScale;
        }
        private struct FixedSettings { internal bool Applied; }
        private FixedSettings fixedAndroidRenderSettings;
        private readonly UniversalRenderPipelineAsset androidPipeline = new UniversalRenderPipelineAsset();
        private AarisMobileWorldBudget temporaryWorldBudget;
        private bool adaptiveAndroidResolution = true;
        private float lastAppliedRenderScale = 1f, originalRenderScale = 1f, minimumAndroidRenderScale = .84f;
        private int lastTargetFps = 30, slowIntervals, steadyIntervals, frameIndex, frameCount;
        private float lastEffectiveTargetFps = 30f;
        private float EffectiveAndroidTargetFps(int requested) => requested;
        /* TUNING */

        private ResolutionFixture()
        {
            temporaryWorldBudget = new AarisMobileWorldBudget(androidPipeline, null);
        }
        private void Expect(float scale, string reason) =>
            Require(Mathf.Approximately(androidPipeline.renderScale, scale), reason);

        internal static void Test()
        {
            var slow = new Sample();
            var healthy = new Sample { p75FrameMs = 33f, p95FrameMs = 33f, p99FrameMs = 33f, meanGpuFrameMs = 15f };
            var f = new ResolutionFixture();
            f.TuneAndroidResolution(slow);
            f.TuneAndroidResolution(slow);
            f.Expect(.95f, "GPU tuning lost while temporary detail relief active");
            f.temporaryWorldBudget.SetResolutionPressure(true, false);
            f.Expect(.65f, "Stale baseline prevented severe relief");
            f.temporaryWorldBudget.SetResolutionPressure(false, false);
            f.Expect(.95f, "Recovery lost adapted scale");
            for (int i = 0; i < 4; i++) f.TuneAndroidResolution(healthy);
            f.temporaryWorldBudget.Restore();
            f.Expect(.975f, "Releasing detail relief reverted adaptive recovery");

            f = new ResolutionFixture();
            f.TuneAndroidResolution(slow);
            f.temporaryWorldBudget.SetResolutionPressure(false, true);
            for (int i = 0; i < 4; i++) f.TuneAndroidResolution(healthy);
            f.Expect(.8f, "Normal tuning overwrote flight cap");
            f.temporaryWorldBudget.Restore();
            f.Expect(1f, "Landing did not restore scale");
            f.TuneAndroidResolution(slow);
            f.Expect(1f, "Pre-flight slow window survived cap");
            f.androidPipeline.renderScale = .89f;
            f.TuneAndroidResolution(slow);
            f.TuneAndroidResolution(slow);
            f.temporaryWorldBudget.SetResolutionPressure(true, false);
            f.temporaryWorldBudget.Restore();
            f.Expect(.89f, "External settings overwritten");

            f = new ResolutionFixture();
            f.fixedAndroidRenderSettings.Applied = true;
            f.TuneAndroidResolution(slow);
            f.TuneAndroidResolution(slow);
            f.Expect(1f, "Adaptive settings took over a fixed profile");
            f.fixedAndroidRenderSettings.Applied = false;
            f.lastTargetFps = 60;
            f.TuneAndroidResolution(slow);
            Require(f.frameIndex == 0 && f.frameCount == 0, "Refresh change retained samples");
        }
    }

    private static void TestPeriodicHitches()
    {
        foreach (int hz in new[] { 25, 30, 45, 60 })
        {
            float step = 1f / hz;
            foreach (float spacing in new[] { .5f, 1f, 2f, 5f })
            {
                var p = new Pressure();
                int transitions = 0;
                bool resized = false;
                float next = spacing;
                for (float t = 0f; t < 120f;)
                {
                    float dt = step;
                    if (t >= next) { dt = .1f; next += spacing; }
                    bool before = p.Heavy;
                    p.Observe(dt, step);
                    t += dt;
                    if (p.Heavy != before) transitions++;
                    resized |= p.Severe || p.Sustained;
                }
                string profile = hz + " Hz, " + spacing + " s";
                Require(!resized, "Isolated slow frames switched resolution/profile at " + profile);
                Require(spacing <= 1f ? p.Heavy && transitions == 1 : !p.Heavy && transitions == 0,
                    "Unexpected periodic relief transitions at " + profile + " count " + transitions);
                for (int i = 0; i < hz * 14; i++) p.Observe(step, step);
                Require(!p.Heavy, "Detail did not return at " + profile);
            }
        }
        // Windows that straddle a pause or a refresh change cannot qualify together.
        foreach (bool pause in new[] { false, true })
        {
            var p = new Pressure();
            for (int i = 0; i < 60; i++) p.Observe(i % 15 == 0 ? .1f : 1f / 30f);
            if (pause) p.ResetWindow();
            float step = pause ? 1f / 30f : 1f / 60f;
            for (int i = 0; i < (pause ? 60 : 120); i++) p.Observe(i % (pause ? 15 : 30) == 0 ? .1f : step, step);
            Require(!p.Heavy, "Hitch history survived a timing reset");
        }
    }

    private static void TestWarmMatch()
    {
        var p = new Pressure();
        for (int i = 0; i < 3600; i++) p.Observe(1f / 30f);
        Require(!p.Heavy, "Healthy first two minutes changed detail");
        for (int i = 0; i < 50; i++) p.Observe(i % 5 == 0 ? 2f / 30f : 1f / 30f);
        Require(!p.Heavy, "Short burst changed detail");
        for (int i = 0; i < 90; i++) p.Observe(i % 5 == 0 ? 2f / 30f : 1f / 30f);
        Require(p.Heavy && !p.Severe && !p.Sustained, "Recurring misses need reversible relief only");
        for (int i = 0; i < 900; i++) p.Observe(1f / 30f, hot: true);
        Require(p.Heavy && !p.Severe, "Restored expensive passes while still hot");
        for (int i = 0; i < 360; i++) p.Observe(1f / 30f);
        Require(!p.Heavy, "Did not recover after cooling");

        p = new Pressure();
        for (int i = 0; i < 1800; i++) p.Observe(1f / 25f, 1f / 25f);
        Require(!p.Heavy, "Healthy 25 FPS divisor was treated as a missed 30 FPS target");
        for (int i = 0; i < 60; i++) p.Observe(1f / 24f, 1f / 30f);
        for (int i = 0; i < 60; i++) p.Observe(1f / 25f, 1f / 25f);
        Require(!p.Heavy, "Combined distinct display modes");
        for (int i = 0; i < 120; i++) p.Observe(1f / 24f, 1f / 30f);
        Require(p.Heavy && !p.Severe && !p.Sustained, "Sustained 24 FPS missed a 30 FPS target");

        foreach (int fps in new[] { 45, 60 })
        {
            p = new Pressure();
            for (int i = 0; i < 300; i++) p.Observe(1f / 30f, 1f / fps);
            Require(!p.Heavy, "Steady 30 on a faster screen was treated as jitter");
            for (int i = 0; i < 600; i++) p.Observe((i % 6 == 0 ? 1.65f : 1f) / fps, 1f / fps);
            Require(p.Heavy && !p.Severe && !p.Sustained, "Missed high-refresh stutter at " + fps);
        }

        // Simulate a device that meets budget only while the relief is active.
        // A fixed recovery timer used to oscillate for the rest of the match.
        foreach (bool resize in new[] { false, true })
        {
            p = new Pressure();
            int transitions = 0;
            for (float time = 0f; time < 180f;)
            {
                bool previous = resize ? p.Severe : p.Heavy;
                float dt = previous ? 1f / 30f : resize ? .075f : .05f;
                p.Observe(dt);
                time += dt;
                if (previous != (resize ? p.Severe : p.Heavy)) transitions++;
            }
            Require(transitions > 1 && transitions <= 10, "Repeated restoration churn: " + transitions);
            for (int i = 0; i < 3300; i++) p.Observe(1f / 30f);
            Require(!p.Heavy && !p.Severe, "Recovery delay did not expire");
        }
    }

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
        TestWarmMatch();
        TestPeriodicHitches();
        ResolutionFixture.Test();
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
