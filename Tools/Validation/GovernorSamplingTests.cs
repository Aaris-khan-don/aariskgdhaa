using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering.Universal;
using Aaris.MapReview;

namespace UnityEngine
{
    public class Object { }
    public class GameObject : Object { }
    public class AudioClip : Object { }
    public class TextAsset : Object { }
    public class AsyncOperation { public bool isDone; public int priority; }
    public sealed class ResourceRequest : AsyncOperation { }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    { public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType type) { } }
    public static class Time
    {
        public static int frameCount;
        public static float unscaledTime, unscaledDeltaTime;
    }
    public static class Application { public static int targetFrameRate = 30; }
    public struct RefreshRate { public double value; }
    public struct Resolution { public RefreshRate refreshRateRatio; }
    public static class Screen { public static Resolution currentResolution; }
    public static class SystemInfo
    { public static int systemMemorySize = 4096; public static string graphicsDeviceName = "Adreno (TM) 610"; }
    public static class Resources
    { public static ResourceRequest LoadAsync<T>(string path) where T : Object { return new ResourceRequest(); } }
    public static class QualitySettings { public static int asyncUploadTimeSlice = 2; }
    public struct FrameTiming
    {
        public double cpuMainThreadFrameTime, cpuRenderThreadFrameTime, gpuFrameTime;
        public ulong frameStartTimestamp;
    }
    public static class FrameTimingManager
    {
        public static FrameTiming Latest;
        public static bool Enabled = true;
        public static bool IsFeatureEnabled() => Enabled;
        public static void CaptureFrameTimings() { }
        public static uint GetLatestTimings(uint count, FrameTiming[] result) { result[0] = Latest; return 1u; }
    }
    public static class Mathf
    {
        public static int Min(int a,int b) => Math.Min(a,b);
        public static float Min(float a,float b) => Math.Min(a,b);
        public static int Max(int a,int b) => Math.Max(a,b);
        public static float Max(float a,float b) => Math.Max(a,b);
        public static float Abs(float value) => Math.Abs(value);
        public static int CeilToInt(float value) => (int)Math.Ceiling(value);
        public static int RoundToInt(float value) => (int)Math.Round(value);
        public static int Clamp(int v,int a,int b) => Math.Max(a,Math.Min(v,b));
        public static float Clamp(float v,float a,float b) => Math.Max(a,Math.Min(v,b));
    }
}
namespace UnityEngine.Rendering.Universal
{ public sealed class UniversalRenderPipelineAsset { public float renderScale = 1f; } }
namespace UnityEngine.Profiling
{
    public static class Profiler
    {
        public static int Reads;
        public static long GetAllocatedMemoryForGraphicsDriver() { Reads++; return 0L; }
    }
}
namespace Aaris.MapReview
{
    internal static class AarisAndroidThermalGovernor
    {
        internal static bool ModerateThermalPressure, SuspendSpeculativePrefetch;
    }
    internal sealed class AarisMobileRuntime
    {
        private readonly float[] frameTimes = new float[180], sortedTimes = new float[180];
        private int frameIndex, frameCount;
        private const float ReportInterval = 15f;
        private float sampleAt;
        private bool resumeLandscapeWind;
        private int lastDiagnosticFrame = -1, lowMemoryReportObservedFrame = -1,
            assetUnloadCompletionObservedFrame = -1;
        private readonly UniversalRenderPipelineAsset androidPipeline = new UniversalRenderPipelineAsset();
        private bool adaptiveAndroidResolution = true;
        private float minimumAndroidRenderScale = 0.84f, originalRenderScale = 1f, lastAppliedRenderScale = 1f;
        private int slowIntervals, steadyIntervals, lastTargetFps;
        private float lastEffectiveTargetFps;
        private int originalAsyncUploadTimeSlice = 2, appliedAsyncUploadTimeSlice = 2;
        private int previousImportDeferrals, asyncUploadRecoveryWindows;
        private bool asyncUploadGovernorReady = true, modifiedAsyncUploadTimeSlice;
        private readonly FrameTiming[] mobileFrameTimings = new FrameTiming[1];
        private int timingFrameCounter, timingSamples, gpuLimitedSamples, cpuLimitedSamples;
        private double gpuFrameTimeTotalMs, cpuMainTimeTotalMs, cpuRenderTimeTotalMs;
        private int peakFixedStepsInWindow, fixedStepsInWindow;
        /* GOVERNOR_FIELDS */

