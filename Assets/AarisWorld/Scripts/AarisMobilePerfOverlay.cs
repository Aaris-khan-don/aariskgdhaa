using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    // Opt-in Android diagnostics: never changes scene quality, physics, HUD or gameplay.
    // No disk IO, collections or formatted strings in the per-frame sample path.
    [DefaultExecutionOrder(32000)]
    public sealed class AarisMobilePerfOverlay : MonoBehaviour
    {
        private const int SampleCapacity = 256;
        private const float RefreshIntervalSeconds = 1f;
        private const float GestureHoldSeconds = 1.2f;
        private const float GestureReleaseSeconds = 0.6f;
        private const int MaxPendingCsvChars = 65536;
        private const double BytesPerMiB = 1048576.0;
        private const int CaptureBuckets = 4001;
        private const float CaptureWarmupSeconds = 20f;
        private const int HitchReportLines = 48;
        private const float HitchThresholdMs = 20f;
        private const int MaximumCaptureSeconds = 1200;

        private static AarisMobilePerfOverlay instance;
        private readonly float[] recentFramesMs = new float[SampleCapacity];
        private readonly float[] sortedFramesMs = new float[SampleCapacity];
        private readonly StringBuilder pendingCsv = new StringBuilder(2048);

        private int frameCount, nextFrameIndex, stallsOver50, stallsOver100;
        private float maxFrameMs, nextReportAt, gestureStartedAt, gestureReadyAt;
        private int gestureFingers;
#if UNITY_ANDROID && !UNITY_EDITOR
        private readonly Touch[] gestureStartTouches = new Touch[4];
#endif
        private bool gestureConsumed, overlayVisible, recording, writerFailed;
        private string csvPath, display = "";
        private GUIStyle overlayStyle;
        private ProfilerRecorder mainThreadRecorder, gcAllocRecorder, drawsRecorder, batchesRecorder, setPassRecorder;
        private ProfilerRecorder renderThreadRecorder, gpuRecorder;
        private HitchSample[] hitches = Array.Empty<HitchSample>();
        private AarisThirdPersonPlayer capturePlayer;
        private AarisOfflineDrop captureDrop;
        private ViewSample previousView;
        private int previousViewFrame = -1;
        private struct ViewSample
        {
            internal Vector3 position;
            internal short heading;
            internal byte phase; // Zero is unavailable. Store DropPhase + 1.
            internal bool terrainSide;
        }
        private struct HitchSample
        {
            internal int sample, unityFrame, activity, streamingWork;
            internal long gcBytes, draws, setPasses;
            internal float durationMs, cpuMainMs, cpuRenderMs;
            internal AarisMobileStreamingFrameGate.Work peakWork;
            internal float peakWorkMs;
            internal ViewSample view;
        }
        // Include the full lead-in to the worst present. A normal 60 Hz
        // frame never appears in the >20 ms log but can start costly work.
        private const int ContextCapacity = 31;
        private struct FrameContext
        {
            public int sample, frame, activity, work, thermal, grassRoots, grassBatches;
            public float intervalMs, grassMs, grassRange, colliderMs, wakeMs;
            public long gcBytes, draws;
        }
        // Update measures N-1. Physics and bot work for N may have already
        // run, and grass for N is submitted later by the render pipeline.
        private readonly FrameContext[] sections = new FrameContext[2];
        private readonly FrameContext[] recent = new FrameContext[ContextCapacity];
        private readonly FrameContext[] worst = new FrameContext[ContextCapacity];
        private int contextCursor, contextCount, worstCount;

        internal enum Section { Colliders, CameraWake, Grass }

        internal static long BeginSection() =>
            !ReferenceEquals(instance, null) && instance.capturing && instance.captureStarted &&
            instance.capturePausedAt < 0f ? AarisMobileStreamingFrameGate.Timestamp() : 0L;

        internal static void EndSection(long start, Section kind, int roots = 0, int batches = 0, float range = 0f)
        {
            if (start == 0 || ReferenceEquals(instance, null)) return;
            float ms = AarisMobileStreamingFrameGate.ElapsedMs(start);
            int frame = Time.frameCount;
            ref FrameContext c = ref instance.sections[frame & 1];
            if (c.frame != frame) c = new FrameContext { frame = frame };
            if (kind == Section.Colliders) c.colliderMs += ms;
            else if (kind == Section.CameraWake) c.wakeMs += ms;
            else
            {
                c.grassMs += ms;
                c.grassRoots += roots;
                c.grassBatches += batches;
                c.grassRange = Mathf.Max(c.grassRange, range);
            }
        }

        private void RememberContext(float ms, long gcBytes, long draws)
        {
            int frame = Time.frameCount - 1;
            FrameContext c = sections[frame & 1];
            if (c.frame != frame) c = new FrameContext { frame = frame };
            c.sample = captureFrames;
            c.intervalMs = ms;
            c.gcBytes = gcBytes;
            c.draws = draws;
            c.activity = (int)AarisMobileStreamingFrameGate.PreviousFrameActivity;
            c.work = AarisMobileStreamingFrameGate.PreviousFrameWorkMask;
            c.thermal = AarisAndroidThermalGovernor.ThermalStatus;
            recent[contextCursor] = c;
            contextCursor = (contextCursor + 1) % ContextCapacity;
            contextCount = Math.Min(contextCount + 1, ContextCapacity);
            if (ms <= HitchThresholdMs || ms < captureWorstMs ||
                (ms == captureWorstMs && worstCount >= contextCount)) return;
            // Copy in chronological order only on a new maximum. Equal
            // durations may fill an initially incomplete lead-in exactly once.
            worstCount = contextCount;
            int first = (contextCursor - contextCount + ContextCapacity) % ContextCapacity;
            int span = Math.Min(contextCount, ContextCapacity - first);
            Array.Copy(recent, first, worst, 0, span);
            if (span < contextCount) Array.Copy(recent, 0, worst, span, contextCount - span);
        }

        private int hitchCount, stallRun, longestStallRun;
        private int drawCount, batchCount, setPassCount, gcCount;
        private double drawTotal, batchTotal, setPassTotal, gcTotal;
        private long gcPeak;
        private Task writeTask;
        private Task hitchWriteTask;
        private string hitchCsvPath;
        private FrameTiming[] frameTiming;
        private AarisVehicleWorld vehicleWorld;
        private int[] captureHistogram;
        private struct MinuteSample
        {
            internal int frames, late, stalls, drawSamples, gcSamples, submissionsSaved;
            internal int overBudget, halfSecond, oneSecond, slowDrawSamples, streamingStalls;
            internal int shortLate, shortLateWithStreaming;
            internal double slowDraws;
            internal long peakDraws;
            internal float fastestMs, slowestMs, worstMs;
            internal double elapsedMs, draws, allocated;
            internal int lastThermal;
        }
        private MinuteSample[] minutes;
        private float previousBudgetMs, previousLateMs;
        private bool capturing, captureStarted, skipCaptureFrame;
        private float captureStartsAt, captureEndsAt, nextCaptureSampleAt, capturePausedAt = -1f;
        private int captureFrames, captureStalls, captureLongStalls;
        private int captureFreshAtStart, captureReusedAtStart;
        private int captureCpuCount, captureRenderCount, captureGpuCount;
        private double captureFrameSum, captureCpuSum, captureRenderSum, captureGpuSum;
        private double capturePeakReservedMiB;
        private float captureWorstMs;
        private int captureThermalStart;
        private string captureReport = "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState() { instance = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
#if UNITY_ANDROID || UNITY_EDITOR || DEVELOPMENT_BUILD
            if (instance != null) return;
            var host = new GameObject("__AarisMobilePerfOverlay");
            DontDestroyOnLoad(host);
            instance = host.AddComponent<AarisMobilePerfOverlay>();
#endif
        }

        private void Awake()
        {
            // The immediate-mode controls use explicit rectangles.
            useGUILayout = false;
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;
            nextReportAt = Time.unscaledTime + RefreshIntervalSeconds;
            display = "Perf capture warming up...";
        }

        private void Update()
        {
            HandleControls();
            if (hitchWriteTask != null && hitchWriteTask.IsCompleted &&
                (hitchWriteTask.IsFaulted || hitchWriteTask.IsCanceled))
            {
                captureReport += "\nHITCH EXPORT FAILED; the in-memory evidence remains available.";
                hitchWriteTask = null;
            }
            if (capturing) AarisMobileStreamingFrameGate.BeginBudgetFrame();
            if (!overlayVisible && !recording && !capturing)
            {
                if (pendingCsv.Length > 0 || writeTask != null) TryFlushCsv();
                return;
            }

            float ms = Time.unscaledDeltaTime * 1000f;
            float now = Time.unscaledTime;
            if (capturing && now >= captureStartsAt && capturePausedAt < 0f)
            {
                if (!captureStarted)
                {
                    // Start counters after warmup and exclude the interval
                    // that straddled the beginning of the measurement.
                    captureStarted = true;
                    captureThermalStart = AarisAndroidThermalGovernor.ThermalStatus;
                    vehicleWorld = AarisVehicleWorld.ActiveWorld;
                    captureFreshAtStart = vehicleWorld != null ? vehicleWorld.FreshVehicleBuilds : 0;
                    captureReusedAtStart = vehicleWorld != null ? vehicleWorld.ReusedVehicleBuilds : 0;
                }
                else if (skipCaptureFrame) skipCaptureFrame = false;
                else if (ms > 0f && ms < 120000f) RecordCaptureFrame(ms);
#if UNITY_ANDROID && !UNITY_EDITOR
                // Delta describes the interval that just ended. An FPS
                // change earlier in this Update applies to the next one.
                SetCaptureCadence(AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds(),
                    AarisMobileStreamingFrameGate.RefreshSeconds);
#endif
            }
            if (capturing && captureStarted && capturePausedAt < 0f && now >= nextCaptureSampleAt)
            {
                nextCaptureSampleAt = now + RefreshIntervalSeconds;
                capturePeakReservedMiB = Math.Max(capturePeakReservedMiB,
                    Profiler.GetTotalReservedMemoryLong() / BytesPerMiB);
                SampleCaptureTimings();
                if (now >= captureEndsAt) FinishCapture();
            }
            if (!overlayVisible && !recording) return;
            if (ms >= 0f && ms < 120000f)
            {
                recentFramesMs[nextFrameIndex] = ms;
                nextFrameIndex = (nextFrameIndex + 1) % SampleCapacity;
                if (frameCount < SampleCapacity) frameCount++;
                if (ms > maxFrameMs) maxFrameMs = ms;
                if (ms >= 50f) stallsOver50++;
                if (ms >= 100f) stallsOver100++;
            }

            if (Time.unscaledTime < nextReportAt) return;
            nextReportAt = Time.unscaledTime + RefreshIntervalSeconds;
            if (frameCount == 0) return;
            // One 100-slot census per second ONLY while overlay/CSV is on.
            // No native renderer/receiver reads in disabled gameplay.
            AarisOfflineBRDirector.RivalPerfSample ai;
            bool aiReady = AarisOfflineBRDirector.TrySampleRivalPerf(out ai);
            string aiLabel = aiReady
                ? string.Format(CultureInfo.InvariantCulture,
                    "spawn {0} alive {1} dormant {2} virtual {3} rig {4} far {5} phys {6} attackers {7}",
                    ai.spawned, ai.alive, ai.dormant, ai.virtualBodies,
                    ai.detailedRigs, ai.farMeshes, ai.physicalReceivers, ai.attackers)
                : "battle not started";

            Array.Copy(recentFramesMs, sortedFramesMs, frameCount);
            Array.Sort(sortedFramesMs, 0, frameCount);
            float p50 = Percentile(0.50f);
            float p95 = Percentile(0.95f);
            float p99 = Percentile(0.99f);
            float sum = 0f;
            for (int i = 0; i < frameCount; i++) sum += recentFramesMs[i];
            float fps = sum > 0f ? 1000f * frameCount / sum : 0f;
            double cpuMs = ReadTimingMs(mainThreadRecorder);
            long gcBytes = ReadGcAllocatedBytes(gcAllocRecorder);
            double monoMiB = Profiler.GetMonoUsedSizeLong() / BytesPerMiB;
            double unityReservedMiB = Profiler.GetTotalReservedMemoryLong() / BytesPerMiB;

            display = string.Format(CultureInfo.InvariantCulture,
                "AARIS PERF  |  F8 / 3 fingers: overlay\n" +
                "FPS avg {0:F1}  |  target {1}\n" +
                "Frame ms p50 {2:F1}  p95 {3:F1}  p99 {4:F1}\n" +
                "Worst {5:F1} ms  |  >=50ms {6}  >=100ms {7}\n" +
                "CPU main last {8} ms  |  GC last {9} B\n" +
                "Unity mono {10:F0} MiB  reserved {11:F0} MiB\n" +
                "AI {13}\n" +
                "CSV {12}  |  F9 / 4 fingers: toggle\n{14}",
                fps, Application.targetFrameRate, p50, p95, p99,
                maxFrameMs, stallsOver50, stallsOver100,
                cpuMs < 0 ? "n/a" : cpuMs.ToString("F1", CultureInfo.InvariantCulture),
                gcBytes < 0 ? "n/a" : gcBytes.ToString(CultureInfo.InvariantCulture),
                monoMiB, unityReservedMiB, writerFailed ? "ERROR" : recording ? "ON" : "OFF",
                aiLabel, CaptureStatus(now));

            if (recording && !writerFailed)
            {
                if (pendingCsv.Length < MaxPendingCsvChars)
                {
                    pendingCsv.Append(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)).Append(',')
                        .Append(SceneManager.GetActiveScene().buildIndex).Append(',')
                        .Append(fps.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                        .Append(p50.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                        .Append(p95.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                        .Append(p99.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                        .Append(maxFrameMs.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                        .Append(stallsOver50).Append(',').Append(stallsOver100).Append(',')
                        .Append(cpuMs.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                        .Append(gcBytes).Append(',')
                        .Append(monoMiB.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                        .Append(unityReservedMiB.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                        .Append(aiReady ? ai.spawned : -1).Append(',')
                        .Append(aiReady ? ai.alive : -1).Append(',')
                        .Append(aiReady ? ai.dormant : -1).Append(',')
                        .Append(aiReady ? ai.virtualBodies : -1).Append(',')
                        .Append(aiReady ? ai.detailedRigs : -1).Append(',')
                        .Append(aiReady ? ai.farMeshes : -1).Append(',')
                        .Append(aiReady ? ai.physicalReceivers : -1).Append(',')
                        .Append(aiReady ? ai.attackers : -1).AppendLine();
                }
                else { recording = false; writerFailed = true; }
            }
            stallsOver50 = 0;
            stallsOver100 = 0;
            maxFrameMs = 0f;
            TryFlushCsv();
        }

        private float Percentile(float fraction)
        {
            int index = Mathf.Clamp(Mathf.CeilToInt(frameCount * fraction) - 1, 0, frameCount - 1);
            return sortedFramesMs[index];
        }

        // Delta time observed in Update describes the preceding frame. Take
        // the pose after both camera owners have finished their LateUpdate.
        private void LateUpdate()
        {
            if (!capturing || !captureStarted || capturePausedAt >= 0f) return;
            var player = AarisBattleHUD.InputPlayer;
            if (player == null || player.AimCamera == null) return;
            if (player != capturePlayer)
            {
                capturePlayer = player;
                captureDrop = player.GetComponent<AarisOfflineDrop>();
            }
            if (captureDrop == null) return;
            previousView = new ViewSample
            {
                position = player.transform.position,
                heading = (short)(Mathf.RoundToInt(player.AimCamera.transform.eulerAngles.y) % 360),
                phase = (byte)((int)captureDrop.Phase + 1),
                terrainSide = player.TerrainSideHitFrame == Time.frameCount
            };
            previousViewFrame = Time.frameCount;
        }

        private void StartCapture(int seconds)
        {
            // The writer reads this fixed buffer after capture. Never mutate it
            // until the previous export completes, and never resize in gameplay.
            if (hitchWriteTask != null && !hitchWriteTask.IsCompleted) return;
            seconds = Mathf.Clamp(seconds, 1, MaximumCaptureSeconds);
            // Each stored interval consumes >20ms of the capture duration, so
            // at most 50 samples/second fit. Reserve two polling frames of slack.
            int required = seconds * 50 + 128;
            if (hitches.Length < required) hitches = new HitchSample[required];
            hitchCsvPath = null;
            if (captureHistogram == null) captureHistogram = new int[CaptureBuckets];
            else Array.Clear(captureHistogram, 0, captureHistogram.Length);
            if (minutes == null) minutes = new MinuteSample[MaximumCaptureSeconds / 60];
            else Array.Clear(minutes, 0, minutes.Length);
            captureFrames = captureStalls = captureLongStalls = hitchCount = 0;
            contextCursor = contextCount = worstCount = 0;
            Array.Clear(sections, 0, sections.Length);
            stallRun = longestStallRun = 0;
            previousBudgetMs = previousLateMs = 0f;
            previousViewFrame = -1;
            capturePlayer = null;
            captureDrop = null;
            drawCount = batchCount = setPassCount = gcCount = 0;
            drawTotal = batchTotal = setPassTotal = gcTotal = 0d;
            gcPeak = -1;
            captureCpuCount = captureRenderCount = captureGpuCount = 0;
            captureFrameSum = captureCpuSum = captureRenderSum = captureGpuSum = 0d;
            capturePeakReservedMiB = captureWorstMs = 0f;
            captureStartsAt = Time.unscaledTime + CaptureWarmupSeconds;
            captureEndsAt = captureStartsAt + seconds;
            nextCaptureSampleAt = captureStartsAt;
            capturePausedAt = -1f;
            captureStarted = skipCaptureFrame = false;
            captureReport = "";
            capturing = true;
            UpdateRecorders();
        }

        private void SetCaptureCadence(float budget, float refresh)
        {
            previousBudgetMs = 1000f * budget;
            previousLateMs = 1000f * AarisMobileStreamingFrameGate.LateInterval(budget, refresh);
        }

        private void RecordCaptureFrame(float ms)
        {
            // 0.25 ms bins through 1 second plus an overflow bin. This
            // measures the whole run with constant memory at any device FPS.
            int bucket = Mathf.Min(CaptureBuckets - 1, (int)(ms * 4f));
            captureHistogram[bucket]++;
            captureFrames++;
            // Use the previous interval boundary. Excluded warmup and pause
            // gaps must not advance the comparison between early and late play.
            ref MinuteSample minute = ref minutes[Math.Min(minutes.Length - 1, (int)(captureFrameSum / 60000d))];
            captureFrameSum += ms;
            if (ms > 1000f / 30f) captureStalls++;
            if (ms >= 100f) captureLongStalls++;

            long draws = ObserveCount(drawsRecorder, ref drawTotal, ref drawCount);
            ObserveCount(batchesRecorder, ref batchTotal, ref batchCount);
            long setPasses = ObserveCount(setPassRecorder, ref setPassTotal, ref setPassCount);
            long gcBytes = ReadGcAllocatedBytes(gcAllocRecorder);
            RememberContext(ms, gcBytes, draws);
            captureWorstMs = Mathf.Max(captureWorstMs, ms);
            minute.frames++;
            minute.elapsedMs += ms;
            minute.worstMs = Mathf.Max(minute.worstMs, ms);
            if (previousBudgetMs > 0f)
            {
                if (minute.fastestMs == 0f || previousBudgetMs < minute.fastestMs)
                    minute.fastestMs = previousBudgetMs;
                minute.slowestMs = Mathf.Max(minute.slowestMs, previousBudgetMs);
                if (ms >= previousBudgetMs * 1.42f) minute.overBudget++;
                // A lost panel refresh can fall below 1.42x the target.
                // Correlate these delays with work in the completed frame.
                if (ms < 100f && previousLateMs > 0f && ms >= previousLateMs)
                {
                    minute.shortLate++;
                    if (AarisMobileStreamingFrameGate.PreviousFrameWorkMask != 0)
                        minute.shortLateWithStreaming++;
                }
            }
            if (ms >= 50f) minute.late++;
            stallRun = ms >= 250f ? stallRun + 1 : 0;
            longestStallRun = Math.Max(stallRun, longestStallRun);
            if (ms >= 500f) minute.halfSecond++;
            if (ms >= 1000f) minute.oneSecond++;
            if (ms >= 100f)
            {
                minute.stalls++;
                if (AarisMobileStreamingFrameGate.PreviousFrameWorkMask != 0) minute.streamingStalls++;
            }
            if (draws > 0)
            {
                minute.draws += draws;
                minute.drawSamples++;
                minute.peakDraws = Math.Max(minute.peakDraws, draws);
                if (ms >= 100f) { minute.slowDraws += draws; minute.slowDrawSamples++; }
            }
            minute.submissionsSaved += AarisOfflineBRDirector.PreviousGearSavings;
            minute.lastThermal = AarisAndroidThermalGovernor.ThermalStatus;
            if (gcBytes >= 0)
            {
                minute.allocated += gcBytes;
                minute.gcSamples++;
                gcTotal += gcBytes;
                gcCount++;
                gcPeak = Math.Max(gcPeak, gcBytes);
            }
            // Keep every >20ms interval, including 20-33ms microstutters at
            // 60Hz. A capped 30Hz frame is also recorded and labelled honestly;
            // CPU work and presentation interval are separate measurements.
            if (ms > HitchThresholdMs)
            {
                int slot = hitchCount++;
                if (slot >= hitches.Length) return; // Report overflow explicitly.
                hitches[slot] = new HitchSample
                {
                    sample = captureFrames,
                    unityFrame = Mathf.Max(0, Time.frameCount - 1),
                    durationMs = ms,
                    cpuMainMs = (float)ReadTimingMs(mainThreadRecorder),
                    cpuRenderMs = (float)ReadTimingMs(renderThreadRecorder),
                    gcBytes = gcBytes,
                    draws = draws,
                    setPasses = setPasses,
                    activity = (int)AarisMobileStreamingFrameGate.PreviousFrameActivity,
                    streamingWork = AarisMobileStreamingFrameGate.PreviousFrameWorkMask,
                    peakWork = AarisMobileStreamingFrameGate.PreviousPeakWork,
                    peakWorkMs = AarisMobileStreamingFrameGate.PreviousPeakWorkMs,
                    view = previousViewFrame == Time.frameCount - 1 ? previousView : default
                };
            }
        }

        private static long ObserveCount(ProfilerRecorder recorder, ref double total, ref int count)
        {
            if (!recorder.Valid || recorder.Count == 0) return -1;
            long value = recorder.LastValue;
            // A backend can expose the render counters but produce only
            // zeroes. Include only positive observations from rendered frames.
            if (value <= 0) return -1;
            total += value;
            count++;
            return value;
        }

        private string CapturePercentile(double fraction)
        {
            int rank = (int)Math.Ceiling(captureFrames * fraction);
            int cumulative = 0;
            for (int i = 0; i < CaptureBuckets - 1; i++)
            {
                cumulative += captureHistogram[i];
                if (cumulative >= rank)
                    return ((i + 1) * .25f).ToString("F2", CultureInfo.InvariantCulture);
            }
            return ">=1000";
        }

        private void SampleCaptureTimings()
        {
            double cpu = ReadTimingMs(mainThreadRecorder);
            double render = ReadTimingMs(renderThreadRecorder);
            double gpu = ReadTimingMs(gpuRecorder);
            if ((cpu < 0d || render < 0d || gpu < 0d) && FrameTimingManager.IsFeatureEnabled())
            {
                if (frameTiming == null) frameTiming = new FrameTiming[1];
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1u, frameTiming) > 0u)
                {
                    FrameTiming timing = frameTiming[0];
                    if (cpu < 0d) cpu = timing.cpuMainThreadFrameTime;
                    if (render < 0d) render = timing.cpuRenderThreadFrameTime;
                    if (gpu < 0d) gpu = timing.gpuFrameTime;
                }
            }
            AccumulateTiming(cpu, ref captureCpuSum, ref captureCpuCount);
            AccumulateTiming(render, ref captureRenderSum, ref captureRenderCount);
            AccumulateTiming(gpu, ref captureGpuSum, ref captureGpuCount);
        }

        private static double ReadTimingMs(ProfilerRecorder recorder)
        {
            if (!recorder.Valid || recorder.Count == 0 ||
                recorder.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds) return -1d;
            long ns = recorder.LastValue;
            return ns > 0 ? ns / 1000000d : -1d;
        }

        private static void AccumulateTiming(double ms, ref double sum, ref int count)
        {
            if (!(ms > 0d && ms < 120000d)) return;
            sum += ms;
            count++;
        }

        private static string FormatAverage(double sum, int count)
        {
            return count > 0 ? (sum / count).ToString("F2", CultureInfo.InvariantCulture) : "n/a";
        }

        private void FinishCapture()
        {
            capturing = false;
            UpdateRecorders();
            if (captureFrames == 0) return;
            string vehicleSummary = vehicleWorld == null ? "n/a" :
                string.Format(CultureInfo.InvariantCulture, "{0} built, {1} reused, {2} currently cached",
                    vehicleWorld.FreshVehicleBuilds - captureFreshAtStart,
                    vehicleWorld.ReusedVehicleBuilds - captureReusedAtStart,
                    vehicleWorld.ParkedCacheCount);
            captureReport = string.Format(CultureInfo.InvariantCulture,
                "Aaris {0} | {1} | {2}\n" +
                "{3:F1}s, {4} frames | {5:F1} FPS avg | p99 frame {6} ms | worst {7:F2} ms\n" +
                ">33.3 ms {8} | >=100 ms {9} | Unity reserved sampled peak {10:F0} MiB\n" +
                "Sampled CPU main/render/GPU ms {11}/{12}/{13}\n" +
                "Android thermal status {14} -> {15} (-1 unavailable)\n" +
                "Vehicles {16}",
                Application.version, SystemInfo.graphicsDeviceType, SystemInfo.graphicsDeviceName,
                captureFrameSum / 1000d, captureFrames, captureFrames * 1000d / captureFrameSum,
                CapturePercentile(0.99), captureWorstMs, captureStalls, captureLongStalls,
                capturePeakReservedMiB, FormatAverage(captureCpuSum, captureCpuCount),
                FormatAverage(captureRenderSum, captureRenderCount), FormatAverage(captureGpuSum, captureGpuCount),
                captureThermalStart, AarisAndroidThermalGovernor.ThermalStatus, vehicleSummary);

            int activeRenderers = 0;
            foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (renderer.enabled && !renderer.forceRenderingOff) activeRenderers++;
            var report = new StringBuilder(captureReport);
            report.AppendFormat(CultureInfo.InvariantCulture,
                "\np95 frame {0} ms | mean draws {1} | mean batches {2} | mean SetPass {7} | enabled renderers at end {3}" +
                "\nGC mean {4} B | GC max {5} B | intervals >20 ms {6}",
                CapturePercentile(0.95), FormatAverage(drawTotal, drawCount),
                FormatAverage(batchTotal, batchCount), activeRenderers,
                FormatAverage(gcTotal, gcCount), gcPeak >= 0 ? gcPeak.ToString(CultureInfo.InvariantCulture) : "n/a",
                hitchCount, FormatAverage(setPassTotal, setPassCount));
            report.AppendFormat(CultureInfo.InvariantCulture,
                "\nLongest run >=250 ms {0} frames | render counts use positive samples", longestStallRun);
            for (int i = 0; i < minutes.Length; i++)
            {
                MinuteSample m = minutes[i];
                if (m.frames == 0) continue;
                report.AppendFormat(CultureInfo.InvariantCulture,
                    "\nMinute {0} | frames {1} | {2:F1} FPS | >=50 ms {3} | >=100 ms {4}" +
                    " | mean draws {5} | mean GC B {6} | gear submissions saved/frame {7} | end thermal {8}",
                    i + 1, m.frames, 1000d * m.frames / m.elapsedMs, m.late, m.stalls,
                    FormatAverage(m.draws, m.drawSamples), FormatAverage(m.allocated, m.gcSamples),
                    FormatAverage(m.submissionsSaved, m.frames), m.lastThermal);
                report.AppendFormat(CultureInfo.InvariantCulture, " | worst {0:F1} ms", m.worstMs);
                if (m.fastestMs > 0f)
                    report.AppendFormat(CultureInfo.InvariantCulture,
                        " | paced target {0:F1}-{1:F1} FPS | >=1.42x interval {2}" +
                        " | late <100 ms {3} ({4} with streaming work)",
                        1000f / m.slowestMs, 1000f / m.fastestMs, m.overBudget,
                        m.shortLate, m.shortLateWithStreaming);
                report.AppendFormat(CultureInfo.InvariantCulture,
                    " | >=500 ms {0} | >=1000 ms {1} | >=100 ms with streaming work {2}" +
                    " | draws <100 ms {3} ({4} samples) | draws >=100 ms {5} ({6} samples) | peak draws {7}",
                    m.halfSecond, m.oneSecond, m.streamingStalls,
                    FormatAverage(m.draws - m.slowDraws, m.drawSamples - m.slowDrawSamples),
                    m.drawSamples - m.slowDrawSamples, FormatAverage(m.slowDraws, m.slowDrawSamples),
                    m.slowDrawSamples, m.drawSamples > 0 ? m.peakDraws.ToString(CultureInfo.InvariantCulture) : "n/a");
            }
            int retained = Math.Min(hitchCount, hitches.Length);
            report.Append("\nFrame intervals include the FPS cap; they are not CPU work time.");
            if (hitchCount > retained)
                report.AppendFormat(CultureInfo.InvariantCulture, "\nEVIDENCE INCOMPLETE: {0} intervals exceeded capture capacity.", hitchCount - retained);
            for (int i = Math.Max(0, retained - HitchReportLines); i < retained; i++)
            {
                HitchSample hitch = hitches[i];
                report.AppendFormat(CultureInfo.InvariantCulture,
                    "\nFrame {0}, {1:F2} ms, GC {2} B, signals {3}, streaming mask {4:X}, draws {5}, SetPass {6}",
                    hitch.sample, hitch.durationMs,
                    hitch.gcBytes >= 0 ? hitch.gcBytes.ToString(CultureInfo.InvariantCulture) : "n/a",
                    (AarisMobileStreamingFrameGate.FrameActivity)hitch.activity, hitch.streamingWork,
                    hitch.draws >= 0 ? hitch.draws.ToString(CultureInfo.InvariantCulture) : "n/a",
                    hitch.setPasses >= 0 ? hitch.setPasses.ToString(CultureInfo.InvariantCulture) : "n/a");
                if (hitch.view.phase != 0)
                    report.AppendFormat(CultureInfo.InvariantCulture, ", {0} at {1:F1}/{2:F1}/{3:F1}, yaw {4}{5}",
                        (AarisOfflineDrop.DropPhase)(hitch.view.phase - 1), hitch.view.position.x, hitch.view.position.y,
                        hitch.view.position.z, hitch.view.heading, hitch.view.terrainSide ? ", terrain side" : "");
                if (hitch.peakWorkMs > 0f)
                    report.AppendFormat(CultureInfo.InvariantCulture, ", longest measured {0} {1:F2} ms",
                        hitch.peakWork, hitch.peakWorkMs);
            }
            ExportCaptureHitches(retained);
            if (!string.IsNullOrEmpty(hitchCsvPath))
                report.Append("\nAll >20ms intervals are exported asynchronously: ").Append(hitchCsvPath);
            if (worstCount > 0)
                report.Append("\nWorst frame and lead-in: ").Append(Path.ChangeExtension(hitchCsvPath, "context.csv"));
            captureReport = report.ToString();
        }

        private void ExportCaptureHitches(int count)
        {
            // Formatting and file IO run after the measured window. The hot
            // capture path only writes structs into the preallocated buffer.
#if UNITY_EDITOR
            string folder = Path.Combine(Path.GetTempPath(), "aaris-mobile-perf");
#else
            string folder = Path.Combine(Application.persistentDataPath, "aaris-diagnostics");
#endif
            hitchCsvPath = Path.Combine(folder, "hitches_" +
                DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + ".csv");
            string path = hitchCsvPath;
            HitchSample[] samples = hitches;
            int contextLength = worstCount;
            FrameContext[] context = worst;
            hitchWriteTask = Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                using (var writer = new StreamWriter(path, false, Encoding.UTF8, 16384))
                    WriteHitchRows(writer, samples, count);
                if (contextLength > 0)
                {
                    using var history = new StreamWriter(Path.ChangeExtension(path, "context.csv"), false, Encoding.UTF8);
                    history.WriteLine("sample,unity_frame,interval_ms,gc_bytes,draws,activity_mask,streaming_mask,thermal_status,collider_refresh_ms,rival_camera_wake_ms,grass_submit_ms,grass_roots,grass_batches,grass_range_m");
                    for (int i = 0; i < contextLength; i++)
                    {
                        FrameContext c = context[i];
                        history.WriteLine(FormattableString.Invariant(
                            $"{c.sample},{c.frame},{c.intervalMs:F3},{c.gcBytes},{c.draws},{c.activity},{c.work},{c.thermal},{c.colliderMs:F3},{c.wakeMs:F3},{c.grassMs:F3},{c.grassRoots},{c.grassBatches},{c.grassRange:F1}"));
                    }
                }
            });
        }

        // The worker shares the managed heap with gameplay. Avoid a boxed
        // params array and formatted string for each of up to 60,128 rows.
        private static void WriteHitchRows(TextWriter writer, HitchSample[] samples, int count)
        {
            var names = Enum.GetNames(typeof(AarisMobileStreamingFrameGate.Work));
            var phases = Enum.GetNames(typeof(AarisOfflineDrop.DropPhase));
            var digits = new char[64]; // Enough for a finite float in fixed-point notation.
            writer.WriteLine("sample,unity_frame,interval_ms,cpu_main_latest_ms,cpu_render_latest_ms,gc_bytes,activity_mask,streaming_mask,draws,setpasses,peak_work,peak_work_ms,player_x,player_y,player_z,camera_yaw,drop_phase,terrain_side_hit");
            for (int i = 0; i < count; i++)
            {
                ref HitchSample sample = ref samples[i];
                WriteInteger(sample.sample);
                WriteInteger(sample.unityFrame);
                WriteTime(sample.durationMs);
                WriteTime(sample.cpuMainMs);
                WriteTime(sample.cpuRenderMs);
                WriteInteger(sample.gcBytes);
                WriteInteger(sample.activity);
                WriteInteger(sample.streamingWork);
                WriteInteger(sample.draws);
                WriteInteger(sample.setPasses);
                if (sample.peakWorkMs > 0f)
                {
                    writer.Write(names[(int)sample.peakWork]);
                    writer.Write(',');
                    WriteTime(sample.peakWorkMs, false);
                }
                else writer.Write(','); // Both fields empty when only admission was observed.
                if (sample.view.phase == 0) writer.Write(",,,,,,");
                else
                {
                    writer.Write(',');
                    WriteTime(sample.view.position.x);
                    WriteTime(sample.view.position.y);
                    WriteTime(sample.view.position.z);
                    WriteInteger(sample.view.heading);
                    writer.Write(phases[sample.view.phase - 1]);
                    writer.Write(sample.view.terrainSide ? ",1" : ",0");
                }
                writer.WriteLine();
            }

            void WriteInteger(long value)
            {
                if (!value.TryFormat(digits, out int written, default, CultureInfo.InvariantCulture))
                    throw new InvalidDataException("Hitch counter exceeded buffer");
                writer.Write(digits, 0, written);
                writer.Write(',');
            }

            void WriteTime(float value, bool comma = true)
            {
                if (!value.TryFormat(digits, out int written, "F3", CultureInfo.InvariantCulture))
                    throw new InvalidDataException("Hitch time exceeded buffer");
                writer.Write(digits, 0, written);
                if (comma) writer.Write(',');
            }
        }

        private string CaptureStatus(float now)
        {
            if (!capturing) return captureReport.Length > 0
                ? "Capture ready to copy" : "Capture includes a 20s warmup";
            bool warmingUp = now < captureStartsAt;
            int remaining = Mathf.Max(0, Mathf.CeilToInt((warmingUp ? captureStartsAt : captureEndsAt) - now));
            return (warmingUp ? "Capture warmup " : "Capture running ") + remaining + "s";
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) gestureFingers = 0;
            if (!capturing) return;
            if (paused)
            {
                if (capturePausedAt < 0f) capturePausedAt = Time.unscaledTime;
                contextCursor = contextCount = 0;
                Array.Clear(sections, 0, sections.Length);
                stallRun = 0;
            }
            else if (capturePausedAt >= 0f)
            {
                float gap = Mathf.Max(0f, Time.unscaledTime - capturePausedAt);
                captureStartsAt += gap;
                captureEndsAt += gap;
                capturePausedAt = -1f;
                skipCaptureFrame = true;
            }
        }

        private void HandleControls()
        {
            if (Input.GetKeyDown(KeyCode.F8)) SetOverlay(!overlayVisible);
            if (Input.GetKeyDown(KeyCode.F9)) SetLogging(!recording);
#if UNITY_ANDROID && !UNITY_EDITOR
            int fingers = Input.touchCount;
            int gesture = fingers == 3 || fingers == 4 ? fingers : 0;
            // Never turn a sustained Fire/Jump chord or camera drag into
            // diagnostic UI or disk logging. Require release before rearming.
            if (fingers < 3)
            {
                gestureFingers = 0;
                gestureConsumed = false;
                return;
            }
            if (gestureConsumed) return;
            if (gesture == 0 || gesture < gestureFingers || AarisBattleHUD.HasHeldButton)
            {
                gestureConsumed = true;
                return;
            }
            // A stationary thumb can still be steering or holding a wall preview.
            // A resting floating stick on blank ground has no movement intent.
            var player = AarisBattleHUD.InputPlayer;
            int steering = -1;
            if (player != null)
            {
                if (player.isActiveAndEnabled)
                {
                    if (player.MoveStickInput.sqrMagnitude > 0f) steering = player.MoveFingerId;
                }
                else if (player.Flight != null) steering = player.Flight.MoveFingerId;
            }
            bool starting = gesture != gestureFingers;
            bool addedContact = false;
            float tolerance = Screen.height * .02f;
            for (int i = 0; i < gesture; i++)
            {
                Touch touch = AarisHudButton.FrameTouch(i);
                if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled ||
                    touch.fingerId == steering || AarisVehicleHUD.OwnsDrivePointer(touch.fingerId) ||
                    AarisOfflineTacticalHUD.TryGetWallDragOrigin(touch.fingerId, out _))
                {
                    gestureConsumed = true;
                    return;
                }
                if (gestureFingers == 0)
                {
                    gestureStartTouches[i] = touch;
                    continue;
                }
                // The touch array can reorder. Measure displacement from
                // the original hold so even a slow swipe cancels it.
                int slot = 0;
                while (slot < gestureFingers && gestureStartTouches[slot].fingerId != touch.fingerId) slot++;
                // Adding a fourth finger restarts the timer, never the other
                // three origins. A second unknown ID means a replacement.
                if (slot == gestureFingers && starting && !addedContact)
                {
                    gestureStartTouches[slot] = touch;
                    addedContact = true;
                    continue;
                }
                if (slot == gestureFingers || touch.phase == TouchPhase.Began ||
                    (touch.position - gestureStartTouches[slot].position).sqrMagnitude > tolerance * tolerance)
                {
                    gestureConsumed = true;
                    return;
                }
            }
            if (starting)
            {
                gestureFingers = gesture;
                gestureStartedAt = Time.unscaledTime;
                return;
            }
            if (Time.unscaledTime < gestureReadyAt ||
                Time.unscaledTime - gestureStartedAt < GestureHoldSeconds)
                return;
            gestureConsumed = true;
            gestureReadyAt = Time.unscaledTime + GestureReleaseSeconds;
            if (gesture == 3) SetOverlay(!overlayVisible);
            else SetLogging(!recording);
#endif
        }

        private void SetOverlay(bool value)
        {
            overlayVisible = value;
            UpdateRecorders();
        }

        private void SetLogging(bool value)
        {
            if (value && writerFailed) return;
            if (value && string.IsNullOrEmpty(csvPath))
            {
                csvPath = Path.Combine(Application.persistentDataPath, "AarisDiagnostics",
                    "perf_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv");
                pendingCsv.AppendLine("utc,scene_build_index,avg_fps,p50_ms,p95_ms,p99_ms,worst_ms,stalls_50ms,stalls_100ms,cpu_main_last_ms,gc_last_bytes,unity_mono_mib,unity_reserved_mib,ai_spawned,ai_alive,ai_dormant,ai_virtual,ai_detailed_rigs,ai_far_meshes,ai_physical_receivers,ai_attackers");
            }
            recording = value;
            UpdateRecorders();
            if (!recording) TryFlushCsv();
        }

        private void UpdateRecorders()
        {
            bool needed = overlayVisible || recording || capturing;
            if (needed && !mainThreadRecorder.Valid)
                mainThreadRecorder = TryStartCounter(ProfilerCategory.Render, "CPU Main Thread Frame Time");
            if (needed && !gcAllocRecorder.Valid)
            {
                // GC.Alloc is an allocation marker, not the whole-frame byte
                // counter. Never label a marker duration/count as memory.
                try { gcAllocRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame"); }
                catch (Exception) { /* No fabricated zero when unavailable. */ }
            }
            if (capturing)
            {
                if (!renderThreadRecorder.Valid)
                    renderThreadRecorder = TryStartCounter(ProfilerCategory.Render, "CPU Render Thread Frame Time");
                if (!gpuRecorder.Valid)
                    gpuRecorder = TryStartCounter(ProfilerCategory.Render, "GPU Frame Time");
                if (!drawsRecorder.Valid)
                    drawsRecorder = TryStartCounter(ProfilerCategory.Render, "Draw Calls Count");
                if (!batchesRecorder.Valid)
                    batchesRecorder = TryStartCounter(ProfilerCategory.Render, "Batches Count");
                if (!setPassRecorder.Valid)
                    setPassRecorder = TryStartCounter(ProfilerCategory.Render, "SetPass Calls Count");
            }
            else
            {
                if (drawsRecorder.Valid) drawsRecorder.Dispose();
                if (batchesRecorder.Valid) batchesRecorder.Dispose();
                if (setPassRecorder.Valid) setPassRecorder.Dispose();
                if (renderThreadRecorder.Valid) renderThreadRecorder.Dispose();
                if (gpuRecorder.Valid) gpuRecorder.Dispose();
            }
            if (!needed)
            {
                if (mainThreadRecorder.Valid) mainThreadRecorder.Dispose();
                if (gcAllocRecorder.Valid) gcAllocRecorder.Dispose();
            }
        }

        private static ProfilerRecorder TryStartCounter(ProfilerCategory category, string name)
        {
            try { return ProfilerRecorder.StartNew(category, name); }
            catch (Exception) { return default; }
        }

        internal static long ReadGcAllocatedBytes(ProfilerRecorder recorder)
        {
            // Release players can omit this counter, and a newly started
            // recorder has no completed frame yet. Both are unavailable, not
            // evidence of zero allocations. Verify units before reading data.
            if (!recorder.Valid || recorder.UnitType != ProfilerMarkerDataUnit.Bytes ||
                recorder.Count == 0) return -1L;
            long value = recorder.LastValue;
            return value >= 0L ? value : -1L;
        }

        private void TryFlushCsv()
        {
            if (writeTask != null)
            {
                if (!writeTask.IsCompleted) return;
                if (writeTask.IsFaulted || writeTask.IsCanceled)
                {
                    writerFailed = true;
                    recording = false;
                    pendingCsv.Length = 0;
                }
                writeTask = null;
            }
            if (writerFailed || pendingCsv.Length == 0 || string.IsNullOrEmpty(csvPath)) return;
            string path = csvPath;
            string chunk = pendingCsv.ToString();
            pendingCsv.Length = 0;
            // Never block Unity's render thread on Android flash writes.
            writeTask = Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, chunk, Encoding.UTF8);
            });
        }

        private void OnGUI()
        {
            if (!overlayVisible) return;
            if (overlayStyle == null)
            {
                overlayStyle = new GUIStyle(GUI.skin.label);
                overlayStyle.normal.textColor = Color.white;
                overlayStyle.fontSize = 13;
                overlayStyle.wordWrap = true;
            }
            float width = Mathf.Min(356f, Screen.width - 16f);
            var outer = new Rect(8f, 8f, width, 224f);
            Color prior = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.82f);
            GUI.DrawTexture(outer, Texture2D.whiteTexture);
            GUI.color = prior;
            GUI.Label(new Rect(14f, 13f, width - 12f, 181f), display, overlayStyle);
            if (capturing)
            {
                if (GUI.Button(new Rect(14f, 193f, 110f, 30f), "Stop capture")) FinishCapture();
            }
            else
            {
                if (GUI.Button(new Rect(14f, 193f, 70f, 30f), "2 min")) StartCapture(120);
                if (GUI.Button(new Rect(90f, 193f, 70f, 30f), "20 min")) StartCapture(1200);
                // A 20 second warmup can miss ejection and most of a drop.
                if (GUI.Button(new Rect(166f, 193f, 72f, 30f), "60s now"))
                {
                    StartCapture(60);
                    if (capturing)
                    {
                        captureStartsAt = nextCaptureSampleAt = Time.unscaledTime;
                        captureEndsAt = captureStartsAt + 60f;
                    }
                }
                if (captureReport.Length > 0 &&
                    GUI.Button(new Rect(244f, 193f, 110f, 30f), "Copy report"))
                    GUIUtility.systemCopyBuffer = captureReport;
            }
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
            if (mainThreadRecorder.Valid) mainThreadRecorder.Dispose();
            if (gcAllocRecorder.Valid) gcAllocRecorder.Dispose();
            if (drawsRecorder.Valid) drawsRecorder.Dispose();
            if (batchesRecorder.Valid) batchesRecorder.Dispose();
            if (setPassRecorder.Valid) setPassRecorder.Dispose();
            if (renderThreadRecorder.Valid) renderThreadRecorder.Dispose();
            if (gpuRecorder.Valid) gpuRecorder.Dispose();
            TryFlushCsv();
        }
    }
}
