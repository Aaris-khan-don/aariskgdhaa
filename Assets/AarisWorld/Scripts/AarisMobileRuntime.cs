using System;
using System.Collections;
using System.IO;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Profiling;
#if UNITY_ANDROID && !UNITY_EDITOR
using System.Threading.Tasks;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#endif

namespace Aaris.MapReview
{
    // The APK reviews a fixed terrain. Editor assets stay readable and editable.
    [DisallowMultipleComponent, DefaultExecutionOrder(-300)]
    public sealed class AarisMobileRuntime : MonoBehaviour
    {
        // Runtime VFX may request local point/spot lights even when the active
        // URP asset has additional lights disabled. On Android those components
        // would still enter native light/culling bookkeeping while contributing
        // zero surface lighting. Suppress only that proven no-op configuration;
        // Editor and future pipeline assets retain the authored local lights.
        internal static bool CanRenderAdditionalLights()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
            return asset == null ||
                asset.additionalLightsRenderingMode != LightRenderingMode.Disabled;
#else
            return true;
#endif
        }

        // The 180-frame rolling history drives the existing quality controller.
        // At 30 Hz it only covers six seconds of a 15-second report. Keep a
        // separate constant-space histogram for every frame between reports.
        // Match the overlay's quarter-millisecond bins. 1000 is the overflow
        // floor, with a separate exact maximum even for multi-second stalls.
        [Serializable]
        private struct IntervalStats
        {
            public int frames, over50Ms, over100Ms, atLeastOneSecond, collections;
            // These four buckets partition intervals >=50 ms. Masks describe
            // co-occurrence with the longest such interval, not causation.
            public int slowActivityOnly, slowStreamingOnly, slowBoth, slowUnmarked;
            public int slowestActivityMask, slowestStreamingMask, slowestFrameInInterval;
            // View buckets partition the samples. The activity buckets can
            // overlap a view or each other, including a turn during pickup.
            public FrameGroup loadingOrUnknown, plane, freefall, canopy, ground;
            public FrameGroup turn, loot, botWake, shot;
            public double seconds;
            public float p50Ms, p95Ms, p99Ms, maxMs;
        }

        [Serializable]
        private struct FrameGroup
        {
            public int frames, atLeast50Ms, atLeast100Ms, slowWithStreaming;
            public float maxMs;

            internal void Add(float seconds, float ms, int work)
            {
                frames++;
                if (ms > maxMs) maxMs = ms;
                if (seconds < .05f) return;
                atLeast50Ms++;
                if (seconds >= .1f) atLeast100Ms++;
                if (work != 0) slowWithStreaming++;
            }
        }

        private sealed class FrameInterval
        {
            private readonly int[] bins = new int[4001];
            private IntervalStats stats;
            private int startingCollections;
            internal AarisOfflineDrop.DropPhase? PresentedPhase;

            internal void Reset(int collections)
            {
                Array.Clear(bins, 0, bins.Length);
                stats = default;
                PresentedPhase = null;
                startingCollections = collections;
            }

            internal void Add(float seconds)
            {
                var phase = PresentedPhase;
                PresentedPhase = null;
                if (!(seconds > 0f) || float.IsInfinity(seconds)) return;
                float ms = seconds * 1000f;
                int bin = seconds >= 1f ? 4000 : (int)(ms * 4f);
                bins[bin]++;
                stats.frames++;
                stats.seconds += seconds;
                AarisMobileStreamingFrameGate.ReadCompletedFrame(out int activity, out int work);
                switch (phase)
                {
                    case AarisOfflineDrop.DropPhase.InPlane: stats.plane.Add(seconds, ms, work); break;
                    case AarisOfflineDrop.DropPhase.Freefall: stats.freefall.Add(seconds, ms, work); break;
                    case AarisOfflineDrop.DropPhase.Opening:
                    case AarisOfflineDrop.DropPhase.Gliding:
                    case AarisOfflineDrop.DropPhase.Landing: stats.canopy.Add(seconds, ms, work); break;
                    case AarisOfflineDrop.DropPhase.Landed: stats.ground.Add(seconds, ms, work); break;
                    default: stats.loadingOrUnknown.Add(seconds, ms, work); break;
                }
                var flags = (AarisMobileStreamingFrameGate.FrameActivity)activity;
                if ((flags & AarisMobileStreamingFrameGate.FrameActivity.Turn) != 0) stats.turn.Add(seconds, ms, work);
                if ((flags & AarisMobileStreamingFrameGate.FrameActivity.Loot) != 0) stats.loot.Add(seconds, ms, work);
                if ((flags & AarisMobileStreamingFrameGate.FrameActivity.BotWake) != 0) stats.botWake.Add(seconds, ms, work);
                if ((flags & AarisMobileStreamingFrameGate.FrameActivity.Shot) != 0) stats.shot.Add(seconds, ms, work);
                // Include an exact 50 ms present on a 60 Hz display, while
                // retaining the original strict counters for older readers.
                if (seconds >= .05f)
                {
                    if (activity != 0 && work != 0) stats.slowBoth++;
                    else if (activity != 0) stats.slowActivityOnly++;
                    else if (work != 0) stats.slowStreamingOnly++;
                    else stats.slowUnmarked++;
                    if (ms > stats.maxMs)
                    {
                        stats.slowestActivityMask = activity;
                        stats.slowestStreamingMask = work;
                        stats.slowestFrameInInterval = stats.frames;
                    }
                }
                if (seconds > .05f) stats.over50Ms++;
                if (seconds > .1f) stats.over100Ms++;
                if (ms > stats.maxMs) stats.maxMs = ms;
            }

            private float Percentile(int percent)
            {
                int rank = (int)((stats.frames * (long)percent + 99) / 100);
                for (int i = 0; i < bins.Length - 1; i++)
                {
                    rank -= bins[i];
                    if (rank <= 0) return Math.Min(stats.maxMs, (i + 1) * .25f);
                }
                return 1000f;
            }

