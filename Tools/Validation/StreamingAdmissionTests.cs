// Controlled API fixtures around the ENTIRE production gate, not a policy mirror.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Aaris.MapReview;

namespace UnityEngine
{
    public class Object { }
    public class Renderer : Object { }
    public class GameObject : Object
    {
        public Renderer renderer;
        public int rendererReads;
        public T GetComponentInChildren<T>(bool includeInactive) where T : Object
        { rendererReads++; return renderer as T; }
    }
    public class AudioClip : Object { }
    public class TextAsset : Object { }
    public sealed class CharacterController : Object { public bool enabled, destroyed; }
    public class AsyncOperation
    {
        private bool done;
        public int reads, priority;
        public bool isDone { get { reads++; return done; } set { done = value; } }
    }
    public class Mesh : Object { }
    public sealed class ResourceRequest : AsyncOperation
    {
        private Object value;
        public int assetReads;
        public Object asset { get { assetReads++; return value; } set { this.value = value; } }
    }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType type) { }
    }
    public static class Time
    {
        private static int frame;
        public static int frameReads;
        public static int frameCount { get { frameReads++; return frame; } set { frame = value; } }
        public static float unscaledDeltaTime;
        public static float unscaledTime;
        public static float time => unscaledTime;
    }
    public static class Application { public static int targetFrameRate = 30; public static bool isPlaying = true; }
    public struct RefreshRate { public double value; }
    public struct Resolution { public RefreshRate refreshRateRatio; }
    public static class Screen
    {
        public const int width = 1280, height = 720;
        public static int reads;
        public static Resolution resolution;
        public static Resolution currentResolution { get { reads++; return resolution; } }
    }
    public enum TouchPhase { Began, Moved, Stationary, Ended, Canceled }
    public struct Vector2
    {
        public float x, y;
        public float sqrMagnitude => x * x + y * y;
        public static float Dot(Vector2 a, Vector2 b) => a.x * b.x + a.y * b.y;
        public static Vector2 operator -(Vector2 a, Vector2 b) =>
            new Vector2 { x = a.x - b.x, y = a.y - b.y };
    }
    public struct Touch { public int fingerId; public TouchPhase phase; public Vector2 position, deltaPosition; }
    public sealed class AarisThirdPersonPlayer
    {
        public int MoveFingerId = -1, LookFingerId = -1;
        public Vector2 LastLookPosition;
        public AarisOfflineDrop Flight;
        /* AIM_METHODS */
        public bool isActiveAndEnabled = true;
    }
    public sealed class AarisOfflineDrop
    {
        public int LookFingerId = -1, MoveFingerId = -1;
        public Vector2 LastLookPosition;
#if UNITY_ANDROID && !UNITY_EDITOR
        private int retiredVisualFrame = -1;
        public bool TryReserveRetirement(float due) { /* FLIGHT_RETIRE */ }
#endif
    }
    public static class AarisHudButton
    {
        /* FRAME_TOUCH */
        public static void ResetSnapshot() => sampledFrame = -1;
    }
    public static class AarisOfflineTacticalHUD
    {
        public static int wallDrag = -1;
        public static Vector2 wallOrigin;
        public static bool TryGetWallDragOrigin(int id, out Vector2 origin)
        {
            origin = wallOrigin;
            return id == wallDrag;
        }
    }
    public static class AarisVehicleHUD
    {
        public static int arrow = -1;
        public static bool OwnsDrivePointer(int id) => id == arrow;
    }
    public static class AarisBattleHUD
    {
        public static bool HasDueFireInput;
        public static int fireDrag = -1, button = -1;
        public static Vector2 fireOrigin;
        public static bool TryGetFireDragOrigin(int id, out Vector2 origin, out bool captured)
        {
            captured = id == button || id == fireDrag;
            origin = fireOrigin;
            return id == fireDrag;
        }
        public static AarisThirdPersonPlayer InputPlayer;
    }
    public static class Input
    {
        public static Touch[] touches;
        public static int touchCount => touches.Length;
        public static int reads;
        public static Touch GetTouch(int i) { reads++; return touches[i]; }
    }
    public static class Mathf
    {
        public static float Abs(float a) => Math.Abs(a);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
    }
    public static class SystemInfo
    {
        public static int ram, memoryReads, gpuReads;
        public static string gpu;
        public static int systemMemorySize { get { memoryReads++; return ram; } }
        public static string graphicsDeviceName { get { gpuReads++; return gpu; } }
    }
    public static class Resources
    {
        public static int requests;
        public static ResourceRequest last;
        public static string lastPath;
        public static ResourceRequest LoadAsync<T>(string path) where T : Object
        { requests++; lastPath = path; return last = new ResourceRequest(); }
    }
}

namespace Aaris.MapReview
{
    // Only native handles/disposal are controlled here. The runner inserts the
    // production retirement method, and it calls the complete production gate.
    // This is a scheduling regression, not a Unity destruction-time benchmark.
    internal sealed class RivalReceiverRetirementFixture
    {
        internal sealed class Receiver
        {
            internal int disposals;
            internal void Dispose() { disposals++; }
        }
        private CharacterController capsule = new CharacterController();
        private Receiver hitReceiver = new Receiver();
        private bool virtualBody = true;
        /* RECEIVER_RETIREMENT_POLICY */
        private float receiverUnusedSince;
        private static int lastReceiverRetireFrame = -1;
        internal CharacterController Capsule => capsule;
        internal Receiver Query => hitReceiver;
        internal float PendingSince => receiverUnusedSince;
        internal static int LastRetiredFrame => lastReceiverRetireFrame;
        internal static float DistantSquared => (ReceiverRetireDistance + 10f) * (ReceiverRetireDistance + 10f);
        internal static float NearSquared => (ReceiverRetireDistance - 1f) * (ReceiverRetireDistance - 1f);
        internal float DueAt => receiverUnusedSince + ReceiverRetireAfterSeconds;
        internal bool Virtual { set { virtualBody = value; } }
        internal int destroyedCount;
        internal RivalReceiverRetirementFixture(float since = 1f) { receiverUnusedSince = since; }
        internal static void Reset() { lastReceiverRetireFrame = -1; }
        private void Destroy(CharacterController retired) { retired.destroyed = true; destroyedCount++; }
        internal void Retire(float now, float distanceSquared, bool needed = false) =>
            RetireUnusedPhysicalReceiver(now, distanceSquared, needed);
        private void RetireUnusedPhysicalReceiver(float now, float playerDistanceSqr, bool needsPhysicalReceiver)
        { /* RECEIVER_RETIREMENT_BODY */ }
    }
    // Production governor polls Android on a coroutine. This fixture exposes
    // only its cached decisions to compile/test the actual admission gate.
    internal static class AarisAndroidThermalGovernor
    {
        internal static bool SuspendSpeculativePrefetch;
        internal static bool ModerateThermalPressure;
    }

    public static class AarisMobileRuntime
    {
        /* GPU_POLICY */
    }
}

internal static class StreamingAdmissionTests
{
    private static int checks;
    private static void Check(bool ok, string message)
    { checks++; if (!ok) throw new Exception(message); }
    private static void Frame(int frame, float delta = 0.016f)
    {
        Time.frameCount = frame;
        Time.unscaledDeltaTime = delta;
        Time.unscaledTime = frame * delta;
    }
    private static void Configure(int ram = 4096, string gpu = "Adreno (TM) 610",
        int targetFps = 30, double refreshHz = 60d)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        typeof(AarisMobileStreamingFrameGate).GetMethod("Reset",
            BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
#endif
        AarisHudButton.ResetSnapshot();
        SystemInfo.ram = ram; SystemInfo.gpu = gpu;
        Application.targetFrameRate = targetFps;
        Screen.resolution = new Resolution {
            refreshRateRatio = new RefreshRate { value = refreshHz }
        };
        Screen.reads = 0;
        SystemInfo.memoryReads = SystemInfo.gpuReads = Resources.requests = 0;
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = false;
        AarisAndroidThermalGovernor.ModerateThermalPressure = false;
        Frame(1);
    }
    private static ResourceRequest Load(string path = "optional-model")
    { return AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(path); }

#if UNITY_ANDROID && !UNITY_EDITOR
    private static void ReadGesture() { /* READ_GESTURE */ }
    /* DEFER_WIND */
    /* HIGH_VIEW */

    private static void RidgeApproach()
    {
        bool high = UseHighView(false, 420f);
        Check(high && UseHighView(high, 115.1f), "Flight cap released too early");
        high = UseHighView(high, 115f);
        Check(!high, "Landing approach stayed capped");
        for (int i = 0; i < 48; ++i)
        {
            high = UseHighView(high, i % 2 == 0 ? 114f : 119f);
            Check(!high, "Small terrain step restarted flight recovery");
        }
        Check(!UseHighView(high, 130f) && UseHighView(high, 130.1f), "Ravine did not restore aerial cap");
        foreach (float missing in new[] { float.PositiveInfinity, float.NegativeInfinity, float.NaN, -1f })
            Check(!UseHighView(true, missing), "Invalid height retained flight cap");
    }

    // Production runtime admission helper with the complete production gate.
    // This reproduces the early Update / later native work / LateUpdate order.
    private sealed class QualityClaim
    {
        private int worldBudgetWorkFrame = -1;
        private bool lowMemoryPending, criticalAssetCleanupPending;
        /* QUALITY_ADMISSION */
        internal bool Claim() => TryClaimWorldBudgetWork(true);
    }

    private static void DisplayModeSwitch()
    {
        Configure(refreshHz: 90);
        Frame(500);
        AarisMobileStreamingFrameGate.ObserveFrameTiming(18d, 0d);
        float safe = AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds();
        Check(Math.Abs(AarisMobileStreamingFrameGate.RefreshSeconds - 1f / 90f) < .00001f,
            "Lost native refresh period at 30 FPS");
        Check(Math.Abs(safe - 1f / 30f) < .0001f &&
            AarisMobileStreamingFrameGate.HasCadenceHeadroom(AarisMobileStreamingFrameGate.FastCadenceBudgetMs),
            "A 90 Hz display should permit a 45 FPS trial at 18 ms");
        Screen.resolution = new Resolution { refreshRateRatio = new RefreshRate { value = 60 } };
        for (int i = 1; i < 120; i++)
        {
            Frame(500 + i);
            AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds();
        }
        Check(Screen.reads == 1, "Extra display reads while testing eligibility");
        Frame(620);
        Check(AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds() == safe && Screen.reads == 2 &&
            Math.Abs(AarisMobileStreamingFrameGate.RefreshSeconds - 1f / 60f) < .00001f &&
            !AarisMobileStreamingFrameGate.HasCadenceHeadroom(AarisMobileStreamingFrameGate.FastCadenceBudgetMs),
            "A 60 Hz switch should veto the same 18 ms sample while 30 FPS stays unchanged");
        Screen.resolution = new Resolution { refreshRateRatio = new RefreshRate { value = 90.0001 } };
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        Frame(621);
        AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds();
        Check(Screen.reads == 3 && Math.Abs(AarisMobileStreamingFrameGate.FastCadenceBudgetMs - 1000f / 45) < .001f,
            "Resume used the old display instead of refreshing both budgets");
        Screen.resolution = new Resolution { refreshRateRatio = new RefreshRate { value = double.NaN } };
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        Frame(622);
        AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds();
        Check(AarisMobileStreamingFrameGate.RefreshSeconds == 0f, "Stale refresh rate on unavailable display");

        Configure(refreshHz: 90);
        for (int i = 1; i <= 120; i++)
        {
            Frame(i, i % 2 == 0 ? 4f / 90 : 3f / 90);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
        }
        Check(AarisMobileStreamingFrameGate.LimitViewPrefetch, "Missed repeated 90 Hz delays");
        Screen.resolution = new Resolution { refreshRateRatio = new RefreshRate { value = 120 } };
        Frame(121, 1f / 30f);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch && Screen.reads == 2,
            "Reused frame debt at a different panel rate and identical target");

        Configure(refreshHz: 90);
        for (int i = 1; i <= 120; ++i)
        {
            Frame(i, i == 104 || i == 116 ? 2f / 30f : 1f / 30f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
        }
        Check(AarisMobileStreamingFrameGate.LimitViewPrefetch, "Lost separated double presents");
        Screen.resolution = new Resolution { refreshRateRatio = new RefreshRate { value = 120 } };
        Frame(121, 1f / 30f);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch && Screen.reads == 2,
            "Double presents from the old mode still blocked camera prefetch");
        for (int i = 122; i <= 130; ++i)
        {
            Frame(i, i == 122 || i == 130 ? 2f / 30f : 1f / 30f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(AarisMobileStreamingFrameGate.LimitViewPrefetch == (i == 130),
                "New mode needs two fresh, separate stalls");
        }
    }

