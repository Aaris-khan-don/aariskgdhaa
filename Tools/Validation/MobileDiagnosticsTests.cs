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
    public enum Work { General }
    public enum FrameActivity { Turn = 1, Shot = 2, Loot = 512, BotWake = 1024 }
    public static int PreviousActivity, PreviousWork;
    public static void ResetObservedFrameTiming() { }
    public static void ReadCompletedFrame(out int activity, out int work)
    {
        activity = PreviousActivity;
        work = PreviousWork;
    }
    public static int RetiredAdditiveSceneCount;
    public static bool Constrained;
    public static bool IsConstrainedDevice() => Constrained;
    public static bool Available = true, Claimed, CameraTurning, DueOnly;
    public static bool ContinuationAvailable = true;
    public static bool UnusedAssetCleanupInProgress;
    public static int Requests, PeriodicSignals;
    public static float PacedSeconds = 1f / 30f;
    public static float RefreshSeconds;
    /* LATE_INTERVAL */
    public static float CurrentPacedFrameBudgetSeconds() => PacedSeconds;
    public static bool WorldWorkReserved => false;
    public static int SevereSignals, DistrictHolds;
    public static void HoldDistrictPrefetch() { DistrictHolds++; }
    public static void MarkSeverePressure() { SevereSignals++; }
    public static void MarkPeriodicStalls() { PeriodicSignals++; }
    public static bool TryClaimMeasuredWork(Work work, bool due = false)
    {
        Requests++;
        if (!Available || Claimed || (DueOnly && !due)) return false;
        Claimed = true;
        return true;
    }
    public static bool TryClaimOptionalModelBuild() => TryClaimMeasuredWork(Work.General);
    public static bool CanContinueMeasuredWork(Work work) => ContinuationAvailable;
    public static bool ObserveFrameTiming(double cpu, double gpu, ulong timestamp = 0) => true;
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
    public const float Deg2Rad = (float)Math.PI / 180f;
    public static int Min(int x, int y) => Math.Min(x, y);
    public static float Min(float x, float y) => Math.Min(x, y);
    public static float Max(float x, float y) => Math.Max(x, y);
    public static float Clamp(float value, float low, float high) => Min(high, Max(low, value));
    public static float Abs(float value) => Math.Abs(value);
    public static float Tan(float value) => (float)Math.Tan(value);
    public static float Atan(float value) => (float)Math.Atan(value);
    public static bool Approximately(float x, float y) => Abs(x - y) < .000001f;
}
static class Shader
{
    public static float GrassRange;
    public static int Writes;
    public static int PropertyToID(string name) => name == "_AarisGrassInvRangeSq" ? 1 :
        throw new Exception("Unexpected foliage global");
    public static float GetGlobalFloat(int id) => GrassRange;
    public static void SetGlobalFloat(int id, float value) { GrassRange = value; Writes++; }
}
sealed class Terrain
{
    public float treeDistance, treeBillboardDistance;
    private float baseRange, patchError;
    public static int GeometryReads, GeometryWrites;
    public float basemapDistance
    {
        get { GeometryReads++; return baseRange; }
        set { GeometryWrites++; baseRange = value; }
    }
    public float heightmapPixelError
    {
        get { GeometryReads++; return patchError; }
        set { GeometryWrites++; patchError = value; }
    }
    private float details;
    public int detailWrites;
    public float detailObjectDistance
    {
        get => details;
        set { details = value; detailWrites++; }
    }
    private float treeLod = 1f;
    public int lodWrites;
    public float treeLODBiasMultiplier
    {
        get => treeLod;
        set { treeLod = value; lodWrites++; }
    }
}
sealed class UniversalRenderPipelineAsset
{
    public float renderScale = 1f, shadowDistance = 70f;
    public int msaaSampleCount = 1;
}
static class Screen { public static int width = 1280, height = 720; }
static class QualitySettings { public static float lodBias = 1f; }
static class AarisDistantGrass
{
    public static bool Available;
    public static Camera ScopeCamera;
    public static void SetScopeCamera(Camera camera) => ScopeCamera = camera;
}
static class Time { public static float timeScale = 1f, unscaledTime, unscaledDeltaTime; public static int frameCount; }
struct Vector3 { public float x, y, z; }
struct Vector4
{
    public float x, y, z, w;
    public Vector4(float x, float y, float z, float w)
    { this.x = x; this.y = y; this.z = z; this.w = w; }
}
sealed class Transform { public Vector3 position, forward; }
static class AarisChunkHlodGroup
{
    public static bool Limited;
    public static void LimitOutsideView(Camera view) { Limited = view != null; }
    public static void LimitDistantProxies(bool value, Vector3 eye) { Limited = value; }
}
sealed class Camera { public Transform transform = new Transform(); public bool isActiveAndEnabled = true, orthographic; public float fieldOfView = 60f, aspect = 1.8f; }
sealed class AarisThirdPersonPlayer { public bool AimRequested = true; public Camera AimCamera; public float AimLookScale = 1f, AimPresentation, SprintTreeScale = 1f; }
sealed class AarisOfflineDrop
{
    public enum DropPhase { InPlane, Freefall, Opening, Gliding, Landing, Landed }
    public DropPhase Phase;
    public bool RouteReady;
    public bool isActiveAndEnabled = true, HasLanded, HighAltitudeView;
    public T GetComponent<T>() where T : new() => new T();
}
static class AarisAndroidThermalGovernor
{
    public static bool ModerateThermalPressure, SuspendSpeculativePrefetch;
}
internal sealed class AarisMobileWorldBudget { /* WORLD_BUDGET */ }

static class MobileDiagnosticsTests
{
    private static int assertions;
    private static void Require(bool passed, string message)
    {
        assertions++;
        if (!passed) throw new Exception(message);
    }

    // Replay the production early Update policy and LateUpdate together.
    // The gate double models another owner's reservation, not engine timing.
    private sealed class WorldFrameFixture
    {
        private readonly UniversalRenderPipelineAsset androidPipeline = new UniversalRenderPipelineAsset();
        private readonly FrameInterval frameInterval = new FrameInterval();
        private readonly Terrain[] terrains;
        private AarisOfflineDrop startupDrop;
        private AarisThirdPersonPlayer scopedViewPlayer;
        private AarisMobileWorldBudget worldBudget, temporaryWorldBudget;
        private Pressure worldPressure;
        private bool monitorFromFlight, highView, appliedHighView, appliedBusyView, appliedCriticalView, appliedCompactGrass;
        private float criticalScale;
        private bool cpuOnlyTiming;
        private float latestCpuOnlyFrameMs;
        private int timingSamples, cpuLimitedSamples, gpuLimitedSamples;
        private double gpuFrameTimeTotalMs;
        private bool lowMemoryPending, criticalAssetCleanupPending;
        private bool vegetationRecoveryPending;
        private bool scopedVegetationRangeAvailable;
        private bool appliedMeadow;
        private float flightResolutionUntil, nextScopedViewCheck;
        private int scopedVegetationTier, worldBudgetWorkFrame = -1;
        private int foliageReads;
        private Terrain[] foliageTiles;
        private Terrain[] mobileFoliageTiles
        {
            get { foliageReads++; return foliageTiles; }
            set { foliageTiles = value; }
        }
        private Vector4[] foliageFootprints;
        private float[] originalTreeDistances, appliedTreeDistances, originalDetailDistances, appliedDetailDistances;
        private float[] originalBillboardDistances, appliedBillboardDistances;
        private const float LandingRenderGraceSeconds = 1.5f;
        private void ApplyWorldBudget() { worldBudget = new AarisMobileWorldBudget(androidPipeline, terrains); }
        // Native recorder and writer stand-ins for the actual Android callbacks.
        private AarisMobileWorldBudget.FramePacing framePacing;
        private ProfilerRecorder cpuOnlyFrameRecorder;
        private bool resumeLandscapeWind, adaptiveRecoveryPending;
        private int frameIndex, frameCount, timingFrameCounter, cpuOnlyTimingSamples;
        private int slowIntervals, steadyIntervals, fixedStepsInWindow, peakFixedStepsInWindow;
        private double cpuMainTimeTotalMs, cpuRenderTimeTotalMs;
        private float sampleAt;
        private const float ReportInterval = 15f;
        private static void SetCpuOnlyFrameTimingPaused(ref ProfilerRecorder recorder, bool paused) { }
        private void Record(string reason) { Require(reason == "pause", "Unexpected lifecycle report"); }
        /* WORLD_FRAME */

        private WorldFrameFixture(bool temporary = false, int samples = 1, int tileCount = 1)
        {
            terrains = new Terrain[tileCount];
            for (int i = 0; i < tileCount; i++)
                terrains[i] = new Terrain { basemapDistance = 500f, heightmapPixelError = 3f,
                    treeDistance = 600f, detailObjectDistance = 100f, treeBillboardDistance = 100f };
            androidPipeline.msaaSampleCount = samples;
            QualitySettings.lodBias = 1f;
            Time.timeScale = 1f;
            if (temporary) temporaryWorldBudget = new AarisMobileWorldBudget(androidPipeline, terrains, true);
            else
            {
                worldBudget = new AarisMobileWorldBudget(androidPipeline, terrains);
                worldBudget.SetGrassRange(AarisMobileWorldBudget.WideDetails);
            }
            mobileFoliageTiles = terrains;
            originalTreeDistances = Array.ConvertAll(terrains, t => 600f);
            appliedTreeDistances = Array.ConvertAll(terrains, t => AarisMobileWorldBudget.WideTrees);
            originalDetailDistances = Array.ConvertAll(terrains, t => 100f);
            appliedDetailDistances = Array.ConvertAll(terrains, t => AarisMobileWorldBudget.WideDetails);
            originalBillboardDistances = Array.ConvertAll(terrains, t => 100f);
            appliedBillboardDistances = Array.ConvertAll(terrains, t => 85f);
            for (int i = 0; !temporary && i < tileCount; i++)
            {
                terrains[i].treeDistance = appliedTreeDistances[i];
                terrains[i].detailObjectDistance = appliedDetailDistances[i];
                terrains[i].treeBillboardDistance = appliedBillboardDistances[i];
            }
            AarisMobileStreamingFrameGate.Requests = 0;
            AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress = false;
            AarisMobileStreamingFrameGate.ContinuationAvailable = true;
        }
        private void Tick(int frame, bool available = true, float dt = 1f / 30f, float clockHz = 30f)
        {
            Time.frameCount = frame;
            Time.unscaledTime = frame / clockHz;
            Time.unscaledDeltaTime = dt;
            AarisMobileStreamingFrameGate.Available = available;
            AarisMobileStreamingFrameGate.Claimed = false;
            ObserveWorldFrame(dt);
            LateUpdate();
        }
        public static void TestPresentedPhase()
        {
            var f = new WorldFrameFixture();
            f.startupDrop = new AarisOfflineDrop { Phase = AarisOfflineDrop.DropPhase.InPlane };
            f.Tick(1);
            f.startupDrop.RouteReady = true;
            f.frameInterval.Add(.2f);
            f.Tick(2);
            f.startupDrop.Phase = AarisOfflineDrop.DropPhase.Freefall;
            f.frameInterval.Add(.03f);
            f.Tick(3);
            f.startupDrop.Phase = AarisOfflineDrop.DropPhase.Opening;
            f.frameInterval.Add(.095f);
            var sample = f.frameInterval.Finish(0);
            Require(sample.loadingOrUnknown.maxMs == 200f && sample.plane.frames == 1 &&
                sample.plane.atLeast50Ms == 0 && sample.freefall.atLeast50Ms == 1 &&
                sample.canopy.frames == 0, "phase tags must describe the preceding presented frame");
        }

        private void BusyView()
        {
            worldBudget.SetPressure(true);
            appliedBusyView = true;
            terrains[0].treeDistance = appliedTreeDistances[0] = AarisMobileWorldBudget.BusyTrees;
            terrains[0].detailObjectDistance = appliedDetailDistances[0] = AarisMobileWorldBudget.PressureDetails;
            terrains[0].treeBillboardDistance = appliedBillboardDistances[0] = 55f;
        }
        private static void TestGroundProxyRecovery()
        {
            foreach (bool temporary in new[] { false, true })
            {
                var f = new WorldFrameFixture(temporary);
                f.startupDrop = new AarisOfflineDrop { HasLanded = true };
                var lens = new Camera();
                f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = lens };
                int frame = 0;
                for (; frame < 75;)
                {
                    f.Tick(++frame, true, 1f / 15f);
                    Require(AarisChunkHlodGroup.Limited == f.worldPressure.Severe,
                        "Distant meshes changed outside sustained ground pressure");
                }
                Require(f.worldPressure.Severe && !f.worldPressure.Critical && AarisChunkHlodGroup.Limited,
                    "First sustained resize left all distant meshes active");
                lens.fieldOfView = 40f;
                f.Tick(++frame, false);
                Require(!AarisChunkHlodGroup.Limited, "Blocked frame delayed lens visibility");
                lens.fieldOfView = 60f;
                f.Tick(++frame, false);
                Require(AarisChunkHlodGroup.Limited, "Wide lens did not restore ground limit");
                for (int i = 0; i < 270; i++) f.Tick(++frame, false);
                Require(!f.worldPressure.Severe && AarisChunkHlodGroup.Limited,
                    "Distant meshes returned on an occupied frame");
                f.Tick(++frame);
                Require(AarisChunkHlodGroup.Limited, "Distant meshes returned with resolution recovery");
                for (int i = 0; i < 120; i++) f.Tick(++frame);
                Require(!AarisChunkHlodGroup.Limited, "Distant meshes stayed hidden after recovery");
            }
        }

        private static void TestPersistentOverload()
        {
            foreach (int height in new[] { 720, 900, 1080 })
            foreach (bool cpuBound in new[] { false, true })
            {
                Screen.height = height;
                var f = new WorldFrameFixture();
                f.timingSamples = 5;
                f.cpuLimitedSamples = cpuBound ? 4 : 1;
                f.gpuLimitedSamples = cpuBound ? 1 : 4;
                for (int i = 1; i <= 135; i++)
                {
                    f.Tick(i, false, i % 3 == 0 ? .100f : .050f);
                    if (i == 45) Require(f.androidPipeline.renderScale == 1f, "Resize before four windows");
                    if (i == 90) Require(f.androidPipeline.renderScale == .65f &&
                        f.terrains[0].treeBillboardDistance == 55f, "Missing intermediate relief");
                }
                float expected = cpuBound || height == 720 ? .65f : height == 900 ? .60f : .55f;
                Terrain tile = f.terrains[0];
                Require(f.worldPressure.Critical && Mathf.Approximately(f.androidPipeline.renderScale, expected),
                    "15 FPS critical scale mismatch at height " + height + " cpuBound=" + cpuBound);
                Require(tile.treeDistance == 240f && tile.treeBillboardDistance == 40f &&
                    tile.detailObjectDistance == 40f, "Critical relief changed close cover or missed geometry");
                // A new report clears the timing counts. Do not reallocate a
                // target on that boundary, or restore on an interaction frame.
                f.timingSamples = f.cpuLimitedSamples = f.gpuLimitedSamples = 0;
                for (int i = 136; i <= 285; i++) f.Tick(i, false);
                Require(Mathf.Approximately(f.androidPipeline.renderScale, expected) &&
                    tile.treeBillboardDistance == 40f && tile.detailObjectDistance == 40f,
                    "Deferred recovery escaped the native-work reservation");
                f.Tick(286);
                Require(f.androidPipeline.renderScale == .65f && tile.treeBillboardDistance == 55f &&
                    tile.detailObjectDistance == 40f, "Skipped the intermediate recovery tier");
                for (int i = 287; i <= 380; i++) f.Tick(i);
                Require(f.androidPipeline.renderScale == 1f && f.androidPipeline.shadowDistance == 0f,
                    "Heavy passes returned with the target resize");
                for (int i = 381; i <= 480; i++) f.Tick(i);
                Require(f.androidPipeline.shadowDistance == 48f && tile.treeDistance == 360f &&
                    tile.treeBillboardDistance == 85f, "Did not restore stable wide view");
            }
            Screen.height = 720;
            var stalled = new WorldFrameFixture();
            AarisMobileStreamingFrameGate.DistrictHolds = 0;
            for (int i = 1; i <= 10; i++) stalled.Tick(i, false, 1f);
            Require(stalled.worldPressure.Critical && stalled.androidPipeline.renderScale == .65f &&
                AarisMobileStreamingFrameGate.DistrictHolds > 0, "Lost district hold at 1 FPS");
            stalled.startupDrop = new AarisOfflineDrop();
            stalled.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = new Camera() };
            stalled.UpdateGroundView();
            Require(!AarisChunkHlodGroup.Limited, "Flight must keep the complete island");
            stalled.startupDrop.HasLanded = true;
            stalled.UpdateGroundView();
            Require(AarisChunkHlodGroup.Limited, "Grounded wide view missed critical relief");
            stalled.scopedViewPlayer.AimLookScale = .5f;
            stalled.UpdateGroundView();
            Require(!AarisChunkHlodGroup.Limited, "Scoped view lost distant cover");
            stalled.scopedViewPlayer.AimLookScale = 1f;
            stalled.scopedViewPlayer.AimCamera.fieldOfView = 40f;
            stalled.UpdateGroundView();
            Require(!AarisChunkHlodGroup.Limited, "Narrow lens lost distant cover");
            stalled.scopedViewPlayer.AimCamera.fieldOfView = 60f;
            for (int i = 11; i <= 420; i++) stalled.Tick(i);
            Require(!AarisChunkHlodGroup.Limited, "Healthy frames did not restore skyline");
            int holds = AarisMobileStreamingFrameGate.DistrictHolds;
            stalled.Tick(421);
            Require(AarisMobileStreamingFrameGate.DistrictHolds == holds &&
                stalled.androidPipeline.renderScale == 1f, "Stale district hold after recovery");

            var zoom = new WorldFrameFixture();
            zoom.scopedVegetationRangeAvailable = true;
            for (int i = 1; i <= 90; i++) zoom.Tick(i, false, .1f);
            zoom.scopedViewPlayer = new AarisThirdPersonPlayer {
                AimCamera = new Camera { fieldOfView = 16f },
                AimLookScale = Mathf.Tan(8f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad)
            };
            zoom.Tick(100);
            Require(zoom.scopedVegetationTier == 2 && zoom.terrains[0].treeBillboardDistance == 85f &&
                zoom.terrains[0].treeDistance > 360f, "Critical view clipped accepted zoom range");
            zoom.scopedViewPlayer.AimLookScale = 1f;
            zoom.scopedViewPlayer.AimCamera.fieldOfView = 60f;
            zoom.Tick(101, false);
            Require(zoom.terrains[0].treeBillboardDistance == 40f && zoom.terrains[0].treeDistance == 240f,
                "Zoom exit retained full detail on a busy frame");