            internal IntervalStats Finish(int collections)
            {
                if (stats.frames == 0) return default;
                stats.atLeastOneSecond = bins[4000];
                stats.collections = Math.Max(0, collections - startingCollections);
                stats.p50Ms = Percentile(50);
                stats.p95Ms = Percentile(95);
                stats.p99Ms = Percentile(99);
                IntervalStats result = stats;
                Reset(collections);
                return result;
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private readonly FrameInterval frameInterval = new FrameInterval();

        private const float SceneRetirementCalmSeconds = 2f;
        private const float ProactiveAssetCleanupCooldownSeconds = 30f;
#endif

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_DiagnosticsRecord =
            new ProfilerMarker("Aaris.Diagnostics.Record");
#endif
        [SerializeField] private Terrain[] terrains;
        [SerializeField] private WindZone foliageWindZone;
        private AarisLandscapeWind landscapeWind;
        private bool resumeLandscapeWind;
        [SerializeField] private bool releaseTerrainPaintCpuCopies = false;
        [SerializeField] private int targetFrameRate = 60;
        [Header("Android runtime performance (adaptive internal render scale)")]
        [SerializeField] private bool adaptiveAndroidResolution = true;
        [SerializeField, Range(0.65f, 1f)] private float minimumAndroidRenderScale = 0.84f;
        private readonly float[] frameTimes = new float[180];
        private readonly float[] sortedTimes = new float[180];
        private int frameIndex, frameCount;
        private float sampleAt;
        private static float unloadAfter;
        private static bool lowMemoryPending;
        // Notification handling and reclaim admission have different lifetimes.
        // A signal received during another scan/cooldown must retain one
        // coalesced request without releasing pools or logging every frame.
        // Android pressure belongs to the process, not one match. Keep only
        // primitive intent/cooldown state across scene destruction; native
        // operations are owned by the shared streaming gate, never an actor.
        private static bool criticalAssetCleanupPending;
        private AsyncOperation unloading;
        // Distinguish Unity asset cleanup cost from unrelated stalls or LMKs.
        // Wall-clock duration includes frames spent waiting for completion;
        // it is NOT a measurement of CPU time spent within the engine.
        private float assetUnloadStartedRealtime = -1f, lastAssetUnloadElapsedMs = -1f;
        private int assetUnloadStartedCount, assetUnloadCompletedCount, assetUnloadSuppressedCount;
        private string logPath;
        private long releasedPaintBytes;
        private string lastError = "";
        private int auditedTiles, visibleHeightmaps, paintedTiles;
        private int alphamapCount, invalidTerrainMaterials;
        private bool terrainLitAvailable;
        // Restore water shadow properties when this scene runtime exits.
        private MeshRenderer oceanShadowRenderer;
        private UnityEngine.Rendering.ShadowCastingMode originalOceanCasting;
        private bool originalOceanReceiving, changedOceanCasting, changedOceanReceiving;
        private const float ReportInterval = 15f;
        // Share one ordered writer across match changes. An Editor Play Mode
        // capture exercises the same snapshot and encoding path as Android.
        private static readonly AarisDiagnosticWriter.ReportFile reportFile =
            new AarisDiagnosticWriter.ReportFile();
        private static readonly AarisDiagnosticWriter diagnosticWriter =
            new AarisDiagnosticWriter(InitializeLogFile, AppendReport);
        private long diagnosticSession;
        private string reportVersion, reportDevice, reportGpu, reportApi;
#if UNITY_ANDROID && !UNITY_EDITOR
        private AarisOfflineDrop startupDrop;
        private float startupTime;
        private int startupSampleIndex;
        // Terrain metadata inspection is nonessential. It has its own native
        // frame slot, followed by a different slot for profiler/JSON output.
        // Never combine that cold-start scan with URP's first terrain frame.
        private bool terrainAuditPending, terrainAuditReportPending;
        private bool previousProcessExitReportPending;
        // Diagnostics are observations, not gameplay. Preserve immediate
        // crash/low-memory/stall evidence, but allow only one non-urgent
        // periodic JSON/profiler snapshot in a rendered Android frame.
        private int lastDiagnosticFrame = -1;
        // Asset-unload completion can consume the native main thread in its
        // last frame. Defer the nonessential full profiler/JSON snapshot until
        // a later frame; record the completion counters immediately.
        private bool assetUnloadCompletionReportPending;
        private int assetUnloadCompletionObservedFrame = -1;
        // The low-memory callback can destroy pools and launch native asset
        // reclamation. Defer the full profiler/JSON snapshot rather than adding
        // that nonessential work to the same overloaded Android frame.
        private static bool lowMemoryReportPending;
        private static int lowMemoryReportObservedFrame = -1;
        // Heavy profiler/JSON snapshots must not extend the very frame that
        // already stalled or the opening scene's first frame. Keep each event
        // pending and let the shared Android streaming budget admit it later.
        private bool startupReportPending;
        private bool frameStallReportPending;
        private int frameStallObservedFrame = -1;
        // One prior-process OS report only, never queried during a hot frame.
        private AarisAndroidExitHistory.Snapshot previousExitSnapshot;
        private bool previousExitReady;
        // Bound catch-up physics bursts on small Android GPUs without changing
        // the authored 50 Hz fixed timestep or any gameplay collision shapes.
        private float originalMaximumDeltaTime, appliedMaximumDeltaTime;
        private bool modifiedMaximumDeltaTime;
        private float nextLongFrameReportAt;
        // Two counters only: no allocations or hierarchy queries per physics tick.
        private int physicsStepsBeforeRender, peakFixedStepsInWindow, fixedStepsInWindow;
        // Known constrained GPUs start with the mobile world profile. Other
        // 4 GB phones need sustained misses before switching for this match.
        private UniversalRenderPipelineAsset androidPipeline;
        private AarisAdreno610RenderSettings fixedAndroidRenderSettings;
        private bool adreno610Terrain;
        private const float LandingRenderGraceSeconds = 1.5f;
        private AarisMobileWorldBudget worldBudget, temporaryWorldBudget;
        private bool highView, appliedHighView, appliedBusyView, appliedCriticalView, appliedCompactGrass;
        private float criticalScale;
        private bool vegetationRecoveryPending;
        // World settings and the following vegetation LateUpdate are one
        // native transition. Reuse its reservation without admitting unrelated
        // imports into the same recovery frame.
        private int worldBudgetWorkFrame = -1;
        private float flightResolutionUntil;
        private AarisMobileWorldBudget.Pressure worldPressure;
        private bool monitorFromFlight;
        private int priorWorldTarget;
        private AarisMobileWorldBudget.FramePacing framePacing;
        private bool manageGroundCadence;
        private float originalRenderScale = 1f;
        private float lastAppliedRenderScale = 1f;
        private int originalMsaaSamples, appliedMsaaSamples;
        private bool modifiedMsaaSamples;
        private float originalMipBudgetMB, appliedMipBudgetMB;
        private bool modifiedMipBudget;
        // Limit simultaneous texture-streaming file reads without lowering mip resolution.
        private int originalMipFileRequests, appliedMipFileRequests;
        private bool modifiedMipFileRequests;
        // Unity 6's native texture/mesh upload ring remains the original 16 MB.
        // Only its render-thread time slice is adjusted after measured stalls
        // coincide with optional model imports, never by a per-frame poll.
        private int originalAsyncUploadTimeSlice, appliedAsyncUploadTimeSlice;
        private int previousImportDeferrals, asyncUploadRecoveryWindows;
        private bool asyncUploadGovernorReady, modifiedAsyncUploadTimeSlice;
        private float originalShadowDistance, appliedShadowDistance;
        private bool modifiedShadowDistance;
        // Info log stack traces cost managed/native stack walking when gameplay
        // emits frequent telemetry. Retain messages and all warning/error traces.
        private StackTraceLogType previousInfoLogStackTrace;
        private bool infoLogStackTraceOverridden;
        private int originalShadowCascades, appliedShadowCascades;
        private bool modifiedShadowCascades;
        // Android-only, reversible controls for 2 GB phones. These never alter
        // serialized TerrainData, scenes, SpeedTree prefabs or material assets.
        private Terrain[] mobileFoliageTiles;
        private Vector4[] foliageFootprints; // Static terrain min XZ and max XZ.
        private float[] originalDetailDistances, appliedDetailDistances;
        private float[] originalBillboardDistances, appliedBillboardDistances;
        private float[] originalTreeDistances, appliedTreeDistances;
        private AarisThirdPersonPlayer scopedViewPlayer;
        private bool scopedVegetationRangeAvailable;
        private bool appliedMeadow;
        private float nextScopedViewCheck;
        private int scopedVegetationTier;
        private int[] originalFullLodTreeCounts;
        private const int LowMemoryFullLodTreeLimit = 50;
        private TerrainData[] mobileWindData;
        private float[] originalGrassWindStrength;
        private WindZone[] mobileWindZones;
        private float[] originalWindMain, originalWindTurbulence;
        private float[] originalWindPulseMagnitude, originalWindPulseFrequency;
        private int suppressedWindZones, suppressedGrassTiles;
        private int slowIntervals, steadyIntervals, lastTargetFps;
        private bool adaptiveRecoveryPending;
        private float lastEffectiveTargetFps;
        private bool proactiveAssetCleanupPending;
        // A scene reload must not reset the cooldown imposed by a previous
        // critical/proactive pass over the same process-wide asset registry.
        private static float proactiveAssetCleanupAfter;
        // A CPU-bound stutter must not be "fixed" by blurring the GPU output.
        // This scratch array is reused; sampling runs at most once per 15 frames.
        private readonly FrameTiming[] mobileFrameTimings = new FrameTiming[1];
        // Release GLES3 leaves global GPU timing disabled because recording
        // it can itself stall tile GPUs. Observe only native active CPU work.
        private ProfilerRecorder cpuOnlyFrameRecorder;
        private bool cpuOnlyTiming;
        private int cpuOnlyTimingSamples;
        private float latestCpuOnlyFrameMs = -1f;
        private int timingFrameCounter, timingSamples, gpuLimitedSamples, cpuLimitedSamples;
        private double gpuFrameTimeTotalMs, cpuMainTimeTotalMs, cpuRenderTimeTotalMs;
#endif
        private static Sample latestSnapshot;
        // The manual copy button can request a fresh report even if storage
        // has failed or the writer has dropped a nonessential sample.
        public static string LatestReport => latestSnapshot?.Encode() ?? "Starting map...";

        internal static ProfilerRecorder StartCpuOnlyFrameRecorder()
        {
            try
            {
                return ProfilerRecorder.StartNew(ProfilerCategory.Internal,
                    "CPU Main Thread Frame Time", 1);
            }
            catch (Exception) { return default; }
        }

        internal static double ConsumeCpuOnlyFrameTiming(ref ProfilerRecorder recorder)
        {
            // A missing counter, wrong units, stopped recorder or an empty
            // interval is unavailable; none is evidence of zero CPU work.
            if (!recorder.Valid || !recorder.IsRunning ||
                recorder.UnitType != Unity.Profiling.ProfilerMarkerDataUnit.TimeNanoseconds ||
                recorder.Count == 0) return -1d;
            long ns = recorder.LastValue;
            // Reset stops collection. Restart the same native recorder so
            // the next 15-frame interval must provide a fresh sample.
            recorder.Reset();
            recorder.Start();
            return ns > 0L && ns < 180000000L ? ns / 1000000d : -1d;
        }

        internal static void SetCpuOnlyFrameTimingPaused(ref ProfilerRecorder recorder, bool paused)
        {
            if (!recorder.Valid) return;
            recorder.Reset();
            if (!paused) recorder.Start();
        }

        internal static void DisposeCpuOnlyFrameRecorder(ref ProfilerRecorder recorder)
        {
            if (recorder.Valid) recorder.Dispose();
            recorder = default;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
        private static void ConfigureEarlyAndroidLoading()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Set this before the launch scene enqueues the world, so the
            // integration limit applies to the opening load and every replay.
            if (IsBudgetAndroidGpu())
                Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.Low;
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCriticalAssetCleanupState()
        {
            unloadAfter = 0f;
            lowMemoryPending = false;
            criticalAssetCleanupPending = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            lowMemoryReportPending = false;
            lowMemoryReportObservedFrame = -1;
            proactiveAssetCleanupAfter = 0f;
#endif
        }

        private void Awake()
        {
            if (foliageWindZone != null)
                landscapeWind = new AarisLandscapeWind(foliageWindZone);
            AarisMatchLoading.ReportWorldAwake();
            Application.targetFrameRate = targetFrameRate;
#if UNITY_ANDROID && !UNITY_EDITOR
            startupTime = Time.unscaledTime;
            // At the authored 20 ms fixed step, the default 333 ms cap can
            // schedule about 16 physics updates after one stalled frame.
            // Keep at most six catch-up steps on budget GPUs, including 6 GB
            // Adreno 610 phones: GPU/physics speed does not scale with RAM.
            // Normal frames still run at the exact original fixed frequency.
            int ramMB = SystemInfo.systemMemorySize;
            if (ramMB > 0 && IsBudgetAndroidGpu())
            {
                originalMaximumDeltaTime = Time.maximumDeltaTime;
                appliedMaximumDeltaTime = Mathf.Min(
                    originalMaximumDeltaTime, Time.fixedDeltaTime * 6f);
                if (appliedMaximumDeltaTime < originalMaximumDeltaTime)
                {
                    Time.maximumDeltaTime = appliedMaximumDeltaTime;
                    modifiedMaximumDeltaTime = true;
                }
            }
            frameInterval.Reset(GC.CollectionCount(0));
            previousInfoLogStackTrace = Application.GetStackTraceLogType(LogType.Log);
            if (previousInfoLogStackTrace != StackTraceLogType.None)
            {
                Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
                infoLogStackTraceOverridden = true;
            }
#endif
            sampleAt = Time.unscaledTime + ReportInterval;
            Application.lowMemory += OnLowMemory;
            Application.logMessageReceived += OnLog;
            try
            {
                string basePath = Application.persistentDataPath;
#if UNITY_EDITOR
                if (Application.isBatchMode) basePath = Path.GetTempPath();
#endif
                string folder = Path.Combine(basePath, "AarisDiagnostics");
                logPath = Path.Combine(folder, "current.jsonl");
                // Avoid synchronous flash I/O before the first rendered frame.
                // The initial report queues behind file rotation.
                diagnosticSession = diagnosticWriter.BeginSession(logPath);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            { Debug.LogWarning("Aaris diagnostics file unavailable: " + e.Message); logPath = null; }
            // On budget Android, opening-frame JSON/profiler reads compete with
            // first scene rendering and native asset integration. The startup
            // report is retained but scheduled after the opening frames.
#if UNITY_ANDROID && !UNITY_EDITOR
            startupReportPending = true;
#else
            Record("start");
#endif
        }

        private void OnEnable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Latch before attaching the selective counter; do not turn its
            // availability into a later request for global GPU measurements.
            cpuOnlyTiming = !FrameTimingManager.IsFeatureEnabled();
            if (cpuOnlyTiming) cpuOnlyFrameRecorder = StartCpuOnlyFrameRecorder();
            latestCpuOnlyFrameMs = -1f;
            cpuOnlyTimingSamples = 0;
#endif
            landscapeWind?.Enable();
            AarisFoliageReactions.Enable(this);
            AarisFallingLeaves.Ensure(gameObject);
        }

        private void OnDisable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisChunkHlodGroup.LimitDistantProxies(false, default);
            AarisDistantGrass.SetScopeCamera(null);
            (worldBudget ?? temporaryWorldBudget)?.SetSprintScale(1f);
            DisposeCpuOnlyFrameRecorder(ref cpuOnlyFrameRecorder);
            latestCpuOnlyFrameMs = -1f;
#endif
            AarisFallingLeaves.SetOwnerEnabled(gameObject, false);
            AarisFoliageReactions.Disable(this);
            landscapeWind?.Disable();
        }

        private IEnumerator Start()
        {
            // DO NOT re-upload or change readability of TerrainData control
            // splatmaps on Android. Unity owns these GPU textures. The scene's
            // serialized flag might still be true in older projects; ignore it
            // rather than changing the four native TerrainData assets or
            // forcing a platform-specific renderer/material substitution.
            // Choose the saved device policy before submitting the first
            // world frame so startup does not build two different render states.
            ConfigureOceanShadowBudget();
            ConfigureTerrainInstanceRenderer();
#if UNITY_ANDROID && !UNITY_EDITOR
            startupDrop = FindFirstObjectByType<AarisOfflineDrop>();
            ConfigureAndroidQuality();
            // Use a smaller world target before the first terrain draw even
            // on a monitored GPU with an unknown driver ID. The HUD is an
            // overlay and continues to render at display resolution.
            if (monitorFromFlight && androidPipeline != null && startupDrop != null &&
                startupDrop.isActiveAndEnabled && startupDrop.Phase == AarisOfflineDrop.DropPhase.InPlane)
            {
                highView = true;
                if (worldBudget == null)
                {
                    temporaryWorldBudget = new AarisMobileWorldBudget(androidPipeline, terrains, preview: true);
                    temporaryWorldBudget.SetPressure(true);
                    temporaryWorldBudget.SetResolutionPressure(false, true);
                }
                else
                {
                    worldBudget.SetPressure(true);
                    worldBudget.SetResolutionPressure(false, true);
                }
                flightResolutionUntil = Time.unscaledTime + LandingRenderGraceSeconds;
            }
#endif
            yield return null; // Keep the opening terrain draw clear of optional audits.
#if UNITY_ANDROID && !UNITY_EDITOR
            // Add the OS thermal sampler AFTER the first rendered frame.
            // It never touches visual fidelity or authoritative gameplay.
            if (GetComponent<AarisAndroidThermalGovernor>() == null)
                gameObject.AddComponent<AarisAndroidThermalGovernor>();
            if (startupDrop == null) startupDrop = FindFirstObjectByType<AarisOfflineDrop>();
            AarisMobileShaderResidency.StartForMatch();
            scopedViewPlayer = startupDrop != null ? startupDrop.GetComponent<AarisThirdPersonPlayer>() : null;
            if (scopedViewPlayer == null) scopedViewPlayer = FindFirstObjectByType<AarisThirdPersonPlayer>();
#endif
            if (releaseTerrainPaintCpuCopies)
                Debug.LogWarning("AARIS_TERRAIN_PAINT_RELEASE_DISABLED: preserve original alphamap GPU uploads.");
#if UNITY_ANDROID && !UNITY_EDITOR
            terrainAuditPending = true;
            StartCoroutine(CollectPreviousProcessExitAfterStartup());
#else
            // Editor terrain verification remains synchronous for scene review.
            AuditNativeTerrain();
            Record("terrain-render-audit");
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator CollectPreviousProcessExitAfterStartup()
        {
            // Defer Android JNI until the opening scene, asset integration and
            // startup snapshots have run. The binder request runs on a worker.
            yield return new WaitForSecondsRealtime(12f);
            Task<AarisAndroidExitHistory.Snapshot> query =
                AarisAndroidExitHistory.QueryAsync();
            while (!query.IsCompleted) yield return null;
            try { previousExitSnapshot = query.GetAwaiter().GetResult(); }
            catch (Exception)
            { previousExitSnapshot = AarisAndroidExitHistory.Snapshot.Unknown("query-error"); }
            previousExitReady = true;
            // Query completion is not an invitation to serialize profiler/JSON
            // on the same frame as an optional asset or native collider import.
            previousProcessExitReportPending = true;
        }
#endif

        // The 2 km visual-only ocean is a flat water surface, not a shadow caster.
        // Disable both shadow passes once before the first camera frame; keep the
        // authored mesh, shader, materials and terrain assets untouched.
        private void ConfigureOceanShadowBudget()
        {
            GameObject ocean = GameObject.Find("Ocean_VisualOnly");
            if (ocean == null) return;
            oceanShadowRenderer = ocean.GetComponent<MeshRenderer>();
            if (oceanShadowRenderer == null) return;
            originalOceanCasting = oceanShadowRenderer.shadowCastingMode;
            originalOceanReceiving = oceanShadowRenderer.receiveShadows;
            if (originalOceanCasting != UnityEngine.Rendering.ShadowCastingMode.Off)
            {
                oceanShadowRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                changedOceanCasting = true;
            }
            if (originalOceanReceiving)
            {
                oceanShadowRenderer.receiveShadows = false;
                changedOceanReceiving = true;
            }
        }

        private void ConfigureTerrainInstanceRenderer()
        {
            // Unity 6 defaults Terrain.drawInstanced to false. Enabling the
            // built-in instance renderer preserves authored heightmaps/layers
            // while moving the four native tiles onto the instanced terrain
            // path. This is runtime-only and never dirties TerrainData assets.
            // The first flight budget also needs the active tiles on
            // devices that must keep the non-instanced terrain renderer.
            if (terrains == null || terrains.Length == 0)
                terrains = Terrain.activeTerrains;
            if (!SystemInfo.supportsInstancing) return;
            if (terrains == null) return;
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain tile = terrains[i];
                if (tile != null && !tile.drawInstanced)
                    tile.drawInstanced = true;
            }
        }

        private void AuditNativeTerrain()
        {
            if (terrains == null || terrains.Length == 0)
                terrains = Terrain.activeTerrains;
            auditedTiles = visibleHeightmaps = paintedTiles = alphamapCount =
                invalidTerrainMaterials = 0;
            int instancedTiles = 0;
            Shader lit = AarisShaderCache.Find("Universal Render Pipeline/Terrain/Lit");
            terrainLitAvailable = lit != null && lit.isSupported;
            if (terrains != null)
            {
                for (int i = 0; i < terrains.Length; i++)
                {
                    Terrain tile = terrains[i];
                    if (tile == null || tile.terrainData == null) continue;
                    auditedTiles++;
                    if (tile.drawInstanced) instancedTiles++;
                    if (tile.gameObject.activeInHierarchy && tile.enabled && tile.drawHeightmap)
                        visibleHeightmaps++;
                    // Diagnostics need counts, not Unity's texture objects.
                    // Avoid materializing all control-map Texture2D references
                    // immediately after the first Android terrain frame.
                    var layers = tile.terrainData.terrainLayers;
                    int controlCount = tile.terrainData.alphamapTextureCount;
                    if (layers != null && layers.Length > 0 && controlCount > 0)
                        paintedTiles++;
                    alphamapCount += controlCount;
                    Material material = tile.materialTemplate;
                    if (material != null && (material.shader == null || !material.shader.isSupported))
                        invalidTerrainMaterials++;
                }
            }
            // One bounded diagnostic on startup, not a per-frame scan.
            Debug.Log("AARIS_TERRAIN_RENDER_AUDIT" +
                " tiles=" + auditedTiles +
                " visible_heightmaps=" + visibleHeightmaps +
                " painted_tiles=" + paintedTiles +
                " alphamaps=" + alphamapCount +
                " invalid_materials=" + invalidTerrainMaterials +
                " urp_terrain_lit=" + (terrainLitAvailable ? "supported" : "missing") +
                " instancing=" + (auditedTiles == 0 ? "none" : instancedTiles == 0 ? "disabled" :
                    instancedTiles == auditedTiles ? "enabled" : "partial") +
                " api=" + SystemInfo.graphicsDeviceType);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // Runs once after URP initializes. The source pipeline asset and terrain
        // materials stay untouched; only this Android player's runtime quality changes.
        private void ConfigureAndroidQuality()
        {
            // RAM is not a GPU score: inexpensive Mali-G52 phones can have
            // 4 GB and still struggle with thousands of windy SpeedTrees.
            // Enable the constrained-GPU path without blurring stronger GPUs.
            int memoryMB = SystemInfo.systemMemorySize;
            bool constrainedGraphics = memoryMB <= 2304 || IsBudgetAndroidGpu();
            if (memoryMB <= 0) return;
            androidPipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (androidPipeline == null) return;
            bool adreno610 = IsAdreno610(SystemInfo.graphicsDeviceName ?? "");
            adreno610Terrain = adreno610;
            originalRenderScale = androidPipeline.renderScale;
            lastAppliedRenderScale = originalRenderScale;
            lastTargetFps = Application.targetFrameRate;
            lastEffectiveTargetFps = EffectiveAndroidTargetFps(lastTargetFps);
            if (constrainedGraphics)
            {
                originalAsyncUploadTimeSlice = QualitySettings.asyncUploadTimeSlice;
                appliedAsyncUploadTimeSlice = originalAsyncUploadTimeSlice;
                asyncUploadGovernorReady = originalAsyncUploadTimeSlice > 1;
                previousImportDeferrals =
                    AarisMobileStreamingFrameGate.ImportDeferredAttempts +
                    AarisMobileStreamingFrameGate.ImportSettleDeferredAttempts;
            }
            monitorFromFlight = constrainedGraphics || memoryMB <= 4096;
            // A fast GPU can still share a 4 GB memory budget with Android.
            // Limit streamed mip residency before choosing any GPU quality caps.
            if (monitorFromFlight)
            {
                float mipBudgetMB = memoryMB <= 2304 ? 160f : 224f;
                originalMipBudgetMB = QualitySettings.streamingMipmapsMemoryBudget;
                appliedMipBudgetMB = Mathf.Min(originalMipBudgetMB, mipBudgetMB);
                if (appliedMipBudgetMB < originalMipBudgetMB)
                {
                    QualitySettings.streamingMipmapsMemoryBudget = appliedMipBudgetMB;
                    modifiedMipBudget = true;
                }
            }
            // Unlisted GPUs start with the existing authored quality. Monitor
            // a 4 GB device even when this setup returns before the GPU caps.
            if (memoryMB > 3072 && !constrainedGraphics) return;
            // Preserve the original Adreno pre-render setup and restoration.
            if (adreno610)
            {
                fixedAndroidRenderSettings = new AarisAdreno610RenderSettings(androidPipeline);
                lastAppliedRenderScale = androidPipeline.renderScale;
                appliedMsaaSamples = androidPipeline.msaaSampleCount;
                appliedShadowCascades = androidPipeline.shadowCascadeCount;
            }
            else if (constrainedGraphics)
            {
                originalMsaaSamples = androidPipeline.msaaSampleCount;
                appliedMsaaSamples = Mathf.Min(originalMsaaSamples, 2);
                if (appliedMsaaSamples < originalMsaaSamples)
                {
                    androidPipeline.msaaSampleCount = appliedMsaaSamples;
                    modifiedMsaaSamples = true;
                    Debug.Log("AARIS_ANDROID_MSAA_BUDGET original=" +
                        originalMsaaSamples + " applied=" + appliedMsaaSamples);
                }
            }
            // On entry-level Android GPUs, 16 concurrent texture file reads can
            // compete with terrain and model streaming during cold start. Restrict
            // only simultaneous IO, not mip quality, texture size or vegetation.
            // Never raise a lower user-authored limit on other devices.
            if (constrainedGraphics)
            {
                originalMipFileRequests = QualitySettings.streamingMipmapsMaxFileIORequests;
                appliedMipFileRequests = Mathf.Min(originalMipFileRequests, 8);
                if (originalMipFileRequests > 8)
                {
                    QualitySettings.streamingMipmapsMaxFileIORequests = appliedMipFileRequests;
                    modifiedMipFileRequests = true;
                }
            }
            // The authored URP shadow distance spans 1000 m of a 2 km map.
            // Rendering distant tree/house shadow casters consumes fill,
            // draw and bandwidth budget on tile-based mobile GPUs. Keep
            // nearby buildings and foliage grounded by real shadows, but
            // avoid drawing shadow casters for most of the distant map.
            // The Adreno profile owns its shadow settings; the existing
            // budget policy continues to own every other device profile.
            if (adreno610)
                appliedShadowDistance = androidPipeline.shadowDistance;
            else
            {
                originalShadowDistance = androidPipeline.shadowDistance;
                float mobileShadowDistance = constrainedGraphics ? 120f : 240f;
                appliedShadowDistance = Mathf.Min(originalShadowDistance, mobileShadowDistance);
                if (appliedShadowDistance < originalShadowDistance)
                {
                    androidPipeline.shadowDistance = appliedShadowDistance;
                    modifiedShadowDistance = true;
                }
            }
            if (constrainedGraphics && !adreno610)
            {
                // Four cascades render distant shadow casters repeatedly. Keep
                // two near-camera cascades with real shadows for players,
                // buildings and foliage, with no edits to the URP source asset.
                originalShadowCascades = androidPipeline.shadowCascadeCount;
                appliedShadowCascades = Mathf.Min(originalShadowCascades, 2);
                if (appliedShadowCascades < originalShadowCascades)
                {
                    androidPipeline.shadowCascadeCount = appliedShadowCascades;
                    modifiedShadowCascades = true;
                }
            }
            if (constrainedGraphics) ApplyWorldBudget();
        }

        private void ApplyWorldBudget()
        {
            // Reuse the tested single-sample, SDR, 0.8x world target and
            // one 1024 shadow atlas. The overlay canvas remains full size.
            if (!fixedAndroidRenderSettings.Applied)
                fixedAndroidRenderSettings = new AarisAdreno610RenderSettings(androidPipeline);
            lastAppliedRenderScale = androidPipeline.renderScale;
            priorWorldTarget = Application.targetFrameRate;
            if (priorWorldTarget > 30) Application.targetFrameRate = 30;
            manageGroundCadence = adreno610Terrain && priorWorldTarget == 60;
            ConfigureLowMemoryVegetation();
            worldBudget = new AarisMobileWorldBudget(androidPipeline, mobileFoliageTiles,
                preview: false, adreno610: adreno610Terrain, reducedTarget: true);
            worldBudget.SetGrassRange(AarisMobileWorldBudget.WideDetails);
        }

        private void UpdateGroundCadence(float dt)
        {
            if (!manageGroundCadence) return;
            if (Time.timeScale <= 0f)
            {
                framePacing.ResetWindow();
                return;
            }
            int current = framePacing.Fast ? priorWorldTarget : 30;
            if (Application.targetFrameRate != current)
            {
                // The user or another owner took over the FPS setting.
                manageGroundCadence = false;
                return;
            }
            bool hot = AarisAndroidThermalGovernor.ModerateThermalPressure ||
                AarisAndroidThermalGovernor.SuspendSpeculativePrefetch ||
                lowMemoryPending || criticalAssetCleanupPending;
            bool ready = startupDrop != null && startupDrop.HasLanded &&
                Time.unscaledTime >= flightResolutionUntil && !worldPressure.Heavy &&
                !worldPressure.PaceRecovery && AarisAndroidThermalGovernor.ThermalStatus >= 0;
            // CPU-only GLES drivers can veto an upgrade without enabling
            // GPU profiling or assuming a 30 FPS present means spare GPU time.
            float budget = AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds();
            float fastBudgetMs = AarisMobileStreamingFrameGate.FastCadenceBudgetMs;
            bool room = AarisMobileStreamingFrameGate.HasCadenceHeadroom(fastBudgetMs);
            framePacing.Observe(dt, budget, ready, hot, room,
                !AarisMobileStreamingFrameGate.IsInteractionFrame, fastBudgetMs);
            int target = framePacing.Fast ? priorWorldTarget : 30;
            if (target != current)
            {
                Application.targetFrameRate = target;
                if (framePacing.Finished) manageGroundCadence = false;
            }
        }

        private bool TryClaimWorldBudgetWork(bool due)
        {
            // A newly delivered warning is promoted to cleanup later in Update.
            // Recheck even a shared claim: cleanup can begin before LateUpdate.
            if (lowMemoryPending || criticalAssetCleanupPending ||
                AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress) return false;
            if (worldBudgetWorkFrame == Time.frameCount)
                return AarisMobileStreamingFrameGate.CanContinueMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.General);
            if (AarisMobileStreamingFrameGate.WorldWorkReserved) return false;
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.General, due)) return false;
            worldBudgetWorkFrame = Time.frameCount;
            return true;
        }