    // At 33 delivered frames/s a 660 RPM burst repeats every three frames.
    // Vary the first shot relative to the severe pressure deferral cycle.
    private static void FireUnderPressure()
    {
        var work = AarisMobileStreamingFrameGate.Work.RivalRig;
        var shot = AarisMobileStreamingFrameGate.FrameActivity.Shot;
        for (int phase = 0; phase < 3; phase++)
        {
            Configure(targetFps: 60);
            int progress = 0, last = -1;
            for (int n = 0; n < 90; n++)
            {
                Frame(n + 10, 1f / 33f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                bool fire = n % 3 == phase;
                bool tail = n > 0 && (n - 1) % 3 == phase;
                AarisBattleHUD.HasDueFireInput = fire;
                ReadGesture();
                bool admitted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true);
                if (fire) AarisMobileStreamingFrameGate.ProtectInteraction(shot);
                Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true),
                    "Repeated request changed the frame decision");
                if (!admitted) continue;
                Check(!fire && !tail, "Pressure retry took a shot or its recovery frame");
                Check(n - last >= 3, "Severe pressure spacing collapsed");
                last = n;
                progress++;
            }
            Console.WriteLine("FIRE_PRESSURE phase=" + phase + " progress=" + progress);
            Check(progress >= 29, "Held fire stranded due work under severe pressure");
        }
        AarisBattleHUD.HasDueFireInput = false;
    }

    // A 660 RPM rifle at 55 delivered frames/s fires every fifth frame.
    // Include a six-frame period to catch retries that collide with frame pressure.
    // Run the streamer's actual poll guard with a continuously required cell.
    // The spatial scan and scene API are replaced by counting poll attempts.
    private sealed class DistrictRetry
    {
        public bool requiredTransitionPending;
        public float nextPollAt;
        public int polls;
        private void BuildSpatialIndexSlice() { }
        public void Poll(float now)
        {
            /* DISTRICT_POLL */
            polls++;
        }
    }

    private static void DistrictRetryDuringTurn()
    {
        foreach (int fps in new[] { 30, 45, 60 })
        foreach (bool load in new[] { false, true })
        for (int start = 10; start < 40; start++)
        {
            Configure(targetFps: fps == 45 ? 60 : fps, refreshHz: fps == 45 ? 90 : 60);
            var retry = new DistrictRetry();
            var regular = new DistrictRetry { nextPollAt = 10f };
            int lastShot = -10;
            bool admitted = false;
            for (int n = 0; n <= start + 12; n++)
            {
                Frame(n + 10, 1f / fps);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                bool fire = n == 0 || n * 520 / (60 * fps) != (n - 1) * 520 / (60 * fps);
                if (fire) lastShot = n;
                AarisBattleHUD.HasDueFireInput = fire;
                ReadGesture();
                regular.Poll(Time.unscaledTime);
                Check(regular.polls == 0, "Pan advanced an ordinary district poll");
                if (n >= start)
                {
                    int before = retry.polls;
                    retry.Poll(Time.unscaledTime);
                    if (retry.polls != before)
                    {
                        admitted = load ? AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad()
                            : AarisMobileStreamingFrameGate.TryClaimSceneRetirement();
                        if (admitted)
                        {
                            Check(n - lastShot > 1,
                                "District retry took a shot frame");
                            break;
                        }
                        retry.requiredTransitionPending = true;
                        retry.nextPollAt = Time.unscaledTime + .05f;
                    }
                }
                if (fire) AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Shot);
            }
            Check(admitted, "50 ms district retry missed available turn frames at " + fps);
        }
    }

    // Alternate present intervals during a continuous Fire drag. The shot
    // and its tail can consume every pressure release while district detail
    // is due. Exercise the actual gesture reader and the shared Android gate.
    private static void MixedPressureFireDrag(int target, int hz, int rpm,
        int regular, int slow, int cycle, int frames, int expectedShots)
    {
        for (int offset = 0; offset < cycle; offset++)
        {
            Configure(targetFps: target, refreshHz: hz);
            int shots = 0, grants = 0, lastShot = -10, lastGrant = -10;
            float now = 120f, nextShot = now;
            for (int n = 0; n < frames; n++)
            {
                float dt = ((n + offset) % cycle == 0 ? slow : regular) / (float)hz;
                Frame(n + 10, dt);
                if (n > 0) now += dt;
                Time.unscaledTime = now;
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                bool fire = now >= nextShot;
                if (fire)
                {
                    nextShot += 60f / rpm;
                    lastShot = n;
                    shots++;
                }
                AarisBattleHUD.HasDueFireInput = fire;
                ReadGesture();
                bool admitted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, true);
                Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, true),
                    "Second caller spent the same pressure release");
                if (fire) AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Shot);
                if (!admitted) continue;
                Check(n - lastShot > 1 && n - lastGrant >= 5,
                    "District activation overlapped a shot, its tail or a previous turn slot");
                lastGrant = n;
                grants++;
            }
            Console.WriteLine("MIXED_FIRE_DRAG hz=" + hz + " offset=" + offset +
                " shots=" + shots + " grants=" + grants);
            Check(shots == expectedShots && grants >= 6 && frames - lastGrant <= 16,
                "Mixed pressure stranded due district detail during Fire drag");
        }
        AarisBattleHUD.HasDueFireInput = false;
    }

    // Called with the same captured drag as FireDuringTurn. Vary the
    // presentation clock independently of the trigger.
    private static void TurnPressureCollisions()
    {
        var work = AarisMobileStreamingFrameGate.Work.VisualIn;
        var gateShot = AarisMobileStreamingFrameGate.FrameActivity.Shot;
        foreach (int hz in new[] { 60, 90, 120 })
        {
            int target = hz == 90 ? 60 : 30;
            int ticks = hz == 90 ? 2 : hz / target;
            Configure(targetFps: target, refreshHz: hz);
            int first = -1, last = -10, grants = 0;
            float now = 120f;
            for (int n = 0; n < 90; n++)
            {
                bool late = n % 5 == 4;
                float dt = (ticks + (late ? 1 : 0)) / (float)hz;
                Frame(n + 10, dt);
                Time.unscaledTime = now += dt;
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                ReadGesture();
                Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                    "Pan retry let speculative work through");
                bool accepted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true);
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
                Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true),
                    "Same-frame drag report spent another slot");
                if (!accepted) continue;
                Check(!late && n - last >= 5, "Retry skipped pressure or banked a slot");
                if (first < 0) first = n;
                last = n;
                grants++;
            }
            Console.WriteLine("TURN_PERIODIC hz=" + hz + " first=" + first + " grants=" + grants);
            Check(first == 15 && grants == 15, "Periodic presents stranded due visuals");
        }

        // A 520 RPM burst at low cadence has just one unprotected
        // opening after the first turn cycle. Test the real shot tail.
        Configure(targetFps: 30, refreshHz: 90);
        float elapsed = 120f, nextShot = elapsed;
        int lastShot = -10, shots = 0, admitted = 0;
        for (int n = 0; n < 48; n++)
        {
            float dt = ((n + 3) % 7 == 0 ? 6 : 5) / 90f;
            Frame(n + 10, dt);
            if (n > 0) elapsed += dt;
            Time.unscaledTime = elapsed;
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            bool fire = elapsed >= nextShot;
            AarisBattleHUD.HasDueFireInput = fire;
            ReadGesture();
            if (fire)
            {
                nextShot += 60f / 520f;
                lastShot = n;
                shots++;
            }
            if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true))
            {
                Check(n - lastShot > 1 && n == 6, "Retry took a protected frame");
                admitted++;
            }
            if (fire) AarisMobileStreamingFrameGate.ProtectInteraction(gateShot);
        }
        AarisBattleHUD.HasDueFireInput = false;
        Check(shots == 24 && admitted == 1, "Missed the free frame inside the burst");
    }

    private static int FixedTicks(ref double remainder, float dt)
    {
        const double step = 2822399d / 141120000d; // TimeManager.asset
        remainder += dt;
        int ticks = (int)(remainder / step);
        remainder -= ticks * step;
        return ticks;
    }

    // Reproduce the EarlyUpdate budget, gesture preview and catch-up fence
    // before the district stage asks for the slot. Use the project's 50 Hz
    // fixed clock rather than assuming one physics step per presentation.
    private static void TurnPhysicsCollisions(int hz, bool firing)
    {
        Configure(targetFps: 30, refreshHz: hz);
        double remainder = .010;
        float now = 120f, nextShot = now + .04f;
        int first = -1, grants = 0, last = -10, shots = 0, lastShot = -10;
        var work = AarisMobileStreamingFrameGate.Work.VisualOut;
        for (int n = 0; n < 90; n++)
        {
            bool late = firing ? (n + 4) % 7 == 0 : n % 5 == 4;
            float dt = (hz / 30) * (late ? 2 : 1) / (float)hz;
            Frame(n + 10, dt);
            Time.unscaledTime = now += dt;
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            int ticks = FixedTicks(ref remainder, dt);
            bool fire = firing && now >= nextShot;
            AarisBattleHUD.HasDueFireInput = fire;
            ReadGesture();
            AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(ticks);
            if (fire)
            {
                lastShot = n;
                nextShot = now + 60f / 520f;
                shots++;
            }
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Speculative work stole the turn opening");
            bool granted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true);
            Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true),
                "Duplicate request changed the decision");
            if (fire) AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Shot);
            if (!granted) continue;
            Check(ticks < 3 && n - lastShot > 1 && n - last >= 5,
                "Retirement overlapped a reserved burst, shot, tail or previous grant");
            if (first < 0) first = n;
            last = n;
            grants++;
        }
        AarisBattleHUD.HasDueFireInput = false;
        Console.WriteLine("TURN_PHYSICS hz=" + hz + " shots=" + shots +
            " first=" + first + " grants=" + grants);
        Check(AarisMobileStreamingFrameGate.PhysicsCatchupDeferredFrames == (firing ? 13 : 18),
            "Physics reservations changed");
        Check(firing ? shots == 26 && grants >= 10 : first == 15 && grants == 15,
            "Repeated physics reservations stranded district retirement");
    }

    // With 50/100 ms frames there can already be a pressure wait in
    // progress. Counting a physics reservation as another pressure decision
    // shifted the first eligible retirement from frame index 19 to 37.
    private static void TurnPhysicsWithPendingPressure()
    {
        Configure(targetFps: 30, refreshHz: 60);
        float now = 120f;
        double remainder = 0;
        for (int n = 0; n <= 19; n++)
        {
            float dt = n % 4 == 2 ? .100f : .050f;
            Frame(n + 10, dt);
            Time.unscaledTime = now += dt;
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            ReadGesture();
            int ticks = FixedTicks(ref remainder, dt);
            AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(ticks);
            bool admitted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.VisualOut, true);
            Check(admitted == (n == 19), "Catch-up disturbed an existing pressure wait");
        }
    }

    private static void FireDuringTurn()
    {
        var turn = AarisMobileStreamingFrameGate.FrameActivity.Turn;
        var shot = AarisMobileStreamingFrameGate.FrameActivity.Shot;
        var work = AarisMobileStreamingFrameGate.Work.GroundLoot;
        AarisBattleHUD.InputPlayer = new AarisThirdPersonPlayer();
        AarisBattleHUD.fireDrag = 8;
        AarisBattleHUD.fireOrigin = new Vector2 { x = 900f, y = 300f };
        Input.touches = new[] { new Touch { phase = TouchPhase.Moved, fingerId = 8,
            position = new Vector2 { x = 940f, y = 300f } } };
        TurnPressureCollisions();
        foreach (int hz in new[] { 60, 90, 120 })
        {
            TurnPhysicsCollisions(hz, false);
            TurnPhysicsCollisions(hz, true);
        }
        TurnPhysicsWithPendingPressure();
        DistrictRetryDuringTurn();
        MixedPressureFireDrag(30, 90, 520, 4, 5, 5, 59, 24);
        MixedPressureFireDrag(60, 120, 660, 3, 5, 3, 87, 29);
        // 110 Hz presents every second tick. A 60 Hz target with the same
        // supplied intervals also exercises the pressure deferral.
        foreach (int period in new[] { 5, 6 })
        foreach (int refresh in new[] { 110, 60 })
        for (int phase = 0; phase < period; phase++)
        {
            Configure(targetFps: 60, refreshHz: refresh);
            int last = -1, progress = 0, longest = 0;
            for (int n = 0; n < 150; n++)
            {
                Frame(n + 10, 1f / 55f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                bool fire = n % period == phase;
                bool tail = n > 0 && (n - 1) % period == phase;
                AarisBattleHUD.HasDueFireInput = fire;
                ReadGesture();
                Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                    "Speculation escaped a firing turn");
                bool admitted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true);
                if (fire) AarisMobileStreamingFrameGate.ProtectInteraction(shot);
                AarisMobileStreamingFrameGate.ProtectInteraction(turn, 2);
                Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true),
                    "Duplicate turn report opened another slot");
                if (!admitted) continue;
                Check(!fire && !tail, "Turn retry took a shot or its recovery frame");
                Check(n - last >= 5, "Turn retry banked missed slots");
                longest = Math.Max(longest, n - last);
                last = n;
                progress++;
            }
            longest = Math.Max(longest, 149 - last);
            Console.WriteLine("FIRE_TURN period=" + period + " hz=" + refresh +
                " phase=" + phase + " progress=" + progress + " maxGap=" + longest);
            Check(progress >= (refresh == 110 ? 23 : 12) && longest <= (refresh == 110 ? 12 : 18),
                "Held fire stranded due work during a turn");
        }
        AarisBattleHUD.HasDueFireInput = false;
        AarisBattleHUD.InputPlayer = null;
        AarisBattleHUD.fireDrag = -1;
        AarisBattleHUD.fireOrigin = default;
        Input.touches = Array.Empty<Touch>();
    }

    private static void SustainedTurn()
    {
        Configure();
        int progress = 0;
        var work = AarisMobileStreamingFrameGate.Work.RoadVehicle;
        for (int frame = 10; frame < 70; frame++)
        {
            Frame(frame);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            for (int source = 0; source < 2; source++)
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
            if (frame == 23)
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Shot, 2);
            bool available = frame % 5 == 4 && frame != 24;
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame != available, "Turn tail or shot lost");
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Speculation during turn");
            bool admitted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true);
            Check(admitted == available, "Continuous turn lost due work or bypassed protection");
            if (admitted) progress++;
            Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true), "Two steps per turn");
        }
        Check(progress == 11, "No periodic progress on a long drag");
    }

    // Execute the TickRival admission block. Count the native construction
    // boundary without substituting a different scheduling policy.
    private sealed class ReceiverWake
    {
        private int lastReceiverBuildFrame = -1;
        internal int builds;
        private void EnsurePhysicalReceiver() { builds++; }
        internal void Request()
        {
            /* RECEIVER_WAKE */
        }
    }

    private static void ReceiverWakeDuringRecovery()
    {
        foreach (int ram in new[] { 2048, 4096, 8192 })
        foreach (int fps in new[] { 30, 60 })
        {
            Configure(ram, ram == 8192 ? "Adreno 740" : "Adreno 610", fps, fps);
            var quality = new QualityClaim();
            var wake = new ReceiverWake();
            for (int i = 0; i < 8; i++)
            {
                Frame(10 + 2 * i, 1f / fps);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                if ((i & 1) == 0)
                    Check(quality.Claim(), "Early world admission unexpectedly denied");
                wake.Request();
                wake.Request();
                Check(wake.builds == i + 1, "Receiver delayed or built twice");
                Check(!quality.Claim(), "Terrain growth overlapped a native rival receiver");

                Frame(11 + 2 * i, 1f / fps);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                Check(quality.Claim() && quality.Claim(), "Quiet recovery frame lost after receiver");
            }

            // A pan can expose several different rivals on successive frames.
            // Keep the real frame rollover, one construction per frame and
            // the completed-frame attribution used by hitch diagnostics.
            const int burstFrames = 12, recoveryFrames = 4;
            int startFrame = Time.frameCount + 1, startBuilds = wake.builds;
            for (int i = 0; i < burstFrames + recoveryFrames; i++)
            {
                Frame(startFrame + i, 1f / fps);
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                if (i > 0 && i <= burstFrames)
                {
                    Check((AarisMobileStreamingFrameGate.PreviousFrameActivity &
                        AarisMobileStreamingFrameGate.FrameActivity.BotWake) != 0,
                        "Missing completed wake marker");
                    Check((AarisMobileStreamingFrameGate.PreviousFrameWorkMask &
                        (1 << (int)AarisMobileStreamingFrameGate.Work.RivalReceiver)) != 0,
                        "Missing completed receiver cost attribution");
                }
                if (i < burstFrames)
                {
                    wake.Request();
                    wake.Request();
                    Check(wake.builds == startBuilds + i + 1 && !quality.Claim(),
                        "Burst lost a receiver or admitted terrain on a wake frame");
                }
                else
                    Check(quality.Claim() && quality.Claim(),
                        "Receiver burst left a stale reservation during tile recovery");
            }
        }
    }

    private static void QualityContinuation()
    {
        var general = AarisMobileStreamingFrameGate.Work.General;
        foreach (string cause in new[] { "physics", "catchup", "teardown", "interaction",
            "memory-warning", "cleanup", "completed-cleanup", "audio", "weapon", "loot", "scene", "json" })
        {
            Configure();
            Frame(10);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(!AarisMobileStreamingFrameGate.CanContinueMeasuredWork(general),
                "Continuation manufactured a native-work claim");
            var quality = new QualityClaim();
            Check(quality.Claim() && quality.Claim(), "A controller's own frame claim was revoked");
            Check(AarisMobileStreamingFrameGate.SameFrameDeferredAttempts == 0,
                "Continuation took a second admission slot");
            AsyncOperation operation = null;
            int readyAt = 11;
            switch (cause)
            {
                case "physics": AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame(); break;
                case "catchup": AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(3); break;
                case "teardown":
                    AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame(); readyAt = 12; break;
                case "interaction":
                    AarisMobileStreamingFrameGate.ProtectInteraction(
                        AarisMobileStreamingFrameGate.FrameActivity.Shot, 0); break;
                case "memory-warning":
                    AarisMobileStreamingFrameGate.ReserveLowMemoryNotificationFrame(); readyAt = 12; break;
                case "cleanup":
                    operation = new AsyncOperation();
                    AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(operation);
                    readyAt = 13; break;
                case "completed-cleanup":
                    AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(new AsyncOperation { isDone = true });
                    readyAt = 12; break;
                case "audio":
                    operation = new ResourceRequest();
                    AarisMobileStreamingFrameGate.TrackEssentialAudioLoad((ResourceRequest)operation);
                    readyAt = 12; break;
                case "weapon":
                    operation = new ResourceRequest();
                    AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad((ResourceRequest)operation);
                    readyAt = 12; break;
                case "loot":
                    operation = new ResourceRequest();
                    AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad((ResourceRequest)operation);
                    readyAt = 12; break;
                case "scene":
                    operation = new AsyncOperation();
                    AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(operation);
                    readyAt = 12; break;
                case "json":
                    AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialJsonParse(); readyAt = 12; break;
            }
            Check(!quality.Claim() && !AarisMobileStreamingFrameGate.CanContinueMeasuredWork(general),
                "Cached quality admission bypassed later " + cause);
            if (operation != null) operation.isDone = true;
            for (int frame = 11; frame <= readyAt; frame++)
            {
                Frame(frame);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                Check(quality.Claim() == (frame == readyAt),
                    "Continuation recovery violated the " + cause + " fence at frame " + frame);
            }
            Check(quality.Claim(), "Recovered continuation did not reuse its own claim");
        }

        // Rig/aircraft reservations protect the NEXT frame, so they do not
        // revoke current work early or disappear when its owner retries.
        foreach (bool aircraft in new[] { false, true })
        {
            Configure();
            Frame(20);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            var quality = new QualityClaim();
            Check(quality.Claim(), "Initial quality claim missing");
            if (aircraft) AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft();
            else AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig();
            Check(quality.Claim(), "A future essential model revoked the current frame");
            Frame(21);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(!quality.Claim(), "Next-frame essential model reservation was ignored");
            Frame(22);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(quality.Claim(), "Essential model reservation stranded later recovery");
        }

        // Larger phones do not maintain the constrained work mask. Their
        // admitted work can continue unless a new explicit fence revokes it.
        foreach (string cause in new[] { "physics", "teardown", "interaction", "completed-cleanup" })
        {
            Configure(8192, "Adreno 740");
            Frame(30);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            var quality = new QualityClaim();
            Check(quality.Claim() && quality.Claim(), "Larger Android required a constrained work mask");
            if (cause == "physics") AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            if (cause == "teardown") AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
            if (cause == "interaction") AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Shot, 0);
            if (cause == "completed-cleanup") AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(
                new AsyncOperation { isDone = true });
            Check(!quality.Claim(), "Larger Android continuation bypassed explicit " + cause);
            var fresh = new QualityClaim();
            Check(!fresh.Claim(), "Larger Android initial claim bypassed explicit " + cause);
            Frame(31);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(quality.Claim() && fresh.Claim(), "Larger Android inherited constrained recovery pacing");
        }
    }

    private sealed class Roster
    {
        internal const int RivalCount = 100, OpeningEncounterRivals = 3;
        internal int landingSlot, created;
        internal float nextSpawn;
        internal bool rivalHeadQueriesReady;
        internal readonly bool[] populatedSlots = new bool[RivalCount];
        internal readonly object[] rivalHeadQueries = new object[RivalCount];
        private bool PrepareRivalQuery(int slot) { /* PREPARE_QUERY */ }
        public System.Collections.IEnumerator Open() { /* OPENING_QUERIES */ }
        public bool Admit() { /* ADMIT_ROSTER */ }
    }

    // Reproduce contention when one early poll always fits and later
    // requests either fit or need the measured progress allowance.
    private static void MixedCostProgress()
    {
        foreach (int ram in new[] {4096, 6144})
        foreach (double ms in new[] {15d, 30.4d, 35d})
        {
            Configure(ram);
            int cheap = 0, cars = 0, actors = 0, lastProgress = -4;
            for (int frame = 1; frame <= 600; frame++)
            {
                Frame(frame, 1f / 30f);
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                AarisMobileStreamingFrameGate.ObserveFrameTiming(ms, 20d);
                bool input = frame % 11 == 0;
                if (input) AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
                int before = cheap + cars + actors;
                if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn)) cheap++;
                if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.RoadVehicle, true)) cars++;
                if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.RivalProxy, true)) actors++;
                int built = cheap + cars + actors - before;
                Check(built <= 1 && (!input || built == 0), "Mixed costs broke frame protection");
                if (ms > 34d && built != 0)
                {
                    Check(frame - lastProgress >= 4, "No-slack admissions were too close");
                    lastProgress = frame;
                }
            }
            Console.WriteLine("MIXED RAM=" + ram + " cpu=" + ms + " visual=" + cheap +
                " car=" + cars + " actor=" + actors);
            Check(cheap >= 8 && cars >= 15 && actors >= 15,
                "Stable Update order stranded nearby vehicle or touchdown");
        }
    }

    private static void LateMainThread()
    {
        // Force elapsed time without depending on sleeps or host speed.
        Configure();
        var clock = typeof(AarisMobileStreamingFrameGate).GetField("frameStartTicks",
            BindingFlags.NonPublic | BindingFlags.Static);
        int count = 0, last = -4;
        for (int frame = 1; frame <= 240; frame++)
        {
            Frame(frame, 1f / 30f);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            AarisMobileStreamingFrameGate.ObserveFrameTiming(37d, 34d);
            bool busy = frame == 9 || frame == 10 || frame > 20;
            if (busy)
                clock.SetValue(null, AarisMobileStreamingFrameGate.Timestamp() -
                    System.Diagnostics.Stopwatch.Frequency / 25);
            if (frame == 11) AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
            bool probe = AarisMobileStreamingFrameGate.CanProbePlacement(
                AarisMobileStreamingFrameGate.Work.RoadVehicle);
            bool admitted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.RoadVehicle, true);
            Check(probe == admitted, "Repeated calls consumed a busy-frame deferral");
            if (frame <= 11) Check(!admitted, "Overran a busy or protected frame");
            if (frame == 12) Check(admitted, "Lost the first quiet retry");
            if (!admitted) continue;
            Check(frame - last >= 4, "Back-to-back pressure admissions");
            last = frame;
            count++;
        }
        Check(count >= 15, "Constant CPU pressure stopped work");
    }

    private static void RosterProgress()
    {
        foreach (bool compact in new[] { true, false })
        {
            if (compact) Configure();
            else Configure(8192, "Adreno 740");
            var r = new Roster();
            var loading = r.Open();
            int frame = 0;
            while (++frame < 4000)
            {
                Frame(frame, .1f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.ObserveFrameTiming(94d, 97d);
                if (!loading.MoveNext()) break;
            }
            Check(r.rivalHeadQueriesReady && r.created == (compact ? 3 : 100),
                "Initial physics readiness must match the device budget");
            while (++frame < 6500 && r.landingSlot < 100)
            {
                Frame(frame, .1f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.ObserveFrameTiming(94d, 97d);
                if (Time.time < r.nextSpawn) continue;
                if (frame % 17 == 0)
                    AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
                int n = r.landingSlot, before = r.created;
                bool approved = r.Admit();
                Check(n == r.landingSlot && r.created - before <= 1, "Retry consumed a roster slot");
                if (compact && frame % 17 == 0)
                    Check(!approved && before == r.created, "Roster overlapped a protected input");
                if (!approved) continue;
                Check(r.created == before && r.rivalHeadQueries[n] != null, "Actor admitted before or with its query");
                r.populatedSlots[n] = true;
                r.landingSlot++;
            }
            Check(r.landingSlot == 100 && r.created == 100, "Missing or duplicated rival physics");
            r.landingSlot = 0;
            Check(!r.Admit() && r.created == 100, "Populated seat admitted twice");
        }
    }

    private static void GroundStreamProgress()
    {
        // With a 100 ms frame history, no step fits discretionary headroom.
        // General scenery must not consume the wait of a nearby game object.
        Configure();
        var kinds = new[] { AarisMobileStreamingFrameGate.Work.General,
            AarisMobileStreamingFrameGate.Work.GroundLoot,
            AarisMobileStreamingFrameGate.Work.GroundSupply,
            AarisMobileStreamingFrameGate.Work.RoadVehicle,
            AarisMobileStreamingFrameGate.Work.LeafPool };
        var counts = new int[kinds.Length];
        for (int f = 1; f <= 300; f++)
        {
            Frame(f, .1f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            AarisMobileStreamingFrameGate.ObserveFrameTiming(95d, 96d);
            if (f % 29 == 0) AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
            int accepted = 0;
            if (f % 29 == 0)
                Check(!AarisMobileStreamingFrameGate.CanProbePlacement(AarisMobileStreamingFrameGate.Work.GroundLoot),
                    "Interaction frame repeated a floor probe");
            for (int k = 0; k < kinds.Length; k++)
            {
                if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(kinds[k], k >= 1 && k <= 3)) continue;
                counts[k]++;
                accepted++;
                Check(!AarisMobileStreamingFrameGate.CanProbePlacement(AarisMobileStreamingFrameGate.Work.GroundSupply),
                    "Repeated ground probe after shared admission");
            }
            Check(accepted <= 1 && (f % 29 != 0 || accepted == 0), "Shared slot or input bypass");
        }
        for (int k = 0; k < kinds.Length; k++)
            Check(counts[k] >= 2, "No progress under 10 FPS pressure for " + kinds[k]);
        Configure();
        Frame(1);
        Check(AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
            "body", AarisMobileStreamingFrameGate.Work.RoadVehicle, true) != null, "Vehicle import missing");
        Frame(2);
        Check(AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
            "medkit", AarisMobileStreamingFrameGate.Work.GroundSupply, true) == null,
            "Supply import overlapped a vehicle request");
    }

    // Execute the real vehicle deadline and binding guard with controlled
    // asset identities. No native model, renderer or wheel is simulated.
    private sealed class VehicleWait
    {
        internal sealed class Record
        {
            internal GameObject visible;
            internal int failedSpawnProbes;
            internal float residentModelDueAt = -1f, nextProbe;
            internal readonly Model type = new Model();
        }
        internal sealed class Model
        {
            internal bool useEmbeddedAuthoredWheels, convertAuthoredBodyMaterials, preserveAuthoredUrpMaterials;
            internal string authoredWheelResource, fallbackAuthoredModelResource;
        }
        private const float LoadRadius = 105f;
        internal readonly GameObject[] safeBodyPrefabs = { new GameObject() };
        internal readonly GameObject[] safeWheelPrefabs = { new GameObject() };
        internal readonly GameObject[] prefabs = new GameObject[1], wheelPrefabs = new GameObject[1];
        internal readonly object[] authoredBodyMaterialPrewarms = new object[1];
        internal struct StagedBody { /* VEHICLE_STAGE */ }
        internal readonly StagedBody[] stagedBodies = new StagedBody[1];
        internal readonly ResourceRequest[] authoredBodyRequests = new ResourceRequest[1];
        internal readonly bool[] authoredBodyResolved = new bool[1];
        internal readonly Model[] vehicleTypes = new Model[1];
        private enum BodyImportStage : byte { /* BODY_IMPORT_STAGE */ }
        private readonly BodyImportStage[] bodyImportStages = new BodyImportStage[1];
        private readonly ResourceRequest[] authoredWheelRequests = new ResourceRequest[1];
        private readonly GameObject[] authoredBodiesAwaitingWheels = new GameObject[1];
        private static bool HasEmbeddedWheelSet(GameObject body) => false;
        private static object PrewarmBodyMaterials(int i, GameObject body) => new object();
        private static object StartCoroutine(object job) => job;
        private void CommitAuthoredBody(int i, GameObject body, GameObject wheel = null)
        {
            prefabs[i] = body;
            if (wheel != null) wheelPrefabs[i] = wheel;
        }
        internal void Pump() { /* BODY_PUMP */ }
        private void PublishConvertedBody(int i, GameObject authoredBody, bool embedded)
        {
            /* VEHICLE_PUBLISH */
        }
        internal void CompleteBodyMaterialPrewarm(int typeIndex, ResourceRequest owner)
        {
            /* VEHICLE_COMPLETE */
        }
        internal Record waitingForPlacement;
        internal float nextPoll;
        internal bool ShouldPollVehicles(float now)
        {
            /* VEHICLE_POLL */
        }
        internal bool paceVehicleTransitions, parked;
        internal float parkedCacheAllowedAt, retryBodyPreparationAt;
        internal GameObject preparedBodyClone, preparedBodySource;
        internal object preparedBodyOperation;
        internal static class AarisAndroidMemoryPressure { internal static bool RecentPressure; }
        private bool HasReusableParkedVehicle(Model type, GameObject body, GameObject wheels, float now) => parked;
        internal bool CanStageFit(Record record, int typeIndex, float distanceSq, float now)
        {
            /* VEHICLE_STAGE_FIT */
        }
        internal int retired, indexed;
        internal void Expire(float now, float expiresAt)
        {
            /* VEHICLE_EXPIRY */
            retired++;
        }
        internal void Index()
        {
            /* INDEX_GUARD */
            indexed++;
        }
        internal VehicleWait()
        {
            prefabs[0] = safeBodyPrefabs[0];
            wheelPrefabs[0] = safeWheelPrefabs[0];
        }
        internal bool Ready(Record record, float now, float distance, bool deferCosmetics = false)
        {
            Time.unscaledTime = now;
            float distanceSq = distance * distance;
            int i = 0;
            /* RESIDENT_CLOCK */
            /* RESIDENT_CHECK */
        }
    }

    private struct VehicleBuildWindow { /* VEHICLE_BUILD_WINDOW */ }

    private static void VehicleBuildSlices()
    {
        foreach (int hz in new[] { 20, 30, 45, 60, 90, 120 })
        {
            var window = new VehicleBuildWindow();
            float deadline = 0f;
            int placed = 0, windows = 0, probes = 0, unloaded = 0;
            for (int f = 1; f <= hz * 3; ++f)
            {
                float now = (float)f / hz;
                if (now < deadline) continue;
                deadline = now + .3f;
                probes = unloaded = 0;
                window.Begin(now, ref deadline, ref probes, ref unloaded);
                bool fresh = !window.Resumed;
                Check(fresh == (probes == 0), "Wrong continuation state");
                if (fresh) windows++;
                else Check(probes == 3 && unloaded == 1, "Second frame reset the probe or retirement limit");
                Check(!window.YieldIfAttempted(2, now, ref deadline, probes, unloaded), "Skipped first car");
                window.attempted = true;
                placed++;
                Check(window.YieldIfAttempted(2, now, ref deadline, probes + 3, unloaded + 1),
                    "Two vehicle builds shared one frame");
                Check(fresh ? deadline == now : Math.Abs(deadline - (now - 1f / hz + .3f)) < .0001f,
                    "Continuation slipped or restarted the original polling deadline");
            }
            Check(windows >= 9 && windows <= 10 && placed == windows * 2, "Vehicle throughput changed");

            window = new VehicleBuildWindow();
            probes = unloaded = 0;
            deadline = 1.3f;
            window.Begin(1f, ref deadline, ref probes, ref unloaded);
            window.attempted = true; // Failure after native construction also consumes a frame.
            Check(window.YieldIfAttempted(1, 1f, ref deadline, 1, 0) && deadline == 1.3f,
                "Single-build device inherited a second native slot");
            window.Begin(2f, ref deadline, ref probes, ref unloaded);
            deadline = 2.3f;
            window.attempted = true;
            window.YieldIfAttempted(2, 2f, ref deadline, 7, 3);
            deadline = 4.3f;
            window.Begin(4f, ref deadline, ref probes, ref unloaded);
            Check(probes == 0 && unloaded == 0 && deadline == 4.3f && !window.attempted,
                "Expired arrival carried work through a long pause");
        }
        Console.WriteLine("VEHICLE_BUILD_WINDOW_PASS clocks=6");
    }

    private static void TemporaryPressureExclusions()
    {
        Configure(8192, "Adreno 740", 60);
        var world = new VehicleWait();
        for (int f = 1; f <= 5; ++f)
        {
            Frame(f);
            AarisMobileStreamingFrameGate.MarkSeverePressure();
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            if (f == 1) AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Turn, 0);
            if (f == 2) Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(), "Missing scene owner");
            if (f == 3) AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            if (f < 5) world.Expire(4f, 1f);
            world.Index();
            Console.WriteLine("TEMPORARY_BUDGET frame=" + f + " retired=" + world.retired + " indexed=" + world.indexed);
            Check(world.retired == (f >= 4 ? 1 : 0), "Parked cache expired on a protected frame");
            Check(world.indexed == (f == 5 ? 1 : 0), "District index escaped the shared frame budget");
        }
        Frame(6);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(!AarisMobileStreamingFrameGate.PaceOptionalWork, "Temporary protection stuck");
        world.Expire(4f, 1f);
        world.Index();
        Check(world.retired == 2 && world.indexed == 2, "Healthy parallel policy changed");

        Frame(7);
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        AarisMobileStreamingFrameGate.ReserveLowMemoryNotificationFrame();
        world.parkedCacheAllowedAt = 60f;
        world.Expire(4f, 1f);
        Check(world.retired == 3, "Low memory eviction deferred");
    }

    private static void VehicleArrivalDuringJitter()
    {
        // Some fractional driver clocks round the raw tick and the paced
        // budget in opposite directions on the way to float seconds.
        foreach (double hz in new[] { 60d, 90d, 120d, 144d, 165d, 89.9753d, 119.9753d })
        {
            Configure(8192, "Adreno 740", 60, hz);
            var world = new VehicleWait();
            var car = new VehicleWait.Record();
            car.type.useEmbeddedAuthoredWheels = true;
            var pressure = new WorldPressure();
            var work = AarisMobileStreamingFrameGate.Work.RoadVehicle;
            int admitted = 0, turns = 0, ticks = (int)Math.Ceiling(hz / 60d);
            float clock = 0f;
            for (int f = 1; clock < 18f; f++)
            {
                float dt = (float)((ticks + (clock < 6f && f % 4 == 0 ? 1 : 0)) / hz);
                // Move 0.1 ms across a sample boundary without changing throughput.
                dt += f % 2 == 0 ? -.0001f : .0001f;
                Frame(f, dt);
                clock += dt;
                Time.unscaledTime = clock;
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                pressure.Observe(dt, AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds(),
                    false, AarisMobileStreamingFrameGate.RefreshSeconds);
                if (pressure.PaceRecovery) AarisMobileStreamingFrameGate.MarkSeverePressure();
                bool split = world.CanStageFit(car, 0, 50f * 50f, clock);
                if (clock < 3f || clock >= 17f)
                    Check(!split, "Stable high-end phone retained staged arrival");
                if (clock < 3.3f || clock > 6f) continue;
                Check(split, "Fitting and physics still share a frame at " + hz);
                Check(!world.CanStageFit(car, 0, 12f * 12f, clock), "Delayed a car within reach");
                bool input = f % 7 == 0;
                if (input) AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn, 0);
                bool claimed = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true);
                if (input) { Check(!claimed, "Car took a swipe frame"); turns++; }
                if (claimed) admitted++;
                Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true),
                    "Two vehicle stages admitted on one frame");
            }
            Check(admitted > 5 && turns > 5, "Vehicle progress or input coverage missing");
            Check(!AarisMobileStreamingFrameGate.IsConstrainedDevice(), "Changed hardware policy");
            world.paceVehicleTransitions = true;
            Check(world.CanStageFit(car, 0, 400f, clock), "Lost permanent vehicle pacing");
            world.preparedBodyOperation = new object();
            Check(!world.CanStageFit(car, 0, 400f, clock), "Raced a pending clone");
            world.preparedBodyOperation = null;
            world.preparedBodyClone = world.preparedBodySource = new GameObject();
            Check(!world.CanStageFit(car, 0, 400f, clock), "Reused an unrelated clone");
            world.preparedBodySource = world.prefabs[0];
            Check(world.CanStageFit(car, 0, 400f, clock), "Rejected a matching clone");
            world.parkedCacheAllowedAt = clock + 1f;
            Check(!world.CanStageFit(car, 0, 400f, clock), "Bypassed cache cooldown");
            world.retryBodyPreparationAt = clock + 2f;
            Check(!world.CanStageFit(car, 0, 400f, clock + 1f), "Bypassed fit timeout");
            clock += 2f;
            world.parked = true;
            Check(!world.CanStageFit(car, 0, 400f, clock), "Ignored warm car");
            world.parked = false;
            VehicleWait.AarisAndroidMemoryPressure.RecentPressure = true;
            Check(!world.CanStageFit(car, 0, 400f, clock), "Staged under memory pressure");
            VehicleWait.AarisAndroidMemoryPressure.RecentPressure = false;
            car.failedSpawnProbes = 1;
            Check(!world.CanStageFit(car, 0, 400f, clock), "Repeated staging for a blocked bay");
            Console.WriteLine("VEHICLE_JITTER hz=" + hz + " admitted=" + admitted + " turns=" + turns);
        }
    }

    private static void CompletedBodyAdmission()
    {
        // Execute the real pump and gate. Count access to native boundaries,
        // without assuming how long a particular prefab takes to load.
        foreach (int fps in new[] { 30, 60 })
        {
            Configure(targetFps: fps);
            var world = new VehicleWait();
            world.vehicleTypes[0] = new VehicleWait.Model();
            var body = new GameObject { renderer = new Renderer() };
            var primary = Load("approaching");
            world.authoredBodyRequests[0] = primary;
            primary.asset = body;
            primary.isDone = true;
            int period = 3 * fps / 10;
            for (int frame = 2; frame <= 3 * fps; frame++)
            {
                Frame(frame, 1f / fps);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
                if (frame % (fps / 5) == 0)
                    AarisMobileStreamingFrameGate.ProtectInteraction(
                        AarisMobileStreamingFrameGate.FrameActivity.Shot);
                if (frame % period == 0) world.Pump();
            }
            Check(primary.assetReads == 0 && body.rendererReads == 0 &&
                world.authoredBodyRequests[0] == primary, "Vehicle inspected during drag and fire");
            for (int poll = 1; poll <= 3 && !world.authoredBodyResolved[0]; poll++)
            {
                Frame(3 * fps + poll * period, 1f / fps);
                world.Pump();
            }
            Check(primary.assetReads == 1 && body.rendererReads == 1 && world.prefabs[0] == body,
                "Vehicle did not resume after interaction");
        }
        foreach (int scenario in new[] { 0, 1, 2, 3 })
        {
            Configure();
            var world = new VehicleWait();
            var model = new VehicleWait.Model { fallbackAuthoredModelResource = "replacement" };
            if (scenario == 3) model.authoredWheelResource = "wheel";
            world.vehicleTypes[0] = model;
            var body = new GameObject();
            if (scenario != 1) body.renderer = new Renderer();
            var primary = Load("body");
            world.authoredBodyRequests[0] = primary;
            world.Pump();
            primary.asset = scenario == 2 ? null : body;
            primary.isDone = true;
            Frame(2);
            world.Pump(); // Import completion fence
            for (int frame = 3; frame <= 10; frame++)
            {
                Frame(frame);
                Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Reserve busy frame");
                world.Pump();
            }
            Check(primary.assetReads == 0 && body.rendererReads == 0 &&
                world.authoredBodyRequests[0] == primary && !world.authoredBodyResolved[0],
                "Denied body inspection: asset=" + primary.assetReads + " renderer=" + body.rendererReads);
            Frame(11);
            world.Pump();
            Check(primary.assetReads == 1 && body.rendererReads == (scenario == 2 ? 0 : 1),
                "Body must be inspected once on admission");
            if (scenario == 0)
            {
                Check(world.authoredBodyResolved[0] && world.prefabs[0] == body &&
                    world.authoredBodyRequests[0] == null && Resources.requests == 1, "Primary lost");
                continue;
            }
            Check(Resources.requests == 1 && world.authoredBodyRequests[0] == primary,
                "Body and dependent import shared a slot");
            Frame(12);
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Reserve retry frame");
            world.Pump();
            Check(primary.assetReads == 1 && Resources.requests == 1, "Repeated rejected primary");
            Frame(13);
            world.Pump();
            Check(Resources.requests == 2 && Resources.lastPath == (scenario == 3 ? "wheel" : "replacement"),
                "Dependent import starved or wrong path");
            var next = Resources.last;
            var replacement = new GameObject { renderer = new Renderer() };
            next.asset = scenario == 2 ? null : replacement;
            next.isDone = true;
            Frame(14);
            world.Pump();
            Check(next.assetReads == 0, "Dependent import consumed on completion frame");
            Frame(15);
            world.Pump();
            Frame(16);
            world.Pump();
            Check(next.assetReads == 1 && primary.assetReads == 1 && Resources.requests == 2 &&
                world.authoredBodyResolved[0] && world.authoredBodyRequests[0] == null, "Request ownership");
            Check(world.prefabs[0] == (scenario == 1 ? replacement :
                scenario == 2 ? world.safeBodyPrefabs[0] : body), "Wrong final model");
            if (scenario == 3) Check(world.wheelPrefabs[0] == replacement, "Lost wheel");
        }
    }

    private static void VehicleProgress()
    {
        var world = new VehicleWait();
        var a = new VehicleWait.Record();
        var b = new VehicleWait.Record();
        Check(!world.Ready(a, 0, 140), "Prediction armed a spawn");
        Check(!world.Ready(a, 10, 105) && !world.Ready(a, 11.99f, 15), "Skipped full-model wait");
        Check(world.Ready(a, 12, 15) && !world.Ready(b, 12, 15), "Wait shared across a model type");
        Check(!world.Ready(a, 13, 106) && !world.Ready(a, 40, 6), "Stale wait after leaving");
        Check(world.Ready(a, 40, 6, true), "Severe pressure held the verified vehicle");
        a.visible = new GameObject();
        Check(!world.Ready(a, 41, 6, true), "Visible car eligible for duplicate");
        a.visible = null;
        world.authoredBodyMaterialPrewarms[0] = new object();
        Check(!world.Ready(a, 42, 6, true), "Staged binding bypassed");
        world.authoredBodyMaterialPrewarms[0] = null;
        world.prefabs[0] = new GameObject();
        Check(!world.Ready(a, 43, 6), "Mixed authored body with standby wheels");
        world.prefabs[0] = world.safeBodyPrefabs[0];
        world.wheelPrefabs[0] = null;
        Check(!world.Ready(a, 44, 6), "Missing wheel accepted");
        world.wheelPrefabs[0] = world.safeWheelPrefabs[0];
        a.type.useEmbeddedAuthoredWheels = true;
        Check(!world.Ready(a, 45, 6), "Embedded wheel layout accepted");
        a.type.useEmbeddedAuthoredWheels = false;
        a.type.convertAuthoredBodyMaterials = true;
        Check(!world.Ready(a, 46, 6), "Conversion layout accepted");
        a.type.convertAuthoredBodyMaterials = false;
        a.type.preserveAuthoredUrpMaterials = true;
        Check(!world.Ready(a, 47, 6), "Authored materials accepted");
        Configure();
        Frame(1);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        world.nextPoll = a.nextProbe = 1.15f;
        Check(!world.ShouldPollVehicles(1f), "Distant cars polled per frame");
        world.waitingForPlacement = a;
        AarisMobileStreamingFrameGate.ProtectInteraction(
            AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
        Check(!world.ShouldPollVehicles(1.03f) && a.nextProbe == 1.15f,
            "Input frame woke a vehicle retry");
        Frame(2);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
        Check(!world.ShouldPollVehicles(1.06f), "Physics frame woke a vehicle retry");
        Frame(3);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(world.ShouldPollVehicles(1.1f) && a.nextProbe == 1.1f && world.waitingForPlacement == null,
            "Missed the free frame before a vehicle poll");
        AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
        Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
            AarisMobileStreamingFrameGate.Work.RoadVehicle, true), "Probe bypassed final admission");
        world.waitingForPlacement = b;
        Check(world.ShouldPollVehicles(1.15f) && world.waitingForPlacement == null,
            "Expired wait blocked a regular poll");
        Configure();
        foreach (bool embedded in new[] { true, false })
        {
            var stage = new VehicleWait();
            var delayed = new VehicleWait.Record();
            var owner = new ResourceRequest();
            var upgrade = new GameObject();
            stage.vehicleTypes[0] = delayed.type;
            stage.authoredBodyRequests[0] = owner;
            stage.authoredBodyMaterialPrewarms[0] = new object();
            stage.stagedBodies[0] = new VehicleWait.StagedBody { source = upgrade, embedded = embedded };
            Check(!stage.Ready(delayed, 1, 50), "Staged paint skipped the full-model wait");
            stage.CompleteBodyMaterialPrewarm(0, new ResourceRequest());
            Check(!stage.authoredBodyResolved[0] && stage.authoredBodyRequests[0] == owner &&
                stage.Ready(delayed, 3, 50), "Late paint or stale completion stranded a resident car");
            stage.CompleteBodyMaterialPrewarm(0, owner);
            Check(stage.prefabs[0] == upgrade && stage.authoredBodyResolved[0] &&
                stage.wheelPrefabs[0] == (embedded ? upgrade : stage.safeWheelPrefabs[0]) &&
                delayed.type.useEmbeddedAuthoredWheels == embedded &&
                delayed.type.convertAuthoredBodyMaterials != embedded &&
                stage.stagedBodies[0].source == null && stage.authoredBodyRequests[0] == null &&
                stage.authoredBodyMaterialPrewarms[0] == null && !stage.Ready(delayed, 4, 5),
                "Paint completion did not publish the matching body and wheels together");
        }
        var flight = AarisMobileStreamingFrameGate.Work.FlightVisual;
        for (int f = 1; f <= 20; f++)
        {
            Frame(f, 1f / 30f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            AarisMobileStreamingFrameGate.ObserveFrameTiming(35, 34);
            if (f == 9) AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Drop, 2);
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Scenery took the canopy slot");
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(flight, true)) continue;
            Check(f == 12, "Canopy preparation overlapped ejection or missed the free frame");
            return;
        }
        Check(false, "No pre-deployment progress under pressure");
    }

    // A denied car retries every 150 ms. At 30 Hz that can align
    // with every fifth input frame. Check the real intermediate poll
    // path and the final claim separately.
    private static void VehicleFrameRecovery()
    {
        foreach (int ram in new[] { 4096, 6144 })
        {
            Configure(ram);
            var world = new VehicleWait();
            var record = new VehicleWait.Record();
            var car = AarisMobileStreamingFrameGate.Work.RoadVehicle;
            for (int frame = 1; frame <= 30; frame++)
            {
                Frame(frame, 1f / 30f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.ObserveFrameTiming(34d, 32d);
                float now = frame / 30f;
                bool reserved = frame > 1 && (frame - 1) % 5 == 0;
                if (reserved) AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
                if (!world.ShouldPollVehicles(now)) continue;
                if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(car, true))
                {
                    Check(!reserved && frame == 9 && record.nextProbe <= now,
                        "Missed the earliest available vehicle slot");
                    break;
                }
                world.waitingForPlacement = record;
                world.nextPoll = record.nextProbe = now + .15f;
            }
            Check(world.waitingForPlacement == null, "Recurring input blocked every vehicle retry");
        }
    }

    // Polling every 300 ms at 30 Hz can line up with the same protected
    // frame forever. A pending job is still live, but cannot use a free
    // frame on which it hasn't called the gate.
    private static void IntermittentWaiterProgress()
    {
        foreach (int ram in new[] { 4096, 6144 })
        {
            Configure(ram);
            var car = AarisMobileStreamingFrameGate.Work.RoadVehicle;
            var bot = AarisMobileStreamingFrameGate.Work.RivalProxy;
            var loot = AarisMobileStreamingFrameGate.Work.GroundLoot;
            int cars = 0, bots = 0, pickups = 0, last = -4;
            for (int frame = 1; frame <= 600; frame++)
            {
                Frame(frame, 1f / 30f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.ObserveFrameTiming(34d, 32d);
                bool pollCar = (frame - 1) % 9 == 0;
                bool reserved = pollCar && frame > 1 && frame <= 300;
                if (reserved) AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
                int before = cars + bots + pickups;
                if (pollCar && AarisMobileStreamingFrameGate.TryClaimMeasuredWork(car, true)) cars++;
                if (frame > 1 && AarisMobileStreamingFrameGate.TryClaimMeasuredWork(bot, true)) bots++;
                if (frame > 2 && AarisMobileStreamingFrameGate.TryClaimMeasuredWork(loot, true)) pickups++;
                int admitted = cars + bots + pickups - before;
                if (admitted != 0)
                {
                    Check(!reserved && admitted == 1 && frame - last >= 4,
                        "Periodic polling bypassed input or the shared progress interval");
                    last = frame;
                }
                if (frame == 300 || frame == 600)
                    Console.WriteLine("POLL ram=" + ram + " frame=" + frame + " cars=" + cars +
                        " bots=" + bots + " loot=" + pickups);
                if (frame == 300)
                    Check(cars == 0 && bots >= 12 && pickups >= 12,
                        "Protected 300 ms polls froze unrelated ready work");
            }
            Check(cars >= 3 && bots >= 25 && pickups >= 25,
                "Sparse and continuous work did not share free frames after recovery");
        }
    }

    private struct WorldPressure { /* WORLD_PRESSURE */ }

    private static void OverloadPacing()
    {
        foreach (int hz in new[] { 30, 60 })
        {
            Configure(8192, "Adreno 740", hz, 60d);
            var pressure = new WorldPressure();
            int peak = 0, progress = 0;
            for (int frame = 1; frame <= 300; frame++)
            {
                float dt = frame % 3 == 0 ? .100f : .050f;
                Frame(frame, dt);
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                pressure.Observe(dt, 1f / hz);
                if (pressure.Severe) AarisMobileStreamingFrameGate.MarkSeverePressure();
                int count = 0;
                for (int i = 0; i < 4; i++)
                    if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.RoadVehicle, due: true)) count++;
                if (AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame()) count++;
                if (frame <= 90) continue;
                peak = Math.Max(peak, count);
                progress += count;
            }
            Console.WriteLine("PACING target=" + hz + " peak=" + peak + " admitted=" + progress);
            Check(pressure.Severe && peak == 1 && progress > 10, "Overloaded phone stacked or starved native work");
            Check(!AarisMobileStreamingFrameGate.IsConstrainedDevice(), "Pressure rewrote the device class");
            Frame(301);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad() &&
                !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Lost early-frame limit");
            Frame(302);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch, "Stale misses suppressed prefetch");
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Disabled monitor left a permanent cap");
        }

        // A completed async request still owns its integration frame when
        // pressure clears. Resume normal work on the following frame.
        Configure(8192, "unlisted");
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        Frame(2);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        var request = Load();
        Check(request != null && Load() == null, "Parallel imports on the first slow frame");
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        Frame(3);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(!AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad() && Load() == null,
            "Unfinished import lost its fence on resume");
        request.isDone = true;
        Frame(4);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null && !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Recovery overlapped native integration");
        Frame(5);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(!AarisMobileStreamingFrameGate.PaceOptionalWork && Load() != null && Load() != null,
            "Busy import latched temporary pacing");

        Configure(8192, "unlisted");
        Input.touches = new[] { new Touch { phase = TouchPhase.Began } };
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        Frame(10);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        ReadGesture();
        Check(Load() == null && !AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(),
            "Input overlapped native work on overloaded larger phone");
        Input.touches = Array.Empty<Touch>();
        for (int i = 11; i <= 13; i++)
        {
            AarisMobileStreamingFrameGate.MarkSeverePressure();
            Frame(i);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(3);
            Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad() == (i == 13),
                "Catch-up failed to protect two frames or starved an urgent scene");
        }
        Frame(14);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(!AarisMobileStreamingFrameGate.PaceOptionalWork, "Overload outlived the monitor");
    }

    private static void AlternatingOverloadPacing()
    {
        foreach (int target in new[] { 30, 60 })
        foreach (int slow in new[] { 10, 15, 20, 24 })
        {
            Configure(8192, "Adreno 740", target, 60d);
            var pressure = new WorldPressure();
            int frame = 0, peak = 0, progress = 0, protectedFrames = 0;
            for (int second = 0; second < 35; second++)
            {
                int rate = second < 20 && second % 2 == 0 ? slow : 30;
                for (int i = 0; i < rate; i++)
                {
                    float dt = 1f / rate;
                    Frame(++frame, dt);
                    AarisMobileStreamingFrameGate.BeginOptionalFrame();
                    pressure.Observe(dt, 1f / target);
                    if (pressure.PaceRecovery) AarisMobileStreamingFrameGate.MarkSeverePressure();
                    Check(!pressure.Severe && !pressure.Sustained, "Alternating seconds resized the world");
                    if (second < 6 || second >= 20) continue;
                    Check(pressure.Heavy && pressure.PaceRecovery, "Missed alternating seconds at " + slow);
                    bool gesture = frame % 11 == 0;
                    if (gesture) AarisMobileStreamingFrameGate.ProtectInteraction(
                        AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
                    int count = 0;
                    for (int k = 0; k < 4; k++)
                        if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                            AarisMobileStreamingFrameGate.Work.RoadVehicle, due: true)) count++;
                    if (AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame()) count++;
                    peak = Math.Max(peak, count);
                    progress += count;
                    if (gesture)
                    {
                        Check(count == 0, "Optional work landed on a protected frame");
                        protectedFrames++;
                    }
                }
            }
            Console.WriteLine("ALTERNATING target=" + target + " low=" + slow +
                " peak=" + peak + " admitted=" + progress + " protected=" + protectedFrames);
            Check(peak == 1 && progress > 10 && protectedFrames > 10, "Intermittent work stacked or starved");
            Check(!pressure.Heavy && !AarisMobileStreamingFrameGate.PaceOptionalWork &&
                AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Stable device remained constrained");
        }
    }

    private static void SparseHitchPacing()
    {
        // Replay one 100ms hitch per second. At both rates successive
        // hitches lie outside the streamer's 24-frame history.
        foreach (int hz in new[] { 30, 60 })
        {
            Configure(4096, "Adreno 610", hz, hz);
            var pressure = new WorldPressure();
            float step = 1f / hz, next = 1f;
            int frame = 0, spaced = 0, admitted = 0, last = -1;
            for (float t = 0; t < 40f;)
            {
                float dt = step;
                if (t >= next) { dt = .1f; next += 1f; }
                t += dt;
                Frame(++frame, dt);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                pressure.Observe(dt, step);
                if (pressure.PeriodicStalls) AarisMobileStreamingFrameGate.MarkPeriodicStalls();
                bool accepted = AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild();
                if (t < 3f && dt == step) Check(accepted, "Brief hiccup suppressed steady progress");
                if (t < 8f) { if (accepted) last = frame; continue; }
                Check(AarisMobileStreamingFrameGate.LimitViewPrefetch, "Missed time-based pressure");
                spaced++;
                if (!accepted) continue;
                Check(frame - last >= 2 && dt == step, "Optional integrations bunched up");
                admitted++;
                last = frame;
            }
            Check(admitted * 3 > spaced, "Sparse stalls stranded optional work");
            Frame(++frame, step);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(AarisMobileStreamingFrameGate.LimitViewPrefetch, "Early-frame pressure lost");
            Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(), "Required terrain delayed");
            Frame(++frame, step);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch, "Disabled monitor latched pressure");
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Normal progress did not resume");
        }
        Configure(8192, "Adreno 740");
        AarisMobileStreamingFrameGate.MarkPeriodicStalls();
        Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch, "Fast device gained a prefetch limit");

        // The ground monitor requests pacing during Update. A streamer can
        // already run next frame before the monitor observes another delta.
        Frame(1);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        int builds = 0;
        for (int frame = 2; frame <= 13; frame++)
        {
            AarisMobileStreamingFrameGate.MarkSeverePressure();
            AarisMobileStreamingFrameGate.MarkPeriodicStalls();
            Frame(frame);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(AarisMobileStreamingFrameGate.LimitViewPrefetch,
                "First paced frame missed the pending prefetch limit");
            if (AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) builds++;
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Speculative work stacked in the paced slot");
        }
        Check(builds == 6, "Sparse pacing must space builds without starvation");
        Frame(14);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch &&
            AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
            AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Stale ground prefetch limit");
    }

    private static void IntermittentPacing()
    {
        foreach (int fps in new[] { 30, 45, 60, 90, 120 })
        foreach (int period in new[] { 4, 6, 10, 12 })
        {
            Configure(4096, "Adreno 610", fps, fps);
            int last = -1, admitted = 0;
            for (int f = 1; f <= 240; f++)
            {
                bool late = f % period == 0;
                Frame(f, (late ? 1.7f : 1f) / fps);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                // Multiple streamers cannot advance the observation window.
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) continue;
                Check(!late, "A periodic miss admitted another model");
                if (f > 2 * period)
                    Check(f - last >= 2, "Models stacked on adjacent recovery frames");
                last = f;
                admitted++;
            }
            Check(admitted >= 60, "Intermittent pressure stranded the queue");
            for (int f = 241; f <= 266; f++)
            {
                Frame(f, 1f / fps);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                bool accepted = AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild();
                if (f >= 265) Check(accepted, "Healthy cadence stayed throttled");
            }
        }

        Configure();
        Input.touches = new[] { new Touch { phase = TouchPhase.Moved,
            position = new Vector2 { x = 980 }, deltaPosition = new Vector2 { x = 6 } } };
        int pans = 0;
        for (int f = 10; f < 70; f++)
        {
            Frame(f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            ReadGesture();
            Check(!AarisMobileStreamingFrameGate.IsInteractionFrame, "Slow pan blocked due work");
            Check(AarisMobileStreamingFrameGate.CameraTurning, "Slow pan lost the forest recovery hold");
            if (AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) pans++;
            else Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
                "Near scene blocked by pan spacing");
        }
        Check(pans == 1, "Admitted optional models directly after a required load during pan");
        Configure();
        pans = 0;
        for (int f = 10; f < 70; f++)
        {
            Frame(f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            ReadGesture();
            if (AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) pans++;
        }
        Check(pans == 30, "A continuous slow pan should leave every other frame available");
        foreach (TouchPhase phase in new[] { TouchPhase.Ended, TouchPhase.Canceled })
        {
            Frame(Time.frameCount + 1);
            Input.touches = new[] { new Touch { phase = phase, position = new Vector2 { x = 980 } } };
            ReadGesture();
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Right lift lost its frame");
        }
        Input.touches = new Touch[0];
        Frame(Time.frameCount + 1);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        ReadGesture();
        Check(!AarisMobileStreamingFrameGate.CameraTurning, "Stale camera pan held back terrain");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Right lift left a stale fence");
    }

    // Run the production fallback with controlled catalog and inventory results.
    private sealed class EmergencyStarter
    {
        private sealed class AarisWeaponState
        {
            internal AarisWeaponState(object spec, uint seed) { }
        }
        private static class AarisWeaponCatalog
        {
            internal static object Select(ref uint rng, bool premium) => new object();
        }
        private static class Debug { internal static void LogWarning(string text) { } }
        private sealed class Inventory
        {
            internal bool HasAnyGun, accept;
            internal int attempts;
            internal bool TryPickup(AarisWeaponState state, out AarisWeaponState previous)
            {
                attempts++;
                previous = null;
                HasAnyGun = accept;
                return accept;
            }
        }
        private readonly Inventory inventory = new Inventory();
        private bool starterLootSettled;
        private float starterUnarmedSince = 1f;
        private uint rng = 42, matchSeed = 42;
        private int playerPickupFrame = -1;
        private void Equip() { /* EMERGENCY_EQUIP */ }

        internal void Verify(int ram, int fps)
        {
            Configure(ram, "Adreno 610", fps, fps);
            Frame(4 * fps - 1, 1f / fps);
            Equip();
            Check(inventory.attempts == 0, "Starter bypassed the three-second wait");
            Frame(4 * fps, 1f / fps);
            Equip();
            Check(inventory.attempts == 1 && !starterLootSettled && playerPickupFrame < 0 &&
                !AarisMobileStreamingFrameGate.WorldWorkReserved, "Failed equip stalled streaming");
            Frame(4 * fps + 1, 1f / fps);
            inventory.accept = true;
            Equip();
            Check(inventory.HasAnyGun && starterLootSettled, "Starter delayed");
            var work = AarisMobileStreamingFrameGate.Work.GroundSupply;
            Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true),
                "Optional supply creation admitted on emergency equip");
            Check(playerPickupFrame == Time.frameCount && AarisMobileStreamingFrameGate.WorldWorkReserved,
                "Automatic pickup could retire a second hierarchy on emergency equip");
            Frame(4 * fps + 2, 1f / fps);
            Equip();
            AarisMobileStreamingFrameGate.ReadCompletedFrame(out int activity, out _);
            Check((activity & (int)AarisMobileStreamingFrameGate.FrameActivity.Loot) != 0,
                "Emergency pickup missing from mobile diagnostics");
            Check(inventory.attempts == 2 && !AarisMobileStreamingFrameGate.WorldWorkReserved &&
                AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true),
                "Starter repeated or held the next quiet frame");
        }
    }

    private sealed class RoomStream
    {
        private struct Vector3 { }
        /* LOOT_WINDOW_SIZE */
        private int streamFramesRemaining;
        public int attempts, admitted;

        // The poll schedule is controlled. The window and both admission
        // calls are production code. A valid floor always awaits a model.
        public void Tick(bool refresh)
        {
            if (refresh) streamFramesRemaining = StreamFramesPerRefresh;
            var playerPosition = new Vector3();
            float now = Time.unscaledTime;
            /* LOOT_WINDOW */
        }

        private bool StreamNearby(Vector3 position, float now)
        {
            attempts++;
            const AarisMobileStreamingFrameGate.Work work = AarisMobileStreamingFrameGate.Work.GroundLoot;
            if (AarisMobileStreamingFrameGate.CanProbePlacement(work) &&
                AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true)) admitted++;
            return true;
        }
    }

    private static void RoomStreamDuringTurn()
    {
        foreach (int fps in new[] { 30, 60 })
        for (int offset = 0; offset < 5; ++offset)
        {
            Configure(4096, "Adreno 610", fps, fps);
            var loot = new RoomStream();
            int interval = (int)Math.Ceiling(.33 * fps);
            for (int n = 0; n < 4 * interval + offset; n++)
            {
                Frame(n + 1, 1f / fps);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
                int before = loot.attempts;
                loot.Tick(n >= offset && (n - offset) % interval == 0);
                if (n % 5 != 4) Check(loot.attempts == before, "Protected swipe scanned the loot grid");
                if (n == offset + 4) Check(loot.admitted == 1, "Turn stranded a room pickup");
            }
            int expected = 4 * Math.Min(3, interval / 5);
            Check(loot.attempts == expected && loot.admitted == expected, "Lost or banked room attempts");
        }
    }

    private static void OwnedSwipeTiming()
    {
        // Exercise PreUpdate before the real owners advance their last position.
        foreach (string owner in new[] { "foot", "flight", "fire", "wall" })
        foreach (float x in new[] { 315f, 980f })
        foreach (float pixels in new[] { 0f, 6f, 40f })
        {
            Configure();
            Frame(10);
            var origin = new Vector2 { x = x, y = 300f };
            var player = new AarisThirdPersonPlayer { MoveFingerId = 17 };
            AarisBattleHUD.InputPlayer = player;
            if (owner == "flight")
            {
                player.isActiveAndEnabled = false;
                player.Flight = new AarisOfflineDrop { LookFingerId = 8, LastLookPosition = origin };
            }
            else if (owner == "wall")
            {
                AarisOfflineTacticalHUD.wallDrag = 8;
                AarisOfflineTacticalHUD.wallOrigin = origin;
            }
            else if (owner == "fire")
            {
                AarisBattleHUD.fireDrag = 8;
                AarisBattleHUD.fireOrigin = origin;
            }
            else
            {
                player.LookFingerId = 8;
                player.LastLookPosition = origin;
            }
            Input.touches = new[] { new Touch { phase = TouchPhase.Moved, fingerId = 8,
                position = new Vector2 { x = x, y = origin.y - pixels },
                deltaPosition = new Vector2 { y = pixels == 40f ? 0f : -40f } } };
            ReadGesture();
            string label = owner + " x=" + x + " travel=" + pixels;
            Check(AarisMobileStreamingFrameGate.CameraTurning == (pixels > 0f), label + " pan");
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame == (pixels == 40f), label + " fence");
            if (pixels != 6f)
                Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() == (pixels == 0f),
                    label + " admission");

            // At 720p a 40px vertical turn crosses the early loading threshold
            // but is below the motor's separate six-degree fallback.
            foreach (var release in new[] { "coalesced", "aligned", "opposed", "cancelled", "unowned" })
            {
                Configure();
                Frame(10);
                Touch lift = Input.touches[0];
                lift.phase = release == "cancelled" ? TouchPhase.Canceled : TouchPhase.Ended;
                lift.fingerId = release == "unowned" ? 99 : 8;
                lift.deltaPosition.y = release == "coalesced" ? 0f : release == "opposed" ? 40f : -40f;
                Input.touches[0] = lift;
                Input.reads = 0;
                ReadGesture();
                bool turn = pixels > 0f && (release == "coalesced" || release == "aligned");
                string edge = label + " " + release;
                Check(AarisMobileStreamingFrameGate.CameraTurning == turn, edge + " turn");
                Check(AarisMobileStreamingFrameGate.IsInteractionFrame && Input.reads == 1,
                    edge + " input");
                for (int frame = 11; frame <= 13; frame++)
                {
                    Frame(frame);
                    bool reserved = turn && pixels == 40f && frame <= 12;
                    Check(AarisMobileStreamingFrameGate.IsInteractionFrame == reserved, edge + " tail");
                    if (frame == 11)
                        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() != reserved,
                            edge + " first model");
                }
            }
            AarisBattleHUD.fireDrag = -1;
            AarisBattleHUD.fireOrigin = default;
            AarisOfflineTacticalHUD.wallDrag = -1;
            AarisOfflineTacticalHUD.wallOrigin = default;
        }
        AarisBattleHUD.InputPlayer = null;
        Input.touches = Array.Empty<Touch>();
    }

    private static void CombinedFirePan()
    {
        foreach (bool reverse in new[] { false, true })
        foreach (float sign in new[] { -1f, 1f })
        foreach (var phase in new[] { TouchPhase.Moved, TouchPhase.Ended })
        {
            Configure();
            var start = new Vector2 { x = 900, y = 350 };
            var look = new Touch { fingerId = 2, phase = TouchPhase.Moved,
                position = new Vector2 { x = start.x + 17, y = start.y - sign } };
            var fire = new Touch { fingerId = 3, phase = phase,
                position = new Vector2 { x = start.x - 1, y = start.y + 17 * sign } };
            var combined = AarisThirdPersonPlayer.ResolveAimDrag(look.position - start, fire.position - start);
            Check(combined.x == 17 && combined.y == 17 * sign, "Lost independent aim axes");
            var tie = AarisThirdPersonPlayer.ResolveAimDrag(combined, new Vector2 { x = -17, y = 17 * sign });
            Check(tie.x == 17 && tie.y == combined.y, "Duplicate drag doubled or reversed aim");
            AarisBattleHUD.InputPlayer = new AarisThirdPersonPlayer { LookFingerId = 2, LastLookPosition = start };
            AarisBattleHUD.fireDrag = 3;
            AarisBattleHUD.fireOrigin = start;
            Frame(10);
            Input.touches = reverse ? new[] { look, fire } : new[] { fire, look };
            Input.reads = 0;
            ReadGesture();
            // At 720p neither 17-pixel component reaches 23.04 px alone.
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame && Input.reads == 2,
                "Combined aim did not reserve the early frame");
            Frame(11);
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Merged aim lost its recovery frame");
        }
        AarisBattleHUD.InputPlayer = null;
        AarisBattleHUD.fireDrag = -1;
        AarisBattleHUD.fireOrigin = default;
        Input.touches = Array.Empty<Touch>();
    }

    private static void SlowAimStreaming()
    {
        foreach (int hz in new[] { 30, 60 })
        {
            Configure(targetFps: hz);
            int changes = 0, last = -1;
            AarisBattleHUD.InputPlayer = new AarisThirdPersonPlayer { LookFingerId = 2 };
            Input.touches = new[] { new Touch { fingerId = 2, phase = TouchPhase.Moved } };
            for (int i = 0; i < 60; i++)
            {
                Frame(i + 10, 1f / hz);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisBattleHUD.InputPlayer.LastLookPosition = new Vector2 { x = 750, y = i };
                Input.touches[0].position = new Vector2 { x = 750, y = i + 1 };
                ReadGesture();
                Check(AarisMobileStreamingFrameGate.ViewChanging &&
                    !AarisMobileStreamingFrameGate.TryClaimUnusedAssetCleanupFrame(),
                    "Proactive cleanup took a fine aim frame");
                var kind = changes % 2 == 0 ? AarisMobileStreamingFrameGate.Work.VisualIn :
                    AarisMobileStreamingFrameGate.Work.VisualOut;
                if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(kind, true))
                {
                    Check(i > last + 1 || last < 0, "Reversal stacked root changes on consecutive frames");
                    last = i;
                    changes++;
                }
                else
                {
                    Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
                        "Aim pacing held an actual district entry");
                }
            }
            Check(changes == 30, "Near roots must keep progressing during fine aim");
            Frame(70, 1f / hz);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(!AarisMobileStreamingFrameGate.TryClaimUnusedAssetCleanupFrame() &&
                AarisMobileStreamingFrameGate.TryClaimSceneRetirement(), "Lost post-turn retirement");
            Frame(71, 1f / hz);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(!AarisMobileStreamingFrameGate.ViewChanging &&
                AarisMobileStreamingFrameGate.TryClaimUnusedAssetCleanupFrame(), "Stale pan held cleanup");
            Console.WriteLine("SLOW_AIM hz=" + hz + " frames=60 rootChanges=" + changes);
        }
        AarisBattleHUD.InputPlayer = null;
        Input.touches = Array.Empty<Touch>();
    }

    private static void TwoThumbTurnTiming()
    {
        foreach (bool fireFirst in new[] { false, true })
        foreach (var phase in new[] { TouchPhase.Moved, TouchPhase.Ended })
        foreach (int sign in new[] { -1, 1 })
        {
            Configure();
            Frame(10);
            AarisBattleHUD.InputPlayer = new AarisThirdPersonPlayer { LookFingerId = 3 };
            AarisBattleHUD.fireDrag = 4;
            AarisBattleHUD.fireOrigin = default;
            var pan = new Touch { fingerId = 3, phase = phase, position = new Vector2 { x = 1, y = -sign } };
            var shot = new Touch { fingerId = 4, phase = TouchPhase.Moved,
                position = new Vector2 { y = 40 * sign } };
            Input.touches = fireFirst ? new[] { shot, pan } : new[] { pan, shot };
            ReadGesture();
            Check(AarisMobileStreamingFrameGate.CameraTurning &&
                !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.VisualOut, true),
                "Small second-thumb motion hid the Fire turn from retirement");
            Frame(11);
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Fire turn lost its recovery frame");
            Frame(13);
            Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.VisualIn, true),
                "Arrival did not resume after both thumbs stopped");
        }
        AarisBattleHUD.InputPlayer = null;
        AarisBattleHUD.fireDrag = -1;
        Input.touches = Array.Empty<Touch>();
    }

    private static void WallDragTiming()
    {
        foreach (bool fire in new[] { false, true })
        foreach (bool wallFirst in new[] { false, true })
        foreach (float pixels in new[] { 0f, 6f, 40f })
        {
            Configure();
            Frame(10);
            var origin = new Vector2 { x = 910, y = 320 };
            AarisBattleHUD.InputPlayer = new AarisThirdPersonPlayer {
                LookFingerId = fire ? -1 : 3, LastLookPosition = origin };
            AarisBattleHUD.fireDrag = fire ? 3 : -1;
            AarisBattleHUD.fireOrigin = origin;
            AarisOfflineTacticalHUD.wallDrag = 4;
            AarisOfflineTacticalHUD.wallOrigin = origin;
            var aim = new Touch { phase = TouchPhase.Moved, fingerId = 3,
                position = new Vector2 { x = origin.x + pixels, y = origin.y } };
            var wall = new Touch { phase = TouchPhase.Moved, fingerId = 4,
                position = new Vector2 { x = origin.x - 40, y = origin.y },
                deltaPosition = new Vector2 { x = -40 } };
            Input.touches = wallFirst ? new[] { wall, aim } : new[] { aim, wall };
            Input.reads = 0;
            ReadGesture();
            Check(AarisMobileStreamingFrameGate.CameraTurning, "Lost simultaneous wall aim");
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame == (pixels != 6f),
                "Wall motion overrode the active aim owner");
            // The motor and uGUI reconcile against this same snapshot.
            Check(AarisHudButton.FrameTouch(1).fingerId == Input.touches[1].fingerId &&
                AarisHudButton.FrameTouch(0).fingerId == Input.touches[0].fingerId && Input.reads == 2,
                "Early gesture scan duplicated touch reads");

            // A lift always protects its own frame. The next frame reveals
            // whether a small final aim correction beat the larger wall drag.
            Configure();
            Frame(20);
            aim.phase = TouchPhase.Ended;
            Input.touches = wallFirst ? new[] { wall, aim } : new[] { aim, wall };
            ReadGesture();
            Frame(21);
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame == (pixels != 6f),
                "Wall movement overrode the final aim sample");
        }
        AarisBattleHUD.InputPlayer = null;
        AarisBattleHUD.fireDrag = AarisOfflineTacticalHUD.wallDrag = -1;
        AarisBattleHUD.fireOrigin = AarisOfflineTacticalHUD.wallOrigin = default;
        Input.touches = Array.Empty<Touch>();
    }

    private static void ButtonDragTiming()
    {
        // Right-side fallback applies only to unclaimed motion. One pointer
        // holding an action must not swallow another thumb's real turn.
        foreach (bool driving in new[] { false, true })
        {
            Configure();
            var player = new AarisThirdPersonPlayer { isActiveAndEnabled = !driving };
            AarisBattleHUD.InputPlayer = player;
            if (driving) AarisVehicleHUD.arrow = 12;
            else AarisBattleHUD.button = 12;
            var held = new Touch { fingerId = 12, phase = TouchPhase.Moved,
                position = new Vector2 { x = 1150 }, deltaPosition = new Vector2 { x = 40 } };
            Input.touches = new[] { held };
            Frame(10);
            ReadGesture();
            Check(!AarisMobileStreamingFrameGate.CameraTurning &&
                AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                driving ? "Throttle blocked model work" : "Held action blocked model work");

            var other = held;
            other.fingerId = 13;
            if (!driving)
            {
                AarisBattleHUD.fireDrag = 13;
                other.position.x = 250;
                other.deltaPosition = default;
            }
            Frame(11);
            Input.touches = new[] { held, other };
            ReadGesture();
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Button hid a separate swipe");
            AarisBattleHUD.fireDrag = -1;

            Frame(15);
            held.phase = TouchPhase.Ended;
            Input.touches = new[] { held };
            ReadGesture();
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Lost button release frame");
            AarisBattleHUD.button = AarisVehicleHUD.arrow = -1;
            Frame(16);
            held.phase = TouchPhase.Moved;
            Input.touches = new[] { held };
            ReadGesture();
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Released button blocked fallback");
        }
        AarisBattleHUD.InputPlayer = null;
        Input.touches = Array.Empty<Touch>();
    }

    private static void StickTiming()
    {
        // A diagonal joystick drag and a long camera swipe can cross the
        // split between the controls. The motor keeps the original owners.
        Configure();
        AarisBattleHUD.InputPlayer = new AarisThirdPersonPlayer { MoveFingerId = 17, LookFingerId = 8 };
        var look = new Touch { phase = TouchPhase.Moved, fingerId = 8,
            position = new Vector2 { x = 315 }, deltaPosition = new Vector2 { x = 40 } };
        var stick = new Touch { phase = TouchPhase.Moved, fingerId = 17,
            position = new Vector2 { x = 856 }, deltaPosition = new Vector2 { x = 40 } };
        Frame(2);
        Input.touches = new[] { look };
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.IsInteractionFrame &&
            !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Lost a camera swipe over the left side");
        Frame(5);
        Input.touches = new[] { stick };
        ReadGesture();
        Check(!AarisMobileStreamingFrameGate.IsInteractionFrame &&
            AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Crossing stick blocked nearby loading");
        Frame(9);
        Input.touches = new[] { stick, look };
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Crossed thumbs missed a turn");
        Frame(10);
        var fire = look;
        fire.fingerId = 29;
        AarisBattleHUD.fireDrag = fire.fingerId;
        Input.touches = new[] { stick, fire };
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.CameraTurning &&
            !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Lost a left fire swipe while moving");
        AarisBattleHUD.fireDrag = -1;
        Frame(13);
        AarisBattleHUD.InputPlayer.isActiveAndEnabled = false;
        Input.touches = new[] { look };
        ReadGesture();
        Check(!AarisMobileStreamingFrameGate.IsInteractionFrame, "Disabled motor kept camera ownership");
        Frame(14);
        Input.touches = new[] { stick };
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Missing right-side fallback during handoff");
        Frame(20);
        var flight = new AarisOfflineDrop { LookFingerId = 8 };
        AarisBattleHUD.InputPlayer.Flight = flight;
        Input.touches = new[] { look };
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.CameraTurning &&
            AarisMobileStreamingFrameGate.IsInteractionFrame, "Lost an airborne swipe crossing the screen");
        Check(DeferWind(5.12d, 5d) && !DeferWind(5.16d, 5d), "Wind scan starved or ran into a turn");
        float due = Time.time;
        Check(!flight.TryReserveRetirement(due), "Destroyed a flight model on an active turn");
        Frame(52);
        ReadGesture();
        Check(flight.TryReserveRetirement(due), "Continuous turns starved teardown");
        Check(!flight.TryReserveRetirement(due), "Retired aircraft and canopy together");
        Frame(53);
        flight.LookFingerId = -1;
        ReadGesture();
        Check(!AarisMobileStreamingFrameGate.CameraTurning, "Released flight input retained camera ownership");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Teardown lost its settle frame");
        Frame(58);
        Check(flight.TryReserveRetirement(Time.time), "Clear frame failed to retire the other model");
        Frame(63);
        flight.MoveFingerId = 17;
        Input.touches = new[] { stick };
        ReadGesture();
        Check(!AarisMobileStreamingFrameGate.CameraTurning &&
            AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Canopy stick blocked landing prep");
        Frame(64);
        flight.LookFingerId = 8;
        Input.touches = new[] { stick, look };
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Canopy stick hid the other thumb's swipe");
        Frame(68);
        flight.MoveFingerId = flight.LookFingerId = -1;
        Input.touches = new[] { stick };
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Released canopy stick hid right-side fallback");
        AarisBattleHUD.InputPlayer = null;
        Configure();
        int frame = 10;
        foreach (var phase in new[] { TouchPhase.Began, TouchPhase.Stationary,
            TouchPhase.Moved, TouchPhase.Ended, TouchPhase.Began, TouchPhase.Canceled })
        {
            Frame(frame++);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Input.touches = new[] { new Touch { phase = phase, position = new Vector2 { x = 120 },
                deltaPosition = new Vector2 { x = 40 } } };
            ReadGesture();
            bool edge = phase != TouchPhase.Moved && phase != TouchPhase.Stationary;
            Check(AarisMobileStreamingFrameGate.IsInteractionFrame == edge, "Left stick " + phase);
            if (edge) Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Optional hierarchy admitted during stick input");
        }
        Frame(frame++);
        Input.touches = new Touch[0];
        ReadGesture();
        Check(!AarisMobileStreamingFrameGate.IsInteractionFrame, "Stick release blocked another frame");
        Frame(frame);
        Input.touches = new[] { new Touch { phase = TouchPhase.Began },
            new Touch { phase = TouchPhase.Moved, position = new Vector2 { x = 900 },
                deltaPosition = new Vector2 { x = 40 } } };
        ReadGesture();
        Frame(frame + 2);
        Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Stick hid simultaneous fast turn");
        Frame(frame + 3);
        Check(!AarisMobileStreamingFrameGate.IsInteractionFrame, "Turn protection did not expire");
        Frame(frame + 4);
        Input.touches = new[] { new Touch { phase = TouchPhase.Stationary } };
        AarisBattleHUD.HasDueFireInput = true;
        ReadGesture();
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Work admitted before held shot");
        Frame(frame + 5);
        Input.touches = new Touch[0];
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.IsInteractionFrame, "Buffered tap lost protection");
        Frame(frame + 6);
        AarisBattleHUD.HasDueFireInput = false;
        ReadGesture();
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Press blocked cooldown frames");
    }

    private static void CompletedFrameMarkers()
    {
        Configure();
        Frame(10);
        var shot = AarisMobileStreamingFrameGate.FrameActivity.Shot;
        AarisMobileStreamingFrameGate.MarkActivity(shot);
        Frame(11);
        AarisMobileStreamingFrameGate.ReadCompletedFrame(out int activity, out int work);
        Check(activity == (int)shot && work == 0, "Missing marker before frame rollover");
        AarisMobileStreamingFrameGate.MarkActivity(AarisMobileStreamingFrameGate.FrameActivity.Turn);
        AarisMobileStreamingFrameGate.ReadCompletedFrame(out activity, out work);
        Check(activity == (int)shot && work == 0, "Current turn contaminated previous shot");
        Frame(14);
        AarisMobileStreamingFrameGate.ReadCompletedFrame(out activity, out work);
        Check(activity == 0 && work == 0, "Repeated old marker after a gap");
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        AarisMobileStreamingFrameGate.ReadCompletedFrame(out activity, out work);
        Check(activity == 0 && work == 0, "Restored stale marker on rollover");
    }

    private static void InteractionBudget()
    {
        var shot = AarisMobileStreamingFrameGate.FrameActivity.Shot;
        var visual = AarisMobileStreamingFrameGate.Work.VisualIn;
        Configure();
        Frame(20);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        AarisMobileStreamingFrameGate.ProtectInteraction(shot, 1);
        Check(AarisMobileStreamingFrameGate.RemainingWorkMs(true) == 0f,
            "An interaction must close both ordinary and expired-deadline budget");
        Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(visual, true),
            "An expired background deadline bypassed a combat frame");
        Frame(21);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(AarisMobileStreamingFrameGate.PreviousFrameActivity == shot &&
              AarisMobileStreamingFrameGate.RemainingWorkMs(false) == 0f,
            "The interaction tail and previous-frame hitch marker must survive the frame boundary");
        Frame(22);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        AarisMobileStreamingFrameGate.ObserveFrameTiming(0d, 40d);
        Check(!AarisMobileStreamingFrameGate.HasCadenceHeadroom(1000f / 60f),
            "GPU pressure must veto a faster cadence");
        Check(!AarisMobileStreamingFrameGate.IsInteractionFrame &&
              AarisMobileStreamingFrameGate.RemainingWorkMs(true) == 0f,
            "A GPU already over the paced budget has no optional headroom");
        for (int frame = 23; frame <= 82; frame++)
        {
            Frame(frame);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            if (frame % 15 == 0) AarisMobileStreamingFrameGate.ObserveFrameTiming(5d, 0d);
        }
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(visual, true),
            "Fresh CPU-only samples must not keep a stale GPU stall alive");
        Frame(83);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        AarisMobileStreamingFrameGate.ObserveFrameTiming(150d, 0d);
        Check(!AarisMobileStreamingFrameGate.HasCadenceHeadroom(1000f / 60f),
            "CPU pressure must veto a faster cadence without a GPU timer");
        Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(visual, true),
            "A CPU stall must protect the frame even without a GPU timer");
        Frame(150);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        AarisMobileStreamingFrameGate.ObserveFrameTiming(0d, 5d);
        Check(AarisMobileStreamingFrameGate.HasCadenceHeadroom(1000f / 60f),
            "CPU pressure veto must expire even on GPU-only captures");
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(visual, true),
            "A later GPU-only sample must not inherit expired CPU pressure");
        Frame(160);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(AarisMobileStreamingFrameGate.ObserveFrameTiming(0d, 120d, 123456UL),
            "First timestamped GPU capture must be accepted");
        for (int frame = 175; frame <= 220; frame += 15)
        {
            Frame(frame);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(!AarisMobileStreamingFrameGate.ObserveFrameTiming(0d, 120d, 123456UL),
                "Repeated capture must not extend the timing lifetime");
        }
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(visual, true),
            "Expired repeated GPU capture still stalled streaming");
        Check(AarisMobileStreamingFrameGate.ObserveFrameTiming(4d, 4d, 1UL),
            "A driver timestamp reset must admit a fresh capture");
        Check(AarisMobileStreamingFrameGate.ObserveFrameTiming(4d, 4d, 0UL) &&
            AarisMobileStreamingFrameGate.ObserveFrameTiming(4d, 4d, 0UL),
            "Backends without timestamps still supply useful timing data");
    }

    private static void RequiredDistrictProgress()
    {
        foreach (float delta in new[] { .100f, .500f, 1f })
        foreach (bool retire in new[] { false, true })
        foreach (bool overloaded in new[] { false, true })
        {
            Configure();
            int first = 0;
            for (int frame = 1; frame <= 24; ++frame)
            {
                Frame(frame, delta);
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(5);
                if (overloaded) AarisMobileStreamingFrameGate.HoldDistrictPrefetch();
                Check(AarisMobileStreamingFrameGate.SeverePhysicsCatchup == overloaded,
                    "Rival budget ignored sustained pressure or the third physics burst");
                bool granted = retire ? AarisMobileStreamingFrameGate.TryClaimSceneRetirement() :
                    AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad();
                Check(!granted || frame % 3 == 0, "Required district escaped the physics fence");
                Check(!AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(), "Double decision inside a frame");
                if (granted) { first = frame; break; }
            }
            int expected = delta >= .25f ? (overloaded ? 9 : 21) : (overloaded ? 3 : 9);
            Check(first == expected, "Required district first eligible frame " + first +
                " expected " + expected + " at dt=" + delta + " overload=" + overloaded);
        }
    }

    private static void TimedWorkAttribution()
    {
        Configure();
        const AarisMobileStreamingFrameGate.Work mesh = AarisMobileStreamingFrameGate.Work.LeafPool;
        const AarisMobileStreamingFrameGate.Work supply = AarisMobileStreamingFrameGate.Work.GroundSupply;
        Frame(10);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(mesh, true), "claim failed");
        Frame(11);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.PreviousPeakWorkMs == 0f, "claim invented elapsed work");
        long ticks = System.Diagnostics.Stopwatch.Frequency;
        long end = AarisMobileStreamingFrameGate.Timestamp();
        AarisMobileStreamingFrameGate.RecordMeasuredWork(mesh, end - ticks / 3);
        AarisMobileStreamingFrameGate.RecordMeasuredWork(supply, end - ticks / 100);
        Check(AarisMobileStreamingFrameGate.PreviousPeakWorkMs == 0f, "current timer leaked into prior interval");
        Frame(12);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.PreviousPeakWork == mesh &&
            AarisMobileStreamingFrameGate.PreviousPeakWorkMs >= 330f, "lost largest outlier after second timer");
        Check(AarisMobileStreamingFrameGate.EstimateMs(mesh) < 1f, "long outlier poisoned cost estimate");
        AarisMobileStreamingFrameGate.RecordMeasuredWork(supply, end - ticks / 100);
        Frame(15);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.PreviousPeakWorkMs == 0f, "carried stale peak across frame gap");
        AarisMobileStreamingFrameGate.RecordMeasuredWork(mesh, end - ticks / 100);
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        Frame(16);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.PreviousPeakWorkMs == 0f, "attributed pre-pause work on resume");
    }

    private static void ExpensiveNativeWork()
    {
        const AarisMobileStreamingFrameGate.Work supply = AarisMobileStreamingFrameGate.Work.GroundSupply;
        const AarisMobileStreamingFrameGate.Work rig = AarisMobileStreamingFrameGate.Work.RivalRig;
        long ticks = System.Diagnostics.Stopwatch.Frequency;
        foreach (int rate in new[] { 30, 45, 60 })
        {
            Configure(targetFps: rate == 45 ? 60 : rate, refreshHz: rate == 45 ? 90 : 60);
            Frame(30, 1f / rate);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(supply, true), "supply claim failed");
            // Force a third of one effective display interval without sleeping.
            AarisMobileStreamingFrameGate.RecordMeasuredWork(supply,
                AarisMobileStreamingFrameGate.Timestamp() - ticks / (3 * rate));
            Frame(31, 1f / rate);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(!AarisMobileStreamingFrameGate.CanProbePlacement(rig), "probe ignored costly prior work");
            Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(rig, true), "stacked unrelated integration");
            Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(), "stacked diagnostic");
            Check(Load() == null && Resources.requests == 0, "started optional load on recovery frame");
            Check(AarisMobileStreamingFrameGate.LateFrameBusy, "collider release missed recovery");
            Frame(32, 1f / rate);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(rig, true), "denial extended recovery");
            AarisMobileStreamingFrameGate.RecordMeasuredWork(rig,
                AarisMobileStreamingFrameGate.Timestamp() - ticks / 50);
            Frame(33, 1f / rate);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(), "arrival blocked by optional cooldown");
        }

        // Recovery must remain bounded during sustained expensive batches.
        Configure();
        int admitted = 0;
        for (int frame = 1; frame <= 120; frame++)
        {
            Frame(frame, 1f / 30f);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(supply, true)) continue;
            admitted++;
            AarisMobileStreamingFrameGate.RecordMeasuredWork(supply,
                AarisMobileStreamingFrameGate.Timestamp() - ticks / 80);
        }
        Check(admitted == 60, "expected 60 heavy admissions in 120 frames, got " + admitted);
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(rig, true), "stale recovery after resume");
        Configure();
        Frame(40);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(supply, true), "healthy supply claim failed");
        AarisMobileStreamingFrameGate.RecordMeasuredWork(supply, AarisMobileStreamingFrameGate.Timestamp());
        Frame(41);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(rig, true), "cheap work forced a cooldown");
    }

    private static void LateColliderRelease()
    {
        Configure();
        Frame(10);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.LateFrameBusy, "idle release blocked");
        Check(!DeferWind(5.01d, 5d), "quiet frame delayed ambient leaves");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "read consumed model slot");
        Check(AarisMobileStreamingFrameGate.LateFrameBusy, "earlier model was ignored");
        Frame(11);
        AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Shot, 0);
        Check(AarisMobileStreamingFrameGate.LateFrameBusy, "shot not protected");
        Frame(12);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.LateFrameBusy, "old shot blocked release");
        var scene = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
        Frame(13);
        Check(AarisMobileStreamingFrameGate.LateFrameBusy, "scene integration overlap");
        Check(DeferWind(5.04d, 5d) && !DeferWind(5.16d, 5d), "scene integration must defer wind within its deadline");
        scene.isDone = true;
        Frame(14);
        Check(AarisMobileStreamingFrameGate.LateFrameBusy, "scene completion overlap");
        Frame(15);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.LateFrameBusy, "stale scene signal");
        AarisMobileStreamingFrameGate.ObserveFrameTiming(80, 0);
        Check(AarisMobileStreamingFrameGate.LateFrameBusy, "CPU saturation ignored");
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        for (int i = 16; i <= 18; i++)
        {
            Frame(i);
            AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(4);
            Check(AarisMobileStreamingFrameGate.LateFrameBusy, "catch-up overlap");
            Check(DeferWind(5.1d, 5d) && !DeferWind(5.16d, 5d), "catch-up must defer wind without starvation");
        }
    }

    private static void PhysicsCatchupAdmission()
    {
        Configure(4096, "Adreno (TM) 610");
        Frame(20);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(2);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Normal 30 FPS physics cadence incorrectly throttled");

        Frame(21);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(3);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(4);
        Check(AarisMobileStreamingFrameGate.PhysicsCatchupDeferredFrames == 1,
            "Same-frame repeated physics signal double counted");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "First three-tick catchup was not protected");
        Check(AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
            "optional-model") == null, "Model import bypassed catchup frame");

        Frame(22);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(5);
        Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Diagnostic bypassed catchup frame");

        Frame(23);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(3);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Sustained catchup starved streaming on its third frame");

        AarisMobileStreamingFrameGate.HoldDistrictPrefetch();
        Check(AarisMobileStreamingFrameGate.SeverePhysicsCatchup, "No limit on the third physics burst");
        Frame(24);
        AarisMobileStreamingFrameGate.ReadCompletedFrame(out int activity, out int workMask);
        Check((activity & (int)AarisMobileStreamingFrameGate.FrameActivity.Physics) != 0 &&
            workMask != 0, "Third burst lost its overlap with streaming");
        Check(!AarisMobileStreamingFrameGate.SeverePhysicsCatchup, "Stale physics burst before Update");
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(1);
        Check(!AarisMobileStreamingFrameGate.SeverePhysicsCatchup, "Ordinary physics reduced rival work");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Normal physics failed to recover streaming");

        Frame(25);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Recovered catchup streak did not restart safety fence");
        Check(AarisMobileStreamingFrameGate.PhysicsCatchupDeferredFrames == 3,
            "Catchup deferral counter drifted");

        Configure(6144, "Adreno 610");
        Frame(30);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "6GB Adreno 610 incorrectly bypassed physics fence");

        Configure(8192, "Adreno 730");
        Frame(31);
        AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(6);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Fast Android GPU unexpectedly throttled");
        Check(AarisMobileStreamingFrameGate.PhysicsCatchupDeferredFrames == 0,
            "Subsystem reset leaked physics catchup state");
    }

    private static void Hardware()
    {
        foreach (int ram in new[] { 0, -1, 4096, 6144, 8192 })
            foreach (string gpu in new[] { "Adreno 610", "Adreno (TM) 610",
                "Qualcomm Adreno(TM) 610", "Adreno™ 610", "Adreno-610", "ADRENO_610",
                "Mali_G52", "Mali-G57 MC2", "PowerVR Rogue GE8320" })
            {
                Configure(ram, gpu);
                Check(AarisMobileStreamingFrameGate.IsConstrainedDevice(), "Weak GPU bypassed budget");
                Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "First slot missing");
                Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Duplicate frame slot");
                int memoryReads = SystemInfo.memoryReads, gpuReads = SystemInfo.gpuReads;
                for (int f = 2; f <= 100; f++)
                {
                    Frame(f);
                    Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Fast frame stalled");
                }
                Check(SystemInfo.memoryReads == memoryReads && SystemInfo.gpuReads == gpuReads,
                    "Hot path repeated native device queries");
            }
        foreach (string gpu in new[] { "Adreno 730", "Adreno 6100", "Adreno (TM) 610X",
            "Adreno(TM) 6100", "Adreno™ 610X", "Adreno-618", "NotAdreno_610",
            "Mali-G57 MC4", "Mali-G520 MC2", "PowerVR GE83200", "unknown", "" })
            foreach (int ram in new[] { 0, 6144, 8192 })
            {
                Configure(ram, gpu);
                Check(!AarisMobileStreamingFrameGate.IsConstrainedDevice(), "Fast/unknown GPU misclassified");
                Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                    AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Fast device throttled");
                Check(Load() != null && Load() != null, "Fast imports throttled");
            }
        Configure(2048, "Adreno 730");
        Check(AarisMobileStreamingFrameGate.IsConstrainedDevice(), "Low RAM safety lost");
    }

    private sealed class SupplyPool
    {
        internal enum AarisSupplyKind { Helmet, Medkit }
        internal struct IdleSupply { internal AarisSupplyKind kind; internal GameObject root; }
        internal readonly List<IdleSupply> medicalVisualPool = new List<IdleSupply>();
        private bool CanProbeMedicalPlacement(AarisSupplyKind kind) { /* CASE_PROBE */ }
        internal int floorVisits;
        internal bool Probe(IdleSupply site, bool immediateDrop = false)
        {
            bool deferredByBudget;
            bool accepted = BeforeFloor(site, out deferredByBudget, immediateDrop);
            Check(accepted != deferredByBudget, "A deferred case must retry without a placement cooldown");
            return accepted;
        }
        private bool BeforeFloor(IdleSupply site, out bool deferredByBudget, bool immediateDrop)
        {
            /* BEFORE_FLOOR */
            floorVisits++;
            return true;
        }
    }

    private static void SupplyPlacementDuringImport(int ram)
    {
        Configure(ram);
        var model = Load();
        var pool = new SupplyPool();
        var medkit = new SupplyPool.IdleSupply { kind = SupplyPool.AarisSupplyKind.Medkit };
        Frame(2);
        Check(!pool.Probe(medkit), "Empty pool probed during import");
        pool.medicalVisualPool.Add(medkit); // Missing root cannot be reused.
        var helmet = new SupplyPool.IdleSupply { root = new GameObject() };
        pool.medicalVisualPool.Add(helmet);
        for (int f = 3; f <= 33; f++)
        {
            Frame(f);
            if (f == 33) model.isDone = true;
            pool.Probe(medkit);
        }
        Console.WriteLine("SUPPLY ram=" + ram + " blocked-floor-visits=" + pool.floorVisits);
        Check(pool.floorVisits == 0, "Wrong or missing root caused repeated placement on blocked frames");
        Check(pool.Probe(medkit, true), "Manual drop blocked");
        medkit.root = new GameObject();
        pool.medicalVisualPool.Insert(0, medkit);
        Check(pool.Probe(medkit), "Ready case hidden below wrong kind");
        pool.medicalVisualPool.RemoveAt(0);
        Frame(34);
        Check(pool.Probe(medkit), "Supply did not resume after integration");
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
            AarisMobileStreamingFrameGate.Work.GroundSupply, true), "Floor probe spent the slot");
        Check(!pool.Probe(medkit) && pool.Probe(helmet), "Same-frame admission or pool hit lost");
    }

    private static void PlacementAndPolling()
    {
        const AarisMobileStreamingFrameGate.Work loot = AarisMobileStreamingFrameGate.Work.GroundLoot;
        const AarisMobileStreamingFrameGate.Work supply = AarisMobileStreamingFrameGate.Work.GroundSupply;
        foreach (int ram in new[] { 4096, 6144 })
        {
            SupplyPlacementDuringImport(ram);
            Configure(ram);
            var model = Load();
            int blocked = 0;
            for (int f = 2; f <= 32; f++)
            {
                Frame(f);
                if (f == 32) model.isDone = true;
                for (int caller = 0; caller < 12; caller++)
                {
                    if (!AarisMobileStreamingFrameGate.CanProbePlacement(caller % 2 == 0 ? loot : supply))
                        blocked++;
                    Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
                        "Diagnostics overlapped an unfinished or integrating import");
                }
            }
            Console.WriteLine("PLACEMENT ram=" + ram + " blocked=" + blocked + " modelReads=" + model.reads);
            Check(blocked == 372 && model.reads == 31, "Floor probes or repeated native polling during import");
            Frame(33);
            Check(AarisMobileStreamingFrameGate.CanProbePlacement(loot), "Floor did not resume");
            Check(AarisMobileStreamingFrameGate.CanProbePlacement(supply), "Invalid floor spent an admission");
            var scene = new AsyncOperation();
            AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
            Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(loot, true),
                "A new operation between probe and commit did not revoke permission");
            for (int i = 0; i < 12; i++)
                Check(!AarisMobileStreamingFrameGate.CanProbePlacement(loot), "Scene ignored");
            Check(scene.reads == 1, "Repeated scene scan in one frame");
            scene.isDone = true;
            Frame(34);
            Check(!AarisMobileStreamingFrameGate.CanProbePlacement(loot), "Scene integration ignored");
            Frame(35);
            var audio = new ResourceRequest();
            var weapon = new ResourceRequest();
            var manifest = new ResourceRequest();
            AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(audio);
            AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(weapon);
            AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad(manifest);
            for (int i = 0; i < 12; i++)
                Check(!AarisMobileStreamingFrameGate.CanProbePlacement(supply), "Essential import ignored");
            Check(audio.reads == 1 && weapon.reads == 1 && manifest.reads == 1, "Repeated essential polls");
            audio.isDone = weapon.isDone = manifest.isDone = true;
            Frame(36);
            Check(!AarisMobileStreamingFrameGate.CanProbePlacement(supply), "Lost simultaneous completion");
            Frame(37);
            Check(AarisMobileStreamingFrameGate.CanProbePlacement(supply) &&
                AarisMobileStreamingFrameGate.TryClaimMeasuredWork(supply, true), "Supply did not resume");
        }
        Configure();
        int builds = 0, probes = 0;
        for (int f = 1; f <= 300; f++)
        {
            Frame(f, .1f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            AarisMobileStreamingFrameGate.ObserveFrameTiming(95d, 96d);
            if (!AarisMobileStreamingFrameGate.CanProbePlacement(loot)) continue;
            probes++;
            if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(loot, true)) builds++;
        }
        Console.WriteLine("PLACEMENT overload probes=" + probes + " builds=" + builds);
        Check(probes == builds && builds >= 10 && builds < 60, "Measured probe spent or bypassed a progress slot");

        // A busy district can repeatedly reject an authored site. An invalid
        // first candidate must never monopolize all mature low-budget turns.
        Configure();
        int rejected = 0, supplied = 0;
        for (int f = 1; f <= 300; f++)
        {
            Frame(f, .1f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            AarisMobileStreamingFrameGate.ObserveFrameTiming(95d, 96d);
            if (AarisMobileStreamingFrameGate.CanProbePlacement(loot)) rejected++;
            if (AarisMobileStreamingFrameGate.CanProbePlacement(supply) &&
                AarisMobileStreamingFrameGate.TryClaimMeasuredWork(supply, true)) supplied++;
        }
        Check(rejected >= 5 && supplied >= 5, "Unusable sites starved other urgent work");
        Check(AarisMobileStreamingFrameGate.MeasuredBudgetDueProgressAdmissions == supplied,
            "Rejected sites spent measured admissions");
    }

    private static class RoomArt
    {
        private static Mesh canister, medical;
        /* ROOM_REQUESTS */
        public static Mesh OnApproach() => Poll<Mesh>(WallMesh);
        public static void Reset() { canister = medical = null; pending.Clear(); }
    }

    private static void RoomArtOnApproach()
    {
        foreach (bool missing in new[] { false, true })
        {
            Configure();
            RoomArt.Reset();
            Check(!RoomArt.PrefetchRoomMeshes() && Resources.requests == 1 &&
                Resources.lastPath == "AarisLootGlooCanister", "First room request was not Gloo");
            ResourceRequest wall = Resources.last;
            for (int i = 2; i < 7; ++i)
            {
                Frame(i);
                Check(!RoomArt.PrefetchRoomMeshes() && RoomArt.OnApproach() == null &&
                    Resources.requests == 1, "Flight and pickup started duplicate imports");
            }
            Frame(7);
            if (!missing) wall.asset = new Mesh();
            wall.isDone = true;
            Check(!RoomArt.PrefetchRoomMeshes() && Resources.requests == 1,
                "Medkit reused Gloo import completion frame");
            for (int f = 8; f <= 12 && Resources.requests == 1; ++f) { Frame(f); RoomArt.PrefetchRoomMeshes(); }
            Check(Resources.requests == 2 && Resources.lastPath == "AarisLootMedical", "Medkit import blocked");
            Resources.last.asset = new Mesh();
            Resources.last.isDone = true;
            Frame(13);
            Check(RoomArt.PrefetchRoomMeshes() && RoomArt.PrefetchRoomMeshes() && Resources.requests == 2,
                "Settled room art repeated a request");
        }
    }

    private static void ImportFence()
    {
        Configure(6144);
        ResourceRequest request = Load();
        Check(request != null && request.priority == -1, "Async import missing priority");
        for (int f = 1; f <= 20; f++)
        {
            Frame(f);
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Build overlapped import");
            Check(Load() == null, "Concurrent import admitted");
        }
        Check(Resources.requests == 1, "Rejected imports still touched native API");
        Frame(21); request.isDone = true;
        for (int caller = 0; caller < 8; caller++)
        {
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Completion frame reused");
            Check(Load() == null, "New import on integration frame");
        }
        Frame(22);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Completed import held forever");
        Frame(23);
        Check(Load() != null, "Optional imports did not resume");
        // Essential systems use Resources directly and must never wait here.
        Check(Resources.LoadAsync<GameObject>("essential-weapon") != null,
            "Essential loader intercepted");
        Configure();
        Check(Load(null) == null && Load("") == null && Resources.requests == 0, "Invalid path imported");
    }

    private static void EssentialAudioFence()
    {
        // Actual production gate with mocked native Unity async completion.
        Configure(6144, "Adreno (TM) 610");
        ResourceRequest cue = Resources.LoadAsync<AudioClip>("SFX/ar_shot");
        Check(cue != null && Resources.requests == 1,
            "Direct gameplay audio was suppressed");
        AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(cue);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Optional model overlapped direct audio start");
        for (int frame = 2; frame <= 4; frame++)
        {
            Frame(frame);
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Optional model overlapped essential audio in flight");
            Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
                "Diagnostics overlapped essential audio in flight");
            Check(Load() == null, "Optional import collided with audio");
        }
        cue.isDone = true;
        Frame(5);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Audio completion frame admitted optional model");
        Frame(6);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Audio completion permanently blocked visuals");
        Check(AarisMobileStreamingFrameGate.EssentialAudioDeferredAttempts >= 4,
            "Missing essential audio deferral evidence");
        Configure(6144, "Adreno 610");
        Frame(7);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Scene reset retained old essential audio request");
        Configure(8192, "Adreno 730");
        AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(
            Resources.LoadAsync<AudioClip>("SFX/ar_shot"));
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "High-end Android was throttled by essential audio");
    }

    private static void VehicleRetirementFence()
    {
        foreach (string gpu in new[] { "Adreno 610", "Other" })
        {
            Configure(4096, gpu);
            var scene = new AsyncOperation();
            AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
            for (int f = 2; f <= 40; f++)
            {
                Frame(f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                scene.isDone = f == 40;
                Check(!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(),
                    "Vehicle teardown overlapped district IO or completion after the old half-second grace");
            }
            Frame(41);
            AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
            Check(!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(), "Retirement stole input frame");
            Frame(42);
            AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            Check(!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(), "Concurrent physics work");
            Frame(43);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(), "Retirement lost free frame");
            Check(!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement() &&
                !AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(), "Retirement shared its native slot");
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
            Frame(44);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check((AarisMobileStreamingFrameGate.PreviousFrameWorkMask &
                (1 << (int)AarisMobileStreamingFrameGate.Work.VehicleRetirement)) != 0,
                "Missing vehicle retirement diagnostics");
            Check(!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(), "Missing teardown settle frame");
            Frame(45);
            Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad() &&
                !AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(), "Earlier district admission was ignored");
            Configure(4096, gpu);
            int accepted = 0;
            for (int f = 1; f <= 180; f++)
            {
                Frame(f, .1f);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.ObserveFrameTiming(95d, 96d);
                if (AarisMobileStreamingFrameGate.TryClaimVehicleRetirement()) accepted++;
            }
            Check(accepted >= 4, "Retirement starved under sustained frame pressure");
        }
    }

    private static void EssentialImportPressure()
    {
        foreach (Action<ResourceRequest> track in new Action<ResourceRequest>[] {
            AarisMobileStreamingFrameGate.TrackEssentialAudioLoad,
            AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad,
            AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad })
        {
            Configure(8192, "Adreno 730");
            var a = new ResourceRequest();
            track(a);
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Healthy startup throttled " + track.Method.Name);
            Frame(2);
            AarisMobileStreamingFrameGate.MarkSeverePressure();
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(Load() == null && AarisMobileStreamingFrameGate.LateFrameBusy,
                "Pressure ignored an earlier " + track.Method.Name);
            a.isDone = true;
            Frame(3);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
                "Profiler overlapped completion of " + track.Method.Name);

            Frame(4);
            AarisMobileStreamingFrameGate.MarkSeverePressure();
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            var work = AarisMobileStreamingFrameGate.Work.General;
            Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true),
                "Startup completion blocked the next frame");
            var b = new ResourceRequest();
            track(b);
            Check(!AarisMobileStreamingFrameGate.CanContinueMeasuredWork(work),
                "A late " + track.Method.Name + " did not revoke optional continuation");
            Frame(5);
            AarisMobileStreamingFrameGate.MarkSeverePressure();
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(Load() == null && !AarisMobileStreamingFrameGate.CanProbePlacement(work),
                "Optional work stacked on " + track.Method.Name);
            b.isDone = true;
            Frame(6);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(Load() == null, "Lost recovery completion of " + track.Method.Name);
            Frame(7);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(Load() != null && Load() != null && a.reads == 2 && b.reads == 2,
                "Retained a completed import or failed to resume parallel work");
        }
        Configure(8192, "Adreno 730");
        var audio = new ResourceRequest();
        var weapon = new ResourceRequest();
        var loot = new ResourceRequest();
        AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(audio);
        AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(weapon);
        AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad(loot);
        var model = Load();
        Check(model != null, "Parallel startup blocked a healthy model request");
        for (int f = 2; f <= 5; f++)
        {
            Frame(f);
            if (f < 5) AarisMobileStreamingFrameGate.MarkSeverePressure();
            if (f == 2) audio.isDone = true;
            if (f == 3) model.isDone = true;
            if (f == 4) loot.isDone = true;
            if (f == 5) weapon.isDone = true;
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(Load() == null, "Import escaped during mixed completion at " + f);
        }
        Frame(6);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null && Load() != null && audio.reads == 1 && model.reads == 2 &&
            loot.reads == 3 && weapon.reads == 4, "Mixed startup imports did not drain cleanly");
        Console.WriteLine("ESSENTIAL_IMPORT_PRESSURE_PASS channels=3");
    }

    private static void MidImportPressure()
    {
        Configure(8192, "Adreno 730");
        var first = Load("rig");
        var last = Load("vehicle");
        Check(first != null && last != null, "Healthy imports were serialized");
        for (int f = 2; f <= 501; f++)
        {
            Frame(f);
            if (f == 3) first.isDone = true;
            bool pressure = f <= 4 || f >= 498;
            if (pressure) AarisMobileStreamingFrameGate.MarkSeverePressure();
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            if (pressure)
            {
                Check(Load() == null && Resources.requests == 2,
                    "New import overlapped pre-pressure requests");
                Check(!AarisMobileStreamingFrameGate.CanProbePlacement(
                    AarisMobileStreamingFrameGate.Work.GroundLoot) &&
                    !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame() &&
                    !AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(),
                    "Optional work ignored a pending import");
            }
            else Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "An old import kept throttling recovered frames");
            Check(last.reads == f - 1 && first.reads == Math.Min(2, f - 1),
                "Pending import polled repeatedly or completed request retained");
        }
        last.isDone = true;
        Frame(502);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null && !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Recovery overlapped the final import integration");
        Frame(503);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null && Load() != null && last.reads == 501,
            "Parallel imports did not resume after integration");

        Configure(8192, "Adreno 730");
        first = Load();
        first.isDone = true;
        Frame(2);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(!AarisMobileStreamingFrameGate.PaceOptionalWork &&
            AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Healthy completion throttled optional work");
        Frame(3);
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null && first.reads == 1, "Pressure inherited a finished request");

        Configure(8192, "Adreno 730");
        var scene = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
        last = Load();
        Frame(2);
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null, "Mixed requests lost the pressure fence");
        scene.isDone = true;
        Frame(3);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null && last.reads == 2, "District completion masked the remaining import");
        last.isDone = true;
        Frame(4);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null, "Import completion after district recovery was missed");
        Frame(5);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null && Load() != null, "Mixed completions latched pacing");

        Configure(8192, "Adreno 730");
        first = Load();
        first.isDone = true;
        Frame(2);
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null, "First pressured frame missed an import completion");
        Frame(3);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        last = Load();
        Check(last != null, "First completion suppressed future loads");
        Configure(8192, "Adreno 730");
        Frame(2);
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null && last.reads == 0, "Old match retained a pending import");
        Console.WriteLine("MID_IMPORT_PRESSURE_PASS pendingFrames=500");
    }

    private static void MidLoadPressure()
    {
        Configure(8192, "Adreno 730");
        var scene = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
            AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Healthy phone inherited a scene throttle");

        // A large district can outlive several pressure/recovery cycles.
        for (int frame = 2; frame <= 501; frame++)
        {
            Frame(frame);
            bool pressure = frame <= 4 || frame >= 498;
            if (pressure) AarisMobileStreamingFrameGate.MarkSeverePressure();
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            if (pressure)
            {
                Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.RivalRig, true) &&
                    !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame() &&
                    !AarisMobileStreamingFrameGate.CanProbePlacement(
                        AarisMobileStreamingFrameGate.Work.GroundLoot) && Load() == null,
                    "District started before pressure was invisible to optional work");
            }
            else Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "An old speculative load stalled a recovered device");
            Check(scene.reads <= frame, "Native scene was polled repeatedly in one frame");
        }
        scene.isDone = true;
        Frame(502);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
            !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame() &&
            Load() == null && !AarisMobileStreamingFrameGate.TryClaimVehicleRetirement(),
            "Recovery overlapped district completion");
        int reads = scene.reads;
        Frame(503);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
            AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && scene.reads == reads,
            "Completed scene was retained or pacing stuck");

        Configure(8192, "Adreno 730");
        scene = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
        scene.isDone = true;
        Frame(2);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Healthy completion unexpectedly limited work");
        Frame(3);
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Later slowdown inherited a finished scene");
        Configure(8192, "Adreno 730");
        scene = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
        scene.isDone = true;
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        Frame(2);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null, "First pressure frame missed a just-completed scene");
        Frame(3);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null, "First pressure frame permanently held the scene slot");

        Configure(8192, "Adreno 730");
        scene = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
        Configure(8192, "Adreno 730");
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        Frame(2);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null && scene.reads == 0, "New match retained the old district");
        Configure(8192, "Adreno 730");
        AarisMobileStreamingFrameGate.MarkSeverePressure();
        Frame(2);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        scene = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(scene);
        Frame(3);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null, "Recovery started an import during a paced scene load");
        scene.isDone = true;
        Frame(4);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() == null, "Paced scene completion lost its integration frame");
        Frame(5);
        AarisMobileStreamingFrameGate.BeginOptionalFrame();
        Check(Load() != null && Load() != null, "Paced scene never released the native slot");
        Console.WriteLine("MID_LOAD_PRESSURE_PASS pendingFrames=500");
    }

    private static void AdditiveSceneFence()
    {
        // Production gate under controlled native operation states. Multiple
        // streaming systems must each retain their own in-flight reservation.
        Configure(6144, "Adreno 610");
        var first = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(first);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              Load() == null, "Scene started with overlapping FBX import");
        var second = new AsyncOperation();
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(second);
        for (int frame = 2; frame <= 4; frame++)
        {
            Frame(frame);
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                  !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
                "In-flight authored scene collided with optional work");
        }
        first.isDone = true;
        Frame(5);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Scene completion allowed same-frame native integration");
        Frame(6);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Second unfinished scene lost its own fence");
        second.isDone = true;
        Frame(7);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              Load() == null, "Last scene completion allowed concurrent import");
        Frame(8);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Scene completion permanently starved authored detail");
        Check(AarisMobileStreamingFrameGate.AdditiveSceneDeferredAttempts >= 6,
            "Deferred scene/import evidence missing");
        Configure(6144, "Adreno 610");
        Frame(2);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              AarisMobileStreamingFrameGate.AdditiveSceneDeferredAttempts == 0,
            "Subsystem reset retained stale scene fences");
        Configure(8192, "Adreno 730");
        AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(new AsyncOperation());
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "High-end Android GPU was unnecessarily throttled");
    }

    private static void EssentialWeaponFence()
    {
        Configure(6144, "Adreno 610");
        var definitions = Resources.LoadAsync<TextAsset>("weapon_catalog");
        AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(definitions);
        Check(Resources.requests == 1, "Direct catalog request missing");
        Frame(2);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              Load() == null, "Optional import overlapped weapon catalog");
        definitions.isDone = true;
        Frame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Catalog completion frame reused");
        Frame(4);
        var gun = Resources.LoadAsync<GameObject>("gun");
        AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(gun);
        Frame(5);
        Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Gun model import overlapped diagnostic");
        gun.isDone = true;
        Frame(6);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Gun integration frame reused");
        Frame(7);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Completed weapon import starved visuals");
        Check(AarisMobileStreamingFrameGate.EssentialWeaponDeferredAttempts >= 3,
            "Essential weapon deferral count missing");

        Configure(6144, "Adreno 610");
        var audio = Resources.LoadAsync<AudioClip>("shot");
        AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(audio);
        var weapon = Resources.LoadAsync<GameObject>("gun");
        AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(weapon);
        Frame(2);
        weapon.isDone = true;
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Overlap allowed optional import");
        Frame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Unfinished audio was ignored");
        audio.isDone = true;
        Frame(4);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Audio completion bypassed native fence");
        Frame(5);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Overlapping completed imports blocked forever");

        Configure(8192, "Adreno 730");
        AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(
            Resources.LoadAsync<GameObject>("gun"));
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "High-end phone throttled");
        Configure(6144, "Adreno 610");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Static reset retained weapon import");
    }

    private static void EssentialLootAndJsonParseFence()
    {
        Configure(6144, "Adreno 610");
        var manifest = Resources.LoadAsync<TextAsset>("loot_candidates");
        AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad(manifest);
        Frame(2);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              Load() == null && !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Loot manifest import overlapped optional models or diagnostics");
        manifest.isDone = true;
        Frame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Loot completion frame was reused");
        Frame(4);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialJsonParse(),
            "Essential parse reservation missing");
        Frame(5);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              Load() == null && !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Managed JSON parse overlapped optional native work");
        // A second reservation on the first parse frame cannot erase it.
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialJsonParse(),
            "Second parse reservation failed");
        Frame(6);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Concurrent parse reservation overwritten");
        Frame(7);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Completed parse starved optional models");
        Check(AarisMobileStreamingFrameGate.EssentialLootDeferredAttempts >= 2 &&
              AarisMobileStreamingFrameGate.EssentialJsonParseDeferredAttempts >= 3,
            "Missing essential manifest and parse deferral counters");

        Configure(6144, "Adreno 610");
        var audio = Resources.LoadAsync<AudioClip>("SFX");
        AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(audio);
        var gun = Resources.LoadAsync<GameObject>("gun");
        AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(gun);
        var loot = Resources.LoadAsync<TextAsset>("loot");
        AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad(loot);
        Frame(2);
        audio.isDone = gun.isDone = true;
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Simultaneous audio, gun and loot load admitted cosmetics");
        Frame(3);
        loot.isDone = true;
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Third essential completion bypassed shared fence");
        Frame(4);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Three completed essential imports blocked forever");

        Configure(8192, "Adreno 730");
        AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad(
            Resources.LoadAsync<TextAsset>("loot"));
        Check(!AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialJsonParse() &&
              AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "High-end device throttled by JSON parser");
        Configure(6144, "Adreno 610");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Subsystem reset retained manifest or parse reservation");
    }

    // Actual Android retirement loop and gate. Replace only the GameObject
    // mutation with a counter and the same teardown reservation.
    private sealed class FarLoot
    {
        private const float ReleaseMetres = 69f;
        private struct Vector3
        {
            public float x;
            public float sqrMagnitude => x * x;
            public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3 { x = a.x - b.x };
        }
        private sealed class Pickup
        {
            public bool IsConsumed => false;
            public Pickup transform => this;
            public Vector3 position = new Vector3 { x = 90f };
        }
        private readonly Pickup[] farPickups = new Pickup[6];
        private readonly List<Pickup> active = new List<Pickup>();
        private int farCount, lastPickupFrame = -1, nextRetirementFrame;
        internal int Released => farPickups.Length - active.Count;
        internal FarLoot()
        {
            while (farCount < farPickups.Length) active.Add(farPickups[farCount++] = new Pickup());
        }
        private void RetireFarPickupAt(int i, Pickup pickup, float now, int unloaded)
        {
            Check(active[i] == pickup && unloaded == 0, "Changed loot ownership");
            active.RemoveAt(i);
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
        }
        private bool RetireDeferredPickup(Vector3 playerPosition, float now) { /* RETIRE_FAR_PICKUP */ }
        internal bool Step() => RetireDeferredPickup(default(Vector3), Time.unscaledTime);
    }

    private static void LootDuringDistrictEntry()
    {
        foreach (int ram in new[] { 4096, 8192 })
        {
            Configure(ram, ram == 4096 ? "Adreno 610" : "Adreno 730");
            var loot = new FarLoot();
            var district = new AsyncOperation();
            for (int n = 1; n <= 7; n++)
            {
                Frame(n, 1f / 30);
                if (ram == 8192) AarisMobileStreamingFrameGate.MarkSeverePressure();
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                if (n == 1) AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(district);
                if (n == 4) district.isDone = true;
                if (n == 5) AarisMobileStreamingFrameGate.ReservePhysicsCatchupFrame(4);
                if (n == 6) AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Shot, 0);
                if (n == 7) Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, true), "Arrival did not get a quiet frame");
                loot.Step();
            }
            Console.WriteLine("LOOT during district, physics, shot and arrival ram={0} released={1}", ram, loot.Released);
            Check(loot.Released == 0, "A distant pickup retired on an occupied frame");
            int previous = -1;
            for (int n = 8; n <= 160 && loot.Released < 6; n++)
            {
                Frame(n, .07f);
                if (ram == 8192) AarisMobileStreamingFrameGate.MarkSeverePressure();
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                AarisMobileStreamingFrameGate.ObserveFrameTiming(65, 70);
                bool released = loot.Step();
                Check(!loot.Step(), "Duplicate retirement");
                if (!released) continue;
                Check(n > previous + 1 && !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                    "Teardown did not own its slot and settle frame");
                previous = n;
            }
            Check(loot.Released == 6, "Sustained overload stranded or dropped the queue");
        }
    }

    private static void LootTeardownFence()
    {
        Configure(6144, "Adreno 610");
        Frame(12);
        AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Destroyed loot collided with optional model build");
        Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Destroyed loot collided with diagnostic snapshot");
        Frame(13);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Native loot teardown settle frame admitted optional work");
        Frame(14);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Completed loot teardown starved nearby models");

        Configure(8192, "Adreno 730");
        Frame(12);
        AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "High-end device unnecessarily throttled by teardown");
        Configure(6144, "Adreno 610");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Subsystem reset retained previous teardown reservation");
    }

    private static void DiagnosticImportFence()
    {
        // This regression executes the actual production gate with controlled
        // Unity ResourceRequest states, not a mirrored Python policy.
        Configure(6144, "Adreno 610");
        ResourceRequest import = Load();
        Check(import != null, "Optional import not admitted");
        Frame(2);
        Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Profiler/JSON snapshot overlapped unfinished native import");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Other optional model overlapped unfinished import");
        import.isDone = true;
        Frame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Profiler/JSON snapshot reused native integration completion frame");
        Frame(4);
        Check(AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Profiler/JSON snapshot failed to resume after import completion");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Diagnostic and model claimed the same frame");
        Frame(5);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Optional build starved after diagnostic frame");
        // High-end Android and non-Android policies must remain untouched.
        Configure(8192, "Adreno 730");
        Check(Load() != null, "Fast-device import missing");
        Frame(2);
        Check(AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "High-end Android diagnostic incorrectly throttled");
    }

    private static void RepeatedMisses()
    {
        foreach (int display in new[] { 120, 144, 165, 90, 60 })
        {
            Configure(refreshHz: display);
            float refresh = 1f / display;
            float budget = ((display + 29) / 30) * refresh;
            for (int frame = 1; frame <= 40; frame++)
            {
                Frame(frame, budget + (frame % 2 == 0 ? .40f * refresh : 0f));
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
            }
            Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch, "Jitter blocked prefetch at " + display);
            for (int frame = 41; frame <= 60; frame++)
            {
                Frame(frame, budget + (frame % 2 == 0 ? refresh : 0f));
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
            }
            Check(AarisMobileStreamingFrameGate.LimitViewPrefetch,
                "Alternating lost refreshes did not slow speculative work at " + display);
            for (int frame = 61; frame <= 100; frame++)
            {
                Frame(frame, budget);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
            }
            Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch && Screen.reads == 1,
                "Stale pressure or repeated display queries at " + display);
        }
        Configure();
        for (int frame = 1; frame <= 60; frame++)
        {
            Frame(frame, frame % 2 == 0 ? .05f : .033f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
        }
        Check(Screen.reads == 1, "Pacing history polled display per frame");
        Check(AarisMobileStreamingFrameGate.LimitViewPrefetch,
            "Repeated misses kept camera-only speculative work enabled");
        Frame(61);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "No progress after jitter");
        Frame(62);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Back-to-back builds after jitter");
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
            AarisMobileStreamingFrameGate.Work.VisualIn, true), "Jitter starved a due transition");
        Frame(63);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Lost accumulated pressure");
        Frame(64);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Optional work starved");
        for (int frame = 65; frame <= 115; frame++)
        {
            Frame(frame);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            bool admitted = AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild();
            if (frame >= 112) Check(admitted, "Healthy pacing retained stale pressure");
        }
        Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch, "Healthy view prefetch failed to recover");
        Frame(116, .11f);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch, "One hitch blocked camera prefetch");
    }

    private static void SpeculativeStallSpacing()
    {
        foreach (int hz in new[] { 30, 45, 60 })
        {
            Configure(4096, "Adreno (TM) 610", hz, hz == 45 ? 90 : 60);
            int admissions = 0, last = -5;
            for (int frame = 1; frame <= 240; ++frame)
            {
                // A synthetic slow interval follows each optional start.
                Frame(frame, last == frame - 1 ? 3f / hz : 1f / hz);
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) continue;
                if (admissions >= 2) Check(frame - last == 6, "Repeated delayed starts bunched up or starved");
                ++admissions;
                last = frame;
            }
            Check(admissions == 41, "Lost optional progress under repeating stalls");
            Console.WriteLine("BURST_STREAMING target=" + hz + " admissions=" + admissions);
        }

        // First miss alone must permit a fresh start. A second separate
        // miss spaces speculative builds only. A clean retry breaks the pair.
        foreach (bool resume in new[] { false, true })
        {
            Configure();
            for (int i = 1; i <= 14; ++i)
            {
                Frame(i, i == 2 || i == 4 || i == 13 ? .100f : 1f / 30f);
                if (resume && i == 5) AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
                AarisMobileStreamingFrameGate.BeginOptionalFrame();
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                bool started = AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild();
                if (resume && i == 5)
                {
                    Check(started, "Pause kept a speculative hold");
                    break;
                }
                Check(started == (i == 1 || i == 3 || i == 9 || i == 12),
                    "Incorrect speculative spacing on frame " + i);
                if (i == 5)
                    Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(), "Blocked a required district");
                if (i == 6)
                    Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.GroundLoot, true), "Delayed nearby loot");
            }
            if (resume) continue;
            Frame(15, 1f / 30f);
            AarisMobileStreamingFrameGate.BeginOptionalFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Successful retry retained a stale hold");
        }
    }

    private static void RecurringStallRecovery()
    {
        foreach (int hz in new[] { 30, 45, 60 })
        foreach (float stall in new[] { 2f / hz, .100f, .300f })
        {
            Configure(6144, "Adreno (TM) 610", hz, hz == 45 ? 90 : 60);
            float step = 1f / hz;
            int last = -10, admitted = 0;
            for (int i = 1; i <= 96; i++)
            {
                Frame(i, i % 10 == 0 ? stall : step);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                Check(AarisMobileStreamingFrameGate.LimitViewPrefetch == (i >= 20),
                    "Isolated stalls lost across debt repayments or counted twice");
                if (i < 20) continue;
                if (AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                {
                    Check(i - last >= 3, "Speculative work returned before a quiet frame");
                    last = i;
                    admitted++;
                }
            }
            Check(admitted >= 12, "Stalls starved optional builds");
            Frame(97, step);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.VisualIn, true), "Stall spacing blocked a due transition");
            for (int i = 98; i <= 130; i++)
            {
                Frame(i, step);
                AarisMobileStreamingFrameGate.BeginBudgetFrame();
                if (i > 120) Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch &&
                    AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Stall pacing outlived recovery");
            }
        }
        Configure();
        for (int i = 1; i <= 8; i++)
        {
            Frame(i, i < 3 || i == 6 ? .033f : .1f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(AarisMobileStreamingFrameGate.LimitViewPrefetch == (i > 6),
                "Contiguous stall treated as separate loads");
        }
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        Check(!AarisMobileStreamingFrameGate.LimitViewPrefetch, "Old episodes survived pause");
    }

    private static void Pressure()
    {
        RecurringStallRecovery();
        RepeatedMisses();
        Configure();
        int last = -10, count = 0;
        for (int f = 1; f <= 120; f++)
        {
            Frame(f, f % 2 == 0 ? .050f : .033f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) continue;
            if (f > 30) Check(f - last >= 3, "Repeated jitter kept admitting every other frame");
            last = f;
            count++;
        }
        Check(count >= 25 && count < 45, "Jitter spacing lost progress or failed to spread builds");
        Configure();
        Frame(5, .35f);
        AarisMobileStreamingFrameGate.BeginBudgetFrame(); // no requester on the hitch
        for (int f = 6; f <= 9; f++)
        {
            Frame(f);
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() == (f == 9),
                "Missed or extended a hitch hidden behind a different admission fence");
        }
        Configure();
        int admitted = 0;
        for (int frame = 1; frame <= 300; frame++)
        {
            Frame(frame, 0.080f);
            for (int caller = 0; caller < 8; caller++)
                if (AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) admitted++;
        }
        Check(admitted == 100, "Pressure starved work or consumed recovery twice in one frame");
        Check(AarisMobileStreamingFrameGate.PressureDeferredFrames == 200, "Pressure frame evidence wrong");
        Frame(301, 0.08f);
        Check(Load() == null && Resources.requests == 0, "Pressure import bypass");
        Frame(302);
        Check(Load() != null, "Healthy frame failed to recover immediately");
        // A sustained 40 ms frame is under the old 50 ms threshold, but has
        // already missed 30 FPS. Share one decision across every requester.
        Configure();
        int moderateAdmitted = 0;
        for (int frame = 1; frame <= 120; frame++)
        {
            Frame(frame, 0.040f);
            for (int caller = 0; caller < 6; caller++)
                if (AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) moderateAdmitted++;
        }
        Check(moderateAdmitted == 60, "Moderate pressure must admit every other attempt-frame");
        Check(AarisMobileStreamingFrameGate.PressureDeferredFrames == 60,
            "Moderate pressure counted duplicate callers or lost a deferral");
        Frame(121);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Healthy frame must recover from moderate pressure without extra delay");
        Configure();
        Frame(1, 0.050f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "50 ms moderate pressure allowed an optional native import");
        Frame(2, 0.051f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Slow frame unprotected");
        Frame(3);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Recovery retained stale decision");

        // A 500 ms resume/native hitch must not be followed immediately by
        // fresh cosmetic model construction, even when frame pacing recovers.
        // This is a bounded three-frame cooldown; authored visual assets
        // remain eligible on the next attempt.
        Configure();
        Frame(1, 0.500f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Long hitch admitted optional integration");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Second caller bypassed long-hitch admission");
        for (int frame = 2; frame <= 4; frame++)
        {
            Frame(frame, 0.016f);
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Post-hitch recovery admitted early");
        }
        Check(AarisMobileStreamingFrameGate.PressureDeferredFrames == 4,
            "Long hitch cooldown counted a frame more than once");
        Frame(5, 0.016f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Long hitch cooldown delayed optional detail indefinitely");

        // Every rendered frame may be a long hitch on a thermal or memory-
        // pressured Android handset. The 3-frame cooldown previously moved
        // forward forever, making original-detail optional models disappear.
        Configure();
        int longHitchAdmitted = 0;
        for (int frame = 1; frame <= 70; frame++)
        {
            Frame(frame, 0.500f);
            bool accepted = AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild();
            if (accepted) longHitchAdmitted++;
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "More than one long-hitch optional integration per frame");
        }
        Check(longHitchAdmitted == 10,
            "Continuous long hitches permanently starved optional detail");
        Check(AarisMobileStreamingFrameGate.PressureDeferredFrames == 60,
            "Long-hitch deferrals were not capped or counted once per frame");
        Frame(71, 0.016f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Recovered healthy frame retained long-hitch starvation");

        // Several consecutive native hitches still receive a recovery window
        // after the most recent one, unless the bounded fairness cap expires.
        Configure();
        Frame(1, 0.500f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "First long hitch allowed");
        Frame(2, 0.500f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Second long hitch allowed");
        for (int frame = 3; frame <= 5; frame++)
        {
            Frame(frame, 0.016f);
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Final long hitch recovery window ended early");
        }
        Frame(6, 0.016f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Recovery after consecutive hitches did not resume");

        // A 249 ms severe frame uses the original bounded policy; it must
        // not accidentally inherit the larger resume cooldown.
        Configure();
        Frame(1, 0.249f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Severe near-threshold frame admitted");
        Frame(2, 0.016f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Near-threshold frame incorrectly entered long-hitch cooldown");
    }

    private static void RefreshAwarePressure()
    {
        // 60 Hz / 60 FPS: 20 ms is a missed frame budget. Defer optional
        // integrations every other attempt, without starving them.
        Configure(targetFps: 60, refreshHz: 60d);
        for (int f = 1; f <= 12; f++)
        {
            Frame(f, 0.020f);
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() == (f % 2 == 0),
                "60 FPS did not fence optional work on 20 ms frames");
        }
        Check(Screen.reads == 1, "Display refresh queried on hot path");
        // At 30 FPS the same 20 ms is healthy and must not delay assets.
        Configure(targetFps: 30, refreshHz: 60d);
        for (int f = 1; f <= 12; f++)
        {
            Frame(f, 0.020f);
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "30 FPS healthy frame incorrectly deferred");
        }
        // Android 90 Hz displays pace a 60 FPS request at 45 FPS. A normal
        // 23 ms presentation must not masquerade as a missed 60 FPS frame.
        Configure(targetFps: 60, refreshHz: 90d);
        Frame(1, 0.023f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "90 Hz display effective 45 FPS cadence ignored");
        Frame(2, 0.026f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "45 FPS pressure failed to defer import");
        Frame(3, 0.026f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "45 FPS sustained pressure starved import");
        // Two severe deferrals, then an admitted recovery frame.
        Configure(targetFps: 60, refreshHz: 60d);
        for (int f = 1; f <= 3; f++)
        {
            Frame(f, 0.030f);
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() == (f == 3),
                "Severe 60 FPS budget recovery was not bounded");
        }
        // A user quality setting can change FPS without waiting 120 frames.
        Configure(targetFps: 60, refreshHz: 60d);
        Frame(1, 0.020f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Prechange 60 FPS pressure not detected");
        Application.targetFrameRate = 30;
        Frame(2, 0.020f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "FPS target change retained stale frame budget");
        // OS refresh-rate changes are resampled at a bounded cadence.
        Configure(targetFps: 60, refreshHz: 90d);
        Frame(1, 0.020f);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Expected healthy 45 FPS admission");
        Screen.resolution = new Resolution {
            refreshRateRatio = new RefreshRate { value = 60d }
        };
        Frame(121, 0.020f);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Refresh-rate change was not resampled");
        Check(Screen.reads == 2, "Display refresh polling cost is unbounded");
    }

    private static void CleanupPolling()
    {
        var blocked = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),
            typeof(AarisMobileStreamingFrameGate).GetMethod("IsAssetCleanupPending",
                BindingFlags.NonPublic | BindingFlags.Static));
        foreach (string gpu in new[] { "Adreno 610", "Adreno 730" })
        {
            Configure(8192, gpu);
            Time.frameReads = 0;
            for (int i = 0; i < 32; ++i) Check(!blocked(), "Idle cleanup fence");
            int idle = Time.frameReads;
            var cleanup = new AsyncOperation();
            AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(cleanup);
            int before = AarisMobileStreamingFrameGate.CleanupDeferredAttempts;
            for (int f = 1; f <= 30; ++f)
            {
                Frame(f);
                for (int i = 0; i < 16; ++i)
                {
                    Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Build during cleanup");
                    Check(Load() == null, "Import during cleanup");
                    Check(!AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(), "Report during cleanup");
                }
            }
            Console.WriteLine("CLEANUP gpu=" + gpu + " idleFrameReads=" + idle + " polls=" + cleanup.reads);
            Check(cleanup.reads == 30, "Expected one pending read per frame including registration");
            Check(idle == 0, "Idle fence reads the frame counter");
            Check(AarisMobileStreamingFrameGate.CleanupDeferredAttempts - before == 960,
                "Caching must preserve each deferred attempt");
            cleanup.isDone = true;
            Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress && cleanup.reads == 31,
                "Critical recovery used a stale optional observation");
            Check(blocked() && cleanup.reads == 31, "Late completion reused a busy frame");
            Frame(31);
            Check(blocked() && cleanup.reads == 32, "Missing completion observation");
            Frame(32);
            Check(blocked() == (gpu == "Adreno 610"), "Wrong device settle policy");
            Frame(33);
            Check(!blocked(), "Completion held indefinitely");
            Time.frameReads = 0;
            Check(!blocked() && Time.frameReads == 0, "Completion left a permanent polling cost");

            Frame(40);
            AarisMobileStreamingFrameGate.ReserveLowMemoryNotificationFrame();
            Check(blocked(), "Notification frame not protected");
            Frame(41);
            Check(blocked(), "Notification tail not protected");
            Frame(42);
            Check(!blocked(), "Notification tail did not expire");
            Time.frameReads = 0;
            Check(!blocked() && Time.frameReads == 0, "Expired notification still polls");

            var first = new AsyncOperation();
            var replacement = new AsyncOperation();
            AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(first);
            first.isDone = true;
            Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress, "First cleanup did not finish");
            AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(replacement);
            Check(blocked() && replacement.reads == 1, "Repeated replacement poll");
            Frame(43);
            Check(blocked() && replacement.reads == 2 && first.reads == 2, "Wrong cleanup handle");
            replacement.isDone = true;
            AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(new AsyncOperation { isDone = true });
            Check(blocked() && !AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
                "Synchronous replacement lost completion fence");
            Frame(44);
            Check(blocked() == (gpu == "Adreno 610"), "Synchronous completion settle changed");
            Frame(45);
            Check(!blocked(), "Replacement held forever");
        }
    }

    private static void CleanupRigAndReset()
    {
        foreach (string gpu in new[] { "Adreno 610", "Adreno 730" })
        {
            Configure(8192, gpu);
            var cleanup = new AsyncOperation();
            Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
                "Idle Android cleanup reported an active native operation");
            AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(cleanup);
            Check(AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
                "Active Android cleanup handle was not observable");
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && Load() == null,
                "Cleanup allowed optional work");
            cleanup.isDone = true;
            Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
                "Completed Android cleanup was still reported active");
            Frame(2);
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && Load() == null,
                "Cleanup completion frame reused for optional integration");
            Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
                "Completion-frame fence was mistaken for an active native operation");
            Frame(3);
            if (gpu == "Adreno 610")
            {
                Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                    Load() == null, "Constrained GPU overlapped post-cleanup native settle");
                Frame(4);
            }
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Cleanup held forever");
        }
        // An already-complete cleanup is not a no-op: its current frame
        // may still be saturated with native asset integration. Exercise the
        // production gate on both a fast and a constrained Android GPU.
        foreach (string gpu in new[] { "Adreno 610", "Adreno 730" })
        {
            Configure(8192, gpu);
            Frame(12);
            var immediate = new AsyncOperation { isDone = true };
            AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(immediate);
            Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
                "Already-complete Android cleanup was reported active");
            Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && Load() == null,
                "Already-complete cleanup frame admitted optional native work");
            Check(Resources.requests == 0, "Cleanup frame dispatched a native import");
            Frame(13);
            if (gpu == "Adreno 610")
            {
                Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                    Load() == null,
                    "Already-complete cleanup lost constrained next-frame protection");
                Frame(14);
            }
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "Already-complete cleanup held work beyond the settle frame");
        }
        Configure(6144);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig(), "6 GB rig unprotected");
        Frame(2);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && Load() == null,
            "Optional work overlapped reserved rig frame");
        Frame(3);
        Check(Load() != null, "Reservation did not expire");
        Configure(6144);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft(),
            "Constrained aircraft frame not protected");
        // Reservation affects only the following frame: loading/updating the
        // aircraft remains essential and is not queued behind optional models.
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Aircraft reservation blocked its own preparation frame");
        Frame(2);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && Load() == null,
            "Optional model overlapped high-detail aircraft Instantiate");
        Check(Resources.requests == 0, "Aircraft frame dispatched a native optional import");
        Frame(3);
        Check(Load() != null, "Aircraft reservation starved future models");
        // When a second essential system reserves the next frame during a
        // first reservation, both fences must survive independently.
        Configure(6144);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig(),
            "Character rig reservation missing");
        Frame(2);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft(),
            "Overlapping aircraft reservation missing");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Aircraft overwrote current character-rig reservation");
        Frame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Character-rig reservation overwrote aircraft reservation");
        Frame(4);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Consecutive essential frames kept optional admission blocked");
        // Two consecutive requests of the SAME essential kind are not
        // independent unless the already-due current frame is retained.
        // Old single-slot logic overwrote frame 41 with frame 42 here.
        Configure(6144, "Adreno 610");
        Frame(40);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig(),
            "First rig reservation missing");
        Frame(41);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig(),
            "Consecutive rig reservation missing");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              !AarisMobileStreamingFrameGate.TryClaimNonessentialDiagnosticFrame(),
            "Second rig reservation erased current-frame rig protection");
        Frame(42);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && Load() == null,
            "Consecutive rig frame admitted optional native import");
        Frame(43);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Rig overlap protection never expired");

        // Aircraft can also be restarted/respawned across adjacent frames;
        // duplicate same-frame calls must not lose the previous slot.
        Configure(6144, "Adreno 610");
        Frame(60);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft(),
            "First aircraft reservation missing");
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft(),
            "Duplicate aircraft reservation failed");
        Frame(61);
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft(),
            "Second aircraft reservation missing");
        Check(AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft(),
            "Duplicate follow-up aircraft reservation failed");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Aircraft current-frame fence erased by its next-frame reservation");
        Frame(62);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() && Load() == null,
            "Overlapping aircraft frame admitted optional native work");
        Frame(63);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Aircraft overlap fence blocked later visual streaming");

        Configure(8192, "Adreno 730");
        Check(!AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig(), "Fast rig delayed");
        Check(!AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft(),
            "Fast aircraft unnecessarily reserved a frame");
        Check(AarisMobileStreamingFrameGate.ImportDeferredAttempts == 0 &&
              AarisMobileStreamingFrameGate.ImportSettleDeferredAttempts == 0 &&
              AarisMobileStreamingFrameGate.PressureDeferredFrames == 0 &&
              AarisMobileStreamingFrameGate.RigReservedDeferredAttempts == 0,
            "Subsystem reset leaked state");
        Check(Load() != null, "Reset retained old in-flight request");
    }
    private static void ReceiverRetirementAdmission()
    {
        Configure();
        RivalReceiverRetirementFixture.Reset();
        var first = new RivalReceiverRetirementFixture();
        var second = new RivalReceiverRetirementFixture();
        var capsule = first.Capsule;
        var query = first.Query;
        float due = first.DueAt;
        float distant = RivalReceiverRetirementFixture.DistantSquared;
        Frame(100);
        Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, true),
            "Existing rig did not claim the test frame");
        first.Retire(due, distant);
        Check(first.Capsule == capsule && first.Query == query && !capsule.destroyed && query.disposals == 0,
            "Distant receiver teardown overlapped an earlier native rig admission");
        Check(first.PendingSince == 1f && RivalReceiverRetirementFixture.LastRetiredFrame == -1,
            "Denied receiver retirement consumed its dwell or per-frame retry state");
        Frame(101);
        first.Retire(due + .1f, distant);
        Check(first.Capsule == null && first.Query == null && capsule.destroyed && query.disposals == 1 &&
              first.destroyedCount == 1 && first.PendingSince == -1f,
            "Admitted receiver failed to dispose both native bodies exactly once");
        Check(RivalReceiverRetirementFixture.LastRetiredFrame == 101,
            "Successful receiver teardown did not retain the original one-per-frame cap");
        second.Retire(due + .1f, distant);
        Check(second.Capsule != null && second.Query != null && second.destroyedCount == 0 && second.PendingSince == 1f,
            "A second rival retired in the same frame or lost its retry");
        Check(!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.VisualIn, true),
            "Later native model ignored an admitted receiver teardown");
        Frame(102);
        AarisMobileStreamingFrameGate.BeginBudgetFrame();
        Check((AarisMobileStreamingFrameGate.PreviousFrameWorkMask & (1 << (int)AarisMobileStreamingFrameGate.Work.RivalReceiver)) != 0,
            "Receiver teardown work was not attributed to its measured budget");
        second.Retire(due + .2f, distant);
        Check(second.Capsule != null && second.PendingSince == 1f && second.destroyedCount == 0,
            "Receiver teardown ignored the preceding native destruction settle frame");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Receiver destruction lost its next-frame settle fence");
        Frame(103);
        second.Retire(due + .3f, distant);
        Check(second.Capsule == null && second.destroyedCount == 1,
            "Preserved receiver retry did not progress after the shared fence cleared");
        second.Retire(due + .3f, distant);
        Check(second.destroyedCount == 1, "Retired receiver disposed twice");

        // Required/near/native bodies and an unexpired dwell must consume no
        // optional slot. The first four guards also clear a stale dwell.
        for (int guard = 0; guard < 5; guard++)
        {
            Configure();
            RivalReceiverRetirementFixture.Reset();
            var rival = new RivalReceiverRetirementFixture();
            if (guard == 1) rival.Virtual = false;
            if (guard == 2) rival.Capsule.enabled = true;
            rival.Retire(guard == 4 ? rival.DueAt - .1f : rival.DueAt,
                guard == 3 ? RivalReceiverRetirementFixture.NearSquared : distant, guard == 0);
            Check(rival.Capsule != null && rival.Query != null && rival.destroyedCount == 0,
                "Ineligible receiver retired, guard " + guard);
            Check(rival.PendingSince == (guard == 4 ? 1f : -1f),
                "Receiver eligibility/dwell behavior changed, guard " + guard);
            Check(AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.General, true),
                "Ineligible receiver consumed optional admission, guard " + guard);
        }

        // A denied distant actor can approach before admission. Its current
        // gameplay eligibility wins over the old retirement intent.
        Configure();
        RivalReceiverRetirementFixture.Reset();
        var returning = new RivalReceiverRetirementFixture();
        Frame(200);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Return fixture frame claim failed");
        returning.Retire(returning.DueAt, distant);
        Frame(201);
        returning.Retire(10f, RivalReceiverRetirementFixture.NearSquared, true);
        Check(returning.Capsule != null && returning.Query != null && returning.PendingSince == -1f &&
              returning.destroyedCount == 0, "Returning rival lost its gameplay collision receiver");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Cancelled receiver retirement kept the shared native frame reserved");
    }

    private static void ThermalAdmissionSpacing()
    {
        Configure(6144, "Adreno 610");
        AarisAndroidThermalGovernor.ModerateThermalPressure = true;
        Frame(10);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Moderate thermal load blocked first optional model");
        Frame(11);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Moderate thermal load should space optional models by two frames");
        Frame(12);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Moderate thermal spacing starved second model");
        Frame(13);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Moderate spacing allowed consecutive native builds");
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = true;
        Frame(14);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Severe thermal interval allowed optional model too early");
        Frame(15);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Severe thermal interval allowed early native integration");
        Frame(16);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Four-frame thermal spacing permanently starved native models");
        Frame(17);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Severe thermal interval admitted two adjacent native builds");
        Frame(20);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Sustained severe thermal pressure starved authored models");
        Check(AarisMobileStreamingFrameGate.ThermalSpacingDeferredAttempts >= 5,
            "Thermal scheduling deferrals were not diagnosed");
        AarisAndroidThermalGovernor.ModerateThermalPressure = false;
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = false;
        Frame(21);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Cooling failed to restore normal frame-by-frame admission");
        Configure(6144, "Adreno 610");
        Check(AarisMobileStreamingFrameGate.ThermalSpacingDeferredAttempts == 0,
            "Thermal-admission telemetry leaked across gameplay sessions");
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Thermal-admission reset blocked first frame");

        // A scene truly inside the player's load margin bypasses only
        // thermal *spacing*: same-frame ownership and live native imports
        // must still be fenced. This protects geometry on hot traversals.
        Configure(6144, "Adreno 610");
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = true;
        Frame(30);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Severe first model admission blocked");
        Frame(31);
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Predicted-only thermal work incorrectly bypassed spacing");
        Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
            "Player-near original detail waited for speculative thermal cooldown");
        Check(!AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
            "Urgent scene reused a same-frame native integration slot");
        Frame(32);
        Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
            "Two adjacent urgent scene frames incorrectly lost normal admission");
        Check(!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "Optional task bypassed the urgent scene's native frame claim");
        Configure(6144, "Adreno 610");
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = true;
        ResourceRequest pendingSceneImport = Load("optional-prefetch");
        Check(pendingSceneImport != null, "Optional import should launch initially");
        Frame(2);
        Check(!AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
            "Urgent scene bypassed active native import fence");
        pendingSceneImport.isDone = true;
        Frame(3);
        Check(!AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
            "Urgent scene overlapped native import completion");
        Frame(4);
        Check(AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
            "Completed native import kept player-near authored detail blocked");

        // A fast Android GPU never enters the constrained native budget;
        // hot OS telemetry must not invent a new GPU-quality tier.
        Configure(8192, "Adreno 730");
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = true;
        Frame(30);
        Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
              AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "High-end Android incorrectly inherited constrained frame spacing");
    }