        private sealed class Sample
        {
            public int targetFps, frameSamples, framesOver50Ms, gpuTimingSamples,
                gpuLimitedSamples, cpuLimitedSamples, asyncUploadTimeSliceMs;
            public float effectiveTargetFps, averageFps, p75FrameMs, p95FrameMs, p99FrameMs,
                maxFrameMs, meanGpuFrameMs, meanCpuMainMs, meanCpuRenderMs, renderScale;
            public long estimatedGraphicsDriverBytes;
        }
        internal int DiagnosticRecords, LastDiagnosticFrameSamples, LastDiagnosticGpuSamples;
        internal float RenderScale => androidPipeline.renderScale;
        internal int PendingDiagnosticGpuSamples => timingSamples;
        internal int BufferedFrames => frameCount;

        internal AarisMobileRuntime()
        {
            lastTargetFps = Application.targetFrameRate;
            lastEffectiveTargetFps = EffectiveAndroidTargetFps(lastTargetFps);
            sampleAt = Time.unscaledTime + ReportInterval;
            /* GOVERNOR_INITIALIZATION */
        }
        internal void ChangeTargetHistoryForTest() { lastTargetFps = 60; lastEffectiveTargetFps = 60f; }
        internal void Resume() { OnApplicationPause(false); }
        internal void Step(int frame, float now, float delta, double cpuMs, double gpuMs)
        {
            Time.frameCount = frame; Time.unscaledTime = now; Time.unscaledDeltaTime = delta;
            FrameTimingManager.Latest = new FrameTiming {
                cpuMainThreadFrameTime=cpuMs, cpuRenderThreadFrameTime=cpuMs/2d,
                gpuFrameTime=gpuMs, frameStartTimestamp=(ulong)frame
            };
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            SampleMobileFrameTiming();
            /* FRAME_RING_UPDATE */
            /* PERIODIC_UPDATE_TAIL */
        }
        private void Record(string reason)
        {
            // The actual full report is an expensive boundary. Count its
            // admission, then execute its real numeric/tuning/reset section.
            // Profiler, JSON and file subsystems are controlled API fixtures.
            DiagnosticRecords++;
            lastDiagnosticFrame = Time.frameCount;
            var s = new Sample { targetFps = Application.targetFrameRate };
            PopulateFrameSummary(s);
            /* REPORT_TIMING_AND_POLICY */
            LastDiagnosticFrameSamples = s.frameSamples;
            LastDiagnosticGpuSamples = s.gpuTimingSamples;
        }
        /* PRODUCTION_METHODS */
    }
}
internal static class GovernorSamplingTests
{
    private static int checks, failures;
    private static void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    }
    private static AarisMobileRuntime Configure()
    {
        typeof(AarisMobileStreamingFrameGate).GetMethod("Reset", BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
        Time.frameCount=0; Time.unscaledTime=0f; Time.unscaledDeltaTime=.05f;
        Application.targetFrameRate=30;
        Screen.currentResolution = new Resolution { refreshRateRatio = new RefreshRate { value=60d } };
        QualitySettings.asyncUploadTimeSlice=2;
        FrameTimingManager.Enabled=true;
        AarisAndroidThermalGovernor.ModerateThermalPressure=false;
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch=false;
        UnityEngine.Profiling.Profiler.Reads=0;
        return new AarisMobileRuntime();
    }
    private static void Run(AarisMobileRuntime runtime,int first,int last,float delta,double cpu,double gpu)
    {
        for (int frame=first;frame<=last;frame++) runtime.Step(frame,frame*delta,delta,cpu,gpu);
    }
    private static void GpuPressureProgress()
    {
        var runtime=Configure();
        Run(runtime,1,599,.05f,12d,40d);
        Check(runtime.RenderScale==1f,"first slow window retains authored hysteresis");
        Run(runtime,600,1200,.05f,12d,40d);
        Console.WriteLine("SUSTAINED_GPU_POLICY scale="+runtime.RenderScale+" reports="+runtime.DiagnosticRecords);
        Check(Math.Abs(runtime.RenderScale-.90f)<.001f,"two pairs of slow windows reach existing .90 scale after 60 seconds");
        Check(runtime.DiagnosticRecords==0 && UnityEngine.Profiling.Profiler.Reads==0,
            "GPU pressure still suppresses optional profiler/diagnostic work");
        Check(runtime.PendingDiagnosticGpuSamples==80,
            "independent governor samples do not erase pending telemetry GPU evidence");
        Run(runtime,1201,3600,.05f,12d,40d);
        Check(Math.Abs(runtime.RenderScale-.84f)<.001f,"existing serialized scale floor is preserved under long pressure");
    }
    private static void CpuAndMixedPressure()
    {
        foreach (bool mixed in new[] { false,true })
        {
            var runtime=Configure();
            Run(runtime,1,1800,.05f,50d,mixed?50d:12d);
            Check(runtime.RenderScale==1f, mixed?"mixed pressure retains resolution":"CPU-bound pressure retains resolution");
            Check(runtime.DiagnosticRecords==0,"CPU/mixed pressure does not elevate optional diagnostics");
        }
    }
    private static void ImportPressureProgress()
    {
        var runtime=Configure();
        Time.frameCount=1; Time.unscaledTime=.06f; Time.unscaledDeltaTime=.016f;
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        ResourceRequest loading=AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>("controlled-import");
        if (loading==null) throw new Exception("Fixture could not start initial import");
        Run(runtime,2,501,.06f,12d,50d);
        Check(QualitySettings.asyncUploadTimeSlice==1,
            "existing numeric upload governor receives pressure window while diagnostics wait on import");
        Check(runtime.DiagnosticRecords==0 && UnityEngine.Profiling.Profiler.Reads==0,
            "numeric upload response performs no diagnostic profiler snapshot");
        loading.isDone=true;
    }
    private static void AdmittedReportAndResume()
    {
        var runtime=Configure();
        runtime.ChangeTargetHistoryForTest();
        Run(runtime,1,900,1f/60f,5d,5d);
        Check(runtime.DiagnosticRecords==1 && runtime.LastDiagnosticFrameSamples==180 && runtime.LastDiagnosticGpuSamples==60,
            "target-change window preserves admitted report's frame and GPU summary");
        Check(runtime.BufferedFrames==0,"existing display-change pacing history reset remains effective");
        runtime=Configure();
        Run(runtime,1,300,.05f,12d,40d);
        runtime.Resume();
        Run(runtime,301,599,.05f,12d,40d);
        Check(runtime.RenderScale==1f,"resume clears old slow-window pressure before next deadline");
        Run(runtime,600,899,.05f,12d,40d);
        Check(runtime.RenderScale==1f,"resume retains two independent slow windows before adaptation");
        Run(runtime,900,900,.05f,12d,40d);
        Check(Math.Abs(runtime.RenderScale-.95f)<.001f,"post-resume numeric sampling eventually resumes ordinary policy");
    }
    public static int Main()
    {
        try { GpuPressureProgress(); CpuAndMixedPressure(); ImportPressureProgress(); AdmittedReportAndResume(); }
        catch (Exception e) { failures++; Console.WriteLine("FAIL fixture exception: "+e); }
        Console.WriteLine("GOVERNOR_SAMPLING_CHECKS="+checks+" FAILURES="+failures);
        Console.WriteLine("Exact production policy, sampling, frame admission and scheduling bodies; controlled Unity APIs. No device FPS, GPU render quality, or native setter latency measured.");
        return failures==0?0:1;
    }
}