        private void ObserveWorldFrame(float dt)
        {
            if (androidPipeline == null) return;
            if (Time.timeScale <= 0f) { worldPressure.ResetWindow(); return; }
            bool airborne = startupDrop != null && startupDrop.isActiveAndEnabled && !startupDrop.HasLanded;
            bool landed = startupDrop != null && startupDrop.HasLanded && Time.unscaledTime >= flightResolutionUntil;
            worldPressure.Observe(dt, AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds(),
                AarisAndroidThermalGovernor.ModerateThermalPressure ||
                AarisAndroidThermalGovernor.SuspendSpeculativePrefetch,
                AarisMobileStreamingFrameGate.RefreshSeconds,
                landed && (worldBudget != null || temporaryWorldBudget != null));
            // A ground-only phone can miss one refresh every few seconds
            // without ever qualifying for lower quality. Request the shared
            // slot for the next EarlyUpdate too, otherwise MarkPeriodicStalls
            // has no effect on hardware outside the startup profile.
            if (worldPressure.PaceRecovery || worldPressure.SpaceBackgroundWork)
                AarisMobileStreamingFrameGate.MarkSeverePressure();
            if (worldPressure.LimitDistantWork) AarisMobileStreamingFrameGate.HoldDistrictPrefetch();
            if (worldPressure.PeriodicStalls) AarisMobileStreamingFrameGate.MarkPeriodicStalls();
            else if (worldPressure.SpaceBackgroundWork)
                AarisMobileStreamingFrameGate.MarkPeriodicStalls();
            // An unlisted GPU with more RAM can still struggle on descent.
            // Leave its authored view alone through isolated stalls. Only
            // sustained slow windows or severe clusters earn a temporary
            // profile, which stays through the existing touchdown grace.
            if (!monitorFromFlight && airborne && temporaryWorldBudget == null &&
                !worldPressure.Sustained && !worldPressure.Severe) return;
            // Decide once per overload episode. Avoid per-frame Screen calls
            // and target reallocations as timing samples arrive or expire.
            if (!worldPressure.Critical) criticalScale = 0f;
            else if (criticalScale == 0f)
            {
                bool cpuBound = timingSamples >= 4 && cpuLimitedSamples >= 3 &&
                    cpuLimitedSamples >= gpuLimitedSamples * 2;
                int shortEdge = Mathf.Min(Screen.width, Screen.height);
                // Keep the existing cap on small displays and CPU-limited
                // scenes. The extra cut never takes the world below 540px
                // on its shorter side. The overlay uses the full screen.
                criticalScale = cpuBound || shortEdge <= 0 ? .65f :
                    Mathf.Clamp(540f / shortEdge, .55f, .65f);
            }
            highView = airborne && startupDrop.HighAltitudeView;
            float now = Time.unscaledTime;
            // Keep the same target through touchdown and the first burst of
            // nearby colliders, supplies and vehicle work.
            if (airborne) flightResolutionUntil = now + LandingRenderGraceSeconds;
            bool flightResolution = now < flightResolutionUntil;
            bool holdGrowth = worldPressure.RecoveryBlocked || AarisMobileStreamingFrameGate.CameraTurning;
            if (worldBudget == null)
            {
                if (!flightResolution && !worldPressure.Heavy)
                {
                    // Increasing render targets, bringing back shadow passes
                    // and expanding terrain detail is native work too. A quiet
                    // pressure history is not permission to overlap a shot,
                    // asset integration or physics catch-up in THIS frame.
                    if (temporaryWorldBudget == null) return;
                    if (temporaryWorldBudget.SettlingTarget(dt, holdGrowth) ||
                        holdGrowth || !TryClaimWorldBudgetWork(true))
                    {
                        worldPressure.DeferRecovery();
                        return;
                    }
                    if (temporaryWorldBudget.TryFinishTemporaryProfile()) temporaryWorldBudget = null;
                    else worldPressure.DeferRecovery();
                    return;
                }
                // Intermittent misses can shed distant detail and shadows
                // without changing the FPS target or rebuilding the pipeline.
                // Keep the match-long profile for its original device class
                // and sustained overload. Both transitions share admission.
                bool switchProfile = monitorFromFlight && worldPressure.Sustained;
                if (worldPressure.Heavy && (switchProfile || temporaryWorldBudget == null) &&
                    TryClaimWorldBudgetWork(true))
                {
                    if (switchProfile)
                    {
                        temporaryWorldBudget?.Restore();
                        temporaryWorldBudget = null;
                        ApplyWorldBudget();
                        if (scopedVegetationRangeAvailable && startupDrop != null)
                            scopedViewPlayer = startupDrop.GetComponent<AarisThirdPersonPlayer>();
                    }
                    else temporaryWorldBudget = new AarisMobileWorldBudget(androidPipeline, terrains, preview: airborne);
                }
            }
            var budget = worldBudget ?? temporaryWorldBudget;
            if (budget == null) return;
            bool pressure = highView || worldPressure.Heavy;
            float severeScale = worldPressure.Critical ? criticalScale : .65f;
            // Don't resize a CPU-limited ground view. When the driver has
            // no GPU timer, the CPU-only recorder can still veto a resize.
            bool limitedView = flightResolution;
            bool temporaryGround = landed && temporaryWorldBudget != null && worldPressure.LimitDistantWork;
            if (!limitedView && (budget.HasThermalTarget || temporaryGround))
            {
                bool cpuBusy = timingSamples >= 4 && cpuLimitedSamples >= 3 &&
                    cpuLimitedSamples >= gpuLimitedSamples * 2;
                bool cpuSample = cpuOnlyTiming && latestCpuOnlyFrameMs > 0f;
                if (cpuSample)
                    cpuBusy = latestCpuOnlyFrameMs >=
                        .90f * 1000f * AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds();
                bool gpuBusy = !cpuOnlyTiming && timingSamples >= 4 && gpuLimitedSamples >= 3 &&
                    gpuLimitedSamples >= cpuLimitedSamples * 2 &&
                    gpuFrameTimeTotalMs >= timingSamples * (1000d / 30d);
                bool timingReady = cpuOnlyTiming ? cpuSample : timingSamples >= 4;
                limitedView = worldPressure.LimitGroundTarget(cpuBusy, gpuBusy, cpuOnlyTiming, timingReady);
            }
            // Temporary profiles can still be drawing the full-size world at
            // 4x MSAA. Reuse the flight scale with one sample first. The
            // permanent profile already runs single-sampled. Only spend its
            // next resolution step when the first one failed to keep up.
            bool compactTerrain = worldPressure.Critical || (landed && worldPressure.CompactGround);
            bool compactTarget = landed && limitedView && worldPressure.CompactTarget;
            bool singleSample = worldPressure.Severe || compactTarget || (temporaryGround && limitedView);
            if (!worldPressure.Severe && !compactTarget) severeScale = .80f;
            bool settling = budget.SettlingTarget(dt, holdGrowth);
            bool allowRecovery = !budget.NeedsRecovery(pressure, singleSample, limitedView,
                severeScale, compactTerrain) ||
                (!settling && !holdGrowth && TryClaimWorldBudgetWork(true));
            if (!allowRecovery) worldPressure.DeferRecovery();
            // Relief and the active flight cap remain immediate even while
            // recovery of a different property is waiting for its frame.
            budget.SetPressureWithRecovery(pressure, allowRecovery, compactTerrain);
            budget.SetResolutionPressureWithRecovery(singleSample, limitedView,
                allowRecovery && !budget.TerrainRecoveryPending && !budget.ExpandedThisFrame, severeScale);
        }