#endif

    private sealed class SupplySearch
    {
        /* AIRDROP_CONSTANTS */
        private struct Vector3 { }
        private enum AirdropPhase { Waiting, Flyover, Descending, Landed, Exhausted }
        private AirdropPhase Phase = AirdropPhase.Waiting;
        private bool prepared = true, playing = true;
        private int checks, ticks;
        private bool CanEngage { get { checks++; return playing; } }
        private int DropRevision, rejectedSites;
        private float nextDropElapsed = 105f, nextScheduleAt, nextLootPollAt;
        private float MatchElapsed => Time.time;
        private SupplySearch director => this;
        internal int probes, validAt;
        private void TickAirdrop(float now)
        {
            ticks++;
            if (Phase == AirdropPhase.Landed) nextLootPollAt = now + .5f;
        }

        internal static void CheckCadence()
        {
            // Exercise the extracted Update, with animation and loot effects stubbed.
            var drop = new SupplySearch { validAt = 1, nextScheduleAt = 105f };
            for (int i = 0; i < 6300; i++)
            {
                Time.unscaledTime = i / 60f;
                drop.Update();
            }
            Check(drop.checks == 0 && drop.ticks == 0, "Waiting drop polled the director before its deadline");
            Time.unscaledTime = 105f;
            drop.playing = false;
            drop.Update();
            Check(drop.probes == 0 && drop.ticks == 0 && drop.nextScheduleAt == 105f,
                "Paused supply consumed its launch deadline");
            drop.playing = true;
            drop.Update();
            Check(drop.Launched && drop.ticks == 1, "First launch missed its first frame");
            Time.unscaledTime += .1f;
            drop.Update();
            drop.Phase = AirdropPhase.Descending;
            Time.unscaledTime += .1f;
            drop.Update();
            Check(drop.ticks == 3, "Flight animation waited for the schedule clock");

            drop.Phase = AirdropPhase.Landed;
            drop.nextDropElapsed = 255f;
            drop.nextScheduleAt = 135.25f;
            drop.nextLootPollAt = 135.5f;
            Time.unscaledTime = 135.25f;
            drop.Update();
            Check(drop.nextScheduleAt == 136f && drop.ticks == 3, "Schedule-only poll ticked landed loot");
            Time.unscaledTime = 135.5f;
            drop.Update();
            Check(drop.ticks == 4 && drop.nextLootPollAt == 136f, "Loot waited for the next schedule poll");
            drop.nextScheduleAt = 255f;
            drop.nextLootPollAt = 255f;
            drop.validAt = 2;
            Time.unscaledTime = 255f;
            drop.Update();
            Check(drop.DropRevision == 2 && drop.Phase == AirdropPhase.Flyover && drop.ticks == 5,
                "Simultaneous deadlines lost or double-ticked the second flight");
            drop.Phase = AirdropPhase.Landed;
            drop.nextLootPollAt = 285.5f;
            int before = drop.checks;
            for (int i = 0; i <= 600; i++)
            {
                Time.unscaledTime = 285f + i / 60f;
                drop.Update();
            }
            Check(drop.checks - before == 20 && drop.ticks == 25, "Final loot exceeded two polls per second");
            drop.Phase = AirdropPhase.Exhausted;
            before = drop.checks;
            Time.unscaledTime = 600f;
            drop.Update();
            Check(drop.checks == before && drop.ticks == 25, "Exhausted supply kept polling");
        }
        private bool TryChooseAirdropSite(int attempts, out Vector3 location)
        {
            location = default;
            for (int i = 0; i < attempts; i++) if (++probes == validAt) return true;
            return false;
        }
        internal void Update() { /* AIRDROP_UPDATE */ }
        private bool TryScheduleDrop(float elapsed)
        {
            /* AIRDROP_SEARCH */
            DropRevision++;
            Phase = AirdropPhase.Flyover;
            return true;
        }
        internal bool Launched => DropRevision == 1 && rejectedSites == 0;
    }

    private static void SupplySearchBudget()
    {
        var drop = new SupplySearch { validAt = 19 };
        Time.unscaledTime = 104f;
        drop.Update();
        Check(drop.probes == 0, "Supply probed before its deadline");
#if UNITY_ANDROID && !UNITY_EDITOR
        const int frames = 16;
#else
        const int frames = 1;
#endif
        for (int i = 0; i < frames; i++)
        {
            Time.unscaledTime = 105f + i / 30f;
            drop.Update();
            Check(drop.probes == (i + 1) * (16 / frames), "Wrong per-frame supply search budget");
        }
        Time.unscaledTime += 5f;
        drop.Update();
        Check(drop.probes == 16 && !drop.Launched, "Blocked sites ignored the six-second cooldown");
        Time.unscaledTime += 1f;
        for (int i = 0; i < 4; i++) { drop.Update(); Time.unscaledTime += 1f / 30f; }
        Check(drop.probes == 19 && drop.Launched, "Valid site was lost or repeated");
    }

    public static void Main()
    {
        SupplySearchBudget();
        SupplySearch.CheckCadence();
        // Call this public-to-runtime API in every full-source preprocessor
        // variant so an Android-only declaration cannot break Editor callers.
        Configure();
        Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
            "Fresh runtime reported an active shared native cleanup");