            var pipeline = new UniversalRenderPipelineAsset { msaaSampleCount = 4 };
            var budget = new AarisMobileWorldBudget(pipeline, null);
            budget.SetPressure(true);
            Require(pipeline.msaaSampleCount == 4, "A regular hitch changed MSAA");
            budget.SetResolutionPressure(true, false);
            Require(pipeline.msaaSampleCount == 1, "Unlisted GPU kept 4x MSAA under severe load");
            budget.SetResolutionPressureWithRecovery(false, false, false);
            Require(pipeline.msaaSampleCount == 1 && budget.NeedsRecovery(true, false, false),
                "MSAA growth bypassed admission");
            budget.Restore();
            Require(pipeline.msaaSampleCount == 4 && pipeline.renderScale == 1f, "MSAA not restored");
            budget.SetResolutionPressure(true, false);
            pipeline.msaaSampleCount = 2;
            budget.Restore();
            Require(pipeline.msaaSampleCount == 2, "Overwrote another MSAA owner");
        }

        private static void TestSustainedGroundLoad()
        {
            foreach (int fps in new[] { 17, 18, 19, 20 })
            foreach (int height in new[] { 720, 1080 })
            foreach (bool adreno610 in new[] { false, true })
            foreach (float cpuMs in new[] { -1f, 12f, 38f })
            {
                Screen.height = height;
                var f = new WorldFrameFixture(tileCount: 4);
                f.worldBudget.Restore();
                f.androidPipeline.renderScale = .80f;
                f.worldBudget = new AarisMobileWorldBudget(f.androidPipeline, f.terrains,
                    preview: false, adreno610: adreno610, reducedTarget: true);
                f.cpuOnlyTiming = true;
                f.latestCpuOnlyFrameMs = cpuMs;
                f.startupDrop = new AarisOfflineDrop { HasLanded = true };
                var camera = new Camera();
                f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = camera };
                AarisMobileStreamingFrameGate.DistrictHolds = 0;
                int frame = 0;
                while (frame < 4 * fps - 1) f.Tick(++frame, true, 1f / fps);
                Require(!AarisChunkHlodGroup.Limited && f.androidPipeline.renderScale == .80f &&
                    AarisMobileStreamingFrameGate.DistrictHolds == 0, "Early fallback on a brief dip");
                while (frame < 6 * fps) f.Tick(++frame, true, 1f / fps);
                float expected = cpuMs > 30f ? .80f : height == 720 ? .75f : .72f;
                Require(!f.worldPressure.Severe && f.androidPipeline.renderScale == expected,
                    "Ground fallback at " + fps + " FPS, CPU ms " + cpuMs + ", scale " + f.androidPipeline.renderScale);
                Require(AarisChunkHlodGroup.Limited && AarisMobileStreamingFrameGate.DistrictHolds > 0,
                    "Distant work continued through sustained overload");
                camera.fieldOfView = 20f;
                f.Tick(++frame, false);
                Require(!AarisChunkHlodGroup.Limited, "Scope did not restore the skyline");
                camera.fieldOfView = 60f;
                f.Tick(++frame, false);
                Require(AarisChunkHlodGroup.Limited, "Wide view lost the distance limit");
                for (int i = 0; i < 165; i++) f.Tick(++frame);
                Require(f.androidPipeline.renderScale == expected && AarisChunkHlodGroup.Limited,
                    "Short reprieve caused target churn");
                for (int i = 0; i < 300; i++) f.Tick(++frame);
                int holds = AarisMobileStreamingFrameGate.DistrictHolds;
                f.Tick(++frame);
                Require(!AarisChunkHlodGroup.Limited && f.androidPipeline.renderScale == .80f &&
                    AarisMobileStreamingFrameGate.DistrictHolds == holds, "Healthy play retained fallback");
                f.worldBudget.Restore();
            }
            Screen.height = 720;
        }

        private static WorldFrameFixture BudgetPhone(float cpuMs, int shortEdge)
        {
            Screen.height = shortEdge;
            var f = new WorldFrameFixture(tileCount: 4);
            f.worldBudget.Restore();
            f.androidPipeline.renderScale = .80f;
            f.worldBudget = new AarisMobileWorldBudget(f.androidPipeline, f.terrains,
                preview: false, adreno610: true, reducedTarget: true);
            f.worldBudget.SetGrassRange(AarisMobileWorldBudget.WideDetails);
            f.cpuOnlyTiming = true;
            f.latestCpuOnlyFrameMs = cpuMs;
            f.startupDrop = new AarisOfflineDrop { HasLanded = true };
            f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = new Camera() };
            f.scopedVegetationRangeAvailable = true;
            return f;
        }

        private static void TestLongSlowGround()
        {
            foreach (int fps in new[] { 17, 18, 19, 20 })
            foreach (int height in new[] { 720, 1080 })
            foreach (string timer in new[] { "gpu", "mixed", "cpu", "none", "room" })
            {
                var f = BudgetPhone(timer == "room" ? 12f : timer == "cpu" ? 38f : -1f, height);
                if (timer == "gpu" || timer == "mixed")
                {
                    f.cpuOnlyTiming = false;
                    f.timingSamples = 6;
                    f.gpuLimitedSamples = timer == "gpu" ? 5 : 2;
                    f.gpuFrameTimeTotalMs = 6 * 44d;
                }
                bool eligible = timer == "gpu" || timer == "room";
                float first = eligible || timer == "none" ? (height == 720 ? .75f : .72f) : .80f;
                int frame = 0;
                while (frame < fps * 8 - 1) f.Tick(++frame, true, 1f / fps);
                Require(f.androidPipeline.renderScale == first && !f.worldPressure.CompactGround,
                    "Second ground step before eight windows");
                while (frame < fps * 10) f.Tick(++frame, true, 1f / fps);
                Require(f.worldPressure.CompactGround && !f.worldPressure.Severe &&
                    f.worldPressure.CompactTarget == eligible &&
                    f.androidPipeline.renderScale == (eligible ? .65f : first),
                    "Persistent " + fps + " FPS target ignored " + timer);
                foreach (Terrain t in f.terrains)
                    Require(t.basemapDistance == 48f && t.heightmapPixelError == 16f &&
                        t.treeDistance == 240f && t.treeBillboardDistance == 55f,
                        "Persistent pressure did not reduce terrain cost independently");
                f.latestCpuOnlyFrameMs = -1f;
                f.timingSamples = f.gpuLimitedSamples = 0;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 120; i++) f.Tick(++frame, false, 1f / fps);
                Require(GC.GetAllocatedBytesForCurrentThread() == before &&
                    f.androidPipeline.renderScale == (eligible ? .65f : first),
                    "Timer reset changed the target or allocated");
                for (int i = 0; i < 160; i++) f.Tick(++frame, false);
                Require(f.terrains[0].basemapDistance == 48f &&
                    f.androidPipeline.renderScale == (eligible ? .65f : first),
                    "Reserved recovery frames increased work");
                int scaleChanges = 0;
                for (int i = 0; i < 480; i++)
                {
                    float last = f.androidPipeline.renderScale;
                    f.Tick(++frame);
                    if (f.androidPipeline.renderScale == last) continue;
                    scaleChanges++;
                    Require(f.androidPipeline.renderScale > last && !f.worldBudget.TerrainRecoveryPending,
                        "Ground recovery bounced or overlapped terrain growth");
                }
                Require(scaleChanges == (eligible ? 2 : first < .80f ? 1 : 0) &&
                    !f.worldPressure.CompactGround && !f.worldPressure.CompactTarget &&
                    f.androidPipeline.renderScale == .8f && f.terrains[3].basemapDistance == 85f,
                    "Ground tiers failed to recover");
                f.worldBudget.Restore();
            }

            var slow = BudgetPhone(38f, 720);
            int n = 0;
            while (n < 220) slow.Tick(++n, true, .05f);
            slow.latestCpuOnlyFrameMs = 12f;
            slow.Tick(++n, true, .05f);
            Require(slow.androidPipeline.renderScale == .75f, "CPU veto bypassed first target dwell");
            slow.worldPressure.ResetWindow();
            for (int i = 0; i < 50; i++) slow.Tick(++n, true, .05f);
            Require(slow.androidPipeline.renderScale == .75f, "Resume reused stale observations");
            slow.androidPipeline.renderScale = .71f;
            for (int i = 0; i < 260; i++) slow.Tick(++n, true, .05f);
            slow.worldBudget.Restore();
            AarisChunkHlodGroup.LimitDistantProxies(false, default);
            Require(slow.androidPipeline.renderScale == .71f, "Clobbered a newer target owner");
            Console.WriteLine("SLOW_GROUND_17_TO_20FPS scenarios=40");
        }

        private static void TestRepeatingGroundLoad()
        {
            int scenarios = 0;
            foreach (int hz in new[] { 60, 90, 120 })
            foreach (int slowSeconds in new[] { 0, 1, 2, 3 })
            foreach (string timer in new[] { "room", "gpu", "mixed", "cpu", "none" })
            for (int offset = 0; offset < 120; offset += 4)
            {
                AarisMobileStreamingFrameGate.RefreshSeconds = 1f / hz;
                var f = BudgetPhone(timer == "room" ? 12f : timer == "cpu" ? 38f : -1f, 720);
                if (timer == "gpu" || timer == "mixed")
                {
                    f.cpuOnlyTiming = false;
                    f.timingSamples = 6;
                    f.gpuLimitedSamples = timer == "gpu" ? 5 : 2;
                    f.gpuFrameTimeTotalMs = 6 * 44d;
                }
                bool reduce = slowSeconds == 3 && (timer == "room" || timer == "gpu");
                int frame = 0, changes = 0;
                float previous = .8f;
                for (int ticks = offset; ticks < offset + 24 * 60;)
                {
                    int duration = ticks % 240 < slowSeconds * 60 ? 3 : 2;
                    f.Tick(++frame, true, duration / 60f);
                    ticks += duration;
                    float scale = f.androidPipeline.renderScale;
                    if (scale == previous) continue;
                    Require(scale < previous && scale == (changes == 0 ? .75f : .65f),
                        "Repeating load skipped the intermediate target or oscillated");
                    Require(ticks - offset >= (changes == 0 ? 240 : 480), "Shortened tier dwell");
                    changes++;
                    previous = scale;
                }
                Require(changes == (reduce ? 2 : 0) && !f.worldPressure.Severe &&
                    !f.worldPressure.Critical, "Wrong ground tier, panel=" + hz + " timer=" + timer + " phase=" + offset +
                    " slow=" + slowSeconds + " changes=" + changes);
                for (int i = 0; i < 480; i++) f.Tick(++frame);
                Require(f.androidPipeline.renderScale == .80f && !f.worldPressure.Heavy,
                    "Repeating ground pressure did not recover");
                f.worldBudget.Restore();
                scenarios++;
            }
            // A partial history across a resume or display change must
            // not complete a vote for the new session, even at the same
            // 30 FPS target. Seven complete seconds are insufficient.
            foreach (bool resume in new[] { true, false })
            {
                var f = BudgetPhone(12f, 720);
                int frame = 0;
                AarisMobileStreamingFrameGate.RefreshSeconds = 1f / 90f;
                for (int segment = 0; segment < 2; ++segment)
                {
                    for (int i = 0; i < 7; i++)
                    {
                        // Continue the same 3:1 cycle across segments. Starting
                        // a second three-second dip here would create six
                        // consecutive slow windows and invoke sustained relief.
                        bool slow = (segment * 7 + i) % 4 != 3;
                        for (int j = 0; j < (slow ? 20 : 30); ++j)
                            f.Tick(++frame, true, slow ? .05f : 1f / 30f);
                    }
                    Require(f.androidPipeline.renderScale == .80f, "Joined unrelated slow windows, resume=" + resume + " segment=" + segment);
                    if (resume) f.worldPressure.ResetWindow();
                    else AarisMobileStreamingFrameGate.RefreshSeconds = 1f / 120f;
                }
                f.worldBudget.Restore();
            }
            // The existing sustained path must still help a phone that
            // changes display rates under load but stays paced at 30 FPS.
            var sustained = BudgetPhone(12f, 720);
            for (int frame = 1; frame <= 120; ++frame)
            {
                AarisMobileStreamingFrameGate.RefreshSeconds = frame <= 60 ? 1f / 90f : 1f / 120f;
                sustained.Tick(frame, true, .05f);
            }
            Require(sustained.androidPipeline.renderScale == .75f, "Display switch masked a sustained dip");
            sustained.worldBudget.Restore();
            AarisMobileStreamingFrameGate.RefreshSeconds = 0f;
            Console.WriteLine("REPEATING_GROUND_PASS cases=" + scenarios);
        }

        private static void TestUnevenGroundLoad()
        {
            int cases = 0;
            foreach (int hz in new[] { 60, 90, 120 })
            foreach (int rate in new[] { 17, 18, 19, 20, 22, 24 })
            foreach (int period in new[] { 3, 4, 5, 6 })
            foreach (string timer in new[] { "room", "gpu", "cpu", "mixed", "none" })
            for (int offset = 0; offset < period; ++offset)
            {
                AarisMobileStreamingFrameGate.RefreshSeconds = 1f / hz;
                var f = BudgetPhone(timer == "room" ? 12f : timer == "cpu" ? 38f : -1f, 720);
                if (timer == "gpu" || timer == "mixed")
                {
                    f.cpuOnlyTiming = false;
                    f.timingSamples = 6;
                    f.gpuLimitedSamples = timer == "gpu" ? 5 : 2;
                    f.gpuFrameTimeTotalMs = 6 * 44d;
                }
                bool reduce = rate <= 20 && (timer == "room" || timer == "gpu");
                float stall = period / (float)rate - (period - 1) / 30f;
                int frame = 0, changes = 0;
                float elapsed = 0f, firstChange = 0f;
                while (elapsed < 16f)
                {
                    float dt = (frame + offset) % period == 0 ? stall : 1f / 30f;
                    elapsed += dt;
                    float before = f.androidPipeline.renderScale;
                    f.Tick(++frame, true, dt, rate);
                    if (elapsed < 3.99f && f.worldPressure.LimitDistantWork ||
                        elapsed < 7.99f && f.worldPressure.CompactGround)
                        throw new Exception("Bursts skipped the ground dwell");
                    float scale = f.androidPipeline.renderScale;
                    if (scale == before) continue;
                    if (changes++ == 0) firstChange = elapsed;
                    Require(reduce && scale < before && (changes == 1 ?
                        scale == .75f && elapsed >= 3.99f : scale == .65f && elapsed >= firstChange + 3.99f),
                        "Burst resize skipped an intermediate target or ignored CPU pressure");
                }
                Require(changes == (reduce ? 2 : 0) && f.worldPressure.CompactGround == (rate <= 20) &&
                    f.worldPressure.LimitDistantWork == (rate <= 20) && !f.worldPressure.Severe &&
                    !f.worldPressure.Sustained, "Uneven ground load " + hz + "/" + rate + "/" +
                    period + "/" + offset + "/" + timer);
                for (int i = 0; i < 480; ++i) f.Tick(++frame);
                Require(f.androidPipeline.renderScale == .8f && !f.worldPressure.Heavy &&
                    !f.worldPressure.CompactGround, "Ground profile stuck after burst recovery");
                f.worldBudget.Restore();
                ++cases;
            }
            // A refresh change halfway through the fourth window should
            // discard it, even though the requested cadence is unchanged.
            foreach (bool pause in new[] { false, true })
            {
                var pressure = new AarisMobileWorldBudget.Pressure();
                for (int i = 0; i < 63; i++)
                    pressure.Observe(i % 3 == 2 ? .100f : 1f / 30f, refreshSeconds: 1f / 90f);
                if (pause) pressure.Observe(2f);
                for (int i = 0; i < 69; i++)
                    pressure.Observe(i % 3 == 2 ? .100f : 1f / 30f, refreshSeconds: 1f / 120f);
                Require(!pressure.LimitDistantWork, "Old bursts leaked across a cadence reset");
                for (int i = 0; i < 30; i++)
                    pressure.Observe(i % 3 == 2 ? .100f : 1f / 30f, refreshSeconds: 1f / 120f);
                Require(pressure.LimitDistantWork, "New bursts missed after a cadence reset");
            }
            AarisMobileStreamingFrameGate.RefreshSeconds = 0f;
            Console.WriteLine("UNEVEN_GROUND_PASS cases=" + cases);
        }

        private static void TestFoliageViewPriority()
        {
            // Saved terrain order is SW, NW, SE, NE. Start across a seam
            // from the target. No tile may grow until the pan ends.
            int cases = 0;
            foreach (bool scoped in new[] { false, true })
            for (int target = 0; target < 4; ++target)
            {
                var f = new WorldFrameFixture(tileCount: 4);
                f.foliageFootprints = new Vector4[4];
                for (int i = 0; i < 4; i++)
                {
                    float x = i < 2 ? -1000f : 0f, z = (i & 1) == 0 ? -1000f : 0f;
                    f.foliageFootprints[i] = new Vector4(x, z, x + 1000f, z + 1000f);
                    if (scoped) continue;
                    f.appliedBusyView = true;
                    f.terrains[i].treeDistance = f.appliedTreeDistances[i] = 240f;
                    f.terrains[i].treeBillboardDistance = f.appliedBillboardDistances[i] = 55f;
                }
                var camera = new Camera { fieldOfView = scoped ? 16f : 60f };
                f.scopedViewPlayer = new AarisThirdPersonPlayer {
                    AimCamera = camera, AimPresentation = scoped ? 1f : 0f,
                    AimLookScale = scoped ? Mathf.Tan(8f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad) : 1f
                };
                f.scopedVegetationRangeAvailable = scoped;
                float sign = (target & 1) == 0 ? -1f : 1f;
                camera.transform.position = new Vector3 { x = target < 2 ? -300f : 300f,
                    z = -sign * (scoped ? 400f : 60f) };
                camera.transform.forward = new Vector3 { z = sign };
                AarisMobileStreamingFrameGate.CameraTurning = true;
                f.Tick(1);
                float start = scoped ? 360f : 240f;
                Require(Array.TrueForAll(f.terrains, t => t.treeDistance == start), "Pan grew a tile");
                AarisMobileStreamingFrameGate.CameraTurning = false;
                f.Tick(2, false);
                Require(Array.TrueForAll(f.terrains, t => t.treeDistance == start), "Reservation grew a tile");
                f.Tick(3);
                Require(f.terrains[target].treeDistance > start &&
                    f.terrains[target].treeBillboardDistance == 85f, "View waited behind unrelated terrain");
                for (int i = 4; i < 14; ++i) f.Tick(i, false);
                Require(Array.FindAll(f.terrains, t => t.treeDistance > start).Length == 1,
                    "Extra tile grew under contention");
                for (int i = 0; i < 3; ++i)
                {
                    f.Tick(14 + i);
                    Require(Array.FindAll(f.terrains, t => t.treeDistance > start).Length == 2 + i,
                        "View priority starved a tile or grew several at once");
                }
                Require(!f.vegetationRecoveryPending, "View priority left a retry behind");
                f.worldBudget.Restore();
                ++cases;
            }
            Console.WriteLine("FOLIAGE_VIEW_PRIORITY_PASS cases=" + cases);
        }

        private static void TestBlockedScopeRetries()
        {
            AarisDistantGrass.Available = true;
            int frames = 0, reads = 0;
            for (int prepared = 1; prepared <= 3; ++prepared)
            foreach (bool pan in new[] { true, false })
            {
                var f = BudgetPhone(12f, 720);
                var p = f.scopedViewPlayer;
                f.Tick(1);
                p.AimPresentation = 1f;
                p.AimCamera.fieldOfView = 16f;
                p.AimLookScale = .23f;
                for (int i = 0; i < prepared; i++) f.Tick(2 + i);
                Require(f.scopedVegetationTier == 2 && f.vegetationRecoveryPending,
                    "Expected partial narrow range");
                AarisMobileStreamingFrameGate.CameraTurning = pan;
                int before = f.foliageReads;
                for (int i = 0; i < 60; ++i)
                {
                    f.Tick(6 + i, pan);
                    frames++;
                }
                reads += f.foliageReads - before;
                Require(GrassEnd() == 40f && f.vegetationRecoveryPending &&
                    Array.FindAll(f.terrains, t => t.detailObjectDistance == 68f).Length == prepared,
                    "Blocked retry changed shared fade or native range");
                // Contractions must still apply during a blocked turn.
                p.AimCamera.fieldOfView = 30f;
                p.AimLookScale = .46f;
                f.Tick(66, false);
                Require(f.scopedVegetationTier == 1 &&
                    Array.TrueForAll(f.terrains, t => t.treeDistance < 440f),
                    "Blocked tier change retained distant trees");
                AarisMobileStreamingFrameGate.CameraTurning = false;
                f.Tick(67);
                Require(Array.FindAll(f.terrains, t => t.treeDistance > 360f).Length == prepared + 1,
                    "Missed first clear frame or admitted multiple tiles");
                f.worldBudget.Restore();
            }
            AarisDistantGrass.Available = false;
            Console.WriteLine("BLOCKED_SCOPE frames=" + frames + " foliageArrayReads=" + reads);
            Require(reads == 0, "Blocked scope rescanned unchanged terrain");
        }

        private static void TestScopeTurnAdmission()
        {
            // A small pan marks CameraTurning without reserving an interaction
            // frame. A competing model build can also deny the first request.
            foreach (bool pan in new[] { true, false })
            {
                var f = new WorldFrameFixture(tileCount: 4);
                f.scopedVegetationRangeAvailable = true;
                f.scopedViewPlayer = new AarisThirdPersonPlayer {
                    AimCamera = new Camera { fieldOfView = 16f },
                    AimLookScale = Mathf.Tan(8f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad)
                };
                AarisMobileStreamingFrameGate.CameraTurning = pan;
                for (int i = 1; i <= 3; i++) f.Tick(i, pan);
                Require(f.scopedVegetationTier == 0 &&
                    Array.TrueForAll(f.terrains, t => t.treeDistance == 360f && t.detailObjectDistance == 48f),
                    "First scope tile grew on a busy frame");
                Require(!pan || AarisMobileStreamingFrameGate.Requests == 0,
                    "Scope took a work slot during a slow turn");

                AarisMobileStreamingFrameGate.CameraTurning = false;
                f.Tick(4);
                Require(f.terrains[0].treeDistance > 360f && f.terrains[1].treeDistance == 360f,
                    "Blocked scope missed the first clear frame");
                AarisMobileStreamingFrameGate.CameraTurning = true;
                f.Tick(5);
                Require(f.terrains[1].treeDistance == 360f, "Turn admitted another scope tile");
                f.scopedViewPlayer.AimLookScale = 1f;
                f.scopedViewPlayer.AimCamera.fieldOfView = 60f;
                f.Tick(6, false);
                Require(Array.TrueForAll(f.terrains, t => t.treeDistance == 360f && t.detailObjectDistance == 48f),
                    "Turn delayed a scope contraction");
                AarisMobileStreamingFrameGate.CameraTurning = false;
                f.worldBudget.Restore();
            }
        }

        private static void TestLensRetarget()
        {
            // The lens traverses 30 degrees before reaching 16. An admitted
            // medium step must not commit all remaining tiles to that range.
            AarisDistantGrass.Available = true;
            for (int prepared = 1; prepared <= 3; ++prepared)
            {
                var f = BudgetPhone(12f, 720);
                var p = f.scopedViewPlayer;
                f.Tick(1);
                p.AimPresentation = .8f;
                p.AimCamera.fieldOfView = 30f;
                p.AimLookScale = Mathf.Tan(15f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad);
                for (int i = 0; i < prepared; ++i) f.Tick(2 + i);
                Require(f.scopedVegetationTier == 1 && f.vegetationRecoveryPending, "Expected partial scope");
                p.AimCamera.fieldOfView = 16f;
                p.AimLookScale = .23f;
                AarisMobileStreamingFrameGate.CameraTurning = true;
                f.Tick(6);
                AarisMobileStreamingFrameGate.CameraTurning = false;
                f.Tick(7, false);
                Require(f.scopedVegetationTier == 1 &&
                    Array.FindAll(f.terrains, t => t.treeDistance > 360f).Length == prepared,
                    "Retarget ignored turn or reservation");
                int requests = AarisMobileStreamingFrameGate.Requests;
                for (int i = 0; i < 4; ++i)
                {
                    f.Tick(8 + i);
                    Require(Array.FindAll(f.terrains, t => t.detailObjectDistance == 68f).Length == i + 1,
                        "Stale medium growth or multiple scope expansions");
                    Require(i == 3 || GrassEnd() == 40f, "Exposed unfinished scope seam");
                }
                Require(AarisMobileStreamingFrameGate.Requests == requests + 4 &&
                    !f.vegetationRecoveryPending && GrassEnd() > 40f, "Scope work did not settle");
                f.worldBudget.Restore();
            }
            AarisDistantGrass.Available = false;

            var view = new WorldFrameFixture(tileCount: 4);
            view.scopedVegetationRangeAvailable = true;
            var player = view.scopedViewPlayer = new AarisThirdPersonPlayer {
                AimCamera = new Camera { fieldOfView = 30f }, AimPresentation = .5f, AimLookScale = .46f
            };
            view.Tick(1);
            player.AimCamera.fieldOfView = 16f;
            player.AimLookScale = .23f;
            AarisMobileStreamingFrameGate.DueOnly = true;
            view.Tick(2);
            AarisMobileStreamingFrameGate.DueOnly = false;
            Require(view.scopedVegetationTier == 1 &&
                Array.FindAll(view.terrains, t => t.treeDistance > 360f).Length == 2,
                "Due continuation was lost or spent on a deeper zoom");
            player.AimRequested = false;
            int before = AarisMobileStreamingFrameGate.Requests;
            for (int i = 3; i <= 7; ++i) view.Tick(i);
            Require(AarisMobileStreamingFrameGate.Requests == before &&
                Array.FindAll(view.terrains, t => t.treeDistance > 360f).Length == 2,
                "Released lens expanded or prematurely discarded coverage");
            player.AimRequested = true;
            view.Tick(8);
            Require(view.scopedVegetationTier == 2, "Re-aim lost its first eligible frame");
            player.AimRequested = false;
            player.AimCamera.fieldOfView = 30f;
            player.AimLookScale = .46f;
            view.Tick(9, false);
            Require(view.scopedVegetationTier == 1 &&
                Array.TrueForAll(view.terrains, t => t.treeDistance < 440f), "Release delayed contraction");
            player.AimCamera.fieldOfView = 60f;
            player.AimLookScale = 1f;
            view.Tick(10, false);
            Require(!view.vegetationRecoveryPending &&
                Array.TrueForAll(view.terrains, t => t.treeDistance == 360f), "Wide lens retained scope work");
            view.worldBudget.Restore();
            Console.WriteLine("LENS_RETARGET_PASS mediumSteps=1,2,3 finalSteps=4 releasedClaims=0");
        }

        private static void TestScopeTierChangeDuringTurn()
        {
            var f = new WorldFrameFixture(tileCount: 4);
            f.scopedVegetationRangeAvailable = true;
            var player = f.scopedViewPlayer = new AarisThirdPersonPlayer {
                AimCamera = new Camera { fieldOfView = 30f },
                AimLookScale = Mathf.Tan(15f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad)
            };
            for (int i = 1; i <= 4; i++) f.Tick(i);
            Require(f.scopedVegetationTier == 1 && !f.vegetationRecoveryPending, "Medium scope incomplete");
            float medium = f.terrains[0].treeDistance;
            int requests = AarisMobileStreamingFrameGate.Requests;
            player.AimCamera.fieldOfView = 16f;
            player.AimLookScale = Mathf.Tan(8f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad);
            AarisMobileStreamingFrameGate.CameraTurning = true;
            f.Tick(5);
            Require(f.scopedVegetationTier == 1 && requests == AarisMobileStreamingFrameGate.Requests &&
                Array.TrueForAll(f.terrains, t => t.treeDistance == medium), "Turn grew an active scope");
            player.AimCamera.fieldOfView = 60f;
            player.AimLookScale = 1f;
            f.Tick(6);
            AarisMobileStreamingFrameGate.CameraTurning = false;
            f.Tick(7);
            Require(f.scopedVegetationTier == 0 && Array.TrueForAll(f.terrains, t => t.treeDistance == 360f),
                "Canceled zoom expanded after the turn");
            f.worldBudget.Restore();
        }

        private static float GrassEnd() => 1f / (float)Math.Sqrt(Shader.GrassRange);

        private static void TestGrassDuringScopeRelease()
        {
            AarisDistantGrass.Available = true;
            foreach (int fps in new[] { 30, 60, 90, 120 })
            {
                var f = BudgetPhone(12f, 720);
                var p = f.scopedViewPlayer;
                float dt = 1f / fps;
                int frame = 0;
                f.Tick(++frame, true, dt, fps);
                p.AimPresentation = 1f;
                p.AimLookScale = .25f;
                p.AimCamera.fieldOfView = 16f;
                for (int i = 0; i < 4; i++) f.Tick(++frame, true, dt, fps);
                float partialEnd = GrassEnd();
                Require(f.scopedVegetationTier == 2 && !f.vegetationRecoveryPending &&
                    partialEnd > 40f && partialEnd < 53f, "Expected prepared tiles and partial fade");

                // The input can end before the animated lens leaves either tier.
                int writes = Shader.Writes;
                p.AimRequested = false;
                f.Tick(++frame, false, dt, fps);
                Require(GrassEnd() == partialEnd && Shader.Writes == writes,
                    "Released deep sight continued widening grass");
                p.AimLookScale = .46f;
                p.AimCamera.fieldOfView = 30f;
                f.Tick(++frame, false, dt, fps);
                f.Tick(++frame, true, dt, fps);
                Require(f.scopedVegetationTier == 1 && GrassEnd() == partialEnd &&
                    Shader.Writes == writes, "Widened grass during release through medium tier");

                p.AimRequested = true;
                f.Tick(++frame, true, dt, fps);
                Require(GrassEnd() > partialEnd && GrassEnd() <= partialEnd + 100f * dt + .001f,
                    "Re-aim stalled or caught up skipped fade steps");

                // A fully opened sight must still contract on the release frame.
                p.AimLookScale = .25f;
                p.AimCamera.fieldOfView = 16f;
                for (int i = 0; i < fps / 2; i++) f.Tick(++frame, true, dt, fps);
                Require(GrassEnd() == 64f, "Held sight lost its full grass range");
                p.AimRequested = false;
                p.AimLookScale = .46f;
                p.AimCamera.fieldOfView = 30f;
                f.Tick(++frame, false, dt, fps);
                Require(Math.Abs(GrassEnd() - 53.6f) < .001f, "Missed medium fade contraction");
                p.AimLookScale = 1f;
                p.AimCamera.fieldOfView = 60f;
                f.Tick(++frame, false, dt, fps);
                Require(GrassEnd() == 40f, "Blocked wide frame missed immediate fade contraction");
                f.worldBudget.Restore();
            }
            AarisDistantGrass.Available = false;
        }

        private static void TestScopedGrassRamp()
        {
            AarisDistantGrass.Available = true;
            foreach (int fps in new[] { 15, 20, 30, 60, 90, 120 })
            {
                var f = BudgetPhone(12f, 720);
                var player = f.scopedViewPlayer;
                float dt = 1f / fps;
                int frame = 0;
                f.Tick(++frame, true, dt, fps);
                // Start immediately after a settled wide-view poll. Two
                // interaction frames and a pan still own their reservations.
                f.Tick(++frame, true, dt, fps);
                player.AimCamera.fieldOfView = 16f;
                player.AimLookScale = .23f;
                player.AimPresentation = .7f;
                f.Tick(++frame, false, dt, fps);
                AarisMobileStreamingFrameGate.CameraTurning = true;
                f.Tick(++frame, true, dt, fps);
                AarisMobileStreamingFrameGate.CameraTurning = false;
                Require(Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 40f),
                    "Aiming bypassed the busy frame or camera turn");
                int clear = frame + 1, first = 0, steps = 0;
                float maxStep = 0f;
                for (int i = 0; i < fps + 12; ++i)
                {
                    float previous = GrassEnd();
                    f.Tick(++frame, true, dt, fps);
                    float end = GrassEnd();
                    int grown = Array.FindAll(f.terrains, t => t.detailObjectDistance == 68f).Length;
                    if (grown != 0 && first == 0) first = frame;
                    Require(grown == 4 || end == 40f, "Raised grass on a waiting tile");
                    Require(end >= previous && end <= 64f, "Scope ramp overshot or went backwards");
                    if (end > previous) steps++;
                    maxStep = Math.Max(maxStep, end - previous);
                }
                Console.WriteLine("SCOPE_GRASS hz=" + fps + " extraWait=" + (first - clear) +
                    " steps=" + steps + " maxStep=" + maxStep);
                Require(first == clear, "An active lens waited for the idle poll");
                Require(steps >= 5 && maxStep <= 5.001f && GrassEnd() == 64f,
                    "Scope replaced the whole grass band in one frame");
                int writes = Shader.Writes, requests = AarisMobileStreamingFrameGate.Requests;
                for (int i = 0; i < 6; ++i) f.Tick(++frame, true, dt, fps);
                Require(writes == Shader.Writes && requests == AarisMobileStreamingFrameGate.Requests,
                    "Settled scope kept issuing work");
                player.AimLookScale = 1f;
                player.AimCamera.fieldOfView = 60f;
                f.Tick(++frame, false, dt, fps);
                Require(GrassEnd() == 40f, "Wide lens retained an unsafe fade");
                // A blocked frame may close the lens in the middle of the
                // second ramp. There must be no carry-over on the next tick.
                player.AimLookScale = .23f;
                player.AimCamera.fieldOfView = 16f;
                for (int i = 0; i < 4; ++i) f.Tick(++frame, true, dt, fps);
                Require(GrassEnd() > 40f && GrassEnd() < 64f, "Second ramp never began");
                player.AimLookScale = 1f;
                player.AimPresentation = 0f;
                player.AimCamera.fieldOfView = 60f;
                f.Tick(++frame, false, dt, fps);
                f.Tick(++frame, true, dt, fps);
                Require(GrassEnd() == 40f && Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 40f),
                    "A cancelled scope expanded on a later frame");
                f.worldBudget.Restore();
            }

            // The temporary profile also uses the baked layer after landing.
            var landed = new WorldFrameFixture(temporary: true);
            landed.startupDrop = new AarisOfflineDrop { HasLanded = true };
            landed.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = new Camera() };
            var temporary = landed.temporaryWorldBudget;
            var tile = landed.terrains[0];
            temporary.EndFlightPreview();
            temporary.SetGroundRangeTier(2);
            Time.unscaledDeltaTime = .8f;
            Time.frameCount++;
            temporary.SetGroundRangeTier(1);
            landed.UpdateGroundView();
            landed.UpdateGroundView();
            Require(tile.detailObjectDistance == 68f && Math.Abs(GrassEnd() - 45f) < .001f,
                "A stalled frame jumped to full density on touchdown");
            int nativeWrites = tile.detailWrites;
            int slots = AarisMobileStreamingFrameGate.Requests;
            Time.unscaledDeltaTime = 1f / 60f;
            for (int i = 0; i < 20; i++)
            {
                Time.frameCount++;
                landed.UpdateGroundView();
            }
            Require(GrassEnd() == 64f, "Landing fade stopped when distance pressure cleared");
            Require(tile.detailWrites == nativeWrites && AarisMobileStreamingFrameGate.Requests == slots,
                "Landing fade repeated native work");
            temporary.SetGroundRangeTier(1);
            Require(GrassEnd() == 40f, "Temporary wide view retained a zoom fade");
            temporary.Restore();
            AarisDistantGrass.Available = false;
        }

        private static void TestGrassTransition()
        {
            foreach (int fps in new[] { 15, 16, 18, 20 })
            {
                AarisDistantGrass.Available = true;
                var f = BudgetPhone(12f, 720);
                const float normal = 1f / (40f * 40f), compact = 1f / (32f * 32f);
                int frame = 0, fades = 0;
                while (frame < fps * 11)
                {
                    float before = Shader.GrassRange;
                    f.Tick(++frame, true, 1f / fps);
                    Require(Shader.GrassRange >= before && Shader.GrassRange <= compact,
                        "Wide fade reversed under pressure");
                    if (before != Shader.GrassRange) fades++;
                    if (Shader.GrassRange < compact)
                        Require(Array.TrueForAll(f.terrains, t => t.detailObjectDistance >= 40f),
                            "Native grass dropped before the replacement was visible");
                }
                Require(fades >= fps / 2 && Shader.GrassRange == compact &&
                    Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 32f),
                    "Missing or instant dense grass transition");
                var player = f.scopedViewPlayer;
                player.AimCamera.fieldOfView = 16f;
                player.AimLookScale = Mathf.Tan(8f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad);
                for (int i = 0; i < 10 && !f.vegetationRecoveryPending; ++i) f.Tick(++frame, true, 1f / fps);
                Require(f.vegetationRecoveryPending && f.terrains[0].detailObjectDistance == 68f,
                    "Slow scope never started");
                for (int i = 0; i < 10; ++i) f.Tick(++frame, false, 1f / fps);
                Require(f.terrains[3].detailObjectDistance == 32f && Shader.GrassRange == compact,
                    "Scope continuation ignored a reserved frame");
                for (int i = 0; i < 10; ++i) f.Tick(++frame, true, 1f / fps);
                Require(Shader.GrassRange == 1f / (64f * 64f) &&
                    Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 68f), "Clipped zoom");
                player.AimCamera.fieldOfView = 60f;
                player.AimLookScale = 1f;
                f.Tick(++frame, false, 1f / fps);
                Require(Shader.GrassRange == compact &&
                    Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 32f), "Zoom left a wide ring");
                for (int i = 0; i < 158; i++) f.Tick(++frame, false);
                Require(Shader.GrassRange == compact && f.terrains[0].detailObjectDistance == 32f,
                    "Occupied frame admitted grass growth");
                for (int i = 0; i < 480; i++)
                {
                    int before = Array.FindAll(f.terrains, t => t.detailObjectDistance >= 40f).Length;
                    float fade = Shader.GrassRange;
                    f.Tick(++frame);
                    int after = Array.FindAll(f.terrains, t => t.detailObjectDistance >= 40f).Length;
                    Require(after >= before && after <= before + 1 && Shader.GrassRange <= fade &&
                        (before == 4 || Shader.GrassRange == compact), "Revealed an unready terrain seam");
                }
                Require(Shader.GrassRange == normal &&
                    Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 40f),
                    "Wide recovery submitted fully collapsed native detail");
                AarisDistantGrass.Available = false;
                f.Tick(++frame, false);
                Require(Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 40f),
                    "Restored native detail in a reserved frame");
                for (int tile = 0; tile < 4; ++tile)
                {
                    f.Tick(++frame);
                    Require(Array.FindAll(f.terrains, t => t.detailObjectDistance == 48f).Length == tile + 1,
                        "Missing or unpaced native fallback");
                }
                Require(Shader.GrassRange == normal &&
                    Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 48f), "Missing wide recovery");
                AarisDistantGrass.Available = true;
                f.Tick(++frame);
                Require(Array.TrueForAll(f.terrains, t => t.detailObjectDistance == 40f),
                    "Layer reactivation retained the redundant ring");
                f.worldBudget.Restore();
                AarisDistantGrass.Available = false;
            }
            Console.WriteLine("DENSE_GRASS_TRANSITION_PASS fps=15,16,18,20");
        }

        private static void TestUnlistedSlowGround()
        {
            foreach (float cpuMs in new[] { -1f, 12f, 38f })
            {
                var f = new WorldFrameFixture(samples: 4, tileCount: 4);
                f.worldBudget.Restore();
                f.worldBudget = null;
                f.cpuOnlyTiming = true;
                f.latestCpuOnlyFrameMs = cpuMs;
                f.startupDrop = new AarisOfflineDrop { HasLanded = true };
                var camera = new Camera();
                f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = camera };
                foreach (Terrain tile in f.terrains)
                {
                    tile.treeDistance = 850f;
                    tile.detailObjectDistance = 145f;
                    tile.treeBillboardDistance = 175f;
                }
                int frame = 0;
                while (frame < 79) f.Tick(++frame, true, .05f);
                Require(f.terrains[0].treeDistance == 850f && f.androidPipeline.msaaSampleCount == 4,
                    "Early loss of unlisted ground detail");
                while (frame < 120) f.Tick(++frame, true, .05f);
                Require(!f.worldPressure.Severe && f.worldBudget == null && f.temporaryWorldBudget != null,
                    "Unlisted phone changed permanent profile");
                foreach (Terrain tile in f.terrains)
                    Require(tile.treeDistance == 360f && tile.detailObjectDistance == 40f &&
                        tile.treeBillboardDistance == 55f, "Unlisted 20 FPS retained authored ranges");
                Require(f.androidPipeline.renderScale == (cpuMs > 30f ? 1f : .80f) &&
                    f.androidPipeline.msaaSampleCount == (cpuMs > 30f ? 4 : 1), "Unlisted target or CPU veto");
                while (frame < 200) f.Tick(++frame, true, .05f);
                Require(f.worldPressure.CompactGround && f.worldPressure.CompactTarget == (cpuMs == 12f) &&
                    f.androidPipeline.renderScale == (cpuMs > 30f ? 1f : cpuMs == 12f ? .65f : .8f),
                    "Temporary second step needs a valid timing signal");
                camera.fieldOfView = 22f;
                f.Tick(++frame, false);
                Require(Array.TrueForAll(f.terrains, t => t.treeDistance == 510f && t.detailObjectDistance == 68f),
                    "Unlisted ground relief obscured a scope");
                camera.fieldOfView = 60f;
                f.Tick(++frame, false);
                Require(f.terrains[0].treeDistance == 360f, "Zoom exit left expanded vegetation");
                for (int i = 0; i < 520; i++)
                {
                    float oldScale = f.androidPipeline.renderScale;
                    int oldSamples = f.androidPipeline.msaaSampleCount;
                    float oldRange = f.terrains[0].treeDistance;
                    f.Tick(++frame);
                    if (f.androidPipeline.renderScale > oldScale)
                        Require(oldSamples == f.androidPipeline.msaaSampleCount && oldRange == f.terrains[0].treeDistance,
                            "Scale and MSAA or vegetation recovered in the same frame");
                }
                Require(f.temporaryWorldBudget == null && f.androidPipeline.renderScale == 1f &&
                    f.androidPipeline.msaaSampleCount == 4 && !AarisChunkHlodGroup.Limited &&
                    Array.TrueForAll(f.terrains, t => t.treeDistance == 850f && t.detailObjectDistance == 145f),
                    "Unlisted phone failed to restore after slow ground play");
            }
            Console.WriteLine("UNLISTED_GROUND_20FPS range=360 details=40 zoom=510 restored=850");
        }

        private static void TestHotTimingBoundaries()
        {
            foreach (int height in new[] { 720, 1080 })
            foreach (string boundary in new[] { "focus", "pause", "report" })
            {
                var f = BudgetPhone(38f, height);
                bool report = boundary == "report";
                f.cpuOnlyTiming = !report;
                if (report) f.timingSamples = f.cpuLimitedSamples = 6;
                int n = 0;
                AarisAndroidThermalGovernor.ModerateThermalPressure = true;
                for (int i = 0; i < 90; i++) f.Tick(++n, true, 1f / 24f, 24f);
                Require(f.worldPressure.HeatLimited && f.androidPipeline.renderScale == .80f,
                    "Busy CPU should veto a hot target change");

                if (report)
                {
                    // A periodic report consumes the paired timing counters.
                    f.timingSamples = f.cpuLimitedSamples = 0;
                }
                else
                {
                    f.frameInterval.Add(.12f);
                    f.fixedStepsInWindow = 375;
                    f.peakFixedStepsInWindow = 6;
                    if (boundary == "pause")
                    {
                        f.OnApplicationPause(true);
                        Require(f.fixedStepsInWindow == 375 && f.peakFixedStepsInWindow == 6,
                            "Pause lost the outgoing physics evidence");
                        f.OnApplicationPause(false);
                    }
                    else f.OnApplicationFocus(true);
                    Require(f.frameInterval.Finish(0).frames == 0 &&
                        f.fixedStepsInWindow == 0 && f.peakFixedStepsInWindow == 0,
                        "Old physics burst survived " + boundary);
                }
                for (int i = 0; i < 14; i++) f.Tick(++n, true, 1f / 24f, 24f);
                Require(f.androidPipeline.renderScale == .80f, "Resized without fresh timing after " + boundary);
                if (report)
                {
                    f.timingSamples = f.gpuLimitedSamples = 4;
                    f.gpuFrameTimeTotalMs = 4 * 40d;
                }
                else f.latestCpuOnlyFrameMs = 12f;
                for (int i = 0; i < 75; i++) f.Tick(++n, true, 1f / 24f, 24f);
                float target = height == 720 ? .75f : .72f;
                Require(f.androidPipeline.renderScale == target, "Fresh relief blocked after " + boundary);
                f.OnApplicationFocus(true);
                f.Tick(++n);
                Require(f.androidPipeline.renderScale == target, "Resume bounced an applied target");
                AarisAndroidThermalGovernor.ModerateThermalPressure = false;
                f.worldBudget.Restore();
            }
            Screen.height = 720;
        }

        private static void TestTerrainProfile()
        {
            foreach (int height in new[] { 720, 1080 })
            {
                Screen.height = height;
                float target = height == 720 ? .75f : .72f;
                var f = new WorldFrameFixture();
                f.androidPipeline.renderScale = .80f;
                f.worldBudget = new AarisMobileWorldBudget(f.androidPipeline, f.terrains, adreno610: true);
                f.worldBudget.SetResolutionPressure(false, true);
                Require(f.androidPipeline.renderScale == target, "Flight budget missing");
                f.worldBudget.SetResolutionPressure(false, false);
                for (int i = 1; i <= 3600; i++) f.Tick(i);
                AarisAndroidThermalGovernor.ModerateThermalPressure = true;
                for (int i = 3601; i <= 3660; i++) f.Tick(i);
                Require(!f.worldPressure.HeatLimited, "Heat alone changed resolution");
                f.cpuOnlyTiming = true;
                f.latestCpuOnlyFrameMs = 34f;
                for (int i = 3661; i <= 3750; i++) f.Tick(i, true, .05f);
                Require(f.worldPressure.HeatLimited && f.androidPipeline.renderScale == .80f,
                    "CPU-bound work lowered pixel count");
                f.latestCpuOnlyFrameMs = 12f;
                f.Tick(3751, true, .05f);
                Require(f.androidPipeline.renderScale == target, "Hot recurring misses received no relief");
                AarisAndroidThermalGovernor.ModerateThermalPressure = false;
                for (int i = 3752; i <= 3890; i++) f.Tick(i);
                Require(f.androidPipeline.renderScale == target, "Premature thermal recovery");
                for (int i = 3891; i <= 4210; i++) f.Tick(i);
                Require(f.androidPipeline.renderScale == .80f, "Did not recover after cooling");
                f.worldBudget.Restore();

                var sustained = new WorldFrameFixture();
                sustained.androidPipeline.renderScale = .80f;
                sustained.worldBudget = new AarisMobileWorldBudget(sustained.androidPipeline,
                    sustained.terrains, adreno610: true);
                sustained.timingSamples = 6;
                sustained.gpuLimitedSamples = 5;
                sustained.gpuFrameTimeTotalMs = 6 * 16d;
                for (int i = 1; i <= 140; i++) sustained.Tick(i, true, .042f);
                Require(sustained.androidPipeline.renderScale == .80f,
                    "Slow presentation alone was mistaken for expensive GPU work");
                sustained.gpuFrameTimeTotalMs = 6 * 39d;
                sustained.Tick(141, true, .042f);
                Require(sustained.androidPipeline.renderScale == target,
                    "Persistent 24 FPS GPU bottleneck received no relief");
                sustained.timingSamples = sustained.gpuLimitedSamples = 0;
                sustained.gpuFrameTimeTotalMs = 0;
                for (int i = 142; i <= 320; i++) sustained.Tick(i);
                Require(sustained.androidPipeline.renderScale == target,
                    "Timing report or short recovery reallocated the target");
                for (int i = 321; i <= 540; i++) sustained.Tick(i);
                Require(sustained.androidPipeline.renderScale == .80f, "Clean run failed to restore detail");
                sustained.worldBudget.Restore();
            }
            Screen.height = 720;
            foreach (bool adreno610 in new[] { false, true })
            {
                var regular = new Terrain { basemapDistance = 500f, heightmapPixelError = 3f,
                    treeDistance = 360f, detailObjectDistance = 48f };
                var lean = new Terrain { basemapDistance = 30f, heightmapPixelError = 20f };
                var external = new Terrain { basemapDistance = 200f, heightmapPixelError = 5f };
                var budget = new AarisMobileWorldBudget(new UniversalRenderPipelineAsset(),
                    new[] { regular, lean, null, external }, adreno610: adreno610);
                float distance = adreno610 ? 85f : 150f, error = adreno610 ? 10f : 7f;
                Require(regular.basemapDistance == distance && regular.heightmapPixelError == error,
                    "Unexpected startup terrain profile");
                external.basemapDistance = 60f;
                external.heightmapPixelError = 17f;
                for (int match = 0; match < 3; match++)
                {
                    budget.SetPressureWithRecovery(true, true, true);
                    budget.SetPressureWithRecovery(false, false, false);
                    Require(regular.basemapDistance == 48f && regular.heightmapPixelError == 16f,
                        "Denied frame grew terrain detail");
                    budget.SetPressure(true);
                    Require(regular.basemapDistance == 72f && regular.heightmapPixelError == 12f,
                        "Lost intermediate terrain tier");
                    budget.SetPressure(false);
                    Require(regular.basemapDistance == distance && regular.heightmapPixelError == error &&
                        regular.treeDistance == 360f && regular.detailObjectDistance == 48f,
                        "Recovery lost GPU profile or changed foliage");
                }
                Require(lean.basemapDistance == 30f && lean.heightmapPixelError == 20f,
                    "Overrode an already cheaper tile");
                budget.Restore();
                Require(regular.basemapDistance == 500f && regular.heightmapPixelError == 3f &&
                    external.basemapDistance == 60f && external.heightmapPixelError == 17f,
                    "Terrain restoration lost authorship");
            }
        }

        private static void TestBlockedTerrainRecovery()
        {
            int reads = 0;
            for (int restored = 1; restored <= 3; ++restored)
            {
                var tiles = new Terrain[4];
                for (int i = 0; i < tiles.Length; ++i)
                    tiles[i] = new Terrain { basemapDistance = 650f, heightmapPixelError = 3f };
                var b = new AarisMobileWorldBudget(new UniversalRenderPipelineAsset(), tiles, adreno610: true);
                b.SetPressureWithRecovery(true, true, true);
                for (int i = 0; i < restored; ++i)
                {
                    Time.frameCount++;
                    b.SetPressureWithRecovery(true, true, false);
                }
                Terrain.GeometryReads = Terrain.GeometryWrites = 0;
                for (int i = 0; i < 60; ++i)
                {
                    Time.frameCount++;
                    b.SetPressureWithRecovery(true, false, false);
                    Require(b.TerrainRecoveryPending && !b.ExpandedThisFrame, "Lost deferred tile");
                }
                reads += Terrain.GeometryReads;
                Require(Terrain.GeometryWrites == 0, "Changed terrain on a blocked recovery frame");
                // Another owner takes one property during the wait. Recheck
                // both on admission without blocking recovery of the other.
                tiles[restored].basemapDistance = 61f;
                for (int i = restored; i < tiles.Length; ++i)
                {
                    Time.frameCount++;
                    b.SetPressureWithRecovery(true, true, false);
                    Require(tiles[i].heightmapPixelError == 12f &&
                        tiles[i].basemapDistance == (i == restored ? 61f : 72f) &&
                        b.TerrainRecoveryPending == (i < 3), "Lost paced recovery or external owner");
                }
                Time.frameCount++;
                b.SetPressureWithRecovery(false, true, false);
                Require(tiles[0].basemapDistance == 85f, "Expected partial ground restore");
                Time.frameCount++;
                b.SetPressureWithRecovery(true, false, false);
                Require(tiles[0].basemapDistance == 72f && tiles[0].heightmapPixelError == 12f,
                    "Renewed pressure must contract even without admission");
                b.SetPressureWithRecovery(true, false, true);
                Require(Array.TrueForAll(tiles, t => t.heightmapPixelError == 16f) &&
                    tiles[restored].basemapDistance == 61f, "Critical relief lost ownership");
                b.Restore();
            }
            Require(reads == 0, "Blocked recovery geometry reads=" + reads);
            Console.WriteLine("BLOCKED_TERRAIN_PASS frames=180 reads=" + reads);
        }

        private static void TestLandingAndForestRecovery()
        {
            var pipeline = new UniversalRenderPipelineAsset();
            var tiles = new Terrain[4];
            for (int i = 0; i < tiles.Length; ++i)
                tiles[i] = new Terrain { treeDistance = 850f, detailObjectDistance = 145f,
                    treeBillboardDistance = 175f, basemapDistance = 500f, heightmapPixelError = 3f };
            var budget = new AarisMobileWorldBudget(pipeline, tiles, true);
            budget.SetPressureWithRecovery(true, true, true);
            budget.SetResolutionPressure(false, true);
            for (int i = 0; i < 4; ++i)
            {
                budget.SetPressureWithRecovery(true, true, false);
                Require(budget.TerrainRecoveryPending == (i < 3), "Lost pending terrain level");
                budget.SetPressureWithRecovery(true, false, false);
                for (int j = 0; j < 4; ++j)
                    Require(tiles[j].basemapDistance == (j <= i ? 72f : 48f) &&
                        Mathf.Approximately(tiles[j].treeLODBiasMultiplier * QualitySettings.lodBias, .68f),
                        "Tile recovery changed the effective tree bias or grew a second tile");
            }
            Require(!budget.TryFinishTemporaryProfile() && tiles[0].treeDistance == 850f &&
                tiles[1].treeDistance == 280f, "Landing released all tiles together");
            budget.SetPressureWithRecovery(true, false, true);
            foreach (var tile in tiles)
                Require(tile.treeDistance == 280f &&
                    Mathf.Approximately(tile.treeLODBiasMultiplier * QualitySettings.lodBias, .68f),
                    "Interrupted landing changed tree detail");
            tiles[2].detailObjectDistance = 7f;
            for (int i = 0; i < 4; ++i)
            {
                Require(!budget.TryFinishTemporaryProfile() && pipeline.renderScale == .8f,
                    "Render target grew with the forest");
                for (int j = 0; j < 4; ++j)
                    Require(tiles[j].treeDistance == (j <= i ? 850f : 280f) &&
                        tiles[j].basemapDistance == (j <= i ? 500f : 48f) &&
                        tiles[j].heightmapPixelError == (j <= i ? 3f : 16f) &&
                        Mathf.Approximately(tiles[j].treeLODBiasMultiplier * QualitySettings.lodBias, .68f),
                        "Preview grew more than one tile or split the tree LOD across a seam");
            }
            Time.frameCount++;
            Require(!budget.TryFinishTemporaryProfile() && pipeline.renderScale == 1f &&
                pipeline.shadowDistance == 0f && tiles[2].detailObjectDistance == 7f,
                "Lost the target, shadow spacing or an external detail owner");
            Time.frameCount++;
            Require(budget.TryFinishTemporaryProfile() && pipeline.renderScale == 1f &&
                pipeline.shadowDistance == 70f && tiles[2].detailObjectDistance == 7f &&
                Array.TrueForAll(tiles, tile => tile.treeLODBiasMultiplier == 1f),
                "Lost the target or an external detail owner");
            var ground = new AarisMobileWorldBudget(pipeline, tiles);
            ground.SetGroundRangeTier(2);
            ground.SetGroundRangeTier(1, true);
            Require(tiles[0].treeDistance == 360f && tiles[0].detailObjectDistance == 40f &&
                tiles[1].treeDistance == 240f && tiles[1].detailObjectDistance == 40f,
                "Temporary range burst");
            ground.SetGroundRangeTier(2, true);
            Require(tiles[0].treeDistance == 240f && tiles[0].detailObjectDistance == 40f,
                "Range did not contract on renewed pressure");
            ground.SetGroundRangeTier(0);
            for (int i = 0; i < tiles.Length; ++i)
                Require(tiles[i].treeDistance == 510f && tiles[i].detailObjectDistance == (i == 2 ? 7f : 68f),
                    "Scope growth was delayed or another controller lost its range");
            ground.Restore();

            var f = new WorldFrameFixture(true);
            f.temporaryWorldBudget.SetResolutionPressure(false, true);
            AarisMobileStreamingFrameGate.CameraTurning = true;
            for (int frame = 1; frame <= 45; frame++) f.Tick(frame);
            Require(f.temporaryWorldBudget != null && f.androidPipeline.renderScale == .8f,
                "Slow swipe resized the world target");
            AarisMobileStreamingFrameGate.CameraTurning = false;
            f.Tick(46);
            Require(f.temporaryWorldBudget == null, "Stopped camera did not release temporary quality");
        }

        private static void TestIslandDescent()
        {
            var f = new WorldFrameFixture(tileCount: 4);
            f.monitorFromFlight = true;
            f.startupDrop = new AarisOfflineDrop { HighAltitudeView = true };
            f.Tick(1);
            foreach (var t in f.terrains)
                Require(t.treeDistance == 280f && t.basemapDistance == 72f, "Missing aerial profile");
            f.startupDrop.HighAltitudeView = false;
            f.Tick(2);
            Require(f.terrains[0].basemapDistance == 150f && f.terrains[1].basemapDistance == 72f &&
                f.androidPipeline.shadowDistance == 0f, "First terrain change also restored shadows");
            f.startupDrop.HighAltitudeView = true;
            f.Tick(3, false);
            Require(f.terrains[0].basemapDistance == 72f, "New overload did not reverse recovery");
            f.startupDrop.HighAltitudeView = false;
            f.startupDrop.HasLanded = true;
            f.flightResolutionUntil = 0f;
            for (int n = 0; n < 4; n++)
            {
                f.Tick(4 + n);
                for (int i = 0; i < 4; i++)
                    Require(f.terrains[i].basemapDistance == (i <= n ? 150f : 72f) &&
                        f.terrains[i].treeDistance == 280f, "Multiple terrain expansions in one frame");
                Require(f.androidPipeline.renderScale == .8f && f.androidPipeline.shadowDistance == 0f &&
                    QualitySettings.lodBias == .5f, "World passes grew with a terrain tile");
            }
            AarisMobileStreamingFrameGate.CameraTurning = true;
            f.Tick(8);
            AarisMobileStreamingFrameGate.CameraTurning = false;
            f.Tick(9, false);
            Require(f.androidPipeline.shadowDistance == 0f, "Pass recovery ignored swipe or busy frame");
            f.Tick(10);
            Require(f.androidPipeline.shadowDistance == 48f && f.androidPipeline.renderScale == .8f &&
                f.terrains[0].treeDistance == 280f, "Pass recovery grew the view or target");
            f.Tick(11);
            Require(f.androidPipeline.renderScale == 1f && f.terrains[0].treeDistance == 280f,
                "Render target grew with foliage");
            for (int n = 0; n < 4; n++)
            {
                f.Tick(12 + n);
                for (int i = 0; i < 4; i++)
                    Require(f.terrains[i].treeDistance == (i <= n ? 360f : 280f),
                        "Foliage growth lost its own slot");
            }
            int requests = AarisMobileStreamingFrameGate.Requests;
            f.Tick(16);
            Require(requests == AarisMobileStreamingFrameGate.Requests, "Restored island kept reserving work");
            f.worldBudget.Restore();
        }

        private static void TestUnlistedFlight()
        {
            // A GPU outside the startup list on a phone with >4 GB can
            // still miss whole refreshes when the island comes into view.
            var f = new WorldFrameFixture(samples: 4, tileCount: 4);
            f.worldBudget.Restore();
            f.worldBudget = null;
            foreach (var tile in f.terrains)
            {
                tile.treeDistance = 850f;
                tile.detailObjectDistance = 145f;
            }
            f.startupDrop = new AarisOfflineDrop { HighAltitudeView = true };
            int frame = 0;
            for (int i = 0; i < 180; i++) f.Tick(++frame, true, i == 45 ? .12f : 1f / 30f);
            Require(f.temporaryWorldBudget == null && f.terrains[0].treeDistance == 850f &&
                f.androidPipeline.renderScale == 1f && f.androidPipeline.msaaSampleCount == 4 &&
                f.flightResolutionUntil == 0f, "A healthy large phone was capped in flight");
            for (int i = 0; i < 90; i++) f.Tick(++frame, false, 1f / 15f);
            Require(f.temporaryWorldBudget == null, "A reserved frame changed the aerial profile");
            f.Tick(++frame, true, 1f / 15f);
            Console.WriteLine($"AIR_OVERLOAD active={f.temporaryWorldBudget != null} range={f.terrains[0].treeDistance} scale={f.androidPipeline.renderScale} samples={f.androidPipeline.msaaSampleCount}");
            Require(f.worldPressure.Severe && f.temporaryWorldBudget != null && f.worldBudget == null &&
                f.terrains[0].treeDistance == 280f && f.androidPipeline.renderScale == .65f &&
                f.androidPipeline.msaaSampleCount == 1, "Repeated misses in flight never received temporary relief");
            f.startupDrop.HasLanded = true;
            for (int i = 0; i < 40; i++) f.Tick(++frame);
            Require(f.temporaryWorldBudget != null && f.androidPipeline.renderScale <= .8f,
                "Lost relief in landing grace");
            for (int i = 0; i < 420; i++) f.Tick(++frame);
            Require(f.temporaryWorldBudget == null && f.worldBudget == null &&
                f.androidPipeline.renderScale == 1f && f.androidPipeline.msaaSampleCount == 4 &&
                f.androidPipeline.shadowDistance == 70f && QualitySettings.lodBias == 1f,
                "Healthy ground view kept the temporary flight profile");
            foreach (var tile in f.terrains)
                Require(tile.treeDistance == 850f && tile.detailObjectDistance == 145f,
                    "Lost authored ground ranges after temporary flight");
        }

        private static void TestFlightToCombatLens()
        {
            var f = new WorldFrameFixture(temporary: true, samples: 4, tileCount: 4);
            var camera = new Camera();
            f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = camera };
            f.startupDrop = new AarisOfflineDrop { HighAltitudeView = true };
            int frame = 0;
            for (int i = 0; i < 120; i++) f.Tick(++frame, true, .1f);
            f.startupDrop.HasLanded = true;
            for (int i = 0; i < 40; i++) f.Tick(++frame, true, .1f);
            Require(f.worldPressure.Critical && f.terrains[0].treeDistance == 280f,
                "Landing did not keep the flight preview through grace");
            for (int i = 0; i < 10; i++) f.Tick(++frame, true, .1f);
            camera.fieldOfView = 35f;
            f.Tick(++frame, false, .1f);
            foreach (var tile in f.terrains)
                Require(tile.treeDistance == 510f && tile.detailObjectDistance == 68f &&
                    tile.treeBillboardDistance == 85f, "Flight cap masked a ground scope during sustained load");
            camera.fieldOfView = 60f;
            f.Tick(++frame, false, .1f);
            foreach (var tile in f.terrains)
                Require(tile.treeDistance == 240f && tile.detailObjectDistance == 40f &&
                    tile.treeBillboardDistance == 40f, "Wide lens retained its post-flight scope range");
            f.temporaryWorldBudget.Restore();
            foreach (var tile in f.terrains)
                Require(tile.treeDistance == 600f && tile.detailObjectDistance == 100f &&
                    tile.treeBillboardDistance == 100f, "Flight handoff lost authored vegetation");
        }

        private static void TestTemporaryTargetRelease()
        {
            var f = new WorldFrameFixture(temporary: true, samples: 4, tileCount: 4);
            var a = f.androidPipeline;
            f.temporaryWorldBudget.SetPressure(true);
            f.temporaryWorldBudget.SetResolutionPressure(true, true);
            for (int i = 0; i < 4; i++) f.Tick(600 + i);
            Require(a.renderScale == .65f && a.msaaSampleCount == 1 && a.shadowDistance == 0f,
                "Forest release also restored target or passes");
            f.Tick(604);
            Console.WriteLine($"TEMP_TARGET_RELEASE scale={a.renderScale} samples={a.msaaSampleCount} shadows={a.shadowDistance}");
            Require(a.renderScale == 1f && a.msaaSampleCount == 1 && a.shadowDistance == 0f &&
                QualitySettings.lodBias == .5f, "Temporary target, AA and scene passes returned at once");
            int requests = AarisMobileStreamingFrameGate.Requests;
            for (int frame = 605; frame <= 608; frame++) f.Tick(frame);
            AarisMobileStreamingFrameGate.CameraTurning = true;
            f.Tick(609);
            AarisMobileStreamingFrameGate.CameraTurning = false;
            for (int frame = 610; frame <= 616; frame++) f.Tick(frame);
            Require(a.msaaSampleCount == 1 && requests == AarisMobileStreamingFrameGate.Requests,
                "Unsettled temporary target took a work slot");
            f.Tick(617, false);
            Require(a.msaaSampleCount == 1, "A blocked frame restored AA");
            f.Tick(618);
            Require(a.msaaSampleCount == 4 && a.shadowDistance == 0f, "AA returned with shadow passes");
            f.Tick(619);
            Require(f.temporaryWorldBudget == null && a.shadowDistance == 70f &&
                QualitySettings.lodBias == 1f, "Final pass restoration was stranded");
        }

        private static void TestGrassContinuity()
        {
            var pipeline = new UniversalRenderPipelineAsset();
            var tiles = new Terrain[4];
            for (int i = 0; i < tiles.Length; i++)
                tiles[i] = new Terrain { treeDistance = 850f, detailObjectDistance = 145f, treeBillboardDistance = 175f };
            Shader.GrassRange = .125f;
            Shader.Writes = 0;
            var budget = new AarisMobileWorldBudget(pipeline, tiles, preview: true);
            Require(Shader.GrassRange == 1f / (40f * 40f), "Missing fade before landing");
            budget.EndFlightPreview();
            for (int step = 0; step < 600; step++)
            {
                budget.SetGroundRangeTier(1 + step % 2);
                foreach (var tile in tiles)
                    Require(tile.detailObjectDistance == 40f && tile.detailWrites == 2,
                        "Turn or overload moved the detail ring or rewrote the native tile");
            }
            Require(Shader.Writes == 1, "Static view rewrote the grass global");
            for (int i = 0; i < tiles.Length; ++i)
            {
                budget.SetGroundRangeTier(0, true);
                Require(Shader.Writes == 1 && Shader.GrassRange == 1f / (40f * 40f),
                    "Grass reached an unprepared tile during paced recovery");
            }
            budget.SetGroundRangeTier(0, true);
            Require(Shader.GrassRange == 1f / (64f * 64f) && Shader.Writes == 2,
                "The wide fade hid the scoped view");
            budget.Restore();
            Require(Shader.GrassRange == .125f && Array.TrueForAll(tiles, t => t.detailObjectDistance == 145f),
                "Global or native detail cap leaked after teardown");
            Shader.GrassRange = 0f;
            var active = new WorldFrameFixture();
            active.scopedVegetationRangeAvailable = true;
            active.scopedViewPlayer = new AarisThirdPersonPlayer {
                AimCamera = new Camera { fieldOfView = 16f }, AimLookScale = .21f };
            for (int frame = 1; frame <= 8; frame++) active.Tick(frame);
            Require(active.terrains[0].detailObjectDistance == 68f && Shader.GrassRange == 1f / (64f * 64f),
                "Scope and grass fade did not agree");
            active.scopedViewPlayer.AimLookScale = 1f;
            active.Tick(9, false);
            Require(active.terrains[0].detailObjectDistance == 48f && Shader.GrassRange == 1f / (40f * 40f),
                "Scope exit left a hard cutoff");
            Shader.GrassRange = .75f;
            active.worldBudget.SetGrassRange(68f);
            active.worldBudget.Restore();
            Require(Shader.GrassRange == .75f, "Overwrote a newer global");
            Shader.GrassRange = 0f;
        }

        private static void TestSprintLens()
        {
            int cases = 0;
            foreach (bool temporary in new[] { false, true })
            foreach (float baseline in new[] { 45f, 58f, 60f, 75f })
            {
                var f = new WorldFrameFixture(temporary: temporary, tileCount: 4);
                var budget = f.worldBudget ?? f.temporaryWorldBudget;
                var player = f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = new Camera() };
                float tan = Mathf.Tan(baseline * .5f * Mathf.Deg2Rad);
                AarisMobileStreamingFrameGate.CameraTurning = true;
                // Cross pressure transitions on the outgoing and returning ramp.
                for (int step = 0; step <= 120; ++step)
                {
                    float fov = baseline + (60 - Math.Abs(step - 60)) * .05f;
                    player.SprintTreeScale = AarisMobileWorldBudget.SprintScale(baseline, tan, fov);
                    player.AimCamera.fieldOfView = fov;
                    if (step == 24 || step == 92) budget.SetPressure(step == 24);
                    f.LateUpdate();
                    float screen = tan / Mathf.Tan(fov * .5f * Mathf.Deg2Rad);
                    foreach (Terrain t in f.terrains)
                    {
                        Require(Math.Abs(t.treeLODBiasMultiplier * QualitySettings.lodBias * screen - .68f) < 2e-6f,
                            "A sprint/pressure combination moved the tree mesh boundary");
                        ++cases;
                    }
                }
                var first = f.terrains[0];
                player.SprintTreeScale = AarisMobileWorldBudget.SprintScale(baseline, tan, baseline + 3f);
                f.LateUpdate();
                int writes = first.lodWrites;
                for (int i = 0; i < 100; i++) f.LateUpdate();
                Require(first.lodWrites == writes, "Steady sprint rewrote terrain LOD");
                f.terrains[1].treeLODBiasMultiplier = .77f;
                f.highView = true;
                f.LateUpdate();
                Require(Mathf.Approximately(first.treeLODBiasMultiplier * QualitySettings.lodBias, .68f),
                    "Sprint correction leaked into an aerial lens");
                f.highView = false;
                f.LateUpdate();
                f.scopedViewPlayer = null;
                f.LateUpdate();
                Require(Mathf.Approximately(first.treeLODBiasMultiplier * QualitySettings.lodBias, .68f),
                    "Missing player retained sprint correction");
                foreach (float lens in new[] { 8.26f, 16.43f, baseline, baseline + 8f, float.NaN })
                    Require(AarisMobileWorldBudget.SprintScale(baseline, tan, lens) == 1f,
                        "Compensated a scope or unrelated lens");
                budget.SetSprintScale(player.SprintTreeScale);
                budget.Restore();
                Require(first.treeLODBiasMultiplier == 1f && f.terrains[1].treeLODBiasMultiplier == .77f,
                    "Sprint teardown lost authored or externally owned LOD");
                AarisMobileStreamingFrameGate.CameraTurning = false;
            }
            Console.WriteLine("AARIS_SPRINT_LOD_PASS samples=" + cases);
        }

        private static void TestTreeDetail()
        {
            var pipeline = new UniversalRenderPipelineAsset();
            QualitySettings.lodBias = 1f;
            var normal = new Terrain();
            var lean = new Terrain { treeLODBiasMultiplier = .6f };
            var external = new Terrain { treeLODBiasMultiplier = 1.1f };
            var budget = new AarisMobileWorldBudget(pipeline, new[] { normal, null, lean, external });
            budget.SetPressure(true);
            Require(QualitySettings.lodBias == .5f && normal.lodWrites == 1 &&
                Mathf.Approximately(normal.treeLODBiasMultiplier * QualitySettings.lodBias, .68f),
                "Global scene relief also moved SpeedTree thresholds");
            for (int i = 0; i < 600; i++) budget.SetPressureWithRecovery(true, false, true);
            budget.LimitGroundVegetation();
            Require(Mathf.Approximately(normal.treeLODBiasMultiplier * QualitySettings.lodBias, .68f) &&
                normal.lodWrites == 1, "Critical pressure rewrote the tree setting");
            Require(Mathf.Approximately(lean.treeLODBiasMultiplier * QualitySettings.lodBias, .6f * .68f) &&
                lean.lodWrites == 2, "Raised a lower effective tree budget");
            external.treeLODBiasMultiplier = .58f;
            budget.SetPressureWithRecovery(true, false, false);
            Require(normal.lodWrites == 1, "Restored tree detail on a denied frame");
            budget.SetPressureWithRecovery(true, true, false);
            Require(normal.lodWrites == 1, "Leaving critical moved the tree thresholds");
            for (int i = 0; i < 5 && QualitySettings.lodBias == .5f; i++)
            {
                Time.frameCount++;
                budget.SetPressure(false);
                Require(Mathf.Approximately(normal.treeLODBiasMultiplier * QualitySettings.lodBias, .68f),
                    "A paced recovery shifted the effective tree bias");
            }
            Require(normal.treeLODBiasMultiplier == 1f && normal.lodWrites == 2 &&
                QualitySettings.lodBias == .68f, "Tree and global LOD did not recover together");
            budget.SetPressureWithRecovery(true, false, true);
            budget.Restore();
            Require(normal.treeLODBiasMultiplier == 1f && normal.lodWrites == 4,
                "Teardown did not restore tree settings under pressure");
            Require(external.treeLODBiasMultiplier == .58f, "Overwrote newer tree settings");
            Require(lean.treeLODBiasMultiplier == .6f, "Lost the authored tree multiplier");

            foreach (float saved in new[] { .42f, .50f, .61f, .68f, 1.25f })
            {
                QualitySettings.lodBias = saved;
                var tile = new Terrain { treeLODBiasMultiplier = .8f };
                var trial = new AarisMobileWorldBudget(pipeline, new[] { tile });
                float before = QualitySettings.lodBias * tile.treeLODBiasMultiplier;
                for (int step = 0; step < 32; ++step)
                {
                    trial.SetPressureWithRecovery(step % 2 == 0, step % 3 != 0, step % 4 == 0);
                    Require(Mathf.Approximately(QualitySettings.lodBias * tile.treeLODBiasMultiplier, before),
                        "A pressure change shifted an authored SpeedTree threshold");
                }
                if (saved <= .5f) Require(tile.lodWrites == 1, "Redundant tree writes on an already low budget");
                QualitySettings.lodBias = .33f;
                trial.Restore();
                Require(tile.treeLODBiasMultiplier == .8f && QualitySettings.lodBias == .33f,
                    "Lost ownership on teardown after an external LOD change");
            }
            QualitySettings.lodBias = 1f;
        }

        private static void TestDeferredTiers()
        {
            // Fourteen seconds of protected frames used to spend the entire
            // recovery ladder without changing anything on the GPU. Replay
            // both owners, including a larger phone with no startup budget.
            Screen.height = 1080;
            foreach (int hz in new[] { 25, 30, 60, 90, 120 })
            foreach (bool temporary in new[] { false, true })
            foreach (bool clustered in new[] { false, true })
            {
                float dt = AarisMobileStreamingFrameGate.PacedSeconds = 1f / hz;
                var f = new WorldFrameFixture(samples: 4);
                var tile = f.terrains[0];
                var pipeline = f.androidPipeline;
                if (temporary)
                {
                    f.worldBudget.Restore();
                    f.worldBudget = null;
                    tile.treeDistance = 850f;
                }
                int frame = 0;
                for (int i = 0; i < 150; i++)
                {
                    float slow = clustered ? (i % 5 == 4 ? .2f : 1f / 30f) : 1f / 15f;
                    f.Tick(++frame, true, slow);
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 14 * hz; i++) f.Tick(++frame, false, dt);
                Require(GC.GetAllocatedBytesForCurrentThread() == before, "Delayed tiers allocated");
                float trees = temporary ? 510f : 240f;
                Require(pipeline.renderScale == .55f && pipeline.msaaSampleCount == 1 &&
                    tile.basemapDistance == 48f && tile.treeDistance == trees,
                    "Protected view changed before admission");
                f.Tick(++frame, true, .1f);
                AarisAndroidThermalGovernor.ModerateThermalPressure = true;
                f.Tick(++frame, true, dt);
                AarisAndroidThermalGovernor.ModerateThermalPressure = false;
                Require(pipeline.renderScale == .55f && tile.basemapDistance == 48f,
                    "A hitch or thermal warning admitted deferred growth");

                f.Tick(++frame, true, dt);
                Require(pipeline.renderScale == .65f && pipeline.msaaSampleCount == 1 &&
                    tile.basemapDistance == 72f && tile.treeDistance == trees && pipeline.shadowDistance == 0f,
                    "Recovery skipped the intermediate view at " + hz);
                // Deny the next stage long enough to skip the final tier too.
                for (int i = 0; i < 12 * hz; i++) f.Tick(++frame, false, dt);
                int signals = AarisMobileStreamingFrameGate.SevereSignals;
                f.Tick(++frame, true, dt);
                Require(pipeline.renderScale == 1f && pipeline.msaaSampleCount == 1 &&
                    tile.treeDistance == trees && pipeline.shadowDistance == 0f &&
                    AarisMobileStreamingFrameGate.SevereSignals == signals + 1,
                    "Restoring resolution stacked samples, vegetation or native work");
                int requests = AarisMobileStreamingFrameGate.Requests;
                for (int i = 0; i < hz / 5; i++) f.Tick(++frame, true, dt);
                f.Tick(++frame, true, .15f);
                for (int i = 0; i < hz / 5; i++) f.Tick(++frame, true, dt);
                Require(pipeline.msaaSampleCount == 1 && AarisMobileStreamingFrameGate.Requests == requests,
                    "Target settling ignored a hitch or consumed a streaming slot");
                for (int i = 0; i < 4 * hz; i++) f.Tick(++frame, false, dt);
                Require(pipeline.msaaSampleCount == 1 && tile.treeDistance == trees,
                    "Delayed MSAA bypassed admission");
                f.Tick(++frame, true, dt);
                Require(pipeline.msaaSampleCount == 4 && tile.treeDistance == trees &&
                    pipeline.shadowDistance == 0f, "MSAA and final view resumed together");
                for (int i = 0; i < 12 * hz; i++) f.Tick(++frame, true, dt);
                Require(tile.treeDistance == (temporary ? 850f : 360f) &&
                    pipeline.shadowDistance == (temporary ? 70f : 48f) && !f.worldPressure.PaceRecovery &&
                    f.temporaryWorldBudget == null, "Recovery failed to retire at " + hz);
            }
            Screen.height = 720;
            AarisMobileStreamingFrameGate.PacedSeconds = 1f / 30f;

            // An interruption during the sampling wait cannot prevent a
            // cheaper target, overwrite a newer owner or strand teardown.
            foreach (string action in new[] { "relapse", "external", "exit" })
            {
                var pipeline = new UniversalRenderPipelineAsset { msaaSampleCount = 4 };
                var budget = new AarisMobileWorldBudget(pipeline, null);
                budget.SetResolutionPressure(true, false);
                budget.SetResolutionPressureWithRecovery(false, false, true);
                Require(budget.SettlingTarget(.01f, false), "Missing target stabilization");
                if (action == "external") pipeline.msaaSampleCount = 2;
                if (action == "relapse")
                {
                    budget.SetResolutionPressureWithRecovery(true, false, false);
                    Require(pipeline.renderScale == .65f && pipeline.msaaSampleCount == 1,
                        "Pending MSAA held back urgent relief");
                }
                budget.Restore();
                Require(pipeline.msaaSampleCount == (action == "external" ? 2 : 4) &&
                    pipeline.renderScale == 1f && !budget.SettlingTarget(.01f, false),
                    "Teardown lost settings during " + action);
            }
        }

        private static void TestTemporaryGroundCamera()
        {
            foreach (int fps in new[] { 10, 12, 15 })
            {
                var f = new WorldFrameFixture(samples: 4);
                f.worldBudget.Restore();
                f.worldBudget = null;
                var tile = f.terrains[0];
                var camera = new Camera();
                f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = camera };
                f.startupDrop = new AarisOfflineDrop { HasLanded = true };
                tile.treeDistance = 850f;
                tile.detailObjectDistance = 145f;
                tile.treeBillboardDistance = 175f;
                int frame = 0;
                while (frame < fps * 3) f.Tick(++frame, true, 1f / fps);
                Require(tile.treeDistance == 850f, "Brief misses affected the larger phone");
                while (frame < fps * 6) f.Tick(++frame, true, 1f / fps);
                Require(tile.treeDistance == 360f && tile.detailObjectDistance == 40f &&
                    tile.treeBillboardDistance == 55f, "Severe wide camera retained scope distances");
                while (frame < fps * 10) f.Tick(++frame, false, 1f / fps);
                Require(f.worldPressure.Critical && tile.treeDistance == 240f &&
                    tile.detailObjectDistance == 40f && tile.treeBillboardDistance == 40f,
                    "Critical wide camera left the full forest active");
                camera.fieldOfView = 35f;
                f.Tick(++frame, false, 1f / fps);
                Require(tile.treeDistance == 510f && tile.detailObjectDistance == 68f &&
                    tile.treeBillboardDistance == 85f, "Narrow camera lost its range");
                camera.fieldOfView = 60f;
                f.scopedViewPlayer.AimLookScale = .45f;
                f.Tick(++frame, false, 1f / fps);
                Require(tile.treeDistance == 510f, "Aiming cannot depend on an optional native slot");
                f.scopedViewPlayer.AimLookScale = 1f;
                f.Tick(++frame, false, 1f / fps);
                Require(tile.treeDistance == 240f, "Wide view retained zoom distances");
                camera.isActiveAndEnabled = false;
                f.Tick(++frame, false, 1f / fps);
                Require(tile.treeDistance == 510f, "Lost camera left a narrow range");
                camera.isActiveAndEnabled = true;
                f.Tick(++frame, false, 1f / fps);
                tile.treeBillboardDistance = 33f;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 300; i++) f.Tick(++frame, false, 1f / fps);
                Require(GC.GetAllocatedBytesForCurrentThread() == before && tile.treeDistance == 240f,
                    "Steady overload allocated or changed the range");
                for (int i = 0; i < 150; i++) f.Tick(++frame, false);
                Require(tile.treeDistance == 240f, "Denied recovery grew the range");
                f.Tick(++frame);
                Require(tile.treeDistance == 240f && tile.basemapDistance == 72f,
                    "Tree range expanded with terrain recovery");
                f.Tick(++frame);
                Require(tile.treeDistance == 360f, "First independent range recovery missed");
                bool intermediate = false;
                for (int i = 0; i < 480; i++)
                {
                    float oldScale = f.androidPipeline.renderScale, oldTrees = tile.treeDistance;
                    int oldSamples = f.androidPipeline.msaaSampleCount;
                    f.Tick(++frame);
                    if (tile.treeDistance == 510f) intermediate = true;
                    if (tile.treeDistance > oldTrees)
                        Require(f.androidPipeline.msaaSampleCount == oldSamples &&
                            f.androidPipeline.renderScale == oldScale, "Range and target grew together");
                }
                Require(intermediate && tile.treeDistance == 850f && tile.detailObjectDistance == 145f &&
                    tile.treeBillboardDistance == 33f && f.temporaryWorldBudget == null,
                    "Range recovery skipped a stage or clobbered another owner");
            }
        }

        private static void TestSparseGroundAdmission()
        {
            // At a 30 FPS cap a single lost refresh can cost much less
            // than half a frame. Use real display divisors, including 144 Hz.
            foreach (int display in new[] { 90, 120, 144, 165, 60 })
            {
                var phone = new WorldFrameFixture();
                phone.worldBudget.Restore();
                phone.worldBudget = null;
                float refresh = AarisMobileStreamingFrameGate.RefreshSeconds = 1f / display;
                float budget = AarisMobileStreamingFrameGate.PacedSeconds =
                    ((display + 29) / 30) * refresh;
                int n = 0;
                for (int i = 0; i < 360; ++i)
                    phone.Tick(++n, true, budget + (i % 30 == 0 ? .45f * refresh : 0f));
                Require(!phone.worldPressure.SpaceBackgroundWork, "Sub-refresh drift " + display);
                AarisMobileStreamingFrameGate.PeriodicSignals = 0;
                for (int i = 0; i < 900; ++i)
                    phone.Tick(++n, true, budget + (i % 30 == 0 ? refresh : 0f));
                Require(phone.worldPressure.SpaceBackgroundWork &&
                    AarisMobileStreamingFrameGate.PeriodicSignals > 600,
                    "One missed refresh per second escaped pacing at " + display);
                Require(!phone.worldPressure.Heavy && phone.temporaryWorldBudget == null &&
                    phone.androidPipeline.renderScale == 1f, "Sparse misses lowered detail " + display);
                for (int i = 0; i < 300; ++i) phone.Tick(++n, true, budget);
                Require(!phone.worldPressure.SpaceBackgroundWork, "Continued pacing at " + display);
            }
            AarisMobileStreamingFrameGate.RefreshSeconds = 0f;
            // A ground-only profile has no hardware streaming cap. The
            // detector must actually reach the gate even without a resize.
            foreach (int hz in new[] { 30, 45, 60 })
            {
                var f = new WorldFrameFixture();
                f.worldBudget.Restore();
                f.worldBudget = null;
                AarisMobileStreamingFrameGate.PacedSeconds = 1f / hz;
                AarisMobileStreamingFrameGate.SevereSignals = 0;
                AarisMobileStreamingFrameGate.PeriodicSignals = 0;
                float lost = hz == 30 ? .05f : 2f / hz;
                int frame = 0;
                for (int i = 0; i < 12 * hz; i++)
                    f.Tick(++frame, true, i == hz || i == hz + 1 ? lost : 1f / hz);
                Require(AarisMobileStreamingFrameGate.SevereSignals == 0 &&
                    AarisMobileStreamingFrameGate.PeriodicSignals == 0,
                    "An isolated burst started temporary pacing");
                for (int i = 0; i < 18 * hz; i++)
                    f.Tick(++frame, true, i % hz == 0 ? lost : 1f / hz);
                Require(f.worldPressure.SpaceBackgroundWork && !f.worldPressure.Heavy &&
                    f.worldBudget == null && f.temporaryWorldBudget == null &&
                    f.androidPipeline.renderScale == 1f, "Sparse stalls changed quality");
                int signals = AarisMobileStreamingFrameGate.SevereSignals;
                Require(signals > 9 * hz && AarisMobileStreamingFrameGate.PeriodicSignals == signals,
                    "Sparse ground misses never activated the shared slot and prefetch spacing");
                for (int i = 0; i < 10 * hz; i++) f.Tick(++frame, true, 1f / hz);
                signals = AarisMobileStreamingFrameGate.SevereSignals;
                for (int i = 0; i < hz; i++) f.Tick(++frame, true, 1f / hz);
                Require(!f.worldPressure.SpaceBackgroundWork &&
                    AarisMobileStreamingFrameGate.SevereSignals == signals &&
                    AarisMobileStreamingFrameGate.PeriodicSignals == signals,
                    "Smooth play continued renewing temporary pacing");
            }
            AarisMobileStreamingFrameGate.PacedSeconds = 1f / 30f;
        }

        private static void TestIntermittentGroundView()
        {
            var f = new WorldFrameFixture(tileCount: 4);
            f.worldBudget.Restore();
            f.androidPipeline.renderScale = .80f;
            f.worldBudget = new AarisMobileWorldBudget(f.androidPipeline, f.terrains, adreno610: true);
            f.startupDrop = new AarisOfflineDrop { HasLanded = true };
            f.scopedVegetationRangeAvailable = true;
            f.scopedViewPlayer = new AarisThirdPersonPlayer { AimCamera = new Camera() };
            int frame = 0;
            for (int second = 0; second < 12; second++)
            {
                int fps = second % 2 == 0 ? 20 : 30;
                for (int i = 0; i < fps; i++) f.Tick(++frame, true, 1f / fps);
                Require(f.androidPipeline.renderScale == .80f && !AarisChunkHlodGroup.Limited,
                    "Alternating load changed the render target or hid building groups");
                foreach (Terrain t in f.terrains)
                {
                    Require(second < 4 ? t.treeDistance == 360f && t.detailObjectDistance == 48f :
                        t.treeDistance == 240f && t.detailObjectDistance == 40f &&
                        t.heightmapPixelError == 12f && t.basemapDistance == 72f,
                        "Late, early or partial ground relief");
                    Require(Mathf.Approximately(t.treeLODBiasMultiplier * QualitySettings.lodBias, .68f) &&
                        Shader.GrassRange == 1f / (40f * 40f),
                        "Alternating load moved the tree LOD or wide grass fade");
                }
            }
            f.scopedViewPlayer.AimLookScale = .2f;
            f.scopedViewPlayer.AimCamera.fieldOfView = 12f;
            for (int i = 0; i < 12; i++) f.Tick(++frame);
            foreach (Terrain t in f.terrains)
                Require(t.treeDistance > 360f, "Intermittent pressure blocked the scope");
            f.scopedViewPlayer.AimLookScale = 1f;
            f.scopedViewPlayer.AimCamera.fieldOfView = 60f;
            f.Tick(++frame);
            foreach (Terrain t in f.terrains) Require(t.treeDistance == 240f, "Wide angle held scope range");
            for (int i = 0; i < 420; i++) f.Tick(++frame);
            foreach (Terrain t in f.terrains)
                Require(t.treeDistance == 360f && t.detailObjectDistance == 48f &&
                    t.heightmapPixelError == 10f && t.basemapDistance == 85f,
                    "Four-tile recovery did not finish");
            f.worldBudget.Restore();
        }

        private static void TestTemporaryGroundBudget()
        {
            // An unlisted GPU above the flight-monitor RAM threshold starts
            // with no permanent or preview profile. Use the saved scene ranges.
            var f = new WorldFrameFixture();
            AarisMobileStreamingFrameGate.SevereSignals = 0;
            f.worldBudget.Restore();
            f.worldBudget = null;
            var tile = f.terrains[0];
            tile.treeDistance = 850f;
            tile.detailObjectDistance = 145f;
            tile.treeBillboardDistance = 175f;
            f.androidPipeline.msaaSampleCount = 4;
            for (int i = 1; i <= 90; i++) f.Tick(i);
            Require(f.temporaryWorldBudget == null && tile.treeDistance == 850f,
                "Healthy larger phone lost its forest");
            for (int i = 91; i <= 120; i++) f.Tick(i, true, 1f / 15f);
            Require(f.temporaryWorldBudget != null && tile.treeDistance == 850f &&
                tile.treeBillboardDistance == 175f && tile.detailObjectDistance == 145f,
                "Ordinary pressure trimmed the temporary ground view");
            Require(AarisMobileStreamingFrameGate.SevereSignals == 0, "Brief misses switched streaming policy");
            for (int i = 121; i <= 240; i++) f.Tick(i, false, 1f / 15f);
            Require(AarisMobileStreamingFrameGate.SevereSignals > 60, "Temporary GPU relief missed native work");
            Require(f.worldPressure.Critical && f.worldBudget == null &&
                f.androidPipeline.msaaSampleCount == 1 && f.androidPipeline.renderScale == .65f,
                "Temporary profile failed to reduce target on sustained overload");
            Require(tile.treeDistance == 510f && tile.treeBillboardDistance == 85f &&
                tile.detailObjectDistance == 68f && tile.basemapDistance == 48f &&
                tile.heightmapPixelError == 16f, "Ground-only path left the full terrain active");
            Require(tile.treeDistance >= ScopedVegetationDistance(360f, 850f, 2) &&
                tile.detailObjectDistance >= ScopedVegetationDistance(48f, 145f, 2),
                "Temporary forest failed to cover the largest mobile zoom");
            tile.treeBillboardDistance = 61f;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 241; i <= 1240; i++) f.Tick(i, false, 1f / 15f);
            Require(GC.GetAllocatedBytesForCurrentThread() == before && tile.treeBillboardDistance == 61f,
                "Stable severe frame allocated or repeated native writes");
            for (int i = 1241; i <= 1390; i++) f.Tick(i, false);
            Require(!f.worldPressure.Critical && tile.basemapDistance == 48f &&
                tile.heightmapPixelError == 16f, "Small-screen terrain recovery bypassed admission");
            f.Tick(1391);
            Require(tile.basemapDistance == 72f && tile.heightmapPixelError == 12f &&
                tile.treeDistance == 510f, "Terrain and vegetation grew together");
            for (int i = 1392; i <= 1490; i++) f.Tick(i);
            Require(f.androidPipeline.msaaSampleCount == 4 && tile.treeDistance == 510f,
                "Vegetation grew on the MSAA recovery frame");
            for (int i = 1491; i <= 1600; i++) f.Tick(i, false);
            Require(f.temporaryWorldBudget != null && tile.treeDistance == 510f,
                "Temporary vegetation recovery ignored interaction");
            f.Tick(1601);
            Require(f.temporaryWorldBudget == null && tile.treeDistance == 850f &&
                tile.treeBillboardDistance == 61f && tile.detailObjectDistance == 145f &&
                tile.heightmapPixelError == 3f && tile.basemapDistance == 500f,
                "Temporary restoration lost original settings or a newer owner");

            var small = new Terrain { treeDistance = 125f, treeBillboardDistance = 42f,
                detailObjectDistance = 17f, basemapDistance = 32f, heightmapPixelError = 20f };
            var limited = new AarisMobileWorldBudget(f.androidPipeline, new[] { null, small });
            limited.LimitGroundVegetation();
            limited.SetGroundRangeTier(2);
            limited.SetGroundRangeTier(0);
            limited.SetPressureWithRecovery(true, false, true);
            Require(small.treeDistance == 125f && small.treeBillboardDistance == 42f &&
                small.detailObjectDistance == 17f && small.basemapDistance == 32f &&
                small.heightmapPixelError == 20f, "Raised cheaper authored values");
            limited.Restore();

            var flight = new WorldFrameFixture(temporary: true);
            flight.temporaryWorldBudget.LimitGroundVegetation();
            flight.temporaryWorldBudget.SetGroundRangeTier(2);
            Require(flight.terrains[0].treeDistance == 280f &&
                flight.terrains[0].detailObjectDistance == 40f, "Preview expanded under pressure");
            flight.temporaryWorldBudget.Restore();
            Require(flight.terrains[0].treeDistance == 600f && flight.terrains[0].detailObjectDistance == 100f,
                "Ground limits overwrote the preview's saved values");
        }

        internal static void Test()
        {
            TestUnlistedSlowGround();
            TestLongSlowGround();
            TestRepeatingGroundLoad();
            TestUnevenGroundLoad();
            TestScopeTurnAdmission();
            TestBlockedScopeRetries();
            TestFoliageViewPriority();
            TestScopeTierChangeDuringTurn();
            TestLensRetarget();
            TestGrassDuringScopeRelease();
            TestScopedGrassRamp();
            TestGrassTransition();
            TestSustainedGroundLoad();
            TestHotTimingBoundaries();
            TestTerrainProfile();
            TestTreeDetail();
            TestSprintLens();
            TestGrassContinuity();
            TestBlockedTerrainRecovery();
            TestLandingAndForestRecovery();
            TestIslandDescent();
            TestTemporaryTargetRelease();
            TestUnlistedFlight();
            TestFlightToCombatLens();
            TestDeferredTiers();
            TestSparseGroundAdmission();
            TestIntermittentGroundView();
            TestTemporaryGroundBudget();
            TestTemporaryGroundCamera();
            TestPersistentOverload();
            TestGroundProxyRecovery();
            var f = new WorldFrameFixture(temporary: true);
            f.temporaryWorldBudget.SetPressure(true);
            f.temporaryWorldBudget.SetResolutionPressure(false, true);
            f.flightResolutionUntil = 1f;
            // Keep touching/shooting for three seconds after landing. An
            // expired flight cap must not resize URP on a reserved frame.
            for (int frame = 60; frame < 150; frame++)
            {
                f.Tick(frame, false);
                Require(f.temporaryWorldBudget != null && f.androidPipeline.renderScale == .8f,
                    "Landing recovery overlapped another native/input owner");
            }
            f.Tick(150);
            Require(f.temporaryWorldBudget == null && f.androidPipeline.renderScale == 1f,
                "Landing recovery never resumed after capacity returned");
            Require(QualitySettings.lodBias == 1f && f.terrains[0].basemapDistance == 500f,
                "Temporary recovery lost authored terrain/LOD settings");

            f = new WorldFrameFixture();
            for (int frame = 1; frame <= 180; frame++) f.Tick(frame);
            Require(AarisMobileStreamingFrameGate.Requests == 0,
                "Steady quality consumed the streaming slot every frame");
            for (int i = 0; i < 90; i++) f.worldPressure.Observe(.05f);
            f.Tick(181, false);
            Require(f.worldPressure.Heavy && f.androidPipeline.shadowDistance == 0f,
                "A reserved frame prevented urgent pressure relief");

            f = new WorldFrameFixture();
            f.BusyView();
            f.startupDrop = new AarisOfflineDrop { HasLanded = false, HighAltitudeView = false };
            f.monitorFromFlight = true;
            f.Tick(20, false);
            Require(f.androidPipeline.renderScale == .8f && f.androidPipeline.shadowDistance == 0f,
                "Deferred detail recovery blocked the immediate flight cap");
            f.Tick(21);
            Require(f.androidPipeline.renderScale == .8f && f.androidPipeline.shadowDistance == 48f,
                "Detail recovery fought the active flight owner");

            f = new WorldFrameFixture();
            f.BusyView();
            f.worldBudget.SetResolutionPressure(true, false);
            for (int frame = 30; frame < 120; frame++)
            {
                f.Tick(frame, false);
                Require(f.androidPipeline.renderScale == .65f &&
                    f.androidPipeline.shadowDistance == 0f && f.terrains[0].treeDistance == 240f,
                    "Quality recovery escaped the shared reservation");
            }
            int before = AarisMobileStreamingFrameGate.Requests;
            f.Tick(120);
            Require(f.androidPipeline.renderScale == 1f && f.androidPipeline.shadowDistance == 48f &&
                f.terrains[0].treeDistance == 360f && f.terrains[0].detailObjectDistance == 48f,
                "One admitted recovery did not restore the whole owned view");
            Require(AarisMobileStreamingFrameGate.Requests == before + 1,
                "Update and LateUpdate competed for the same quality recovery");
            before = AarisMobileStreamingFrameGate.Requests;
            for (int frame = 121; frame < 200; frame++) f.Tick(frame);
            Require(AarisMobileStreamingFrameGate.Requests == before,
                "Settled recovery repeatedly claimed the native slot");

            // Four authored tiles, one expansion per eligible frame. Check
            // an interrupted recovery and pressure returning midway through it.
            f = new WorldFrameFixture();
            f.BusyView();
            f.mobileFoliageTiles = new Terrain[4];
            f.originalTreeDistances = new float[4]; f.appliedTreeDistances = new float[4];
            f.originalBillboardDistances = new float[4]; f.appliedBillboardDistances = new float[4];
            f.originalDetailDistances = new float[4]; f.appliedDetailDistances = new float[4];
            for (int i = 0; i < 4; i++)
            {
                f.originalTreeDistances[i] = 600f;
                f.originalBillboardDistances[i] = f.originalDetailDistances[i] = 100f;
                f.mobileFoliageTiles[i] = new Terrain {
                    treeDistance = f.appliedTreeDistances[i] = 240f,
                    treeBillboardDistance = f.appliedBillboardDistances[i] = 55f,
                    detailObjectDistance = f.appliedDetailDistances[i] = 40f
                };
            }
            f.Tick(210);
            f.Tick(211, false);
            Require(f.mobileFoliageTiles[0].treeDistance == 360f &&
                f.mobileFoliageTiles[1].treeDistance == 240f && f.vegetationRecoveryPending,
                "Competing work admitted a second foliage tile");
            f.Tick(212);
            Require(f.mobileFoliageTiles[1].treeDistance == 360f &&
                f.mobileFoliageTiles[2].treeDistance == 240f, "Terrain growth did not resume one tile at a time");
            for (int i = 0; i < 90; i++) f.worldPressure.Observe(.10f);
            f.Tick(213, false);
            foreach (Terrain tile in f.mobileFoliageTiles)
                Require(tile.treeDistance == 240f && tile.detailObjectDistance == 40f,
                    "Urgent foliage contraction waited behind recovery");
            f.worldPressure = default;
            for (int i = 0; i < 4; i++)
            {
                f.Tick(214 + i);
                for (int j = 0; j < 4; j++)
                {
                    Terrain tile = f.mobileFoliageTiles[j];
                    Require(j > i ? tile.treeDistance == 240f && tile.detailObjectDistance == 40f :
                        tile.treeDistance == 360f && tile.treeBillboardDistance == 85f && tile.detailObjectDistance == 48f,
                        "Tile admission missed a range or grew multiple tiles in one frame");
                }
            }
            Require(!f.vegetationRecoveryPending, "Final foliage tile kept requesting work");

            // A fresh warning arrives before its cleanup flag is promoted in
            // Update; an active cleanup can also invalidate an earlier claim.
            f = new WorldFrameFixture();
            f.BusyView();
            f.worldBudget.SetResolutionPressure(true, false);
            f.lowMemoryPending = true;
            f.Tick(300);
            Require(f.androidPipeline.renderScale == .65f && f.androidPipeline.shadowDistance == 0f &&
                f.terrains[0].treeDistance == 240f && AarisMobileStreamingFrameGate.Requests == 0,
                "Fresh memory warning admitted quality growth before cleanup");
            f.lowMemoryPending = false;
            f.criticalAssetCleanupPending = true;
            f.Tick(301);
            Require(f.androidPipeline.renderScale == .65f && f.terrains[0].treeDistance == 240f &&
                AarisMobileStreamingFrameGate.Requests == 0,
                "Pending critical cleanup admitted quality growth");
            f.criticalAssetCleanupPending = false;
            AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress = true;
            f.Tick(302);
            Require(f.androidPipeline.renderScale == .65f && f.terrains[0].treeDistance == 240f &&
                AarisMobileStreamingFrameGate.Requests == 0,
                "Active cleanup admitted quality growth");
            AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress = false;
            f.Tick(303);
            Require(f.androidPipeline.renderScale == 1f && f.terrains[0].treeDistance == 360f &&
                AarisMobileStreamingFrameGate.Requests == 1,
                "Cleared memory pressure stranded quality recovery");
            AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress = true;
            Require(!f.TryClaimWorldBudgetWork(true),
                "Same-frame cached claim bypassed newly started cleanup");
            AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress = false;
            f.lowMemoryPending = true;
            for (int i = 0; i < 90; i++) f.worldPressure.Observe(.1f);
            f.Tick(304);
            Require(f.androidPipeline.renderScale == .65f && f.androidPipeline.shadowDistance == 0f &&
                f.terrains[0].treeDistance == 240f,
                "Memory warning blocked immediate pressure relief");

            // Essential colliders and gameplay can run between the runtime's
            // early Update and LateUpdate. The earlier claim is revocable.
            f = new WorldFrameFixture();
            f.BusyView();
            f.worldBudget.SetResolutionPressure(true, false);
            Time.frameCount = 400;
            Time.unscaledTime = 400f / 30f;
            AarisMobileStreamingFrameGate.Available = true;
            AarisMobileStreamingFrameGate.Claimed = false;
            f.ObserveWorldFrame(1f / 30f);
            AarisMobileStreamingFrameGate.ContinuationAvailable = false;
            f.LateUpdate();
            Require(f.terrains[0].treeDistance == 240f && f.terrains[0].detailObjectDistance == 40f &&
                f.vegetationRecoveryPending,
                "A later essential reservation failed to revoke vegetation growth");
            for (int i = 0; i < 90; i++) f.worldPressure.Observe(.1f);
            f.ObserveWorldFrame(1f / 30f);
            Require(f.androidPipeline.renderScale == .65f && f.androidPipeline.shadowDistance == 0f,
                "Revoked continuation blocked immediate pressure relief");
            f.worldPressure = default;
            AarisMobileStreamingFrameGate.ContinuationAvailable = true;
            f.Tick(401);
            Require(f.androidPipeline.renderScale == 1f && f.terrains[0].treeDistance == 360f,
                "Revoked continuation lost the next-frame recovery");

            // Closing a scope must shrink its wide view immediately even if
            // recovery of unrelated distant passes is still waiting.
            f = new WorldFrameFixture();
            f.BusyView();
            f.scopedVegetationTier = 2;
            f.terrains[0].treeDistance = f.appliedTreeDistances[0] = 510f;
            f.terrains[0].detailObjectDistance = f.appliedDetailDistances[0] = 68f;
            f.Tick(100, false);
            Require(f.terrains[0].treeDistance == 360f && f.terrains[0].detailObjectDistance == 48f &&
                f.terrains[0].treeBillboardDistance == 55f,
                "A delayed quality recovery kept the closed-scope radius");
            f.Tick(101);
            Require(f.terrains[0].treeBillboardDistance == 85f,
                "Scope contraction erased the pending quality recovery");

            // A newer pressure state can shrink one range while another
            // recovery is denied. Returning to the old flags must not lose
            // that partially applied range or leave it shortened forever.
            f = new WorldFrameFixture();
            f.appliedHighView = true;
            f.worldBudget.SetPressure(true);
            f.terrains[0].treeDistance = f.appliedTreeDistances[0] = 280f;
            // Seed the legacy short radius explicitly. The current high
            // profile no longer creates a mixed expansion on its own.
            f.terrains[0].detailObjectDistance = f.appliedDetailDistances[0] = 12f;
            f.terrains[0].treeBillboardDistance = f.appliedBillboardDistances[0] = 55f;
            for (int i = 0; i < 90; i++) f.worldPressure.Observe(.05f);
            f.Tick(100, false);
            Require(f.terrains[0].treeDistance == 240f && f.terrains[0].detailObjectDistance == 12f &&
                f.vegetationRecoveryPending,
                "Mixed relief/recovery did not retain the withheld expansion");
            f.worldPressure = default;
            f.startupDrop = new AarisOfflineDrop { HighAltitudeView = true };
            f.monitorFromFlight = true;
            f.Tick(101, false);
            f.Tick(102);
            Require(f.terrains[0].treeDistance == 280f && f.terrains[0].detailObjectDistance == 40f &&
                !f.vegetationRecoveryPending,
                "A reverting pressure flag erased a pending vegetation recovery");

            f = new WorldFrameFixture();
            f.BusyView();
            f.worldBudget.SetResolutionPressure(true, false);
            f.androidPipeline.renderScale = .72f;
            f.androidPipeline.shadowDistance = 16f;
            f.terrains[0].basemapDistance = 99f;
            f.Tick(40);
            Require(f.androidPipeline.renderScale == .72f && f.androidPipeline.shadowDistance == 16f &&
                f.terrains[0].basemapDistance == 99f, "Recovery overwrote a newer controller");
            before = AarisMobileStreamingFrameGate.Requests;
            for (int frame = 41; frame <= 80; frame++) f.Tick(frame);
            Require(AarisMobileStreamingFrameGate.Requests == before,
                "External scale ownership caused endless recovery claims");
        }
    }

    private sealed class TimingFixture
    {
        private struct FrameTiming
        { internal double cpuMainThreadFrameTime, cpuRenderThreadFrameTime, gpuFrameTime; internal ulong frameStartTimestamp; }
        private static class FrameTimingManager
        {
            internal static FrameTiming next;
            internal static bool IsFeatureEnabled() => true;
            internal static void CaptureFrameTimings() { }
            internal static uint GetLatestTimings(uint count, FrameTiming[] buffer) { buffer[0] = next; return 1; }
        }
        private readonly FrameTiming[] mobileFrameTimings = new FrameTiming[1];
        private ProfilerRecorder cpuOnlyFrameRecorder;
        private bool cpuOnlyTiming;
        private int timingFrameCounter, timingSamples, gpuLimitedSamples, cpuLimitedSamples, cpuOnlyTimingSamples;
        private float latestCpuOnlyFrameMs;
        private double gpuFrameTimeTotalMs, cpuMainTimeTotalMs, cpuRenderTimeTotalMs;
        private static double ConsumeCpuOnlyFrameTiming(ref ProfilerRecorder recorder) => -1d;
        /* FRAME_TIMING */
        private void Capture(double cpu, double gpu, double render = 0d)
        {
            FrameTimingManager.next = new FrameTiming {
                cpuMainThreadFrameTime = cpu, cpuRenderThreadFrameTime = render, gpuFrameTime = gpu };
            for (int i = 0; i < 15; i++) SampleMobileFrameTiming();
        }
        internal static void Test()
        {
            var f = new TimingFixture();
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -2d, 0d, 180d, 999d })
            {
                f.Capture(10d, bad);
                Require(f.timingSamples == 0 && f.gpuFrameTimeTotalMs == 0d,
                    "Unavailable GPU timer contaminated adaptive resolution");
                f.Capture(bad, 10d, bad);
                Require(f.timingSamples == 0 && f.cpuMainTimeTotalMs == 0d && f.cpuRenderTimeTotalMs == 0d,
                    "Unavailable CPU timer became a reliable bottleneck sample");
            }
            f.Capture(12d, 30d);
            Require(f.timingSamples == 1 && f.gpuLimitedSamples == 1 && f.cpuLimitedSamples == 0,
                "Single-threaded Android timing was rejected");
            f.Capture(double.NaN, 10d, 40d);
            Require(f.timingSamples == 2 && f.cpuLimitedSamples == 1 &&
                f.cpuMainTimeTotalMs == 12d && f.cpuRenderTimeTotalMs == 40d,
                "One invalid CPU timer hid the other valid engine timer");
            f.Capture(20d, 12d, double.PositiveInfinity);
            Require(f.timingSamples == 3 && f.cpuLimitedSamples == 2 &&
                f.cpuMainTimeTotalMs == 32d && f.cpuRenderTimeTotalMs == 40d &&
                f.gpuFrameTimeTotalMs == 52d, "Invalid secondary timer poisoned accumulated means");
            // A surviving timer can prove CPU saturation, but a fast one
            // cannot rule out a stall on the thread with a corrupt counter.
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity,
                -2d, 180d, 220d })
            {
                var uncertain = new TimingFixture();
                uncertain.Capture(bad, 12d, 10d);
                uncertain.Capture(10d, 12d, bad);
                Require(uncertain.timingSamples == 2 && uncertain.gpuLimitedSamples == 0 &&
                    uncertain.cpuLimitedSamples == 0 && uncertain.gpuFrameTimeTotalMs == 24d,
                    "A corrupt CPU counter voted for reducing resolution");
            }
        }
    }

    private sealed class ResolutionFixture
    {
        private static class Application { internal static int targetFrameRate = 30; }
        private static class AarisAndroidThermalGovernor
        {
            internal static bool ModerateThermalPressure, SuspendSpeculativePrefetch;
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
        private bool adaptiveRecoveryPending, highView, lowMemoryPending, criticalAssetCleanupPending;
        private Pressure worldPressure;
        private float flightResolutionUntil;
        private int worldBudgetWorkFrame = -1;
        private float lastAppliedRenderScale = 1f, originalRenderScale = 1f, minimumAndroidRenderScale = .84f;
        private int lastTargetFps = 30, slowIntervals, steadyIntervals, frameIndex, frameCount;
        private float lastEffectiveTargetFps = 30f;
        private float EffectiveAndroidTargetFps(int requested) => requested;
        /* QUALITY_ADMISSION */
        /* TUNING */

        private ResolutionFixture()
        {
            temporaryWorldBudget = new AarisMobileWorldBudget(androidPipeline, null);
            AarisMobileStreamingFrameGate.Available = true;
            AarisMobileStreamingFrameGate.Claimed = false;
            AarisMobileStreamingFrameGate.Requests = 0;
            AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress = false;
            AarisMobileStreamingFrameGate.ContinuationAvailable = true;
            AarisMobileStreamingFrameGate.PacedSeconds = 1f / 30f;
            Application.targetFrameRate = 30;
            AarisAndroidThermalGovernor.ModerateThermalPressure = false;
            AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = false;
            Time.timeScale = 1f;
        }
        private void Expect(float scale, string reason) =>
            Require(Mathf.Approximately(androidPipeline.renderScale, scale), reason);
        private void RecoverTick(bool available = true)
        {
            Time.frameCount++;
            Time.unscaledTime = Time.frameCount / 30f;
            AarisMobileStreamingFrameGate.Available = available;
            AarisMobileStreamingFrameGate.Claimed = false;
            TryRecoverAndroidResolution();
        }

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
            f.Expect(.95f, "Adaptive recovery resized inside the diagnostic frame");
            for (int i = 0; i < 90; i++) f.RecoverTick(false);
            Require(f.adaptiveRecoveryPending && f.steadyIntervals == 4,
                "Denied recovery lost its healthy decision or restarted its window");
            f.Expect(.95f, "A denied adaptive recovery enlarged the render target");
            f.RecoverTick();
            f.temporaryWorldBudget.Restore();
            f.Expect(.975f, "Releasing detail relief reverted adaptive recovery");
            int requests = AarisMobileStreamingFrameGate.Requests;
            for (int i = 0; i < 30; i++) f.RecoverTick();
            Require(AarisMobileStreamingFrameGate.Requests == requests,
                "Applied recovery continued claiming future frames");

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

            foreach (string cancel in new[] { "thermal", "pressure", "flight", "memory-warning", "cleanup", "native-cleanup", "external", "pause", "target", "refresh" })
            {
                f = new ResolutionFixture();
                f.TuneAndroidResolution(slow);
                f.TuneAndroidResolution(slow);
                for (int i = 0; i < 4; i++) f.TuneAndroidResolution(healthy);
                f.RecoverTick(false);
                if (cancel == "thermal") AarisAndroidThermalGovernor.ModerateThermalPressure = true;
                if (cancel == "pressure") for (int i = 0; i < 90; i++) f.worldPressure.Observe(.05f);
                if (cancel == "flight") f.flightResolutionUntil = Time.unscaledTime + 5f;
                if (cancel == "memory-warning") f.lowMemoryPending = true;
                if (cancel == "cleanup") f.criticalAssetCleanupPending = true;
                if (cancel == "native-cleanup") AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress = true;
                if (cancel == "external") f.androidPipeline.renderScale = .89f;
                if (cancel == "pause") Time.timeScale = 0f;
                if (cancel == "target") Application.targetFrameRate = 60;
                if (cancel == "refresh") AarisMobileStreamingFrameGate.PacedSeconds = 1f / 25f;
                f.RecoverTick();
                f.Expect(cancel == "external" ? .89f : .95f, "Stale adaptive recovery survived " + cancel);
                Require(!f.adaptiveRecoveryPending && f.steadyIntervals == 0,
                    "Invalidated recovery kept its old healthy window: " + cancel);
            }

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

    private static void TestFastDisplayMisses()
    {
        // The requested 60 FPS uses two or three refreshes per frame here.
        // Losing one tick is at most 1.5 frames and can still beat 30 FPS.
        int cases = 0;
        foreach (int panel in new[] { 90, 120, 144, 165 })
        {
            float tick = 1f / panel;
            float target = tick * ((panel + 59) / 60);
            foreach (int period in new[] { 2, 4, 6 })
            for (int offset = 0; offset < period; offset++)
            {
                var p = new Pressure();
                int entries = 0;
                float time = 0;
                for (int frame = offset; time < 24f; ++frame)
                {
                    float dt = target + (frame % period == 0 ? tick : 0f);
                    bool before = p.Heavy;
                    p.Observe(dt, target, false, tick);
                    if (p.Heavy && !before) entries++;
                    time += dt;
                    Require(!p.Sustained && !p.LimitDistantWork && !p.Severe && !p.Critical,
                        "Fast jitter entered the sustained low-FPS profile");
                    if (time < 3f) Require(!p.Heavy, "Fast jitter skipped dwell time");
                    if (time > 3.25f)
                        Require(p.Heavy && p.PaceRecovery, "Unprotected high-refresh jitter " +
                            panel + " Hz every " + period + " frames, offset " + offset);
                }
                Require(entries == 1, "Fast relief cycled");
                for (int i = 0; i < 12 * 60; ++i) p.Observe(target, target, false, tick);
                Require(!p.Heavy && !p.PaceRecovery && !p.SpaceBackgroundWork, "Fast relief stuck");
                cases++;
            }
            // A stable lower divisor, sub-tick drift, sparse misses and a short
            // cluster must not trigger the three-window quality adjustment.
            foreach (int mode in new[] { 0, 1, 2, 3 })
            {
                var p = new Pressure();
                for (int i = 0; i < 1200; ++i)
                {
                    float extra = mode == 0 ? tick : mode == 1 ? (i % 2) * .45f * tick :
                        mode == 2 ? (i % 30 == 0 ? tick : 0f) : (i < 50 && i % 2 == 0 ? tick : 0f);
                    p.Observe(target + extra, target, false, tick);
                    Require(!p.Heavy && !p.PaceRecovery, "Spurious fast relief at " + panel + " mode=" + mode);
                }
            }
        }
        Console.WriteLine("FAST_DISPLAY_JITTER_PASS cases=" + cases);
    }

    private static void TestUnevenFastCadence()
    {
        // A fast frame, two or three late frames, then another fast one.
        // Unlike stable 30 FPS, this changes the time between steps constantly.
        int cases = 0;
        foreach (int panel in new[] { 60, 90, 120, 144, 165 })
        foreach (int period in new[] { 3, 4 })
        for (int offset = 0; offset < period; ++offset)
        {
            float tick = 1f / panel;
            float target = tick * ((panel + 59) / 60);
            var p = new Pressure();
            int entries = 0;
            int presentedTicks = 0;
            for (int i = offset; presentedTicks < 15 * panel; ++i)
            {
                bool active = p.Heavy;
                int ticks = (panel + 59) / 60 + (i % period == 0 ? 0 : 1);
                float dt = ticks * tick;
                p.Observe(dt, target, false, tick);
                presentedTicks += ticks;
                if (p.Heavy && !active) entries++;
                if (presentedTicks < 3 * panel) Require(!p.Heavy, "Fast mix skipped its dwell");
                if (presentedTicks > 3.25f * panel) Require(p.Heavy && p.PaceRecovery,
                    "Fast minority escaped pacing at " + panel + " Hz, period=" + period);
                Require(!p.Severe && !p.Sustained && !p.LimitDistantWork && !p.CompactTarget,
                    "Display jitter selected the low throughput tier");
            }
            Require(entries == 1, "Relief oscillated in the same run");
            for (int i = 0; i < 800; ++i) p.Observe(target + tick, target, false, tick);
            Require(!p.Heavy && !p.PaceRecovery, "Steady lower divisor failed to recover");
            // One fast frame per 120 frames is not persistent alternation.
            for (int i = 0; i < 1200; ++i)
            {
                p.Observe(target + (i % 120 == 0 ? 0f : tick), target, false, tick);
                Require(!p.Heavy, "An occasional fast frame changed detail");
            }
            cases++;
        }
        Console.WriteLine("FAST_MINORITY_JITTER_PASS cases=" + cases);
    }

    private static void TestAlternatingRefreshMisses()
    {
        // Every busy frame loses one display tick. Vary the length of
        // each phase and its alignment with the sampling window.
        foreach (int panel in new[] { 60, 90, 120 })
        foreach (int phaseMs in new[] { 1000, 2000 })
        for (int offset = 0; offset < 1000; offset += 50)
        {
            var p = new Pressure();
            int entries = 0;
            double seconds = 0;
            while (seconds < 30)
            {
                bool late = ((int)(1000 * seconds + offset) / phaseMs) % 2 == 0;
                float dt = (panel / 30 + (late ? 1 : 0)) / (float)panel;
                bool wasHeavy = p.Heavy;
                p.Observe(dt, 1f / 30f, false, 1f / panel);
                if (p.Heavy && !wasHeavy) entries++;
                Require(!p.Severe && !p.Critical, "A single lost tick resized the target");
                if (seconds >= 10 && !p.Heavy)
                    throw new Exception("No relief at panel=" + panel + " phaseMs=" + phaseMs + " offset=" + offset);
                seconds += dt;
            }
            Require(entries == 1, "Detail oscillated during the same slowdown");
            for (int i = 0; i < 360; i++) p.Observe(1f / 30f, 1f / 30f, false, 1f / panel);
            Require(!p.Heavy && !p.PaceRecovery, "Relief survived stable recovery");
        }

        // Two affected seconds in any five, or a few late frames during
        // alternating seconds, may pace imports but must keep normal detail.
        foreach (bool dense in new[] { false, true })
        {
            var p = new Pressure();
            for (int window = 0; window < 60; window++)
            {
                bool affected = window % (dense ? 3 : 2) == 0;
                int late = !affected ? 0 : dense ? 20 : 4;
                for (int i = 0; i < late; i++) p.Observe(.05f);
                for (int i = 0; i < 30 - late * 3 / 2; i++) p.Observe(1f / 30f);
                Require(!p.Heavy, "Infrequent slow windows reduced quality");
            }
        }
        // Changes of panel rate may preserve the game cap. Two votes
        // before a boundary must not combine with the first one after it.
        foreach (bool pause in new[] { false, true })
        {
            var p = new Pressure();
            for (int window = 0; window < 5; window++)
            {
                if (pause && window == 4) p.ResetWindow();
                bool late = window % 2 == 0;
                bool switched = !pause && window == 4;
                int fps = !late ? 30 : switched ? 24 : 20;
                for (int i = 0; i < fps; i++)
                    p.Observe(1f / fps, 1f / 30f, false, switched ? 1f / 120f : 1f / 60f);
                Require(!p.Heavy, "Combined busy windows across a timing reset");
            }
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

    private static void TestUnevenThroughput()
    {
        float[][] patterns = {
            new[] { 1f / 30f, 1f / 30f, .135f },
            new[] { 1f / 30f, .058f, .058f, .121f },
            new[] { .050f, .100f, .100f, 1f / 30f, 1f / 30f, .100f }
        };
        foreach (float[] pattern in patterns)
        foreach (int hz in new[] { 25, 30, 45, 60 })
        for (int start = 0; start < pattern.Length; start++)
        {
            var p = new Pressure();
            float elapsed = 0f;
            for (int i = start; elapsed < 12f; i++)
            {
                float dt = pattern[i % pattern.Length];
                elapsed += dt;
                p.Observe(dt, 1f / hz);
                if (elapsed < 3.99f && p.Severe || elapsed < 7.99f && p.Critical)
                    throw new Exception("Uneven frames skipped dwell time");
            }
            Require(p.Critical && p.Severe && p.Heavy,
                "Missed burst pattern length=" + pattern.Length + " start=" + start + " hz=" + hz);
        }

        // A one-second reprieve in each group of four must neither
        // permanently block escalation nor let two bad windows suffice.
        foreach (int slow in new[] { 2, 3 })
        {
            var p = new Pressure();
            for (int window = 0; window < 16; window++)
            {
                bool bad = window < 4 || window % 4 >= 4 - slow;
                int rate = bad ? 10 : 30;
                for (int i = 0; i < rate; i++) p.Observe(1f / rate);
                Require(p.Critical == (slow == 3 && window >= 7),
                    "Post-resize rolling history: " + slow + " in four at " + window);
            }
        }
        // Sustained severe pressure in alternating seconds needs low-cost
        // relief, while keeping the resize and permanent profile thresholds.
        foreach (int low in new[] { 10, 11, 12, 13, 14, 15 })
        {
            var alternating = new Pressure();
            int activeSeconds = 0;
            for (int second = 0; second < 60; second++)
            {
                int rate = second % 2 == 0 ? low : 30;
                for (int i = 0; i < rate; i++) alternating.Observe(1f / rate);
                if (alternating.Heavy) activeSeconds++;
                Require(!alternating.Severe && !alternating.Sustained, "Alternating frames resized or changed profile");
            }
            Require(activeSeconds >= 54, "Alternating " + low + "/30 FPS never relieved");
            for (int i = 0; i < 360; i++) alternating.Observe(1f / 30f);
            Require(!alternating.Heavy, "Alternating relief did not recover");
        }
        var sparse = new Pressure();
        for (int second = 0; second < 60; second++)
        {
            int rate = second % 3 == 0 ? 10 : 30;
            for (int i = 0; i < rate; i++) sparse.Observe(1f / rate);
            Require(!sparse.Heavy, "Two slow windows in five triggered relief");
        }

        var moderate = new Pressure();
        for (int i = 0; i < 1200; i++)
            moderate.Observe(i % 3 == 0 ? .100f : 1f / 30f);
        Require(moderate.Heavy && !moderate.Severe, "Faster bursts crossed throughput guard");
    }

    private static void TestClusteredPresents()
    {
        // The average is 15 FPS even when most frames are smooth. Rotate
        // the start so a long present can fall on either side of a window.
        foreach (int hz in new[] { 25, 30, 45, 60, 90, 120 })
        foreach (int period in new[] { 4, 5, 6 })
        foreach (float fast in new[] { 1f / 30f, .050f })
        for (int offset = 0; offset < period; offset++)
        {
            var p = new Pressure();
            float step = 1f / hz;
            float stall = period / 15f - (period - 1) * fast;
            float t = 0f;
            for (int i = offset; t < 13f; i++)
            {
                float dt = i % period == 0 ? stall : fast;
                t += dt;
                p.Observe(dt, step);
                if ((t < 3.99f && p.Severe) || (t < 7.99f && p.Critical))
                    throw new Exception("Clustered presents skipped dwell time");
            }
            string profile = hz + " Hz, period " + period + ", phase " + offset + ", fast " + fast;
            Require(p.Heavy && p.Severe && p.Critical && p.PaceRecovery,
                "Missed 15 FPS with repeated long presents at " + profile);
            for (int i = 0; i < hz * 13; i++) p.Observe(step, step);
            Require(!p.Heavy && !p.Severe && !p.Critical && !p.PaceRecovery,
                "Clustered pressure did not clear at " + profile);
        }

        // At 12 to 14 FPS the stall can move between frames. Different
        // phases and successive windows should still produce relief.
        foreach (int fps in new[] { 12, 13, 14 })
        foreach (int hz in new[] { 25, 30, 60 })
        {
            var p = new Pressure();
            for (int i = 0; i < fps * 15; i++)
                p.Observe(i % 4 == 3 ? 4f / fps - .100f : 1f / 30f, 1f / hz);
            Require(p.Critical, "Missed clustered overload below 15 FPS at " + fps + "/" + hz);
        }

        // Repeated short stalls with healthy throughput and pauses of
        // 250 ms or more cannot by themselves justify a smaller target.
        foreach (float stall in new[] { .125f, .250f, .8f })
        {
            var p = new Pressure();
            for (int i = 0; i < 900; i++)
            {
                p.Observe(i % 5 == 0 ? stall : 1f / 30f);
                if (p.Severe) throw new Exception("Spurious resize for " + stall);
            }
        }
        foreach (bool paused in new[] { false, true })
        {
            var p = new Pressure();
            for (int i = 0; i < 45; i++) p.Observe(i % 5 == 4 ? .2f : 1f / 30f);
            if (paused) p.ResetWindow();
            for (int i = 0; i < 45; i++) p.Observe(i % 5 == 4 ? .2f : 1f / 30f,
                paused ? 1f / 30f : 1f / 60f);
            Require(!p.Severe, "Stalls combined across pause or display change");
        }
    }

    private static void TestLongActiveFrames()
    {
        // Active match, no pause callbacks. The old six-frame minimum took
        // 12 s at 2 FPS and the old 1 s cutoff discarded every 1 FPS frame.
        foreach (float dt in new[] { .25f, .5f, .75f, 1f, 1.1f })
        {
            var p = new Pressure();
            float elapsed = 0f;
            for (int i = 0; elapsed < 11f; i++)
            {
                p.Observe(dt);
                elapsed += dt;
                if (i == 0) Require(!p.Heavy && !p.Severe, "Single loading stall changed detail");
                if (elapsed < 3.99f) Require(!p.Severe, "Skipped sustained overload dwell");
                if (elapsed < 7.99f) Require(!p.Critical, "Skipped critical dwell");
                if (elapsed >= 6f) Require(p.Heavy && p.Severe && p.PaceRecovery,
                    "Long active frames blocked relief " + dt);
            }
            Require(p.Critical, "Critical relief did not arrive at " + dt);
            for (int i = 0; i < 420; i++) p.Observe(1f / 30f);
            Require(!p.Critical && !p.Severe && !p.Heavy && !p.PaceRecovery, "Stuck after a stall run");
        }
        var mixed = new Pressure();
        for (int i = 1; i <= 60; i++) mixed.Observe(i % 6 == 0 ? 1f : 1f / 12f);
        Require(mixed.Critical, "One-second stalls erased repeated 12 FPS observations");
        var isolated = new Pressure();
        for (int i = 0; i < 20; i++)
        {
            isolated.Observe(1.1f);
            isolated.ResetWindow();
            isolated.Observe(.5f);
            isolated.Observe(2f);
        }
        Require(!isolated.Heavy, "Focus, pause or suspend joined unrelated stalls");
    }

    private static void TestWorldPressure()
    {
        TestLongActiveFrames();
        TestClusteredPresents();
        TestUnevenThroughput();
        foreach (int hz in new[] { 25, 30, 45, 60 })
        {
            float step = 1f / hz;
            var jitter = new Pressure();
            for (int i = 0; i < 180; i++)
                jitter.Observe(i % 4 == 3 ? .096f : .060f, step);
            Require(jitter.Heavy && jitter.Severe && jitter.Critical, "Missed 14.5 FPS at " + hz);
            jitter.ResetWindow();
            for (int i = 0; i < hz * 12; i++) jitter.Observe(step, step, hot: true);
            Require(jitter.Critical, "Thermal warning permitted premature recovery");
            for (int i = 0; i < hz * 12; i++) jitter.Observe(step, step);
            Require(!jitter.Heavy && !jitter.Severe && !jitter.Critical, "Recovery at " + hz);

            jitter = new Pressure();
            for (int i = 0; i < 900; i++) jitter.Observe(i % 7 == 0 ? .80f : .050f, step);
            Require(!jitter.Severe && !jitter.Critical, "Outliers alone drove a resize at " + hz);
        }
        var mixed = new Pressure();
        for (int second = 0; second < 4; second++)
        {
            if (second == 2)
                for (int i = 0; i < 20; i++) mixed.Observe(.05f);
            else
                for (int i = 0; i < 10; i++) mixed.Observe(.1f);
            Require(mixed.Severe == (second == 3), "Mixed window count at " + second);
        }
        var cycling = new Pressure();
        int changes = 0;
        for (float elapsed = 0f; elapsed < 180f;)
        {
            bool before = cycling.Critical;
            float dt = before ? 1f / 30f : 1f / 15f;
            cycling.Observe(dt);
            elapsed += dt;
            if (cycling.Critical != before) changes++;
        }
        Require(changes > 1 && changes <= 10, "Critical resize oscillation " + changes);
        for (int i = 0; i < 3300; i++) cycling.Observe(1f / 30f);
        Require(!cycling.Critical && !cycling.Severe && !cycling.Heavy, "Critical cooldown stuck");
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
        Require(first.slowUnmarked == 30 && first.slowestFrameInInterval == 1, "first worst interval");
        Require(history.Finish(10).frames == 0, "no duplicate samples");
        AarisMobileStreamingFrameGate.PreviousActivity = 2;
        history.Add(.049f);
        history.Add(.05f);
        AarisMobileStreamingFrameGate.PreviousWork = 32;
        history.Add(.125f);
        AarisMobileStreamingFrameGate.PreviousActivity = 0;
        history.Add(.060f);
        AarisMobileStreamingFrameGate.PreviousWork = 0;
        history.Add(.099f);
        var marked = history.Finish(10);
        Require(marked.slowActivityOnly == 1 && marked.slowStreamingOnly == 1 &&
            marked.slowBoth == 1 && marked.slowUnmarked == 1 && marked.over50Ms == 3 &&
            marked.over100Ms == 1, "miss categories, equality and strict legacy counters");
        Require(marked.slowestActivityMask == 2 && marked.slowestStreamingMask == 32 &&
            marked.slowestFrameInInterval == 3, "worst interval activity and work");
        Require(marked.shot.frames == 3 && marked.shot.atLeast50Ms == 2 && marked.shot.slowWithStreaming == 1 &&
            marked.shot.atLeast100Ms == 1 && marked.shot.maxMs == 125f, "shot observations include ordinary frames");
        history.Add(.03f);
        history.PresentedPhase = AarisOfflineDrop.DropPhase.InPlane;
        AarisMobileStreamingFrameGate.PreviousActivity = 1;
        history.Add(.05f);
        history.PresentedPhase = AarisOfflineDrop.DropPhase.Freefall;
        AarisMobileStreamingFrameGate.PreviousWork = 16;
        history.Add(.1f);
        history.PresentedPhase = AarisOfflineDrop.DropPhase.Opening;
        AarisMobileStreamingFrameGate.PreviousActivity = 1024;
        history.Add(1.25f);
        history.PresentedPhase = AarisOfflineDrop.DropPhase.Gliding;
        history.Add(.015f);
        history.PresentedPhase = AarisOfflineDrop.DropPhase.Landing;
        AarisMobileStreamingFrameGate.PreviousWork = 0;
        history.Add(.03f);
        history.PresentedPhase = AarisOfflineDrop.DropPhase.Landed;
        AarisMobileStreamingFrameGate.PreviousActivity = 513;
        history.Add(.25f);
        var views = history.Finish(10);
        Require(views.loadingOrUnknown.frames == 1 && views.plane.frames == 1 && views.freefall.frames == 1 &&
            views.canopy.frames == 3 && views.ground.frames == 1 && views.frames == 7, "one phase per presented frame");
        Require(views.plane.atLeast50Ms == 1 && views.freefall.atLeast100Ms == 1 &&
            views.canopy.maxMs == 1250f && views.canopy.atLeast100Ms == 1 && views.ground.maxMs == 250f,
            "phase thresholds and exact long frame");
        Require(views.turn.frames == 3 && views.turn.slowWithStreaming == 1 &&
            views.loot.frames == 1 && views.loot.maxMs == 250f && views.botWake.frames == 3 &&
            views.botWake.slowWithStreaming == 1 && views.shot.frames == 0,
            "swipes, loot and wake-ups overlap without duplicating phase totals");
        AarisMobileStreamingFrameGate.PreviousActivity = 0;
        for (int i = 0; i < 99; i++) history.Add(.01f);
        history.Add(2.75f);
        var second = history.Finish(10);
        Require(second.frames == 100 && second.collections == 0 && second.p99Ms == 10.25f, "rank boundary");
        Require(second.atLeastOneSecond == 1 && second.maxMs == 2750f, "exact long stall");
        Require(second.slowUnmarked == 1 && second.slowBoth == 0 &&
            second.slowestActivityMask == 0 && second.slowestStreamingMask == 0,
            "previous activity leaked across reports");
        history.Add(3f);
        history.PresentedPhase = AarisOfflineDrop.DropPhase.Landed;
        history.Reset(20);
        history.Add(float.NaN); history.Add(float.PositiveInfinity); history.Add(-.1f); history.Add(0f);
        history.Add(1f);
        var afterPause = history.Finish(21);
        Require(afterPause.loadingOrUnknown.frames == 1 && afterPause.ground.frames == 0 &&
            afterPause.turn.frames == 0, "resume clears pending view and activity counters");
        Require(afterPause.frames == 1 && afterPause.p50Ms == 1000f &&
            afterPause.maxMs == 1000f && afterPause.collections == 1, "resume boundary");
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = 0;
        for (int i = 0; i < 120; i++)
        {
            for (int frame = 0; frame < 900; frame++)
            {
                history.PresentedPhase = (AarisOfflineDrop.DropPhase)(frame % 6);
                AarisMobileStreamingFrameGate.PreviousActivity = frame % 2 == 0 ? 1539 : 0;
                history.Add(frame % 60 == 0 ? .05f : 1f / 60);
            }
            count += history.Finish(21).frames;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(count == 108000 && allocated == 0, "30 minute loop allocations: " + allocated);
    }

    private static void TestSparseGroundStalls()
    {
        // A monitor can change modes while the same 30 FPS cap remains
        // active. Only the new rate's misses may delay background work.
        var changing = new Pressure();
        for (int i = 0; i < 300; i++)
            changing.Observe(1f / 30f + (i % 30 == 0 ? 1f / 90f : 0f), 1f / 30f, false, 1f / 90f);
        Require(changing.SpaceBackgroundWork, "No pacing before display switch");
        for (int i = 0; i < 170; i++)
        {
            changing.Observe(1f / 30f + (i % 30 == 0 ? 1f / 120f : 0f), 1f / 30f, false, 1f / 120f);
            Require(!changing.SpaceBackgroundWork, "Old mode's votes survived display switch");
        }
        for (int i = 0; i < 130; i++)
            changing.Observe(1f / 30f + (i % 30 == 0 ? 1f / 120f : 0f), 1f / 30f, false, 1f / 120f);
        Require(changing.SpaceBackgroundWork && !changing.Heavy, "No clean 120 Hz recovery");
        var p = new Pressure();
        // A minute of smooth play, then one missed refresh every two
        // seconds for two minutes. All other frames stay at 30 fps.
        for (int i = 0; i < 1800; i++) p.Observe(1f / 30f);
        Require(!p.SpaceBackgroundWork, "Clean start delayed work");
        int spaced = 0;
        for (int i = 0; i < 3600; i++)
        {
            p.Observe(i % 60 == 0 ? .05f : 1f / 30);
            if (p.SpaceBackgroundWork) spaced++;
            Require(!p.Heavy && !p.Severe, "Sparse refresh misses changed world quality");
        }
        Require(spaced > 3000, "Repeated 50 ms intervals went undetected");
        p.Observe(2f);
        Require(!p.SpaceBackgroundWork, "Stale stall history on resume");
        for (int i = 0; i < 600; i++)
        {
            p.Observe(i == 50 || i == 80 ? .08f : 1f / 30);
            Require(!p.SpaceBackgroundWork, "Short burst held optional work");
        }
        for (int i = 0; i < 600; i++) p.Observe(i % 50 == 0 ? .05f : 1f / 30);
        Require(p.SpaceBackgroundWork, "Did not reactivate after pause");
        for (int i = 0; i < 250; i++) p.Observe(1f / 30f);
        Require(!p.SpaceBackgroundWork, "Recovery never released pacing");
        foreach (int hz in new[] { 45, 60 })
        {
            var fast = new Pressure();
            int protectedFrames = 0;
            for (int i = 0; i < 180 * hz; i++)
            {
                bool late = i >= 60 * hz && i % hz == 0;
                fast.Observe((late ? 2f : 1f) / hz, 1f / hz);
                if (fast.SpaceBackgroundWork) protectedFrames++;
                Require(!fast.Heavy && !fast.Severe, "One missed refresh cut world detail");
            }
            Require(protectedFrames > 108 * hz, "Warm fast display missed sparse stalls");
            for (int i = 0; i < hz * 10; i++) fast.Observe(1f / 30f, 1f / 60f);
            Require(!fast.SpaceBackgroundWork, "A stable slower divisor looked intermittent");
        }
    }

    private static void TestGroundCadence()
    {
        var changing = new AarisMobileWorldBudget.FramePacing();
        for (int i = 0; i < 400; i++) changing.Observe(1f / 30, 1f / 30, true, false, true, true, 1000f / 30);
        Require(!changing.Fast, "A slow display cannot support a useful trial");
        for (int i = 0; i < 350; i++) changing.Observe(1f / 30, 1f / 30, true, false, true, true, 1000f / 45);
        for (int i = 0; i < 30; i++) changing.Observe(1f / 30, 1f / 30, true, false);
        Require(!changing.Fast, "Combined stable windows across a display switch");
        for (int i = 0; i < 350; i++) changing.Observe(1f / 30, 1f / 30, true, false);
        Require(changing.Fast, "Failed to reevaluate the mode after a switch");
        changing.Observe(11f, 1f / 60, true, false);
        Require(changing.Fast, "Background gap consumed the fast trial");
        changing.Observe(11f, 1f / 60, true, true);
        Require(!changing.Fast, "Background gap bypassed thermal relief");
        var governor = new AarisMobileWorldBudget.FramePacing();
        for (int i = 0; i < 600; i++) governor.Observe(1f / 30, 1f / 30, false, false);
        Require(!governor.Fast, "Flight was used as evidence for faster ground play");
        for (int i = 0; i < 420; i++) governor.Observe(1f / 30, 1f / 30, true, true);
        Require(!governor.Fast, "Hot device promoted");
        for (int i = 0; i < 400; i++) governor.Observe(1f / 30, 1f / 30, true, false);
        Require(governor.Fast, "Stable ground cadence never recovered");
        var hot = governor;
        hot.Observe(1f / 60, 1f / 60, true, true);
        Require(!hot.Fast, "Thermal pressure failed to back off");
        for (int i = 0; i < 500; i++) governor.Observe(i == 90 ? .09f : 1f / 45, 1f / 45, true, false);
        Require(governor.Fast, "A transient miss or 90 Hz divisor ended a healthy run");
        var sustained = governor;
        for (int i = 0; i < 5400; i++) sustained.Observe(1f / 60, 1f / 60, true, false);
        sustained.Observe(1f / 60, 1f / 60, true, true);
        Require(!sustained.Fast && !sustained.Finished, "A fast 90s run could not cool down");
        for (int i = 0; i < 2100; i++) sustained.Observe(1f / 30, 1f / 30, true, false, false);
        for (int i = 0; i < 850; i++) sustained.Observe(1f / 30, 1f / 30, true, false);
        Require(!sustained.Fast, "CPU pressure or a short cool interval promoted a retry");
        for (int i = 0; i < 80; i++) sustained.Observe(1f / 30, 1f / 30, true, false, true, false);
        Require(!sustained.Fast, "Promoted during input");
        sustained.Observe(1f / 30, 1f / 30, true, false);
        Require(sustained.Fast, "Cooling failed to recover a proven fast cadence");
        var secondMatchMinute = sustained;
        for (int cycle = 0; cycle < 3; cycle++)
        {
            for (int i = 0; i < 3700; i++) secondMatchMinute.Observe(1f / 60, 1f / 60, true, false);
            for (int i = 0; i < 1800; i++) secondMatchMinute.Observe(1f / 30, 1f / 30, true, true);
            Require(!secondMatchMinute.Fast && !secondMatchMinute.Finished, "Lost a proven cadence to heat");
            for (int i = 0; i < 880; i++) secondMatchMinute.Observe(1f / 30, 1f / 30, true, false);
            Require(!secondMatchMinute.Fast, "Promotion before cool window");
            for (int i = 0; i < 40; i++) secondMatchMinute.Observe(1f / 30, 1f / 30, true, false);
            Require(secondMatchMinute.Fast, "Recovery required a new match");
        }
        for (int i = 0; i < 1200; i++) sustained.Observe(1f / 60, 1f / 60, true, false);
        for (int i = 0; i < 8; i++) sustained.Observe(1f / 30, 1f / 60, true, false);
        for (int i = 0; i < 5400; i++) sustained.Observe(1f / 30, 1f / 30, true, false);
        Require(!sustained.Fast && sustained.Finished, "A recovery failure caused cadence cycling");
        for (int i = 0; i < 10; i++) governor.Observe(1f / 30, 1f / 60, true, false);
        Require(!governor.Fast, "Repeated misses failed to end a trial");
        for (int i = 0; i < 5400; i++) governor.Observe(1f / 30, 1f / 30, true, false);
        Require(!governor.Fast, "A failed trial kept repeating in the same match");
    }

    private sealed class GestureFixture
    {
        enum KeyCode { F8, F9 }
        enum TouchPhase { Began, Moved, Stationary, Ended, Canceled }
        struct Point
        {
            public float x;
            public float sqrMagnitude => x * x;
            public static Point operator -(Point a, Point b) => new Point { x = a.x - b.x };
        }
        struct Touch { public int fingerId; public Point position; public TouchPhase phase; }
        sealed class Canopy { public int MoveFingerId = -1; }
        sealed class Player
        {
            public bool isActiveAndEnabled = true;
            public int MoveFingerId = -1;
            public Point MoveStickInput;
            public Canopy Flight = new Canopy();
        }
        static class AarisBattleHUD
        {
            public static bool HasHeldButton;
            public static Player InputPlayer = new Player();
        }
        static class AarisVehicleHUD
        {
            public static int driver = -1;
            public static bool OwnsDrivePointer(int id) => id == driver;
        }
        static class AarisOfflineTacticalHUD
        {
            public static int wall = -1;
            public static bool TryGetWallDragOrigin(int id, out Point origin)
            {
                origin = default(Point);
                return id == wall;
            }
        }
        static class AarisHudButton
        {
            public static Touch FrameTouch(int i) => Input.samples[i];
        }
        static class Input
        {
            public static int touchCount;
            public static bool GetKeyDown(KeyCode key) => false;
            public static Touch[] samples = new Touch[4];
            public static Touch GetTouch(int i) => samples[i];
        }
        const float GestureHoldSeconds = 1.2f, GestureReleaseSeconds = .6f;
        readonly Touch[] gestureStartTouches = new Touch[4];
        bool overlayVisible, recording, gestureConsumed;
        float gestureReadyAt, gestureStartedAt;
        int gestureFingers;
        void SetOverlay(bool value) => overlayVisible = value;
        void SetLogging(bool value) => recording = value;
        void HandleControls() { /* CONTROLS */ }

        void Frame(int count, float now)
        {
            Input.touchCount = count;
            Time.unscaledTime = now;
            HandleControls();
        }

        public static void Test()
        {
            var g = new GestureFixture();
            for (int i = 0; i < 4; i++)
                Input.samples[i] = new Touch { fingerId = i, phase = TouchPhase.Stationary };
            // The steering thumb can be stationary before the other fingers arrive.
            var player = AarisBattleHUD.InputPlayer;
            for (int count = 3; count <= 4; count++)
            {
                foreach (string control in new[] { "drive", "wall", "walk", "canopy" })
                {
                    var hold = new GestureFixture();
                    AarisVehicleHUD.driver = control == "drive" ? 2 : -1;
                    AarisOfflineTacticalHUD.wall = control == "wall" ? 2 : -1;
                    player.isActiveAndEnabled = control == "wall" || control == "walk";
                    player.MoveFingerId = control == "walk" ? 2 : -1;
                    player.MoveStickInput.x = control == "walk" ? .7f : 0f;
                    player.Flight.MoveFingerId = control == "canopy" ? 2 : -1;
                    hold.Frame(count, 0);
                    hold.Frame(count, 1.3f);
                    Require(!hold.overlayVisible && !hold.recording,
                        "Gameplay hold activated diagnostics: " + control + " fingers=" + count);
                    player.isActiveAndEnabled = true;
                    player.MoveFingerId = player.Flight.MoveFingerId = -1;
                    player.MoveStickInput.x = 0f;
                    AarisVehicleHUD.driver = AarisOfflineTacticalHUD.wall = -1;
                    hold.Frame(count, 2); hold.Frame(count, 3.3f);
                    Require(!hold.overlayVisible && !hold.recording, "Lost control rearmed the same hold");
                    hold.Frame(2, 4); hold.Frame(count, 5); hold.Frame(count, 6.3f);
                    Require(hold.overlayVisible == (count == 3) && hold.recording == (count == 4),
                        "Fresh diagnostic hold was blocked after gameplay");
                }
            }
            var lost = new GestureFixture();
            lost.Frame(4, 0); lost.Frame(3, .5f); lost.Frame(3, 2);
            Require(!lost.overlayVisible, "Lost fourth contact turned CSV hold into an overlay hold");
            var drift = new GestureFixture();
            drift.Frame(3, 0);
            Input.samples[1].position.x = Screen.height * .015f;
            drift.Frame(4, .5f);
            Input.samples[1].position.x = Screen.height * .03f;
            drift.Frame(4, 2);
            Require(!drift.recording, "Adding a fourth finger reset the swipe origin");
            var added = new GestureFixture();
            added.Frame(3, 0);
            Array.Reverse(Input.samples);
            added.Frame(4, .6f); added.Frame(4, 1.3f);
            Require(!added.recording, "Fourth finger inherited elapsed time");
            added.Frame(4, 2);
            Require(added.recording, "A stable fourth finger should start a new timer");
            Array.Reverse(Input.samples);
            AarisBattleHUD.HasHeldButton = true;
            g.Frame(3, 0); g.Frame(3, 1.3f);
            Require(!g.overlayVisible, "Three-finger Fire opened diagnostics");
            g.Frame(4, 2); g.Frame(4, 3.3f);
            Require(!g.recording, "Four-finger Fire started CSV");
            AarisBattleHUD.HasHeldButton = false;
            g.Frame(0, 4); g.Frame(3, 5);
            Input.samples[0].position.x += Screen.height * .03f;
            g.Frame(3, 6.3f);
            Require(!g.overlayVisible, "Aiming drag opened diagnostics");
            g.Frame(0, 7); g.Frame(3, 8);
            Input.samples[1].fingerId = 15;
            g.Frame(3, 9.3f);
            Require(!g.overlayVisible, "Replacement contact inherited a hold");
            g.Frame(0, 10); g.Frame(3, 11);
            Array.Reverse(Input.samples, 0, 3);
            g.Frame(3, 12); Require(!g.overlayVisible, "Early overlay");
            g.Frame(3, 12.3f); g.Frame(3, 14);
            Require(g.overlayVisible, "Stable reordered hold must toggle once");
            g.Frame(0, 15); g.Frame(4, 16); g.Frame(4, 17.3f);
            g.Frame(3, 18); g.Frame(3, 19.4f);
            Require(g.recording && g.overlayVisible, "Releasing CSV also toggled overlay");
        }
    }

    public static void Main()
    {
        GestureFixture.Test();
        TestGroundCadence();
        TestSparseGroundStalls();
        WorldFrameFixture.Test();
        WorldFrameFixture.TestPresentedPhase();
        TimingFixture.Test();
        TestWorldPressure();
        TestFastDisplayMisses();
        TestUnevenFastCadence();
        TestAlternatingRefreshMisses();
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