        // No texture mip limits, render scale, tree counts or source assets change.
        // Unity's async upload pipeline already uses a reusable 16 MB ring.
        // Reclaim only one millisecond of native render-thread upload time
        // when an actual optional import coincides with sustained bad frames.
        // A two-window hysteresis restores full throughput once frames recover.
        private void TuneAndroidUploadBudget(Sample snapshot)
        {
            int current = QualitySettings.asyncUploadTimeSlice;
            snapshot.asyncUploadTimeSliceMs = current;
            if (!asyncUploadGovernorReady || snapshot.frameSamples < 30) return;
            // Another controller changed the global setting: leave it alone.
            if (current != appliedAsyncUploadTimeSlice)
            {
                asyncUploadGovernorReady = false;
                return;
            }
            int totalDeferrals =
                AarisMobileStreamingFrameGate.ImportDeferredAttempts +
                AarisMobileStreamingFrameGate.ImportSettleDeferredAttempts;
            bool importsObserved = totalDeferrals > previousImportDeferrals;
            previousImportDeferrals = totalDeferrals;

            float targetFrameMs = 1000f / Mathf.Max(1f, snapshot.effectiveTargetFps);
            // A 45/60 FPS phone can miss its presentation budget for many
            // 28-49 ms frames without crossing the legacy 50 ms counter.
            // Require sustained p75 pressure as well as a bad p95: one
            // unrelated frame hitch must not slow background uploads.
            bool sustainedPacingMiss = snapshot.p75FrameMs >
                targetFrameMs * 1.20f;
            bool pressure = importsObserved &&
                snapshot.p95FrameMs > targetFrameMs * 1.4f &&
                (snapshot.framesOver50Ms >= 3 || sustainedPacingMiss);
            if (pressure)
            {
                asyncUploadRecoveryWindows = 0;
                if (current > 1)
                {
                    QualitySettings.asyncUploadTimeSlice = 1;
                    appliedAsyncUploadTimeSlice = 1;
                    modifiedAsyncUploadTimeSlice = true;
                }
            }
            else if (current < originalAsyncUploadTimeSlice)
            {
                bool stable = snapshot.framesOver50Ms == 0 &&
                    snapshot.p95FrameMs < targetFrameMs * 1.15f;
                asyncUploadRecoveryWindows = stable
                    ? asyncUploadRecoveryWindows + 1 : 0;
                if (asyncUploadRecoveryWindows >= 2)
                {
                    QualitySettings.asyncUploadTimeSlice = originalAsyncUploadTimeSlice;
                    appliedAsyncUploadTimeSlice = originalAsyncUploadTimeSlice;
                    asyncUploadRecoveryWindows = 0;
                }
            }
            snapshot.asyncUploadTimeSliceMs = QualitySettings.asyncUploadTimeSlice;
        }