#if UNITY_ANDROID && !UNITY_EDITOR
        DisplayModeSwitch();
        LootDuringDistrictEntry();
        SpeculativeStallSpacing();
        TimedWorkAttribution();
        ExpensiveNativeWork();
        LateColliderRelease();
        RivalPacingTests.Run();
        StickTiming();
        ButtonDragTiming();
        OwnedSwipeTiming();
        CombinedFirePan();
        SlowAimStreaming();
        TwoThumbTurnTiming();
        WallDragTiming();
        RoomStreamDuringTurn();
        foreach (int ram in new[] { 2048, 4096 })
            foreach (int fps in new[] { 30, 60 }) new EmergencyStarter().Verify(ram, fps);
        RidgeApproach();
        RoomArtOnApproach();
        CompletedFrameMarkers();
        ReceiverWakeDuringRecovery();
        SustainedTurn();
        FireDuringTurn();
        FireUnderPressure();
        GroundStreamProgress();
        IntermittentWaiterProgress();
        MixedCostProgress();
        LateMainThread();
        VehicleFrameRecovery();
        VehicleArrivalDuringJitter();
        VehicleBuildSlices();
        TemporaryPressureExclusions();
        CompletedBodyAdmission();
        VehicleProgress();
        RosterProgress();
        IntermittentPacing();
        SparseHitchPacing();
        AlternatingOverloadPacing();
        OverloadPacing();
        Configure();
        Frame(40);
        AarisMobileStreamingFrameGate.HoldDistrictPrefetch();
        Check(AarisMobileStreamingFrameGate.DistrictPrefetchHeld, "Missing hold on detection frame");
        Frame(41);
        Check(AarisMobileStreamingFrameGate.DistrictPrefetchHeld, "Hold expired before early callbacks");
        Frame(42);
        Check(!AarisMobileStreamingFrameGate.DistrictPrefetchHeld, "Disabled monitor blocked prefetch");
        AarisMobileStreamingFrameGate.HoldDistrictPrefetch();
        AarisMobileStreamingFrameGate.ResetObservedFrameTiming();
        Check(!AarisMobileStreamingFrameGate.DistrictPrefetchHeld, "Pause retained district hold");
        ReceiverRetirementAdmission();
        VehicleRetirementFence();
        EssentialImportPressure();
        MidImportPressure();
        CleanupPolling();
        PlacementAndPolling(); Hardware(); ImportFence(); EssentialAudioFence(); MidLoadPressure(); AdditiveSceneFence(); DiagnosticImportFence(); EssentialWeaponFence(); EssentialLootAndJsonParseFence(); Pressure(); RefreshAwarePressure(); PhysicsCatchupAdmission(); RequiredDistrictProgress(); InteractionBudget(); CleanupRigAndReset(); LootTeardownFence(); ThermalAdmissionSpacing(); QualityContinuation();
        Console.WriteLine("STREAMING_ADMISSION_ANDROID_PASS checks=" + checks);
#else
        for (int f = 1; f <= 100; f++)
        {
            Frame(f, 0.5f);
            Check(!AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress,
                "Non-Android runtime exposed an Android cleanup handle");
            Check(!AarisMobileStreamingFrameGate.IsConstrainedDevice(), "Non-Android policy changed");
            Check(!AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig(), "Non-Android rig delayed");
            Check(AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild() &&
                  AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(), "Non-Android build delayed");
            AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
            AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Shot, 0);
            Check(AarisMobileStreamingFrameGate.CanContinueMeasuredWork(AarisMobileStreamingFrameGate.Work.General),
                "Non-Android continuation inherited Android ownership checks");
            Check(Load() != null && Load() != null, "Non-Android import delayed");
        }
        Check(SystemInfo.memoryReads == 0 && SystemInfo.gpuReads == 0, "Non-Android queried device");
        Console.WriteLine("STREAMING_ADMISSION_NON_ANDROID_PASS checks=" + checks);
#endif
        Console.WriteLine("Controlled API fixture; no Unity/PhysX timing or Android FPS claim.");
    }
}
