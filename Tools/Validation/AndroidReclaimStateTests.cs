using System;
using UnityEngine;

namespace UnityEngine
{
    public sealed class AsyncOperation { public bool isDone; }
    public static class Time
    {
        public static float unscaledTime, realtimeSinceStartup, smoothDeltaTime;
        public static int frameCount;
    }
    public static class Mathf { public static float Max(float a, float b) => Math.Max(a, b); }
    public static class Resources
    {
        public static int Calls;
        public static AsyncOperation Last;
        public static AsyncOperation UnloadUnusedAssets()
        {
            Calls++;
            Last = new AsyncOperation();
            return Last;
        }
    }
}

static class AarisOfflineFragGrenade
{
    internal static int Releases;
    internal static void ReleaseInactivePooledGrenades() { Releases++; }
}
static class AarisMobileStreamingFrameGate
{
    internal static int RetiredAdditiveSceneCount, Claims, Fences, NotificationFences;
    internal static float LastAdditiveSceneRetirementAt = -1f;
    internal static AsyncOperation unusedAssetCleanup;
    /* PRODUCTION_GLOBAL_CLEANUP_PREDICATE */
    internal static bool Constrained = true, AllowClaim = true, AllowDiagnostics = true;
    internal static bool IsConstrainedDevice() => Constrained;
    internal static float CurrentPacedFrameBudgetSeconds() => 1f / 30f;
    internal static bool TryClaimUnusedAssetCleanupFrame()
    { Claims++; return AllowClaim && !UnusedAssetCleanupInProgress; }
    internal static bool TryClaimNonessentialDiagnosticFrame() => AllowDiagnostics && !UnusedAssetCleanupInProgress;
    internal static void DeferOptionalWorkDuringAssetCleanup(AsyncOperation op)
    { Fences++; unusedAssetCleanup = op; }
    internal static void ClearRetiredAdditiveSceneSignals()
    { RetiredAdditiveSceneCount = 0; LastAdditiveSceneRetirementAt = -1f; }
    internal static void ReserveLowMemoryNotificationFrame() { NotificationFences++; }
}
static class AarisAndroidMemoryPressure
{
    internal static bool Available = true, Pressure;
    internal static int Queries;
    internal static float lastPressureAt = -1f;
    internal static bool RecentPressure => lastPressureAt >= 0f && Time.unscaledTime - lastPressureAt <= 10f;
    internal static bool TrySample(out bool pressure)
    {
        Queries++; pressure = Available && Pressure;
        if (Available) lastPressureAt = pressure ? Time.unscaledTime : -1f;
        return Available;
    }
}
sealed class RuntimeFixture
{
    /* PRODUCTION_CONSTANTS */
    /* PRODUCTION_CRITICAL_STATE */
    /* PRODUCTION_RESET */
    internal bool proactiveAssetCleanupPending;
    internal AsyncOperation unloading;
    internal float assetUnloadStartedRealtime = -1f, lastAssetUnloadElapsedMs = -1f;
    internal int assetUnloadStartedCount, assetUnloadCompletedCount, assetUnloadSuppressedCount;
    internal bool assetUnloadCompletionReportPending;
    internal int assetUnloadCompletionObservedFrame;
    private int lastDiagnosticFrame = -1;
    internal int LowMemoryRecords;
    internal bool ReportedAssetUnloadInProgress =>
        /* PRODUCTION_CLEANUP_DIAGNOSTIC_PREDICATE */;
    internal void Record(string reason)
    {
        if (reason != "low-memory") throw new Exception("unexpected report branch: " + reason);
        lastDiagnosticFrame = Time.frameCount;
        LowMemoryRecords++;
    }
    /* PRODUCTION_DIAGNOSTIC_GATE */
    internal void DeliverDiagnostics()
    {
        /* PRODUCTION_LOW_MEMORY_REPORT */
    }
    /* PRODUCTION_CALLBACK */
    internal void Step()
    {
        /* PRODUCTION_COMPLETION */
        /* PRODUCTION_CRITICAL */
        /* PRODUCTION_PRESSURE */
        /* PRODUCTION_PROACTIVE */
    }
}
static class ReclaimTests
{
    static int assertions;
    static void Check(bool result, string message) { assertions++; if (!result) throw new Exception(message); }
    static void At(float seconds)
    { Time.unscaledTime = Time.realtimeSinceStartup = seconds; Time.frameCount++; }
    static RuntimeFixture Reset()
    {
        RuntimeFixture.ResetCriticalAssetCleanupState();
        Resources.Calls = 0; Resources.Last = null;
        AarisOfflineFragGrenade.Releases = 0;
        AarisMobileStreamingFrameGate.Claims = AarisMobileStreamingFrameGate.Fences = AarisMobileStreamingFrameGate.NotificationFences = 0;
        AarisMobileStreamingFrameGate.unusedAssetCleanup = null;
        AarisMobileStreamingFrameGate.ClearRetiredAdditiveSceneSignals();
        AarisMobileStreamingFrameGate.AllowClaim = AarisMobileStreamingFrameGate.Constrained = true;
        AarisMobileStreamingFrameGate.AllowDiagnostics = true;
        AarisAndroidMemoryPressure.Available = true; AarisAndroidMemoryPressure.Pressure = false;
        AarisAndroidMemoryPressure.lastPressureAt = -1f; AarisAndroidMemoryPressure.Queries = 0;
        Time.smoothDeltaTime = 1f / 30f;
        At(0f);
        return new RuntimeFixture();
    }
    static void Retired(float at)
    { AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount++; AarisMobileStreamingFrameGate.LastAdditiveSceneRetirementAt = at; }
    static void OrdinaryAdmission()
    {
        var r = Reset();
        for (int match = 0; match < 3; match++)
        {
            r = new RuntimeFixture();
            for (int f = 0; f <= 9000; f++) { At(match * 300f + f / 30f); r.Step(); }
        }
        Check(Resources.Calls == 0 && AarisAndroidMemoryPressure.Queries == 0, "idle matches triggered120s or periodic reclaim");
        r = Reset(); Retired(0f); At(120f); r.Step();
        Check(Resources.Calls == 0 && AarisAndroidMemoryPressure.Queries == 1, "retirement without pressure reclaimed");
        AarisAndroidMemoryPressure.Pressure = true; AarisMobileStreamingFrameGate.Constrained = false; r.Step();
        Check(Resources.Calls == 0 && AarisAndroidMemoryPressure.Queries == 1, "unconstrained device polled/reclaimed");
        AarisMobileStreamingFrameGate.Constrained = true; AarisMobileStreamingFrameGate.AllowClaim = false; r.Step();
        Check(Resources.Calls == 0 && r.proactiveAssetCleanupPending, "denied frame lost pending request");
        AarisMobileStreamingFrameGate.AllowClaim = true; Time.smoothDeltaTime = .05f; r.Step();
        Check(Resources.Calls == 0, "bad frame admitted proactive scan");
        Time.smoothDeltaTime = 0f; r.Step(); Check(Resources.Calls == 0, "zero timing admitted proactive scan");
        Time.smoothDeltaTime = 1f / 30f; AarisMobileStreamingFrameGate.LastAdditiveSceneRetirementAt = 119f; r.Step();
        Check(Resources.Calls == 0, "less than2s calm admitted");
        At(121f); r.Step();
        Check(Resources.Calls == 1 && r.assetUnloadStartedCount == 1 && AarisMobileStreamingFrameGate.Fences == 1, "pressure/calm/frame admission missing");
        Check(AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount == 0 && !r.proactiveAssetCleanupPending, "retirement/request not consumed");
        Retired(122f); At(140f); r.Step(); Check(Resources.Calls == 1, "pending operation overlapped");
        Resources.Last.isDone = true; r.Step();
        Check(r.assetUnloadCompletedCount == 1 && r.lastAssetUnloadElapsedMs == 19000f, "completion evidence wrong");
        r.Step(); Check(r.assetUnloadCompletedCount == 1, "completion counted twice");
        Check(Resources.Calls == 1, "30s proactive cooldown skipped");
        At(151f); r.Step(); Check(Resources.Calls == 2, "due proactive retry omitted");
    }
    static void CriticalPriorityAndCooldown()
    {
        var r = Reset(); Retired(99f); At(100f);
        Time.smoothDeltaTime = .5f; AarisMobileStreamingFrameGate.AllowClaim = false;
        r.OnLowMemory();
        Check(AarisMobileStreamingFrameGate.NotificationFences == 1 && Resources.Calls == 0, "callback blocked/did native reclaim");
        r.Step();
        Check(Resources.Calls == 1 && AarisMobileStreamingFrameGate.Claims == 0 && AarisOfflineFragGrenade.Releases == 1, "critical notification obeyed optional gate");
        Check(RuntimeFixture.lowMemoryReportPending && RuntimeFixture.proactiveAssetCleanupAfter == 130f && RuntimeFixture.unloadAfter == 130f, "critical evidence/cooldowns absent");
        Check(AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount == 0, "critical did not cover retired scenes");
        Resources.Last.isDone = true; At(101f); r.Step();
        r.OnLowMemory(); r.Step();
        Check(Resources.Calls == 1 && r.assetUnloadSuppressedCount == 1 && AarisOfflineFragGrenade.Releases == 2, "repeated critical event bypassed cooldown or pool release");
        Check(RuntimeFixture.criticalAssetCleanupPending, "deferred critical notification was discarded");
        int notificationFrame = RuntimeFixture.lowMemoryReportObservedFrame;
        for (int frame = 0; frame < 800; frame++) { At(102f + frame / 30f); r.Step(); }
        Check(Resources.Calls == 1 && r.assetUnloadSuppressedCount == 1 && AarisOfflineFragGrenade.Releases == 2 &&
            RuntimeFixture.lowMemoryReportObservedFrame == notificationFrame, "retry frames repeated callback side effects");
        At(130f); r.Step(); Check(Resources.Calls == 2 && !RuntimeFixture.criticalAssetCleanupPending, "coalesced critical request not retried aftercooldown");

        r = Reset(); At(100f); Retired(97f); AarisAndroidMemoryPressure.Pressure = true; r.Step();
        Check(Resources.Calls == 1, "proactive setup");
        Resources.Last.isDone = true; At(101f); r.OnLowMemory(); r.Step();
        Check(Resources.Calls == 2 && AarisOfflineFragGrenade.Releases == 1, "genuine critical escalation blocked by proactive cooldown");
    }
    static void StalePressureAndCriticalDuringProactive()
    {
        var r = Reset(); Retired(97f); At(100f); AarisAndroidMemoryPressure.Pressure = true;
        AarisMobileStreamingFrameGate.AllowClaim = false; r.Step();
        Check(r.proactiveAssetCleanupPending && Resources.Calls == 0, "stale setup");
        // A delayed/backgrounded JNI result leaves no fresh signal. The
        // production sampler reports false until its one worker completes.
        AarisAndroidMemoryPressure.Available = false; AarisMobileStreamingFrameGate.AllowClaim = true;
        At(120f); Check(!AarisAndroidMemoryPressure.RecentPressure, "signal should be stale"); r.Step();
        Check(Resources.Calls == 0, "stale pending pressure admitted native reclaim");
        AarisAndroidMemoryPressure.Available = true; AarisAndroidMemoryPressure.Pressure = false;
        At(121f); r.Step(); Check(Resources.Calls == 0 && !r.proactiveAssetCleanupPending, "healthy resample retained request");
        AarisAndroidMemoryPressure.Pressure = true; At(122f); r.Step();
        Check(Resources.Calls == 1, "fresh pressure could not re-admit deferred reclaim");

        r = Reset(); At(100f); Retired(97f); AarisAndroidMemoryPressure.Pressure = true; r.Step();
        At(101f); r.OnLowMemory(); r.Step();
        Check(Resources.Calls == 1 && r.assetUnloadSuppressedCount == 1 && AarisOfflineFragGrenade.Releases == 1,
            "critical during pending proactive setup");
        int notificationFrame = RuntimeFixture.lowMemoryReportObservedFrame;
        Check(RuntimeFixture.criticalAssetCleanupPending, "critical during proactive lost its pending request");
        Resources.Last.isDone = true; At(102f); r.Step();
        Check(Resources.Calls == 2 && !RuntimeFixture.criticalAssetCleanupPending && r.assetUnloadCompletedCount == 1,
            "critical escalation did not follow completed proactive operation");
        Check(AarisOfflineFragGrenade.Releases == 1 && r.assetUnloadSuppressedCount == 1 &&
            RuntimeFixture.lowMemoryReportObservedFrame == notificationFrame, "deferred escalation repeated pool release/notification report");
        Resources.Last.isDone = true; At(103f); r.Step(); At(140f); r.Step();
        Check(Resources.Calls == 2 && r.assetUnloadCompletedCount == 2, "critical retry repeated without another event");
    }
    static void CoalescedCriticalCallbacks()
    {
        var r = Reset(); At(100f);
        for (int i = 0; i < 5; i++) r.OnLowMemory();
        r.Step();
        Check(Resources.Calls == 1 && AarisOfflineFragGrenade.Releases == 1 && RuntimeFixture.lowMemoryReportPending,
            "same-frame notification cohort did not coalesce");
        At(101f); for (int i = 0; i < 5; i++) r.OnLowMemory(); r.Step();
        int notificationFrame = RuntimeFixture.lowMemoryReportObservedFrame;
        Check(RuntimeFixture.criticalAssetCleanupPending && r.assetUnloadSuppressedCount == 1 && AarisOfflineFragGrenade.Releases == 2,
            "in-flight notification cohort not retained once");
        // The operation completing after its cooldown must allow exactly one
        // follow-up even if no additional OS callback is delivered.
        At(140f); r.Step(); Check(Resources.Calls == 1, "active scan overlapped aftercooldown");
        Resources.Last.isDone = true; r.Step();
        Check(Resources.Calls == 2 && !RuntimeFixture.criticalAssetCleanupPending && AarisOfflineFragGrenade.Releases == 2 &&
            RuntimeFixture.lowMemoryReportObservedFrame == notificationFrame, "in-flight cohort replayed callback or failed to retry");
    }
    static void CrossMatchActiveOperation()
    {
        var oldRuntime = Reset(); At(100f); oldRuntime.OnLowMemory(); oldRuntime.Step();
        var previousOperation = Resources.Last;
        // A scene reload creates a fresh manager, but Unity owns the operation
        // and the shared gate still holds it. No old MonoBehaviour is retained.
        var newRuntime = new RuntimeFixture(); At(101f); newRuntime.OnLowMemory(); newRuntime.Step();
        int notificationFrame = RuntimeFixture.lowMemoryReportObservedFrame;
        Check(!previousOperation.isDone && Resources.Calls == 1 && RuntimeFixture.criticalAssetCleanupPending,
            "new match overlapped old scene's active reclaim or lost critical intent");
        At(102f); newRuntime.Step();
        Check(Resources.Calls == 1 && AarisOfflineFragGrenade.Releases == 2 &&
            newRuntime.assetUnloadSuppressedCount == 1 && RuntimeFixture.lowMemoryReportObservedFrame == notificationFrame,
            "cross-match wait repeated callback side effects");
        previousOperation.isDone = true;
        AarisMobileStreamingFrameGate.AllowClaim = false; Time.smoothDeltaTime = .5f;
        newRuntime.Step();
        Check(Resources.Calls == 1 && RuntimeFixture.criticalAssetCleanupPending,
            "new match reset the process critical cooldown");
        At(130f); newRuntime.Step();
        Check(Resources.Calls == 2 && !RuntimeFixture.criticalAssetCleanupPending,
            "critical retry did not follow old scene's cooldown independently of optional frame gate");
    }
    static void CrossMatchPendingIntent()
    {
        var oldRuntime = Reset(); At(100f); Retired(97f); AarisAndroidMemoryPressure.Pressure = true;
        oldRuntime.Step();
        var previousOperation = Resources.Last;
        At(101f); oldRuntime.OnLowMemory(); oldRuntime.Step();
        int notificationFrame = RuntimeFixture.lowMemoryReportObservedFrame;
        Check(Resources.Calls == 1 && RuntimeFixture.criticalAssetCleanupPending &&
            AarisOfflineFragGrenade.Releases == 1 && RuntimeFixture.lowMemoryReportPending,
            "old match did not retain its deferred critical cohort");
        oldRuntime = null;
        var newRuntime = new RuntimeFixture(); At(102f); newRuntime.Step();
        Check(Resources.Calls == 1 && RuntimeFixture.criticalAssetCleanupPending &&
            AarisOfflineFragGrenade.Releases == 1 && RuntimeFixture.lowMemoryReportObservedFrame == notificationFrame,
            "scene destruction lost intent or repeated pool release/notification evidence");
        previousOperation.isDone = true;
        AarisMobileStreamingFrameGate.AllowClaim = false; Time.smoothDeltaTime = .5f;
        At(103f); newRuntime.Step();
        Check(Resources.Calls == 2 && !RuntimeFixture.criticalAssetCleanupPending &&
            AarisOfflineFragGrenade.Releases == 1 && RuntimeFixture.lowMemoryReportPending,
            "old scene's critical escalation did not survive until proactive completion");
        newRuntime.DeliverDiagnostics();
        Check(newRuntime.LowMemoryRecords == 0 && RuntimeFixture.lowMemoryReportPending,
            "new scene logged deferred cohort during native cleanup");
        Resources.Last.isDone = true; At(104f); newRuntime.Step(); newRuntime.DeliverDiagnostics();
        Check(newRuntime.LowMemoryRecords == 0, "completion frame admitted notification profiler work");
        At(105f); newRuntime.DeliverDiagnostics(); newRuntime.DeliverDiagnostics();
        Check(newRuntime.LowMemoryRecords == 1 && !RuntimeFixture.lowMemoryReportPending &&
            AarisOfflineFragGrenade.Releases == 1,
            "deferred cohort was lost or logged/trimmed twice after scene change");

        // Even a callback immediately before scene destruction is a process
        // signal. Its next manager handles the original cohort exactly once.
        oldRuntime = Reset(); At(100f); oldRuntime.OnLowMemory(); oldRuntime = null;
        newRuntime = new RuntimeFixture(); At(101f); newRuntime.Step();
        Check(Resources.Calls == 1 && AarisOfflineFragGrenade.Releases == 1 &&
            RuntimeFixture.lowMemoryReportPending && !RuntimeFixture.lowMemoryPending,
            "callback before scene destruction was lost or handled twice");
    }
    static void CrossMatchProactiveCooldown()
    {
        var oldRuntime = Reset(); At(100f); oldRuntime.OnLowMemory(); oldRuntime.Step();
        Resources.Last.isDone = true; At(101f); oldRuntime.Step();
        var newRuntime = new RuntimeFixture(); At(102f); Retired(99f); AarisAndroidMemoryPressure.Pressure = true;
        newRuntime.Step();
        Check(Resources.Calls == 1 && newRuntime.proactiveAssetCleanupPending,
            "new scene bypassed proactive cooldown set by old critical cleanup");
        At(130f); newRuntime.Step();
        Check(Resources.Calls == 2, "process proactive cooldown did not permit due cleanup");
        Resources.Last.isDone = true; At(131f); newRuntime.Step();
        var thirdRuntime = new RuntimeFixture(); At(133f); Retired(130f); thirdRuntime.Step();
        Check(Resources.Calls == 2, "new scene reset cooldown set by old proactive cleanup");
        At(160f); thirdRuntime.Step(); Check(Resources.Calls == 3, "post-restart proactive retry was lost");
    }
    static void CrossMatchCleanupDiagnostics()
    {
        var oldRuntime = Reset();
        Check(!oldRuntime.ReportedAssetUnloadInProgress, "idle manager reported native cleanup");
        At(100f); oldRuntime.OnLowMemory(); oldRuntime.Step();
        var previousOperation = Resources.Last;
        Check(oldRuntime.ReportedAssetUnloadInProgress, "originating manager lost active cleanup evidence");
        oldRuntime = null;
        var newRuntime = new RuntimeFixture();
        Check(newRuntime.unloading == null && newRuntime.ReportedAssetUnloadInProgress,
            "new scene reported idle while previous scene's native cleanup remained active");
        Check(newRuntime.assetUnloadStartedCount == 0 && newRuntime.assetUnloadCompletedCount == 0,
            "shared progress incorrectly changed scene-local counter meanings");
        previousOperation.isDone = true;
        Check(!newRuntime.ReportedAssetUnloadInProgress,
            "completed shared operation remained reported as active");
        Check(newRuntime.assetUnloadStartedCount == 0 && newRuntime.assetUnloadCompletedCount == 0,
            "observing shared completion fabricated local counter events");
        // Preserve the local-operation evidence on non-Android/editor paths
        // where the shared gate is not attached to the native request.
        var localOnly = Reset(); localOnly.unloading = new AsyncOperation();
        Check(AarisMobileStreamingFrameGate.unusedAssetCleanup == null && localOnly.ReportedAssetUnloadInProgress,
            "local native operation disappeared from diagnostics");
        localOnly.unloading.isDone = true;
        Check(!localOnly.ReportedAssetUnloadInProgress, "completed local operation reported active");
    }
    static void Main()
    {
        OrdinaryAdmission(); CriticalPriorityAndCooldown(); StalePressureAndCriticalDuringProactive();
        CoalescedCriticalCallbacks(); CrossMatchActiveOperation(); CrossMatchPendingIntent(); CrossMatchProactiveCooldown();
        CrossMatchCleanupDiagnostics();
        Console.WriteLine("ANDROID_RECLAIM_STATE_CSHARP_PASS assertions=" + assertions);
    }
}