        // Unity 6's frame timing API is only active on supported devices/builds.
        // Never infer GPU load from Time.unscaledDeltaTime: that also includes
        // scripting, asset loading, physics, device pacing and OS scheduling.
        private void SampleMobileFrameTiming()
        {
            if (++timingFrameCounter < 15) return;
            timingFrameCounter = 0;
            if (cpuOnlyTiming)
            {
                double cpuMs = ConsumeCpuOnlyFrameTiming(ref cpuOnlyFrameRecorder);
                latestCpuOnlyFrameMs = (float)cpuMs;
                if (cpuMs > 0d)
                {
                    cpuOnlyTimingSamples++;
                    AarisMobileStreamingFrameGate.ObserveFrameTiming(cpuMs, -1d);
                }
                // CPU saturation can veto a target change. Only the pressure
                // history can request relief when no GPU time is available.
                return;
            }
            if (!FrameTimingManager.IsFeatureEnabled()) return;
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1u, mobileFrameTimings) == 0u)
                return;
            FrameTiming timing = mobileFrameTimings[0];
            // Some Android graphics backends report no separate render-thread
            // timer (0 ms on single-threaded rendering). Rejecting the whole
            // sample hides valid GPU + main-thread timings and can make the
            // governor downscale a CPU-bound scene unnecessarily.
            // Drivers can return an unavailable or corrupt timer independently
            // after a backend reset. Match the streaming gate's valid range;
            // do not let NaN/Infinity enter means or count as a reliable pair.
            double cpuMain = timing.cpuMainThreadFrameTime > 0d && timing.cpuMainThreadFrameTime < 180d
                ? timing.cpuMainThreadFrameTime : 0d;
            double cpuRender = timing.cpuRenderThreadFrameTime > 0d && timing.cpuRenderThreadFrameTime < 180d
                ? timing.cpuRenderThreadFrameTime : 0d;
            double cpuWork = Math.Max(cpuMain, cpuRender);
            // A single working timer is sufficient to hold optional streaming.
            // Only compare CPU and GPU bottlenecks when both are available.
            if (!AarisMobileStreamingFrameGate.ObserveFrameTiming(cpuWork, timing.gpuFrameTime,
                timing.frameStartTimestamp)) return;
            if (!(timing.gpuFrameTime > 0d && timing.gpuFrameTime < 180d) || cpuWork <= 0d)
                return;
            timingSamples++;
            gpuFrameTimeTotalMs += timing.gpuFrameTime;
            cpuMainTimeTotalMs += cpuMain;
            cpuRenderTimeTotalMs += cpuRender;
            // A zero counter is normal on single-threaded backends. A
            // corrupt or out-of-range counter could conceal a CPU stall.
            // Preserve the usable timings and any positive CPU evidence,
            // but do not lower resolution on that incomplete comparison.
            bool cpuCountersValid = (cpuMain > 0d || timing.cpuMainThreadFrameTime == 0d) &&
                (cpuRender > 0d || timing.cpuRenderThreadFrameTime == 0d);
            if (cpuCountersValid && timing.gpuFrameTime >= cpuWork * 1.1d)
                gpuLimitedSamples++;
            else if (cpuWork >= timing.gpuFrameTime * 1.2d)
                cpuLimitedSamples++;
        }

        private static bool IsBudgetAndroidGpu()
        {
            // A narrow, auditable list: many 4 GB budget gaming phones still
            // use these limited tile-based GPUs. Avoid RAM-only classification.
            string gpu = SystemInfo.graphicsDeviceName ?? "";
            // On some Android drivers the same entry-level G57 is reported
            // as "Mali-G57 MC2", "Mali G57 MC2" or "Mali-G57 MP2".
            // Match only the small 1/2-core variants: broad "Mali-G57"
            // would unnecessarily downgrade stronger MC3/MC4 phones.
            // This runs only at quality setup, never on the render hotpath.
            string normalizedGpu = gpu.Replace('-', ' ').Replace('_', ' ');
            // Match GPU + core count together: MC21 or an unrelated driver
            // token must not masquerade as a Mali-G57 MC2.
            bool smallG57 = HasExactGpuModel(normalizedGpu, "Mali G57 MC1") ||
                            HasExactGpuModel(normalizedGpu, "Mali G57 MC2") ||
                            HasExactGpuModel(normalizedGpu, "Mali G57 MP1") ||
                            HasExactGpuModel(normalizedGpu, "Mali G57 MP2");
            // GPU vendors report equivalent chips with dashes, spaces and
            // underscores. Reuse the normalized name for the older Mali line
            // as well; otherwise "Mali G52" misses the same budget as
            // "Mali-G52" (likewise "Mali-G51" and "Mali-G31").
            bool legacyMali = HasExactGpuModel(normalizedGpu, "Mali G52") ||
                              HasExactGpuModel(normalizedGpu, "Mali G51") ||
                              HasExactGpuModel(normalizedGpu, "Mali G31");
            // Android's trademark suffix can appear between Adreno and 610.
            // Keep these exact low-end matches, not a blanket Adreno rule.
            // False prefix matches on newer devices needlessly lower quality.
            bool smallAdreno610 = IsAdreno610(gpu);
            bool smallPowerVr =
                HasExactGpuModel(gpu, "PowerVR GE8320") ||
                HasExactGpuModel(gpu, "PowerVR Rogue GE8320");
            return smallG57 || legacyMali || smallPowerVr || smallAdreno610;
        }

        private static bool IsAdreno610(string gpu)
        {
            // Keep this decision shared by frame pacing, URP and streaming.
            // An attached trademark or a different separator must not let
            // the same chip skip its sustained profile on a 6 GB phone.
            return HasExactGpuModel(gpu, "Adreno 610") ||
                   HasExactGpuModel(gpu, "Adreno (TM) 610") ||
                   HasExactGpuModel(gpu, "Adreno(TM) 610") ||
                   HasExactGpuModel(gpu, "Adreno™ 610") ||
                   HasExactGpuModel(gpu, "Adreno-610") ||
                   HasExactGpuModel(gpu, "Adreno_610");
        }

        // Vehicle streaming must use the SAME GPU classification as terrain,
        // shadows and vegetation. A 4 GB Adreno 610 device is still GPU-limited
        // even though its physical memory exceeds the 3 GB vehicle threshold.
        internal static bool UseConstrainedGpuStreamingBudget()
        {
            return IsBudgetAndroidGpu();
        }

        // Model prefixes are not interchangeable: Mali-G520 is not G52,
        // and Mali-G570 MC2 is not G57 MC2. Skip accidental substring hits
        // while accepting vendor punctuation and suffixes such as "MC2".
        // One-time setup-only helper; never runs per rendered frame.
        private static bool HasExactGpuModel(string description, string model)
        {
            // Driver labels can list an invalid prefix before a later exact
            // GPU name; scan every candidate rather than only the first.
            int start = 0;
            while (start <= description.Length - model.Length)
            {
                int index = description.IndexOf(model, start, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return false;
                int end = index + model.Length;
                if ((index == 0 || !char.IsLetterOrDigit(description[index - 1])) &&
                    (end == description.Length || !char.IsLetterOrDigit(description[end])))
                    return true;
                start = index + 1;
            }
            return false;
        }

        // One-time, Android-only vegetation work: static wind is much cheaper
        // than animated leaf/grass vertex deformation on weak mobile GPUs.
        // Preserve close cover, native tree count and full-resolution materials.
        private void ConfigureLowMemoryVegetation()
        {
            mobileFoliageTiles = terrains != null && terrains.Length > 0
                ? terrains : Terrain.activeTerrains;
            int count = mobileFoliageTiles == null ? 0 : mobileFoliageTiles.Length;
            originalDetailDistances = new float[count];
            appliedDetailDistances = new float[count];
            originalBillboardDistances = new float[count];
            appliedBillboardDistances = new float[count];
            if (count > 1) foliageFootprints = new Vector4[count];
            originalTreeDistances = new float[count];
            appliedTreeDistances = new float[count];
            originalFullLodTreeCounts = new int[count];
            mobileWindData = new TerrainData[count];
            originalGrassWindStrength = new float[count];
            scopedVegetationRangeAvailable = SystemInfo.systemMemorySize > 3072 && count > 0;
            appliedMeadow = AarisDistantGrass.Available;
            for (int i = 0; i < count; i++)
            {
                Terrain tile = mobileFoliageTiles[i];
                if (tile == null) continue;
                originalDetailDistances[i] = tile.detailObjectDistance;
                originalBillboardDistances[i] = tile.treeBillboardDistance;
                originalTreeDistances[i] = tile.treeDistance;
                originalFullLodTreeCounts[i] = tile.treeMaximumFullLODCount;
                appliedDetailDistances[i] = Mathf.Min(originalDetailDistances[i], AarisMobileWorldBudget.WideDetails);
                if (appliedMeadow) appliedDetailDistances[i] = Mathf.Min(appliedDetailDistances[i],
                    AarisMobileWorldBudget.PressureDetails);
                appliedBillboardDistances[i] = Mathf.Min(originalBillboardDistances[i], 85f);
                // Live cover and collisions are untouched. Scope extensions
                // start from the same wide-view radius on entry and exit.
                appliedTreeDistances[i] = Mathf.Min(originalTreeDistances[i], AarisMobileWorldBudget.WideTrees);
                if (appliedDetailDistances[i] < originalDetailDistances[i])
                    tile.detailObjectDistance = appliedDetailDistances[i];
                if (appliedBillboardDistances[i] < originalBillboardDistances[i])
                    tile.treeBillboardDistance = appliedBillboardDistances[i];
                if (appliedTreeDistances[i] < originalTreeDistances[i])
                    tile.treeDistance = appliedTreeDistances[i];
                // Keep authored tree coverage and the near billboard transition,
                // while capping full-detail meshes in dense groves on weak GPUs.
                if (originalFullLodTreeCounts[i] > LowMemoryFullLodTreeLimit)
                    tile.treeMaximumFullLODCount = LowMemoryFullLodTreeLimit;
                TerrainData data = tile.terrainData;
                if (data == null) continue;
                if (count > 1)
                {
                    Vector3 corner = tile.transform.position;
                    Vector3 size = data.size;
                    foliageFootprints[i] = new Vector4(corner.x, corner.z, corner.x + size.x, corner.z + size.z);
                }
                mobileWindData[i] = data;
                originalGrassWindStrength[i] = data.wavingGrassStrength;
                if (originalGrassWindStrength[i] > 0f)
                {
                    data.wavingGrassStrength = 0f;
                    suppressedGrassTiles++;
                }
            }
            // A WindZone inherits Component (not Behaviour), so wind is
            // disabled via its force fields, never by toggling enabled.
            // This leaves any other components on the same GameObject intact.
            mobileWindZones = UnityEngine.Object.FindObjectsByType<WindZone>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            int zoneCount = mobileWindZones.Length;
            originalWindMain = new float[zoneCount];
            originalWindTurbulence = new float[zoneCount];
            originalWindPulseMagnitude = new float[zoneCount];
            originalWindPulseFrequency = new float[zoneCount];
            for (int i = 0; i < zoneCount; i++)
            {
                WindZone zone = mobileWindZones[i];
                if (zone == null) continue;
                if (zone == foliageWindZone && zone.mode == WindZoneMode.Directional)
                {
                    // Keep the authored breeze. SpeedTree prefab LODs budget its vertex work.
                    mobileWindZones[i] = null;
                    continue;
                }
                originalWindMain[i] = zone.windMain;
                originalWindTurbulence[i] = zone.windTurbulence;
                originalWindPulseMagnitude[i] = zone.windPulseMagnitude;
                originalWindPulseFrequency[i] = zone.windPulseFrequency;
                if (!Mathf.Approximately(zone.windMain, 0f) ||
                    !Mathf.Approximately(zone.windTurbulence, 0f) ||
                    !Mathf.Approximately(zone.windPulseMagnitude, 0f))
                    suppressedWindZones++;
                zone.windMain = 0f;
                zone.windTurbulence = 0f;
                zone.windPulseMagnitude = 0f;
                zone.windPulseFrequency = 0f;
            }
            Debug.Log("AARIS_ANDROID_LOW_RAM_VEGETATION gpu=" +
                      SystemInfo.graphicsDeviceName + " tiles=" + count +
                      " grass_wind_disabled=" + suppressedGrassTiles +
                      " wind_zones_disabled=" + suppressedWindZones +
                      " details_max_m=" + (appliedMeadow ? AarisMobileWorldBudget.PressureDetails :
                          AarisMobileWorldBudget.WideDetails) +
                      " trees_max_m=" + AarisMobileWorldBudget.WideTrees +
                      " tree_billboards_m=85 tree_full_lod_cap=" +
                      LowMemoryFullLodTreeLimit +
                      " render_scale=" + androidPipeline.renderScale +
                      " cascades=" + androidPipeline.shadowCascadeCount);
        }

        private void UpdateGroundView()
        {
            var temporary = temporaryWorldBudget;
            bool pastGrace = temporary != null && Time.unscaledTime >= flightResolutionUntil;
            if (pastGrace && worldPressure.Heavy && Time.timeScale > 0f &&
                startupDrop != null && startupDrop.HasLanded)
                temporary.EndFlightPreview();
            // Tier zero can be ready on all tiles before the shader fade
            // finishes. Keep advancing it when distance pressure clears.
            bool manageRange = pastGrace && (worldPressure.LimitDistantWork ||
                temporary.GroundRangeTier > 0 || temporary.GroundGrassPending);
            bool ground = (worldPressure.LimitDistantWork || AarisChunkHlodGroup.Limited || manageRange) &&
                Time.timeScale > 0f &&
                startupDrop != null && startupDrop.HasLanded && scopedViewPlayer != null;
            Camera camera = ground ? scopedViewPlayer.AimCamera : null;
            bool wide = camera != null && camera.isActiveAndEnabled && !camera.orthographic &&
                camera.fieldOfView >= 50f && scopedViewPlayer.AimLookScale >= .95f;
            // Keep the skyline in the final view even under sustained load.
            // Only offscreen exclusions can wait behind other recovery work.
            // Flight, zoom and an unknown camera always restore immediately.
            bool hideDistant = worldPressure.LimitDistantWork && wide;
            bool holdGrowth = worldPressure.RecoveryBlocked || AarisMobileStreamingFrameGate.CameraTurning;
            if (wide && !hideDistant && AarisChunkHlodGroup.Limited &&
                (holdGrowth || worldBudgetWorkFrame == Time.frameCount ||
                 (worldBudget ?? temporary)?.TargetSettling == true ||
                 (temporary != null && temporary.GroundRangeTier > 0) || !TryClaimWorldBudgetWork(true)))
            {
                hideDistant = true;
                worldPressure.DeferRecovery();
            }
            AarisChunkHlodGroup.LimitOutsideView(hideDistant ? camera : null);
            if (!manageRange || Time.timeScale <= 0f) return;
            int tier = wide ? (worldPressure.Critical ? 2 : worldPressure.LimitDistantWork ? 1 : 0) : 0;
            // A lens change must preserve visibility immediately. Ordinary
            // recovery waits for a separate frame from terrain or target growth.
            if (wide && tier < temporary.GroundRangeTier)
            {
                if (holdGrowth || temporary.TargetSettling ||
                    worldBudgetWorkFrame == Time.frameCount ||
                    !TryClaimWorldBudgetWork(true))
                {
                    worldPressure.DeferRecovery();
                    return;
                }
                tier = temporary.GroundRangeTier - 1;
            }
            temporary.SetGroundRangeTier(tier, paceGrowth: wide);
        }

        // Only rank an admitted growth step. Use the last presented lens
        // pose, since the player places this frame's camera later in LateUpdate.
        private int PreferredFoliageTile(Camera camera, int desired)
        {
            if (foliageFootprints == null || camera == null || !camera.isActiveAndEnabled ||
                camera.orthographic) return 0;
            // Wide recovery restores the 55-85 m billboard band. A scope
            // opens a more distant tree band, sometimes across a terrain seam.
            float distance = 70f;
            if (desired > scopedVegetationTier)
            {
                const float wide = AarisMobileWorldBudget.WideTrees;
                distance = .5f * (ScopedVegetationDistance(wide, float.PositiveInfinity, scopedVegetationTier) +
                    ScopedVegetationDistance(wide, float.PositiveInfinity, desired));
            }
            Transform view = camera.transform;
            Vector3 eye = view.position, forward = view.forward;
            float x = eye.x + forward.x * distance, z = eye.z + forward.z * distance;
            for (int i = 0; i < foliageFootprints.Length; ++i)
            {
                Vector4 bounds = foliageFootprints[i];
                if (x >= bounds.x && x < bounds.z && z >= bounds.y && z < bounds.w) return i;
            }
            return 0;
        }

        private void LateUpdate()
        {
            // Delta in the next Update belongs to the view submitted now.
            // Wait for the flight controller and input events to finish Update.
            // InPlane is also the initial enum value behind the boarding mask.
            frameInterval.PresentedPhase = startupDrop != null && startupDrop.RouteReady
                ? startupDrop.Phase : (AarisOfflineDrop.DropPhase?)null;
            UpdateGroundView();
            // Run before the idle, turn and scope polling gates. A paused or
            // stationary camera needs no repeated terrain property writes.
            (worldBudget ?? temporaryWorldBudget)?.SetSprintScale(
                !highView && scopedViewPlayer != null ? scopedViewPlayer.SprintTreeScale : 1f);
            // The scope can use baked silhouettes immediately, even when
            // a swipe or shot temporarily defers native terrain expansion.
            if (AarisDistantGrass.Available)
                AarisDistantGrass.SetScopeCamera(!highView && scopedViewPlayer != null &&
                    scopedViewPlayer.AimPresentation > 0f ? scopedViewPlayer.AimCamera : null);
            if (worldBudget == null || Time.timeScale <= 0f) return;
            bool busy = worldPressure.Heavy;
            bool critical = worldPressure.Critical;
            bool meadow = AarisDistantGrass.Available;
            bool compactGrass = worldPressure.CompactGround && !highView && meadow;
            if (scopedVegetationTier == 0)
                worldBudget.BlendWideGrass(compactGrass, appliedCompactGrass || vegetationRecoveryPending);
            compactGrass &= worldBudget.CompactGrassReady;
            bool profileChanged = busy != appliedBusyView || compactGrass != appliedCompactGrass ||
                highView != appliedHighView || critical != appliedCriticalView || meadow != appliedMeadow;
            bool changed = vegetationRecoveryPending || profileChanged;
            float now = Time.unscaledTime;
            // An aim begun just after an idle poll used to wait up to
            // 160 ms before even requesting the first tile. The stored
            // shoulder blend needs no camera query while walking normally.
            if (!changed && scopedVegetationTier == 0)
            {
                if (AarisMobileStreamingFrameGate.CameraTurning) return;
                if (now < nextScopedViewCheck && (!scopedVegetationRangeAvailable ||
                    scopedViewPlayer == null || scopedViewPlayer.AimPresentation <= 0f)) return;
            }
            int desired = 0;
            Camera camera = scopedViewPlayer != null ? scopedViewPlayer.AimCamera : null;
            if (scopedVegetationRangeAvailable && !highView && camera != null && camera.isActiveAndEnabled && !camera.orthographic &&
                !AarisAndroidThermalGovernor.SuspendSpeculativePrefetch)
            {
                float zoom = scopedViewPlayer.AimLookScale;
                if (zoom < 0.68f)
                    desired = ScopedVegetationTier(zoom, camera.fieldOfView, camera.aspect,
                        scopedVegetationTier);
            }
            // On release the animated lens stays narrow for several frames.
            // Keep existing coverage until its normal exit threshold, but do
            // not start or continue growing tiles for an abandoned sight.
            bool releasing = desired != 0 && !scopedViewPlayer.AimRequested;
            if (releasing && desired > scopedVegetationTier) desired = scopedVegetationTier;
            // Poll the wide view slowly, but retry a blocked narrow lens on
            // the next frame. Recompute the tier in case the player unscopes.
            if (desired == 0) nextScopedViewCheck = now + 0.16f;
            if (!changed && desired == scopedVegetationTier)
            {
                if (desired != 0 && !releasing)
                    worldBudget.AdvanceGrassRange(ScopedVegetationDistance(
                        AarisMobileWorldBudget.WideDetails, float.PositiveInfinity, desired));
                return;
            }
            // Growing the native view is optional work. Shrink immediately
            // when the scope closes, the frustum widens or the phone heats up.
            // Finish a pressure transition before admitting a zoom expansion.
            bool retarget = vegetationRecoveryPending && !profileChanged &&
                scopedVegetationTier == 1 && desired == 2;
            if (changed && desired > scopedVegetationTier) desired = scopedVegetationTier;
            // Light swipes mark a turn without taking the interaction slot.
            // Hold the first tile to the same turn rule as the remaining ones.
            if (desired > scopedVegetationTier &&
                (worldBudget.ExpandedThisFrame || AarisMobileStreamingFrameGate.CameraTurning)) return;
            if (desired > scopedVegetationTier &&
                !TryClaimWorldBudgetWork(false)) return;
            bool recovering = vegetationRecoveryPending || (appliedBusyView && !busy) ||
                (appliedHighView && !highView) || (appliedCriticalView && !critical) ||
                (appliedCompactGrass && !compactGrass) || (appliedMeadow && !meadow);
            // A narrow lens can request its first tile on a slow frame. Give
            // the remaining tiles the same chance or the first stays alone
            // forever at 15-20 FPS and the shared fade never reaches the scope.
            bool allowRecovery = !recovering;
            if (recovering && !releasing && !worldBudget.TerrainRecoveryPending && !worldBudget.ExpandedThisFrame &&
                (desired != 0 || !worldPressure.RecoveryBlocked) && !AarisMobileStreamingFrameGate.CameraTurning)
            {
                // The lens can pass the medium tier before its fourth tile.
                // Only a fresh speculative grant can promote the target. If
                // denied, the original medium continuation remains eligible.
                if (retarget && !worldPressure.RecoveryBlocked && worldBudgetWorkFrame != Time.frameCount &&
                    TryClaimWorldBudgetWork(false))
                {
                    desired = 2;
                    allowRecovery = true;
                }
                else allowRecovery = TryClaimWorldBudgetWork(true);
            }
            if (!allowRecovery)
            {
                worldPressure.DeferRecovery();
                // The previous pass already applied every contraction. While
                // this same lens and profile are waiting for a growth slot,
                // retain the retry without walking the terrain array again.
                if (!profileChanged && desired == scopedVegetationTier) return;
            }
            int firstTile = allowRecovery && !highView && (desired > scopedVegetationTier ||
                (recovering && desired == 0 && !busy)) ? PreferredFoliageTile(camera, desired) : 0;
            scopedVegetationTier = desired;
            vegetationRecoveryPending = false;
            // Remember contractions even if another range could not grow.
            // Otherwise a second overload midway through a recovery can
            // leave all four tiles permanently shortened when it clears.
            // Pending growth is tracked per target below.
            appliedHighView = highView;
            appliedBusyView = busy;
            appliedCriticalView = critical;
            appliedCompactGrass = compactGrass;
            appliedMeadow = meadow;
            // A single recovery used to expand all four terrain tiles at
            // once on descent and after pressure cleared in a dense forest.
            // Give one tile the growth slot. Shrinks still apply to every tile,
            // and a skipped or externally controlled tile cannot block the rest.
            bool grewTile = false;
            for (int pass = 0; pass < mobileFoliageTiles.Length; pass++)
            {
                // Move one tile to the front without reordering the remaining
                // tiles or their ownership snapshots. Still visit every shrink.
                int i = pass == 0 ? firstTile : pass <= firstTile ? pass - 1 : pass;
                Terrain tile = mobileFoliageTiles[i];
                if (tile == null) continue;
                bool allowGrowth = allowRecovery && !grewTile;
                float trees = ScopedVegetationDistance(AarisMobileWorldBudget.WideTrees, originalTreeDistances[i], desired);
                // Preserve the narrow view's visibility. Only trim the wide
                // view, leaving collision data and baked trees untouched.
                if (desired == 0 && (busy || highView))
                    trees = Mathf.Min(trees, busy ? AarisMobileWorldBudget.BusyTrees : AarisMobileWorldBudget.HighTrees);
                if (!allowGrowth)
                {
                    vegetationRecoveryPending |= trees > appliedTreeDistances[i];
                    trees = Mathf.Min(trees, appliedTreeDistances[i]);
                }
                if (!Mathf.Approximately(trees, appliedTreeDistances[i]) &&
                    Mathf.Approximately(tile.treeDistance, appliedTreeDistances[i]))
                {
                    grewTile |= trees > appliedTreeDistances[i];
                    tile.treeDistance = trees;
                    appliedTreeDistances[i] = trees;
                }
                // Count only near geometry. Preserve distant silhouettes,
                // wind, native colliders and the existing scoped view.
                float billboards = Mathf.Min(originalBillboardDistances[i],
                    desired == 0 && (busy || highView) ? (critical ? 40f : 55f) : 85f);
                if (!allowGrowth)
                {
                    vegetationRecoveryPending |= billboards > appliedBillboardDistances[i];
                    billboards = Mathf.Min(billboards, appliedBillboardDistances[i]);
                }
                if (!Mathf.Approximately(billboards, appliedBillboardDistances[i]) &&
                    Mathf.Approximately(tile.treeBillboardDistance, appliedBillboardDistances[i]))
                {
                    grewTile |= billboards > appliedBillboardDistances[i];
                    tile.treeBillboardDistance = billboards;
                    appliedBillboardDistances[i] = billboards;
                }
                float details = ScopedVegetationDistance(AarisMobileWorldBudget.WideDetails, originalDetailDistances[i], desired);
                // All painted details reach zero by 40 m with the baked
                // layer. Avoid submitting a 40–48 m ring of collapsed
                // native meshes every frame. Preserve both scoped ranges.
                if (desired == 0 && (busy || highView || meadow))
                    details = Mathf.Min(details, compactGrass ? AarisMobileWorldBudget.CompactDetails :
                        AarisMobileWorldBudget.PressureDetails);
                if (!allowGrowth)
                {
                    vegetationRecoveryPending |= details > appliedDetailDistances[i];
                    details = Mathf.Min(details, appliedDetailDistances[i]);
                }
                if (!Mathf.Approximately(details, appliedDetailDistances[i]) &&
                    Mathf.Approximately(tile.detailObjectDistance, appliedDetailDistances[i]))
                {
                    grewTile |= details > appliedDetailDistances[i];
                    tile.detailObjectDistance = details;
                    appliedDetailDistances[i] = details;
                }
            }
            // Do not expose the seam between a newly grown and a waiting tile.
            if (!vegetationRecoveryPending || desired == 0)
                worldBudget.AdvanceGrassRange(ScopedVegetationDistance(
                    AarisMobileWorldBudget.WideDetails, float.PositiveInfinity, desired), allowGrowth: !releasing);
        }

        // Android rounds requested FPS down to a divisor of the display rate.
        // For example, a 90 Hz screen requested at 60 FPS actually paces at
        // 45 FPS, so measuring its 22 ms frames against 16.7 ms would wrongly
        // blur the world even though the GPU is meeting the device's pacing.
        private static float EffectiveAndroidTargetFps(int requestedFps)
        {
            if (requestedFps <= 0) return 30f; // Android's -1 default.
            float refreshHz = (float)Screen.currentResolution.refreshRateRatio.value;
            // Invalid display timings must never propagate NaN through the
            // GPU/frame governor or trigger an accidental quality reduction.
            if (float.IsNaN(refreshHz) || float.IsInfinity(refreshHz) ||
                refreshHz < 1f) return requestedFps;
            int divisor = Mathf.Max(1, Mathf.CeilToInt(refreshHz / requestedFps));
            // Android displays may report 90.0001 rather than exactly 90 Hz.
            // Without this precision guard, a 30-FPS request is incorrectly
            // budgeted at 22.5 FPS (4 refresh intervals instead of 3).
            // Tolerate only 0.05 Hz of clock reporting noise; do not round
            // legitimate non-divisor refresh modes such as 59.94 Hz.
            int nearestDivisor = Mathf.RoundToInt(refreshHz / requestedFps);
            if (nearestDivisor >= 1 &&
                Mathf.Abs(refreshHz - nearestDivisor * requestedFps) <= 0.05f)
                divisor = nearestDivisor;
            return refreshHz / divisor;
        }

        // Two sustained slow windows to lower GPU fill cost, four stable windows
        // to recover detail. Outlier hitches (asset loads, GC, OS scheduling)
        // must not blur the image when most frames still meet the budget.
        private void TuneAndroidResolution(Sample sample)
        {
            if (androidPipeline == null || !adaptiveAndroidResolution) return;
            // The generic 0.84 floor / native-resolution recovery would undo
            // the fixed 0.80 Adreno budget and cause avoidable target resizing.
            if (fixedAndroidRenderSettings.Applied) return;
            // A flight/severe cap or another controller currently owns the
            // target. Measurements at that scale cannot justify a resize of
            // the normal ground view. Resume with fresh consecutive windows.
            if (!Mathf.Approximately(androidPipeline.renderScale, lastAppliedRenderScale))
            {
                slowIntervals = steadyIntervals = 0;
                adaptiveRecoveryPending = false;
                sample.renderScale = androidPipeline.renderScale;
                return;
            }
            int targetFps = Application.targetFrameRate;
            if (targetFps <= 0) return;
            float effectiveFps = EffectiveAndroidTargetFps(targetFps);
            // Android can change display refresh during play (e.g. 90 Hz to
            // 60 Hz). Never combine consecutive slow windows measured against
            // different frame budgets or blur the world on the transition.
            if (lastTargetFps != targetFps ||
                Mathf.Abs(lastEffectiveTargetFps - effectiveFps) > 0.5f)
            {
                lastTargetFps = targetFps;
                lastEffectiveTargetFps = effectiveFps;
                slowIntervals = steadyIntervals = 0;
                adaptiveRecoveryPending = false;
                // Old ring-buffer frames were paced against another budget.
                // Refill from the new refresh mode before making a decision.
                frameIndex = frameCount = 0;
                sample.renderScale = androidPipeline.renderScale;
                return;
            }
            float budgetMs = 1000f / effectiveFps;
            bool thermalWarning = AarisAndroidThermalGovernor.ModerateThermalPressure ||
                AarisAndroidThermalGovernor.SuspendSpeculativePrefetch;
            bool sustainedGpuPressure = sample.gpuTimingSamples >= 4 &&
                sample.gpuLimitedSamples >= 3 &&
                sample.gpuLimitedSamples >= sample.cpuLimitedSamples * 2;
            // Ease GPU load before severe throttling only when timing samples
            // agree that resolution is the relevant lever.
            bool nearingThermalLimit = thermalWarning && sustainedGpuPressure &&
                sample.meanGpuFrameMs >= budgetMs * 0.82f;
            if (nearingThermalLimit || (sample.p95FrameMs > budgetMs * 1.20f &&
                sample.p75FrameMs > budgetMs * 1.06f))
            {
                slowIntervals++;
                steadyIntervals = 0;
                adaptiveRecoveryPending = false;
            }
            else if (!thermalWarning && sample.p95FrameMs < budgetMs * 1.08f &&
                     sample.p99FrameMs < budgetMs * 1.40f)
            {
                steadyIntervals++;
                slowIntervals = 0;
            }
            else
            {
                slowIntervals = steadyIntervals = 0;
                adaptiveRecoveryPending = false;
            }

            float current = androidPipeline.renderScale;
            float floor = Mathf.Min(originalRenderScale,
                Mathf.Max(0.82f, Mathf.Clamp(minimumAndroidRenderScale, 0.65f, 1f)));
            if (slowIntervals >= 2)
            {
                bool reliableTimings = sample.gpuTimingSamples >= 4;
                bool measuredCpuBound = reliableTimings &&
                    sample.cpuLimitedSamples >= 3 &&
                    sample.cpuLimitedSamples >= sample.gpuLimitedSamples * 2;
                bool measuredGpuBound = reliableTimings &&
                    sample.gpuLimitedSamples >= 3 &&
                    sample.gpuLimitedSamples >= sample.cpuLimitedSamples * 2;
                // CPU-bound or mixed workloads should not lose clarity.
                if (measuredCpuBound || (reliableTimings && !measuredGpuBound))
                {
                    slowIntervals = 0;
                    sample.renderScale = androidPipeline.renderScale;
                    return;
                }
                if (!reliableTimings)
                {
                    // No GPU timer: only a small fallback reduction after
                    // three slow windows, to preserve legibility and detail.
                    if (slowIntervals < 3) return;
                    floor = Mathf.Max(floor, originalRenderScale * 0.92f);
                }
                float reduced = Mathf.Max(floor, current - 0.05f);
                if (reduced < current - 0.001f) ApplyAdaptiveScale(reduced);
                slowIntervals = 0;
            }
            else if (steadyIntervals >= 4)
            {
                float recovered = Mathf.Min(originalRenderScale, current + 0.025f);
                // Record already owns a diagnostic frame. Retain the decision
                // and resize on a later admitted native-work frame instead of
                // combining target growth with profiler/JSON work.
                if (recovered > current + 0.001f) adaptiveRecoveryPending = true;
                else steadyIntervals = 0;
            }
            sample.renderScale = androidPipeline.renderScale;
        }

        private void TryRecoverAndroidResolution()
        {
            if (!adaptiveRecoveryPending) return;
            // A recovery delayed by input/imports can outlive its supporting
            // healthy window. New pressure or another owner invalidates that
            // decision; it needs fresh healthy samples before trying again.
            if (Time.timeScale <= 0f || androidPipeline == null || !adaptiveAndroidResolution || fixedAndroidRenderSettings.Applied ||
                Application.targetFrameRate != lastTargetFps ||
                Mathf.Abs(1f / AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds() - lastEffectiveTargetFps) > 0.5f ||
                !Mathf.Approximately(androidPipeline.renderScale, lastAppliedRenderScale) ||
                worldPressure.Heavy || worldPressure.Severe || highView || Time.unscaledTime < flightResolutionUntil ||
                AarisAndroidThermalGovernor.ModerateThermalPressure || AarisAndroidThermalGovernor.SuspendSpeculativePrefetch ||
                lowMemoryPending || criticalAssetCleanupPending || AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress)
            {
                adaptiveRecoveryPending = false;
                steadyIntervals = 0;
                return;
            }
            float recovered = Mathf.Min(originalRenderScale, androidPipeline.renderScale + 0.025f);
            if (recovered <= androidPipeline.renderScale + 0.001f)
            {
                adaptiveRecoveryPending = false;
                steadyIntervals = 0;
                return;
            }
            if (!TryClaimWorldBudgetWork(true)) return;
            ApplyAdaptiveScale(recovered);
            adaptiveRecoveryPending = false;
            steadyIntervals = 0;
        }

        private void ApplyAdaptiveScale(float scale)
        {
            if (temporaryWorldBudget == null) androidPipeline.renderScale = scale;
            else if (!temporaryWorldBudget.TrySetAdaptiveScale(scale)) return;
            lastAppliedRenderScale = scale;
        }
#endif

        internal static int ScopedVegetationTier(float zoom, float verticalFov, float aspect,
            int currentTier)
        {
            if (!(zoom > 0f && zoom < 1f) || !(aspect > 0f) ||
                float.IsInfinity(aspect) || !(verticalFov > 0f && verticalFov < 179f))
                return 0;
            float currentTangent = Mathf.Tan(verticalFov * 0.5f * Mathf.Deg2Rad) * aspect;
            float wideAngle = Mathf.Atan(currentTangent / zoom);
            if (!(wideAngle > 0f)) return 0;
            float visibleAngle = Mathf.Atan(currentTangent) / wideAngle;
            // Angle times radius squared bounds the ground sector area.
            // The wider exit thresholds still fit the wide-view envelope:
            // .67 * 1.2² < 1 and .49 * (850 / 600)² < 1.
            if (visibleAngle <= (currentTier == 2 ? 0.49f : 0.45f)) return 2;
            return visibleAngle <= (currentTier >= 1 ? 0.67f : 0.64f) ? 1 : 0;
        }

        internal static float ScopedVegetationDistance(float wideView, float authored, int tier)
        {
            float multiplier = tier == 2 ? AarisMobileWorldBudget.MaxScopeMultiplier : tier == 1 ? 1.2f : 1f;
            return Mathf.Min(authored, wideView * multiplier);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void FixedUpdate()
        {
            physicsStepsBeforeRender++;
        }
#endif

        private void Update()
        {
            float weatherStep = resumeLandscapeWind || Time.timeScale <= 0f ? 0f : Time.deltaTime;
            landscapeWind?.Advance(weatherStep);
            AarisFoliageReactions.Advance(weatherStep);
            resumeLandscapeWind = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Count catch-up steps actually run between two rendered frames.
            // A zero is normal; a burst helps distinguish physics overload.
            int physicsTicks = physicsStepsBeforeRender;
            physicsStepsBeforeRender = 0;
            fixedStepsInWindow += physicsTicks;
            if (physicsTicks > peakFixedStepsInWindow)
                peakFixedStepsInWindow = physicsTicks;
            // This component runs before optional streamers (execution order
            // -300). Fence a burst of three or more completed physics ticks
            // against model integration, without changing the fixed step,
            // collider fidelity, terrain, vegetation or render resolution.
            AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(physicsTicks);
            SampleMobileFrameTiming();
#endif
            float dt = Time.unscaledDeltaTime;
            if (dt > 0)
            {
                frameTimes[frameIndex] = dt;
                frameIndex = (frameIndex + 1) % frameTimes.Length;
                frameCount = Mathf.Min(frameCount + 1, frameTimes.Length);
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            ObserveWorldFrame(dt);
            UpdateGroundCadence(dt);
            TryRecoverAndroidResolution();
            frameInterval.Add(dt);
            // Record real multi-second frames for field triage without doing disk
            // I/O on the game thread. Rate-limit bursts after app resume.
            if (dt >= 0.75f && Time.unscaledTime >= nextLongFrameReportAt)
            {
                nextLongFrameReportAt = Time.unscaledTime + 5f;
                // Capture the event without measuring/serializing on the same
                // overloaded frame. The frame-time ring already holds dt.
                frameStallReportPending = true;
                frameStallObservedFrame = Time.frameCount;
            }
#endif
            // Observe completion without waiting for AsyncOperation on the
            // render thread. Report once, not every frame or every sample.
            if (assetUnloadStartedRealtime >= 0f && unloading != null && unloading.isDone)
            {
                lastAssetUnloadElapsedMs = Mathf.Max(0f,
                    (Time.realtimeSinceStartup - assetUnloadStartedRealtime) * 1000f);
                assetUnloadStartedRealtime = -1f;
                assetUnloadCompletedCount++;
#if UNITY_ANDROID && !UNITY_EDITOR
                // The completion frame is already paying for Unity's native
                // asset reclamation. Keep telemetry from adding profiler
                // queries, JSON serialization and a background task to it.
                assetUnloadCompletionReportPending = true;
                assetUnloadCompletionObservedFrame = Time.frameCount;
#else
                Record("asset-unload-complete");
#endif
            }
            bool receivedLowMemory = lowMemoryPending;
            if (lowMemoryPending)
            {
                lowMemoryPending = false;
                criticalAssetCleanupPending = true;
#if UNITY_ANDROID && !UNITY_EDITOR
                // Reclaim inactive pooled 3D/physics roots before requesting
                // Unity's unused-asset pass. Active grenades keep their
                // original lifetime/appearance and gameplay behavior.
                AarisOfflineFragGrenade.ReleaseInactivePooledGrenades();
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
                lowMemoryReportPending = true;
                lowMemoryReportObservedFrame = Time.frameCount;
#endif
            }
            if (criticalAssetCleanupPending)
            {
                // Keep Unity's critical-memory cleanup. Never force GC or
                // block for completion; repeated signals honor cooldown. An
                // earlier proactive pass may predate this signal's pool trim,
                // so genuine critical escalation keeps its separate priority.
                if (Time.unscaledTime >= unloadAfter && (unloading == null || unloading.isDone) &&
                    !AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress)
                {
                    assetUnloadStartedRealtime = Time.realtimeSinceStartup;
                    unloading = Resources.UnloadUnusedAssets();
#if UNITY_ANDROID && !UNITY_EDITOR
                    // Critical-memory reclamation takes priority over optional
                    // scene hierarchies and cosmetic asset imports. Other
                    // streamers retry without dropping authored content.
                    AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(unloading);
                    // This pass also covers every additive scene retired before
                    // it started, so do not schedule a redundant proactive scan.
                    AarisMobileStreamingFrameGate.ClearRetiredAdditiveSceneSignals();
                    proactiveAssetCleanupPending = false;
                    proactiveAssetCleanupAfter =
                        Time.unscaledTime + ProactiveAssetCleanupCooldownSeconds;
#endif
                    assetUnloadStartedCount++;
                    unloadAfter = Time.unscaledTime + 30;
                    criticalAssetCleanupPending = false;
                }
                else if (receivedLowMemory)
                    // Count deferred notification cohorts, not every retry frame.
                    assetUnloadSuppressedCount++;
            }
#if !UNITY_ANDROID || UNITY_EDITOR
            if (receivedLowMemory) Record("low-memory");
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            // SceneManager.UnloadSceneAsync destroys scene objects but Unity 6
            // explicitly retains regular assets. Only sample Android memory
            // pressure at low frequency, and only queue a reclaim when at least
            // one owned additive scene has actually retired.
            // With no retired scene there is no proactive reclamation work.
            // Do not make Android JNI/binder memory queries at cold start or
            // during stationary play just to discard their result. Critical
            // Application.lowMemory handling above remains unconditional.
            if (AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount > 0 &&
                AarisMobileStreamingFrameGate.IsConstrainedDevice() &&
                AarisAndroidMemoryPressure.TrySample(out bool memoryPressure))
            {
                proactiveAssetCleanupPending =
                    memoryPressure && AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount > 0;
            }

            if (proactiveAssetCleanupPending &&
                // A pending JNI worker or app pause can outlive the last
                // positive sample while an earlier frame gate denied work.
                // Retained intent alone is not current memory-pressure proof.
                AarisAndroidMemoryPressure.RecentPressure &&
                AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount > 0 &&
                AarisMobileStreamingFrameGate.LastAdditiveSceneRetirementAt >= 0f &&
                Time.unscaledTime - AarisMobileStreamingFrameGate.LastAdditiveSceneRetirementAt >=
                    SceneRetirementCalmSeconds &&
                Time.unscaledTime >= proactiveAssetCleanupAfter &&
                (unloading == null || unloading.isDone) &&
                Time.smoothDeltaTime > 0f &&
                Time.smoothDeltaTime <=
                    AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds() * 1.08f &&
                AarisMobileStreamingFrameGate.TryClaimUnusedAssetCleanupFrame())
            {
                assetUnloadStartedRealtime = Time.realtimeSinceStartup;
                unloading = Resources.UnloadUnusedAssets();
                AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(unloading);
                assetUnloadStartedCount++;
                AarisMobileStreamingFrameGate.ClearRetiredAdditiveSceneSignals();
                proactiveAssetCleanupPending = false;
                proactiveAssetCleanupAfter =
                    Time.unscaledTime + ProactiveAssetCleanupCooldownSeconds;
            }

            // Avoid two diagnostic snapshots in the same frame. If a low-memory
            // notification or stall already recorded evidence, retry next
            // frame without losing the completion event or its counters.
            if (assetUnloadCompletionReportPending &&
                Time.frameCount != assetUnloadCompletionObservedFrame &&
                CanRecordPeriodicDiagnostics())
            {
                assetUnloadCompletionReportPending = false;
                Record("asset-unload-complete");
            }
            // Critical-memory cleanup gets the entire notification frame.
            // Keep the event queued if a prior snapshot used this frame, so
            // completion diagnostics and low-memory evidence both survive.
            if (lowMemoryReportPending &&
                Time.frameCount != lowMemoryReportObservedFrame &&
                CanRecordPeriodicDiagnostics())
            {
                lowMemoryReportPending = false;
                Record("low-memory");
            }
            // Urgent stall evidence has priority over optional cold-start
            // telemetry. Use the shared frame gate so a native import or
            // cleanup never lands on the same rendered frame as the snapshot.
            if (frameStallReportPending &&
                Time.frameCount != frameStallObservedFrame &&
                CanRecordPeriodicDiagnostics())
            {
                frameStallReportPending = false;
                Record("frame-stall");
            }
            // Do not walk four native TerrainData tiles on the first scene
            // frame. Reserve an admitted nonessential slot after startup and
            // report it in a different frame so the scan and JSON never stack.
            if (terrainAuditPending && Time.unscaledTime - startupTime >= 2f &&
                CanRecordPeriodicDiagnostics())
            {
                terrainAuditPending = false;
                // The shared gate reserves this frame on budget Android; the
                // local marker also protects fast devices from other reports.
                lastDiagnosticFrame = Time.frameCount;
                AuditNativeTerrain();
                terrainAuditReportPending = true;
            }
            if (terrainAuditReportPending && CanRecordPeriodicDiagnostics())
            {
                terrainAuditReportPending = false;
                Record("terrain-render-audit");
            }
            if (previousProcessExitReportPending && CanRecordPeriodicDiagnostics())
            {
                previousProcessExitReportPending = false;
                Record("previous-process-exit");
            }
            if (startupReportPending && Time.unscaledTime - startupTime >= 0.5f &&
                CanRecordPeriodicDiagnostics())
            {
                startupReportPending = false;
                Record("start");
            }
            // The regular 15-second ring no longer contains the opening frames.
            // Keep three bounded snapshots for comparing cold and warm launches.
            if (startupSampleIndex < 3)
            {
                float seconds = Time.unscaledTime - startupTime;
                float threshold = startupSampleIndex == 0 ? 1f : startupSampleIndex == 1 ? 3f : 8f;
                // A failed due check must not reserve the streamer's slot.
                if (seconds >= threshold && CanRecordPeriodicDiagnostics())
                {
                    startupSampleIndex++;
                    Record("startup");
                }
            }
#endif
            if (Time.unscaledTime >= sampleAt && CanRecordPeriodicDiagnostics())
            {
                Record("sample");
                sampleAt = Time.unscaledTime + ReportInterval;
            }
        }

        private bool CanRecordPeriodicDiagnostics()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // An urgent event or earlier startup snapshot already used this
            // frame. Keep periodic evidence pending until the next frame,
            // rather than scheduling another profiler/JSON/IO task now.
            // Both notification and native-unload completion frames are
            // reserved for reclamation, even if no report ran on them.
            return Time.frameCount != lastDiagnosticFrame &&
                   Time.frameCount != lowMemoryReportObservedFrame &&
                   Time.frameCount != assetUnloadCompletionObservedFrame &&
                   AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame();
#else
            return true;
#endif
        }

        private void OnLowMemory()
        {
            lowMemoryPending = true;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Stop optional streaming as soon as the OS notification arrives,
            // not only after this component eventually begins asset cleanup
            // in Update (which may run after other streamers).
            AarisMobileStreamingFrameGate.ReserveLowMemoryNotificationFrame();
#endif
        }
        private void OnApplicationFocus(bool focused)
        {
            // Android may regain focus after a system overlay without pause.
            // Reset stale frame-time samples before the next quality decision.
            if (focused) OnApplicationPause(false);
        }
        private void OnApplicationPause(bool paused)
        {
            resumeLandscapeWind = true;
            if (!paused)
            {
                // Reset the complete frame window before its Android timing
                // classification so no pre-background interval survives.
                frameIndex = frameCount = 0;
                sampleAt = Time.unscaledTime + ReportInterval;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            worldPressure.ResetWindow();
            framePacing.ResetWindow();
            worldBudgetWorkFrame = -1;
            adaptiveRecoveryPending = false;
            SetCpuOnlyFrameTimingPaused(ref cpuOnlyFrameRecorder, paused);
            AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
            latestCpuOnlyFrameMs = -1f;
            cpuOnlyTimingSamples = 0;
            if (!paused)
            {
                frameInterval.Reset(GC.CollectionCount(0));
                // Discard only reported history. FixedUpdate ticks awaiting
                // this Update still need to fence optional streaming.
                peakFixedStepsInWindow = fixedStepsInWindow = 0;
                slowIntervals = steadyIntervals = 0;
                // Android background time and stale GPU/CPU classifications do
                // not belong to the next post-resume render-quality window.
                timingFrameCounter = timingSamples = gpuLimitedSamples = cpuLimitedSamples = 0;
                gpuFrameTimeTotalMs = cpuMainTimeTotalMs = cpuRenderTimeTotalMs = 0d;
            }
#endif
            if (paused) Record("pause");
        }
        private void OnApplicationQuit() { Record("quit"); }
        private void OnDestroy()
        {
            Application.lowMemory -= OnLowMemory;
            Application.logMessageReceived -= OnLog;
            diagnosticWriter.EndSession(diagnosticSession);
#if UNITY_ANDROID && !UNITY_EDITOR
            DisposeCpuOnlyFrameRecorder(ref cpuOnlyFrameRecorder);
#endif
            // Restore only properties still holding the values that we set.
            // Other water/quality controllers retain their later changes.
            if (oceanShadowRenderer != null)
            {
                if (changedOceanCasting &&
                    oceanShadowRenderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off)
                    oceanShadowRenderer.shadowCastingMode = originalOceanCasting;
                if (changedOceanReceiving && !oceanShadowRenderer.receiveShadows)
                    oceanShadowRenderer.receiveShadows = originalOceanReceiving;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Undo only our own change. Other subsystems might deliberately
            // customize the log stack trace policy while this scene is alive.
            if (infoLogStackTraceOverridden &&
                Application.GetStackTraceLogType(LogType.Log) == StackTraceLogType.None)
                Application.SetStackTraceLogType(LogType.Log, previousInfoLogStackTrace);
            // Global Time settings persist across scene switches; do not undo
            // a later override from another active quality controller.
            if (modifiedMaximumDeltaTime &&
                Mathf.Approximately(Time.maximumDeltaTime, appliedMaximumDeltaTime))
                Time.maximumDeltaTime = originalMaximumDeltaTime;
            // URP pipeline assets and QualitySettings survive scene reloads.
            // Restore only values still owned by this instance; avoid undoing
            // a deliberate change made by another quality controller.
            temporaryWorldBudget?.Restore();
            worldBudget?.Restore();
            if (priorWorldTarget > 30 && Application.targetFrameRate == 30)
                Application.targetFrameRate = priorWorldTarget;
            fixedAndroidRenderSettings.Restore();
            if (androidPipeline != null &&
                Mathf.Approximately(androidPipeline.renderScale, lastAppliedRenderScale))
                androidPipeline.renderScale = originalRenderScale;
            if (modifiedMsaaSamples && androidPipeline != null &&
                androidPipeline.msaaSampleCount == appliedMsaaSamples)
                androidPipeline.msaaSampleCount = originalMsaaSamples;
            if (modifiedMipBudget &&
                Mathf.Approximately(QualitySettings.streamingMipmapsMemoryBudget, appliedMipBudgetMB))
                QualitySettings.streamingMipmapsMemoryBudget = originalMipBudgetMB;
            if (modifiedMipFileRequests &&
                QualitySettings.streamingMipmapsMaxFileIORequests == appliedMipFileRequests)
                QualitySettings.streamingMipmapsMaxFileIORequests = originalMipFileRequests;
            if (modifiedAsyncUploadTimeSlice &&
                QualitySettings.asyncUploadTimeSlice == appliedAsyncUploadTimeSlice)
                QualitySettings.asyncUploadTimeSlice = originalAsyncUploadTimeSlice;
            // Do not leave a shortened shadow range across scene reloads.
            // Nor overwrite an unrelated controller's later quality choice.
            if (modifiedShadowDistance && androidPipeline != null &&
                Mathf.Approximately(androidPipeline.shadowDistance, appliedShadowDistance))
                androidPipeline.shadowDistance = originalShadowDistance;
            if (modifiedShadowCascades && androidPipeline != null &&
                androidPipeline.shadowCascadeCount == appliedShadowCascades)
                androidPipeline.shadowCascadeCount = originalShadowCascades;
            // Undo only properties that still equal our applied values. Other
            // quality controllers and scene reloads retain ownership.
            if (mobileWindZones != null)
                for (int i = 0; i < mobileWindZones.Length; i++)
                {
                    WindZone zone = mobileWindZones[i];
                    if (zone == null) continue;
                    // Leave any subsequent quality controller's changes alone.
                    if (Mathf.Approximately(zone.windMain, 0f) &&
                        Mathf.Approximately(zone.windTurbulence, 0f) &&
                        Mathf.Approximately(zone.windPulseMagnitude, 0f) &&
                        Mathf.Approximately(zone.windPulseFrequency, 0f))
                    {
                        zone.windMain = originalWindMain[i];
                        zone.windTurbulence = originalWindTurbulence[i];
                        zone.windPulseMagnitude = originalWindPulseMagnitude[i];
                        zone.windPulseFrequency = originalWindPulseFrequency[i];
                    }
                }
            if (mobileFoliageTiles != null)
                for (int i = 0; i < mobileFoliageTiles.Length; i++)
                {
                    Terrain tile = mobileFoliageTiles[i];
                    if (tile == null) continue;
                    if (appliedDetailDistances[i] < originalDetailDistances[i] &&
                        Mathf.Approximately(tile.detailObjectDistance, appliedDetailDistances[i]))
                        tile.detailObjectDistance = originalDetailDistances[i];
                    if (appliedBillboardDistances[i] < originalBillboardDistances[i] &&
                        Mathf.Approximately(tile.treeBillboardDistance, appliedBillboardDistances[i]))
                        tile.treeBillboardDistance = originalBillboardDistances[i];
                    if (appliedTreeDistances[i] < originalTreeDistances[i] &&
                        Mathf.Approximately(tile.treeDistance, appliedTreeDistances[i]))
                        tile.treeDistance = originalTreeDistances[i];
                    if (originalFullLodTreeCounts[i] > LowMemoryFullLodTreeLimit &&
                        tile.treeMaximumFullLODCount == LowMemoryFullLodTreeLimit)
                        tile.treeMaximumFullLODCount = originalFullLodTreeCounts[i];
                    if (mobileWindData[i] != null && originalGrassWindStrength[i] > 0f &&
                        Mathf.Approximately(mobileWindData[i].wavingGrassStrength, 0f))
                        mobileWindData[i].wavingGrassStrength = originalGrassWindStrength[i];
                }
#endif
        }

        private void OnLog(string message, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            string detail = message + "\n" + stackTrace;
            lastError = detail.Length > 1536 ? detail.Substring(0, 1536) : detail;
        }

        [Serializable]
        private sealed class Sample : AarisDiagnosticWriter.IReport
        {
            // JsonUtility supports background serialization of plain data.
            // All engine reads finish before publication. Only an explicit
            // copy request can race the worker for this snapshot's encoding.
            [NonSerialized] internal DateTime observedAt;
            [NonSerialized] private string encoded;
            public string Encode()
            {
                lock (this)
                {
                    if (encoded == null)
                    {
                        utc = observedAt.ToString("O");
                        encoded = JsonUtility.ToJson(this);
                    }
                    return encoded;
                }
            }

            public string reason, utc, version, device, gpu, api, lastError;
            public int systemRamMB, targetFps, warningCount, framesOver50Ms, frameSamples;
            // Unity requires identical serialized layouts in Editor and Player.
            public IntervalStats interval = default;
            public int cpuOnlyTimingSamples;
            public float latestCpuOnlyFrameMs = -1f;
            // One-time airplane startup phases, not recurring GPU frame times.
            public float planeModelResolveMs = -1f, planeInstantiateMs = -1f,
                planeTotalCreationMs = -1f;
            // One-time main-thread HUD glyph raster/upload cost, not GPU timing.
            public float hudAtlasBuildMs = -1f;
            // Native FBX LoadAll<AnimationClip> work; measured only while
            // prewarming clips, never by the per-frame render loop.
            public float characterMocapGroupLoadMs = -1f, characterMaxClipGroupLoadMs = -1f;
            public int characterClipGroupLoadCount;
            // One-time essential rig stage durations. Values are actual
            // native/main-thread costs, not GPU frame rendering timings.
            public float characterRigInstantiateMs = -1f;
            public float characterRigGraphSetupMs = -1f;
            public float characterRigBakeMeshMs = -1f;
            // One-time JSON decode only; excludes asynchronous native import.
            public float lootCandidateParseMs = -1f, weaponDefinitionParseMs = -1f;
            public bool planeHighDetailSelected;
            public bool optionalStreamConstrained;
            // -1 means Android Thermal API unavailable / not sampled yet.
            // 0..6 maps to Android PowerManager thermal status.
            public int androidThermalStatus = -1;
            public float androidForecastThermalHeadroom = -1f;
            public bool speculativePrefetchSuspended, moderateThermalPressure;
            public int optionalStreamImportSettleDeferrals, optionalStreamPressureDeferredFrames;
            public int optionalStreamMeasuredBudgetDeferredFrames;
            public int optionalStreamDueProgressAdmissions, optionalStreamSpeculativeProgressAdmissions;
            public int optionalStreamThermalSpacingDeferrals;
            // Render-thread native upload budget, not asset quality or an FPS claim.
            public int asyncUploadTimeSliceMs;
            public int assetUnloadStartedCount, assetUnloadCompletedCount, assetUnloadSuppressedCount;
            public float lastAssetUnloadElapsedMs = -1f;
            public bool assetUnloadInProgress;
            public bool criticalAssetCleanupPending;
            // Cumulative process counters expose bounded diagnostics loss;
            // overload must never silently masquerade as complete evidence.
            public int diagnosticWriterPendingOperations, diagnosticWriterPendingCharacters, diagnosticWriterPendingEncodes;
            public long diagnosticWriterDiscardedReports, diagnosticWriterDiscardedUrgentReports;
            public long diagnosticWriterOversizedReports, diagnosticWriterCanceledReports;
            public long diagnosticWriterCanceledRotations, diagnosticWriterWriteFailures;
            public int androidMemoryPressureFailureCount;
            public string androidMemoryPressureLastFailureCode;
            public string dropPhase;
            public bool weaponCatalogReady;
            public float processSeconds, maxFrameMs;
            public float fixedPhysicsStepMs, maxPhysicsCatchupMs;
            public int peakFixedStepsPerRender, fixedStepsInSample;
            // Unity's graphics allocation estimate is not Android process PSS.
            public long estimatedGraphicsDriverBytes;
            public float effectiveTargetFps;
            public int gpuTimingSamples, gpuLimitedSamples, cpuLimitedSamples;
            public float meanGpuFrameMs, meanCpuMainMs, meanCpuRenderMs;
            public float seconds, averageFps, p75FrameMs, p95FrameMs, p99FrameMs, renderScale = 1f;
            public long unityAllocatedBytes, unityReservedBytes, managedBytes, androidPssKB;
            public ulong textureBytes, desiredTextureBytes;
            public long terrainCpuPaintBytesReleased;
            public int terrainTiles, visibleTerrainHeightmaps, paintedTerrainTiles;
            public int terrainAlphamaps, unsupportedTerrainMaterials;
            public bool terrainLitSupported;
            public int lowMemoryWindZonesDisabled, lowMemoryGrassTilesDisabled;
            public float lowMemoryShadowDistance;
            public bool highAltitudeView, worldHeavy, worldSevere, worldCritical, distantWorkLimited;
            public bool compactGround, compactTarget;
            public float treeDrawMetres, detailDrawMetres;
            public float treeBillboardMetres, treeLodMultiplier, terrainBasemapMetres, terrainPixelError;
            // Read-only URP snapshot: distinguish real GPU state on the phone
            // from serialized high/low assets. No render setting is changed.
            public int urpMsaaSamples = -1, urpShadowCascades = -1;
            public int urpMainLightShadowmapResolution = -1;
            public float urpShadowDistance = -1f;
            public bool urpRequiresDepthTexture, urpRequiresOpaqueTexture, urpSupportsHdr;
            // These count denied admission *attempts*, not unique jobs or
            // milliseconds of work. Source of truth is the native GPU profiler.
            public int optionalStreamCleanupDeferrals;
            public int optionalStreamFrameDeferrals;
            public int optionalStreamImportDeferrals;
            public int optionalStreamRigFrameDeferrals;
            // Previous Android 11+ process exit, not current usage or proof
            // that this launch crashed. -1 means unobserved/unavailable.
            public string previousExitEvidence = "pending";
            public int previousExitReasonCode = -1, previousExitStatusCode = -1;
            public long previousExitTimestampUtcMs = -1;
            public long previousExitPssKB = -1, previousExitRssKB = -1;
        }
        private int warningCount;
        private void Record(string reason)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_DiagnosticsRecord.Auto();
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            // Track early-boot and pause/quit snapshots. Periodic reports
            // yield to any urgent event already emitted this frame.
            lastDiagnosticFrame = Time.frameCount;
#endif
            AarisDiagnosticWriter.Snapshot writerState = diagnosticWriter.ReadSnapshot(diagnosticSession);
            if (diagnosticWriter.TryTakeError(out string writerError))
                Debug.LogWarning("Aaris diagnostics write stopped: " + writerError);
            if (writerState.sessionFailed) logPath = null;
            if (reason == "low-memory") warningCount++;
            float total = 0;
            int framesOver50Ms = 0;
            for (int i = 0; i < frameCount; i++)
            {
                float frameTime = frameTimes[i];
                total += frameTime;
                sortedTimes[i] = frameTime;
                if (frameTime > .05f) framesOver50Ms++;
            }
            Array.Sort(sortedTimes, 0, frameCount);
            var s = new Sample {
                reason = reason, observedAt = DateTime.UtcNow, version = reportVersion ??= Application.version,
                device = reportDevice ??= SystemInfo.deviceModel, gpu = reportGpu ??= SystemInfo.graphicsDeviceName,
                api = reportApi ??= SystemInfo.graphicsDeviceType.ToString(),
                systemRamMB = SystemInfo.systemMemorySize, targetFps = Application.targetFrameRate,
                seconds = Time.unscaledTime, averageFps = total > 0 ? frameCount / total : 0,
                p75FrameMs = frameCount > 0 ? sortedTimes[Mathf.CeilToInt(frameCount * .75f) - 1] * 1000 : 0,
                p95FrameMs = frameCount > 0 ? sortedTimes[Mathf.Clamp(Mathf.CeilToInt(frameCount * .95f) - 1, 0, frameCount - 1)] * 1000 : 0,
                p99FrameMs = frameCount > 0 ? sortedTimes[Mathf.CeilToInt(frameCount * .99f) - 1] * 1000 : 0,
                framesOver50Ms = framesOver50Ms, frameSamples = frameCount,
                processSeconds = Time.realtimeSinceStartup,
                maxFrameMs = frameCount > 0 ? sortedTimes[frameCount - 1] * 1000 : 0,
                fixedPhysicsStepMs = Time.fixedDeltaTime * 1000f,
                maxPhysicsCatchupMs = Time.maximumDeltaTime * 1000f,
                estimatedGraphicsDriverBytes = -1L,
                weaponCatalogReady = AarisWeaponCatalog.Ready,
                unityAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong(), unityReservedBytes = Profiler.GetTotalReservedMemoryLong(),
                managedBytes = GC.GetTotalMemory(false), textureBytes = Texture.currentTextureMemory,
                desiredTextureBytes = Texture.desiredTextureMemory, terrainCpuPaintBytesReleased = releasedPaintBytes,
                terrainTiles = auditedTiles, visibleTerrainHeightmaps = visibleHeightmaps,
                paintedTerrainTiles = paintedTiles, terrainAlphamaps = alphamapCount,
                unsupportedTerrainMaterials = invalidTerrainMaterials,
                terrainLitSupported = terrainLitAvailable,
                androidPssKB = -1, warningCount = warningCount, lastError = lastError,
                assetUnloadStartedCount = assetUnloadStartedCount,
                assetUnloadCompletedCount = assetUnloadCompletedCount,
                assetUnloadSuppressedCount = assetUnloadSuppressedCount,
                lastAssetUnloadElapsedMs = lastAssetUnloadElapsedMs,
                // A previous scene can still own the process-wide native request.
                assetUnloadInProgress = AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress ||
                    (unloading != null && !unloading.isDone),
                criticalAssetCleanupPending = criticalAssetCleanupPending,
                planeModelResolveMs = AarisOfflineDropVisuals.PlaneModelResolveMs,
                planeInstantiateMs = AarisOfflineDropVisuals.PlaneInstantiateMs,
                planeTotalCreationMs = AarisOfflineDropVisuals.PlaneTotalCreationMs,
                planeHighDetailSelected = AarisOfflineDropVisuals.PlaneHighDetailSelected,
                hudAtlasBuildMs = AarisHudGlyphs.AtlasBuildMs,
                lootCandidateParseMs = AarisLootDocument.AndroidParseMs,
                weaponDefinitionParseMs = AarisWeaponCatalog.AndroidDefinitionParseMs
            };
            s.diagnosticWriterPendingOperations = writerState.pendingOperations;
            s.diagnosticWriterPendingCharacters = writerState.pendingReportCharacters;
            s.diagnosticWriterPendingEncodes = writerState.pendingEncodes;
            s.diagnosticWriterDiscardedReports = writerState.discardedReports;
            s.diagnosticWriterDiscardedUrgentReports = writerState.discardedUrgentReports;
            s.diagnosticWriterOversizedReports = writerState.oversizedReports;
            s.diagnosticWriterCanceledReports = writerState.canceledReports;
            s.diagnosticWriterCanceledRotations = writerState.canceledRotations;
            s.diagnosticWriterWriteFailures = writerState.writeFailures;
#if UNITY_ANDROID && !UNITY_EDITOR
            s.androidMemoryPressureFailureCount = AarisAndroidMemoryPressure.FailureCount;
            s.androidMemoryPressureLastFailureCode = AarisAndroidMemoryPressure.LastFailureCode;
            // Android Debug.getPss() synchronously walks process memory and
            // can stall the foreground game, especially on low-memory events.
            // Do not query it on Unity's main thread. The external Android
            // device profiler supplies process PSS when diagnosing OOM/LMK.
            // -1 explicitly means unavailable, not zero memory usage.
            s.androidPssKB = -1;
            if (previousExitReady)
            {
                s.previousExitEvidence = previousExitSnapshot.state;
                s.previousExitReasonCode = previousExitSnapshot.reasonCode;
                s.previousExitStatusCode = previousExitSnapshot.statusCode;
                s.previousExitTimestampUtcMs = previousExitSnapshot.timestampUtcMs;
                s.previousExitPssKB = previousExitSnapshot.historicalPssKB;
                s.previousExitRssKB = previousExitSnapshot.historicalRssKB;
            }
            s.peakFixedStepsPerRender = peakFixedStepsInWindow;
            s.fixedStepsInSample = fixedStepsInWindow;
            if (startupDrop != null) s.dropPhase = startupDrop.Phase.ToString();
            s.lowMemoryWindZonesDisabled = suppressedWindZones;
            s.lowMemoryGrassTilesDisabled = suppressedGrassTiles;
            s.highAltitudeView = highView;
            s.worldHeavy = worldPressure.Heavy;
            s.worldSevere = worldPressure.Severe;
            s.worldCritical = worldPressure.Critical;
            s.distantWorkLimited = worldPressure.LimitDistantWork;
            s.compactGround = worldPressure.CompactGround;
            s.compactTarget = worldPressure.CompactTarget;
            if (terrains != null && terrains.Length > 0 && terrains[0] != null)
            {
                s.treeDrawMetres = terrains[0].treeDistance;
                s.detailDrawMetres = terrains[0].detailObjectDistance;
                s.treeBillboardMetres = terrains[0].treeBillboardDistance;
                s.terrainBasemapMetres = terrains[0].basemapDistance;
                s.terrainPixelError = terrains[0].heightmapPixelError;
                s.treeLodMultiplier = terrains[0].treeLODBiasMultiplier;
            }
            s.lowMemoryShadowDistance = (worldBudget != null || temporaryWorldBudget != null) && androidPipeline != null ? androidPipeline.shadowDistance : appliedShadowDistance;
            s.effectiveTargetFps = EffectiveAndroidTargetFps(s.targetFps);
            s.cpuOnlyTimingSamples = cpuOnlyTimingSamples;
            s.latestCpuOnlyFrameMs = latestCpuOnlyFrameMs;
            s.gpuTimingSamples = timingSamples;
            s.gpuLimitedSamples = gpuLimitedSamples;
            s.cpuLimitedSamples = cpuLimitedSamples;
            if (timingSamples > 0)
            {
                s.meanGpuFrameMs = (float)(gpuFrameTimeTotalMs / timingSamples);
                s.meanCpuMainMs = (float)(cpuMainTimeTotalMs / timingSamples);
                s.meanCpuRenderMs = (float)(cpuRenderTimeTotalMs / timingSamples);
            }
            if (reason == "sample")
            {
                s.interval = frameInterval.Finish(GC.CollectionCount(0));
                // Query the estimated GPU allocation only once per 15-second
                // report, never during startup, low-memory or a frame stall.
                // This is a Unity estimate, NOT Android PSS or exact GPU RAM.
                s.estimatedGraphicsDriverBytes =
                    Profiler.GetAllocatedMemoryForGraphicsDriver();
                peakFixedStepsInWindow = fixedStepsInWindow = 0;
                if (frameCount >= 30) TuneAndroidResolution(s);
                TuneAndroidUploadBudget(s);
                cpuOnlyTimingSamples = 0;
                timingSamples = gpuLimitedSamples = cpuLimitedSamples = 0;
                gpuFrameTimeTotalMs = cpuMainTimeTotalMs = cpuRenderTimeTotalMs = 0d;
            }
            s.characterMocapGroupLoadMs = AarisCharacterVisual.AndroidMocapGroupLoadMs;
            s.characterMaxClipGroupLoadMs = AarisCharacterVisual.AndroidMaxClipGroupLoadMs;
            s.characterClipGroupLoadCount = AarisCharacterVisual.AndroidClipGroupLoadCount;
            s.characterRigInstantiateMs = AarisCharacterVisual.AndroidRigInstantiateMs;
            s.characterRigGraphSetupMs = AarisCharacterVisual.AndroidRigGraphSetupMs;
            s.characterRigBakeMeshMs = AarisCharacterVisual.AndroidRigBakeMeshMs;
            s.optionalStreamRigFrameDeferrals =
                AarisMobileStreamingFrameGate.RigReservedDeferredAttempts;
            s.optionalStreamCleanupDeferrals =
                AarisMobileStreamingFrameGate.CleanupDeferredAttempts;
            s.optionalStreamFrameDeferrals =
                AarisMobileStreamingFrameGate.SameFrameDeferredAttempts;
            s.optionalStreamImportDeferrals =
                AarisMobileStreamingFrameGate.ImportDeferredAttempts;
            s.optionalStreamConstrained = AarisMobileStreamingFrameGate.IsConstrainedDevice();
            s.androidThermalStatus = AarisAndroidThermalGovernor.ThermalStatus;
            s.androidForecastThermalHeadroom = AarisAndroidThermalGovernor.ForecastThermalHeadroom;
            s.speculativePrefetchSuspended = AarisAndroidThermalGovernor.SuspendSpeculativePrefetch;
            s.moderateThermalPressure = AarisAndroidThermalGovernor.ModerateThermalPressure;
            s.optionalStreamImportSettleDeferrals =
                AarisMobileStreamingFrameGate.ImportSettleDeferredAttempts;
            s.optionalStreamPressureDeferredFrames =
                AarisMobileStreamingFrameGate.PressureDeferredFrames;
            s.optionalStreamMeasuredBudgetDeferredFrames =
                AarisMobileStreamingFrameGate.MeasuredBudgetDeferredFrames;
            s.optionalStreamDueProgressAdmissions =
                AarisMobileStreamingFrameGate.MeasuredBudgetDueProgressAdmissions;
            s.optionalStreamSpeculativeProgressAdmissions =
                AarisMobileStreamingFrameGate.MeasuredBudgetSpeculativeProgressAdmissions;
            s.optionalStreamThermalSpacingDeferrals =
                AarisMobileStreamingFrameGate.ThermalSpacingDeferredAttempts;
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)
            {
                s.renderScale = pipeline.renderScale;
                s.urpMsaaSamples = pipeline.msaaSampleCount;
                s.urpShadowCascades = pipeline.shadowCascadeCount;
                s.urpShadowDistance = pipeline.shadowDistance;
                s.urpMainLightShadowmapResolution =
                    pipeline.mainLightShadowmapResolution;
                s.urpRequiresDepthTexture = pipeline.supportsCameraDepthTexture;
                s.urpRequiresOpaqueTexture = pipeline.supportsCameraOpaqueTexture;
                s.urpSupportsHdr = pipeline.supportsHDR;
            }
#endif
            // Do not mutate s after this handoff. The bounded writer owns all
            // periodic encoding, including the UTC string and large JSON text.
            latestSnapshot = s;
            if (logPath == null) return;
            diagnosticWriter.EnqueueSnapshot(diagnosticSession, reason, s);
        }

        // Called on a background worker in Android, before any report append.
        // This function must not use UnityEngine APIs.
        private static string InitializeLogFile(string path)
        {
            try
            {
                string folder = Path.GetDirectoryName(path);
                Directory.CreateDirectory(folder);
                string previous = Path.Combine(folder, "previous.jsonl");
                if (File.Exists(path)) File.Copy(path, previous, true);
                File.WriteAllText(path, "");
                return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return e.Message;
            }
        }

        private static string AppendReport(string path, string report) =>
            reportFile.Append(path, report);

    }
}
