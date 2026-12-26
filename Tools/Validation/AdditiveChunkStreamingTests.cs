// A deliberately small engine substitute: this compiles the *production*
// planner and MonoBehaviour with Mono and exercises the async ownership logic.
using System;
using System.Collections.Generic;
using System.Reflection;
using Aaris.MapReview;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Class)] public sealed class DisallowMultipleComponent : Attribute { }
    [AttributeUsage(AttributeTargets.Class)] public sealed class DefaultExecutionOrder : Attribute
    { public DefaultExecutionOrder(int order) { } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class MinAttribute : Attribute
    { public MinAttribute(float value) { } }
    public class MonoBehaviour { public GameObject gameObject = new GameObject(); }
    public sealed class GameObject { public Scene scene = new Scene { path = "Assets/Boot.unity", isLoaded = true }; }
    public sealed class Transform
    {
        public Vector3 position, forward;
        public object component;
        public T GetComponent<T>() where T : class { return component as T; }
    }
    public sealed class Camera
    {
        public Transform transform = new Transform();
        public bool isActiveAndEnabled = true, orthographic;
        public float fieldOfView = 60f, aspect = 16f / 9f;
    }
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }
    public struct Vector3
    {
        public float x, y, z;
        public static float Dot(Vector3 a, Vector3 b) { return a.x*b.x + a.y*b.y + a.z*b.z; }
    }
    public class AsyncOperation
    {
        public bool isDone;
        private int value;
        public int priority
        {
            get { return value; }
            set
            {
                if (SceneManager.failPriority) throw new InvalidOperationException("priority unavailable");
                this.value = value;
            }
        }
    }
    public static class Time { public static float unscaledTime; public static int frameCount; }
    public static class Mathf
    {
        public static float Max(float a, float b) { return Math.Max(a, b); }
        public static float Min(float a, float b) { return Math.Min(a, b); }
        public const float Deg2Rad = (float)(Math.PI / 180);
        public static float Sqrt(float value) { return (float)Math.Sqrt(value); }
        public static float Tan(float value) { return (float)Math.Tan(value); }
    }
    public static class Debug
    {
        public static readonly List<string> warnings = new List<string>();
        public static void LogWarning(string value) { warnings.Add(value); }
    }
}
namespace UnityEngine.SceneManagement
{
    public enum LoadSceneMode { Additive }
    public struct Scene
    {
        public int handle;
        public string path;
        public bool isLoaded;
        public bool IsValid() { return !string.IsNullOrEmpty(path); }
    }
    public static class SceneUtility
    {
        private static readonly List<string> paths = new List<string> { "Assets/Boot.unity" };
        public static int GetBuildIndexByScenePath(string path)
        {
            if (path == "Assets/CellBootAlias.unity") return 0;
            if (!path.StartsWith("Assets/Cell")) return -1;
            int index = paths.IndexOf(path);
            if (index >= 0) return index;
            paths.Add(path);
            return paths.Count - 1;
        }
        public static string GetScenePathByBuildIndex(int index) => paths[index];
    }
    public static class SceneManager
    {
        public static readonly Dictionary<string, bool> loaded = new Dictionary<string, bool>();
        public static AsyncOperation pending;
        public static string pendingPath;
        public static bool pendingLoad;
        public static bool refuseNext;
        public static bool failPriority, throwNext;
        public static string activating;
        public static int handle, pendingHandle;
        public static int loadCount, unloadCount, pathLookups;
        public static Scene GetSceneByPath(string path)
        {
            pathLookups++;
            bool present = loaded.TryGetValue(path, out bool active) && active;
            return new Scene { path = present || activating == path ? path : null,
                isLoaded = present, handle = handle };
        }
        public static AsyncOperation LoadSceneAsync(string path, LoadSceneMode mode)
        {
            if (pending != null) throw new InvalidOperationException("concurrent operation");
            loadCount++;
            if (throwNext) { throwNext = false; throw new InvalidOperationException("load refused"); }
            if (refuseNext) { refuseNext = false; return null; }
            pendingPath = path;
            pendingLoad = true;
            return pending = new AsyncOperation();
        }
        public static AsyncOperation UnloadSceneAsync(string path)
        {
            if (pending != null) throw new InvalidOperationException("concurrent operation");
            unloadCount++;
            pendingHandle = 0;
            if (throwNext) { throwNext = false; throw new InvalidOperationException("unload refused"); }
            if (refuseNext) { refuseNext = false; return null; }
            pendingPath = path;
            pendingLoad = false;
            return pending = new AsyncOperation();
        }
        public static AsyncOperation UnloadSceneAsync(Scene scene)
        {
            if (pending != null) throw new InvalidOperationException("concurrent operation");
            unloadCount++;
            pendingHandle = scene.handle;
            if (throwNext) { throwNext = false; throw new InvalidOperationException("unload refused"); }
            if (refuseNext) { refuseNext = false; return null; }
            pendingPath = scene.path;
            pendingLoad = false;
            return pending = new AsyncOperation();
        }
        public static void Finish(bool success = true)
        {
            if (pending == null) throw new InvalidOperationException("nothing loading");
            if (success) loaded[pendingPath] = pendingLoad;
            pending.isDone = true;
            pending = null;
        }
        public static void Reset()
        {
            loaded.Clear(); pending = null; loadCount = unloadCount = pendingHandle = pathLookups = 0;
            refuseNext = false;
            activating = null; handle = 1; failPriority = throwNext = false;
        }
    }
}
namespace Aaris.MapReview
{
#if UNITY_6000_0_OR_NEWER
    internal sealed class AarisChunkVisualStage
    {
        internal static AarisChunkVisualStage current;
        internal static bool TryGet(int handle, out AarisChunkVisualStage stage)
        { stage = current; return current != null; }
        internal bool Ready = true, IsRetiring, ActivationInterrupted, isActiveAndEnabled = true;
        internal int steps, cancellations, remainingRoots = 2;
        internal bool holdRetirement;
        internal void SetFocus(Vector3 position, bool required)
        {
            if (IsRetiring) cancellations++;
            IsRetiring = false;
        }
        internal void BeginRetirement() { IsRetiring = true; }
        internal bool PrepareForUnload()
        {
            BeginRetirement();
            if (holdRetirement) return false;
            steps++;
            if (remainingRoots == 0) return true;
            remainingRoots--;
            return false;
        }
    }
    internal static class AarisAndroidMemoryPressure { internal static bool RecentPressure; }
    internal sealed class AarisOfflineDrop
    {
        public bool WaitingForAircraftVisual => false;
        public bool ShouldDeferGroundLoot => false;
        public bool ShouldDeferDistrictDetail => false;
        public bool IsRidingAircraft => false;
    }
#endif
    public sealed class AarisThirdPersonPlayer
    {
        public Camera AimCamera;
        public bool IsInAir { get; set; }
    }

    // The real Android governor uses JNI. The chunk streaming host-engine
    // fixture intentionally models only its cached policy (no Java runtime).
    internal static class AarisAndroidThermalGovernor
    {
        internal static bool SuspendSpeculativePrefetch;
        internal static bool ModerateThermalPressure;
    }

    internal static class AarisMobileStreamingFrameGate
    {
        internal enum Work { SceneLoad, SceneUnload, Index }
        internal static bool PaceOptionalWork => true;
        internal static long Timestamp() { return 1; }
        internal static int measuredWork;
        internal static int warningsAtMeasurement;
        internal static void RecordMeasuredWork(Work work, long start)
        {
            warningsAtMeasurement = Debug.warnings.Count;
            measuredWork++;
        }
        internal static bool TryClaimMeasuredWork(Work work, bool due = false) { return allowOptionalBuild; }
        internal static int requiredClaims;
        internal static int physicsClaims, teardownClaims, trackedSceneLoads;
        internal static int retiredSceneNotifications;
        internal static bool LimitViewPrefetch, DistrictPrefetchHeld, ViewChanging;
        internal static bool allowOptionalBuild = true;
        internal static bool DistrictTurnOpening;
        internal static bool allowRequiredLoad = true, allowRetirement = true;
        internal static void TrackAdditiveSceneOperation(AsyncOperation operation)
        { if (operation != null) trackedSceneLoads++; }
        internal static bool IsConstrainedDevice() { return true; }
        internal static bool TryClaimOptionalModelBuild() { return allowOptionalBuild; }
        internal static bool TryClaimUrgentSceneLoad() { requiredClaims++; return allowRequiredLoad; }
        internal static bool TryClaimSceneRetirement() { return allowRetirement; }
        internal static void ReservePhysicsStreamingFrame() { physicsClaims++; }
        internal static void ReserveNativeTeardownFrame() { teardownClaims++; }
        internal static void NotifyAdditiveSceneRetired()
        { retiredSceneNotifications++; }
    }
}

internal static class AdditiveChunkStreamingTests
{
    private const string Path = "Assets/CellNorth.unity";
    private static int checks;
    private static void Check(bool value, string message)
    {
        checks++;
        if (!value) throw new Exception(message);
    }
    private static void Set(object instance, string field, object value)
    {
        typeof(AarisAdditiveChunkStreamer).GetField(field,
            BindingFlags.NonPublic | BindingFlags.Instance).SetValue(instance, value);
    }
    private static void Invoke(AarisAdditiveChunkStreamer instance, string method)
    {
        typeof(AarisAdditiveChunkStreamer).GetMethod(method,
            BindingFlags.NonPublic | BindingFlags.Instance).Invoke(instance, null);
    }
    private static object Invoke(AarisAdditiveChunkStreamer instance, string method,
        params object[] values)
    {
        return typeof(AarisAdditiveChunkStreamer).GetMethod(method,
            BindingFlags.NonPublic | BindingFlags.Instance).Invoke(instance, values);
    }
    private static T State<T>(AarisAdditiveChunkStreamer instance, int index, string field)
    {
        Array states = (Array)typeof(AarisAdditiveChunkStreamer).GetField("states",
            BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance);
        object state = states.GetValue(index);
        return (T)state.GetType().GetField(field,
            BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).GetValue(state);
    }
    private static int ResidentCount(AarisAdditiveChunkStreamer instance)
    {
        return (int)typeof(AarisAdditiveChunkStreamer).GetField(
            "trackedResidentCount", BindingFlags.NonPublic | BindingFlags.Instance)
            .GetValue(instance);
    }
    private static AarisAdditiveChunkStreamer Make(Transform player)
    {
        var manager = new AarisAdditiveChunkStreamer();
        Set(manager, "player", player);
        Set(manager, "chunks", new[] { new AarisAdditiveChunkStreamer.Chunk
        {
            scenePath = Path, center = new Vector2(0, 0),
            halfExtents = new Vector2(100, 100)
        }});
        Invoke(manager, "Awake");
        Invoke(manager, "OnEnable");
        return manager;
    }
    private static AarisAdditiveChunkStreamer MakeMultiple(
        Transform player, params AarisAdditiveChunkStreamer.Chunk[] entries)
    {
        var manager = new AarisAdditiveChunkStreamer();
        Set(manager, "player", player);
        Set(manager, "chunks", entries);
        Invoke(manager, "Awake");
        Invoke(manager, "OnEnable");
        return manager;
    }

    private static void ResetScene()
    {
        SceneManager.Reset();
#if UNITY_6000_0_OR_NEWER
        AarisChunkVisualStage.current = null;
        AarisAndroidMemoryPressure.RecentPressure = false;
#endif
        AarisMobileStreamingFrameGate.requiredClaims = 0;
        AarisMobileStreamingFrameGate.DistrictTurnOpening = false;
        Time.frameCount = 0;
        AarisMobileStreamingFrameGate.physicsClaims = 0;
        AarisMobileStreamingFrameGate.teardownClaims = 0;
        AarisMobileStreamingFrameGate.trackedSceneLoads = 0;
        AarisMobileStreamingFrameGate.retiredSceneNotifications = 0;
        AarisMobileStreamingFrameGate.measuredWork = 0;
        AarisMobileStreamingFrameGate.LimitViewPrefetch = false;
        AarisMobileStreamingFrameGate.ViewChanging = false;
        AarisMobileStreamingFrameGate.DistrictPrefetchHeld = false;
        AarisMobileStreamingFrameGate.allowOptionalBuild = true;
        AarisMobileStreamingFrameGate.allowRequiredLoad = true;
        AarisMobileStreamingFrameGate.allowRetirement = true;
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = false;
        AarisAndroidThermalGovernor.ModerateThermalPressure = false;
#if UNITY_ANDROID && !UNITY_EDITOR
        // Mimic a fresh Android play session between unrelated test cases.
        // Runtime statics persist only within one session.
        typeof(AarisAdditiveChunkStreamer).GetField("sharedSceneOperation",
            BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
        typeof(AarisAdditiveChunkStreamer).GetField("sharedSceneCompletionFrame",
            BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, -1);
#endif
    }

    private static void Frame(AarisAdditiveChunkStreamer manager,
        Transform player, float time, float x)
    {
        Time.frameCount++;
        Time.unscaledTime = time;
        player.position = new Vector3 { x = x, z = 0 };
        Invoke(manager, "Update");
    }

    private static void CheckUnavailableScene()
    {
        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        int warnings = Debug.warnings.Count;
        SceneManager.refuseNext = true;
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 1 && SceneManager.pending == null &&
            ResidentCount(manager) == 0, "null load waits and does not reserve a resident");
        SceneManager.refuseNext = true;
        Frame(manager, target, 1.6f, 0f);
        Frame(manager, target, 2.2f, 0f);
        Check(SceneManager.loadCount == 2 && Debug.warnings.Count == warnings + 1,
            "repeated load refusals back off without spamming the log");
        Frame(manager, target, 2.7f, 0f);
        Check(SceneManager.pending != null && SceneManager.pendingLoad,
            "valid scene recovers after the refusal clears");
        SceneManager.Finish();
        Frame(manager, target, 2.8f, 0f);
        SceneManager.refuseNext = true;
        Frame(manager, target, 3.5f, 500f);
        Frame(manager, target, 3.8f, 500f);
        Check(SceneManager.unloadCount == 1 && ResidentCount(manager) == 1 &&
            SceneManager.loaded[Path], "a refused unload must not lose ownership");
        Frame(manager, target, 4.1f, 0f);
        Check(SceneManager.unloadCount == 1, "returning to the district cancels stale retirement");
        Frame(manager, target, 4.6f, 500f);
        Check(SceneManager.unloadCount == 2 && SceneManager.pending != null,
            "owned scene can retire on a later departure");
        SceneManager.Finish();
        Frame(manager, target, 4.7f, 500f);
        Check(ResidentCount(manager) == 0, "no resident leak after unload retry");

        ResetScene();
        const string other = "Assets/CellOther.unity";
        manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk { scenePath = Path, halfExtents = new Vector2(10f, 10f) },
            new AarisAdditiveChunkStreamer.Chunk { scenePath = other, halfExtents = new Vector2(10f, 10f) });
        SceneManager.refuseNext = true;
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.pending != null && SceneManager.pendingPath == other,
            "one unavailable scene does not starve the adjacent district");
        ResetScene();
    }

    private static void CheckOperationOutcomes()
    {
        var target = new Transform();
        ResetScene();
        var manager = Make(target);
        int warnings = Debug.warnings.Count;
        Frame(manager, target, 1f, 0f);
        SceneManager.Finish(false);
        Frame(manager, target, 1.1f, 0f);
        Frame(manager, target, 1.4f, 0f);
        Check(SceneManager.loadCount == 1 && ResidentCount(manager) == 0,
            "a completed request with no scene must back off");
        Frame(manager, target, 1.7f, 0f);
        SceneManager.Finish(false);
        Frame(manager, target, 1.8f, 0f);
        Frame(manager, target, 2.5f, 0f);
        Check(SceneManager.loadCount == 2 && Debug.warnings.Count == warnings + 1,
            "accepting a request must not erase earlier failures");
        Frame(manager, target, 2.9f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 3f, 0f);
        Frame(manager, target, 3.4f, 500f);
        SceneManager.Finish(false);
        Frame(manager, target, 3.5f, 500f);
        Frame(manager, target, 3.8f, 500f);
        Check(SceneManager.unloadCount == 1 && ResidentCount(manager) == 1 &&
            AarisMobileStreamingFrameGate.retiredSceneNotifications == 0,
            "a failed unload keeps its owner and cannot trigger native asset cleanup");
        Frame(manager, target, 4.1f, 500f);
        Check(SceneManager.unloadCount == 2, "a successful load reset the retry delay");
        SceneManager.Finish();
        Frame(manager, target, 4.2f, 500f);
        Check(ResidentCount(manager) == 0, "a successful retry released the resident");

        ResetScene();
        manager = Make(target);
        SceneManager.activating = Path;
        Frame(manager, target, 1f, 0f);
        SceneManager.loaded[Path] = true;
        Frame(manager, target, 1.4f, 0f);
        Frame(manager, target, 2f, 500f);
        Check(SceneManager.loadCount == 0 && SceneManager.unloadCount == 0 &&
            AarisMobileStreamingFrameGate.requiredClaims == 0 && ResidentCount(manager) == 1,
            "an external activation must not spend a slot or start a duplicate load");

        ResetScene();
        manager = Make(target);
        Frame(manager, target, 1f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        Frame(manager, target, 1.5f, 500f);
        SceneManager.Finish();
        SceneManager.loaded[Path] = true;
        SceneManager.handle++;
        Frame(manager, target, 1.6f, 500f);
        Frame(manager, target, 3f, 500f);
        Check(ResidentCount(manager) == 1 && SceneManager.unloadCount == 1,
            "a different scene at the same path belongs to its own loader");

        ResetScene();
        manager = Make(target);
        SceneManager.throwNext = true;
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 1, "a thrown load backs off");
        SceneManager.failPriority = true;
        Frame(manager, target, 1.6f, 0f);
        Check(SceneManager.pending != null, "a transient exception cannot disable a built scene forever");
        SceneManager.Finish();
        Frame(manager, target, 1.7f, 0f);
        Check(ResidentCount(manager) == 1, "a priority error must not orphan an accepted request");
    }

    private static void CheckDispatchOwnershipAndAccounting()
    {
        var target = new Transform();
        ResetScene();
        var manager = Make(target);
        Frame(manager, target, 1f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        int owned = State<int>(manager, 0, "ownedHandle");
        Check(!(bool)Invoke(manager, "NeedsTransition", 0, true) &&
            State<bool>(manager, 0, "loadedByThisStreamer") &&
            !State<bool>(manager, 0, "externallyOwned") &&
            State<int>(manager, 0, "ownedHandle") == owned,
            "a loaded scene keeps this streamer's matching ownership");

        // A root callback can replace the scene after NeedsTransition but
        // before dispatch. The exact owned handle must be checked again.
        SceneManager.handle = owned + 1;
        Invoke(manager, "StartOperation", 0, false);
        Check(SceneManager.unloadCount == 0 && SceneManager.pending == null &&
            ResidentCount(manager) == 1 &&
            State<bool>(manager, 0, "externallyOwned"),
            "a same-path replacement cannot be unloaded by a stale owner");

        ResetScene();
        SceneManager.loaded[Path] = true;
        SceneManager.handle = 0;
        manager = Make(target);
        Check(!(bool)Invoke(manager, "NeedsTransition", 0, false) &&
            State<bool>(manager, 0, "externallyOwned") && ResidentCount(manager) == 1,
            "matching the default handle is not proof of ownership");

#if UNITY_6000_0_OR_NEWER
        ResetScene();
        manager = Make(target);
        SceneManager.refuseNext = true;
        Invoke(manager, "StartOperation", 0, true);
        Check(AarisMobileStreamingFrameGate.measuredWork == 1,
            "a null scene request still consumes measured frame work");

        ResetScene();
        manager = Make(target);
        SceneManager.throwNext = true;
        int priorWarnings = Debug.warnings.Count;
        Invoke(manager, "StartOperation", 0, true);
        Check(AarisMobileStreamingFrameGate.measuredWork == 1,
            "a thrown load still consumes measured frame work");
        Check(AarisMobileStreamingFrameGate.warningsAtMeasurement == priorWarnings &&
            Debug.warnings.Count == priorWarnings + 1 && State<float>(manager, 0, "retryDelay") > 0f,
            "measure the failed load before logging its retry");

        ResetScene();
        manager = Make(target);
        Frame(manager, target, 1f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        AarisMobileStreamingFrameGate.measuredWork = 0;
        SceneManager.throwNext = true;
        priorWarnings = Debug.warnings.Count;
        Invoke(manager, "StartOperation", 0, false);
        Check(AarisMobileStreamingFrameGate.measuredWork == 1,
            "a thrown unload still consumes measured frame work");
        Check(AarisMobileStreamingFrameGate.warningsAtMeasurement == priorWarnings &&
            Debug.warnings.Count == priorWarnings + 1 && State<float>(manager, 0, "retryDelay") > 0f,
            "measure the failed unload before logging its retry");
#endif
    }

    private static void CheckCameraPrefetch()
    {
        const string eastPath = "Assets/CellEast.unity", westPath = "Assets/CellWest.unity";
        var east = new AarisAdditiveChunkStreamer.Chunk {
            scenePath = eastPath, center = new Vector2(150f, 0f), halfExtents = new Vector2(20f, 25f)
        };
        var west = new AarisAdditiveChunkStreamer.Chunk {
            scenePath = westPath, center = new Vector2(-140f, 0f), halfExtents = new Vector2(20f, 25f)
        };
        var camera = new Camera();
        var motor = new AarisThirdPersonPlayer { AimCamera = camera };
        var target = new Transform { component = motor };

        ResetScene();
        var manager = MakeMultiple(target, west, east);
        camera.transform.forward = new Vector3 { x = -1f };
        Frame(manager, target, 1f, 0f);
        Check(SceneManager.loadCount == 0, "first heading sample cannot trigger view IO");
        camera.transform.forward = new Vector3 { x = 1f };
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 0, "fast camera turn must not trigger view IO");
        Frame(manager, target, 1.6f, 0f);
        Check(SceneManager.loadCount == 1 && SceneManager.pendingPath == eastPath,
            "held view warms the visible chunk even when a hidden one is nearer");
        SceneManager.Finish();
        Frame(manager, target, 1.7f, 0f);
        camera.transform.forward = new Vector3 { x = -1f };
        Frame(manager, target, 2f, 0f);
        Frame(manager, target, 2.3f, 0f);
        Check(SceneManager.loadCount == 1 && SceneManager.unloadCount == 0,
            "a turn keeps the warm cell resident and does not fill the movement slot");
        Frame(manager, target, 2.6f, -40f);
        Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == westPath,
            "a cell in the actual load margin must bypass camera residency");

        ResetScene();
        manager = MakeMultiple(target, west, east);
        camera.transform.forward = new Vector3 { x = 1f };
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, -9f);
        Check(SceneManager.loadCount == 1 && SceneManager.pendingPath == westPath,
            "predicted traversal takes precedence over the held camera direction");

        ResetScene();
        manager = MakeMultiple(target, east);
        Set(manager, "maxSpeculativeResidentCells", 1);
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 0, "a single speculative slot belongs to traversal");
        Frame(manager, target, 1.6f, 50f);
        Check(SceneManager.loadCount == 1, "low speculative cap cannot prevent urgent loads");

        ResetScene();
        manager = MakeMultiple(target, east);
        motor.IsInAir = true;
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 0, "airborne camera cannot speculate on distant ground");
        motor.IsInAir = false;
        Frame(manager, target, 1.6f, 0f);
        Frame(manager, target, 4f, 0f);
        Check(SceneManager.loadCount == 0, "resuming requires a fresh held view sample");
#if UNITY_ANDROID && !UNITY_EDITOR
        AarisAndroidThermalGovernor.ModerateThermalPressure = true;
        Frame(manager, target, 4.3f, 0f);
        Check(SceneManager.loadCount == 0, "moderate heat keeps the spare slot for movement");
        Frame(manager, target, 4.6f, 9f);
        Check(SceneManager.loadCount == 1, "moderate heat still admits projected movement");

        ResetScene();
        manager = MakeMultiple(target, east);
        AarisMobileStreamingFrameGate.LimitViewPrefetch = true;
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 0, "slow frames should defer camera-only loads");
        Frame(manager, target, 1.6f, 9f);
        Check(SceneManager.loadCount == 1 && SceneManager.pendingPath == eastPath,
            "the remaining warm slot must admit movement during repeated misses");

        ResetScene();
        manager = MakeMultiple(target, east);
        AarisMobileStreamingFrameGate.LimitViewPrefetch = true;
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 50f);
        Check(SceneManager.loadCount == 1, "frame misses delayed required nearby detail");

        foreach (float step in new[] { 0f, 9f, 50f })
        {
            ResetScene();
            manager = MakeMultiple(target, east);
            AarisMobileStreamingFrameGate.ViewChanging = true;
            Frame(manager, target, 1f, 0f);
            Frame(manager, target, 1.3f, 0f);
            Check(SceneManager.loadCount == 0, "Last rendered heading started IO during a swipe");
            if (step == 0f) AarisMobileStreamingFrameGate.ViewChanging = false;
            Frame(manager, target, 1.6f, step);
            Check(SceneManager.loadCount == 1 && SceneManager.pendingPath == eastPath,
                "Gesture delayed a settled view, travel prediction or actual arrival");
        }
#endif
        Check(AarisChunkStreamingPolicy.IntersectsViewCone(0f, 0f, 1f, 0f, .6f, 120f, 90f, 20f, 25f),
            "a chunk edge can meet the view even when its centre is outside");
        Check(!AarisChunkStreamingPolicy.IntersectsViewCone(0f, 0f, 1f, 0f, .2f, 120f, 90f, 20f, 25f),
            "a scoped lens must exclude the same side chunk");
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private static void CheckViewBoundaryChurn()
    {
        ResetScene();
        var camera = new Camera();
        camera.transform.forward = new Vector3 { x = -1f };
        var target = new Transform { component = new AarisThirdPersonPlayer { AimCamera = camera } };
        var manager = Make(target);
        // Stand facing a district, straddling its 170 m retirement edge.
        // Travel is far too slow to reach the 90 m required area on prediction.
        float now = 1f;
        Frame(manager, target, now, 271f);
        for (int i = 0; i < 24; i++)
        {
            float x = (i & 1) == 0 ? 269f : 271f;
            Frame(manager, target, now += .3f, x);
            if (SceneManager.pending == null) continue;
            SceneManager.Finish();
            Frame(manager, target, now += .1f, x);
        }
        Console.WriteLine("View edge: loads={0}, unloads={1}", SceneManager.loadCount, SceneManager.unloadCount);
        Check(SceneManager.loadCount == 0 && SceneManager.unloadCount == 0,
            "small reversals at the retirement boundary churned camera-only detail");
        Frame(manager, target, now += .3f, 250f);
        Check(SceneManager.loadCount == 1, "a steady view can still warm the inner band");
        SceneManager.Finish();
        Frame(manager, target, now += .1f, 250f);
        Frame(manager, target, now += .3f, 269f);
        Check(SceneManager.unloadCount == 0, "warm detail must keep its full retention radius");
        Frame(manager, target, now += .3f, 271f);
        Check(SceneManager.unloadCount == 1, "distant owned detail must still retire promptly");

        ResetScene();
        manager = Make(target);
        Set(manager, "lookaheadSeconds", 3f);
        Frame(manager, target, 1f, 279f);
        Frame(manager, target, 1.3f, 269f);
        Check(SceneManager.loadCount == 1, "the camera buffer must never delay a driving prefetch");
    }

    private static void CheckOverloadedDistrict()
    {
        foreach (bool recover in new[] { true, false })
        {
            ResetScene();
            var target = new Transform();
            var manager = Make(target);
            Set(manager, "lookaheadSeconds", 3f);
            AarisMobileStreamingFrameGate.DistrictPrefetchHeld = true;
            Frame(manager, target, 1f, 279f);
            Frame(manager, target, 1.3f, 269f);
            Check(SceneManager.loadCount == 0, "Driving prediction loaded during severe pressure");
            AarisMobileStreamingFrameGate.DistrictPrefetchHeld = !recover;
            Frame(manager, target, 1.6f, recover ? 259f : 180f);
            Check(SceneManager.loadCount == 1, "Missed actual entry or recovered prediction");
            SceneManager.Finish();
            Frame(manager, target, 1.7f, 180f);
            Frame(manager, target, 2.5f, 500f);
            Check(SceneManager.unloadCount == 1, "Overload prevented distant retirement");
        }
    }

    private static void CheckRequiredTransitionRetries()
    {
        ResetScene();
        var player = new Transform();
        var streamer = Make(player);
        AarisMobileStreamingFrameGate.allowRequiredLoad = false;
        Frame(streamer, player, 1f, 0f);
        Frame(streamer, player, 1.01f, 0f);
        Check(AarisMobileStreamingFrameGate.requiredClaims == 1, "No extra poll outside a turn opening");
        AarisMobileStreamingFrameGate.DistrictTurnOpening = true;
        Frame(streamer, player, 1.02f, 0f);
        Check(AarisMobileStreamingFrameGate.requiredClaims == 2 && SceneManager.loadCount == 0,
            "Opening must still honor native admission");
        AarisMobileStreamingFrameGate.allowRequiredLoad = true;
        Frame(streamer, player, 1.04f, 0f);
        Check(SceneManager.loadCount == 1, "Missed turn opening on required entry");
        SceneManager.Finish();
        Frame(streamer, player, 1.1f, 0f);
        AarisMobileStreamingFrameGate.allowRetirement = false;
        Frame(streamer, player, 1.4f, 500f);
        AarisMobileStreamingFrameGate.allowRetirement = true;
        Frame(streamer, player, 1.42f, 0f);
        Frame(streamer, player, 1.48f, 500f);
        Check(SceneManager.unloadCount == 0, "Returning must cancel the retry and restore regular polling");

        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        AarisMobileStreamingFrameGate.allowRequiredLoad = false;
        Frame(manager, target, 1f, 0f);
        Check(SceneManager.loadCount == 0, "required load must honor native admission");
        AarisMobileStreamingFrameGate.allowRequiredLoad = true;
        Frame(manager, target, 1.06f, 0f);
        Check(SceneManager.loadCount == 1, "required load retries before the regular poll");
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        AarisMobileStreamingFrameGate.allowRetirement = false;
        Frame(manager, target, 1.4f, 500f);
        Check(SceneManager.unloadCount == 0 &&
            AarisMobileStreamingFrameGate.teardownClaims == 0,
            "busy frame must not start or reserve a district unload");
        AarisMobileStreamingFrameGate.allowRetirement = true;
        Frame(manager, target, 1.46f, 0f);
        Check(SceneManager.unloadCount == 0, "a returned player cancels deferred retirement");
        AarisMobileStreamingFrameGate.allowRetirement = false;
        Frame(manager, target, 1.8f, 500f);
        AarisMobileStreamingFrameGate.allowRetirement = true;
        Frame(manager, target, 1.86f, 500f);
        Check(SceneManager.unloadCount == 1 &&
            AarisMobileStreamingFrameGate.teardownClaims == 1,
            "deferred retirement retries and claims one native slot");
        ResetScene();
    }

    private static void CheckCameraWarmYield(bool reachedRequired, int retryHz = 0, bool turnBack = false)
    {
        const string eastPath = "Assets/CellWarmEast.unity", westPath = "Assets/CellRouteWest.unity";
        var camera = new Camera();
        var motor = new AarisThirdPersonPlayer { AimCamera = camera };
        var target = new Transform { component = motor };
        ResetScene();
        var manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = eastPath, center = new Vector2(150f, 0f), halfExtents = new Vector2(20f, 20f)
            },
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = westPath, center = new Vector2(-145f, 0f), halfExtents = new Vector2(20f, 20f)
            });
        camera.transform.forward = new Vector3 { x = 1f };
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 1 && SceneManager.pendingPath == eastPath, "camera owns one warm detail scene");
#if UNITY_6000_0_OR_NEWER
        if (retryHz != 0) AarisChunkVisualStage.current = new AarisChunkVisualStage();
#endif
        SceneManager.Finish();
        Frame(manager, target, 1.4f, 0f);
        Frame(manager, target, 1.7f, reachedRequired ? 45f : 0f);

        AarisAndroidThermalGovernor.ModerateThermalPressure = true;
        camera.transform.forward = new Vector3 { x = -1f };
        Frame(manager, target, 2f, 0f);
        Frame(manager, target, 2.3f, 0f);
        Check(SceneManager.unloadCount == 0, "looking away alone cannot unload a warm scene");
        Frame(manager, target, 2.6f, -8f);
        Frame(manager, target, 2.9f, -16f);
        Check(SceneManager.unloadCount == 0, "camera turn grace keeps detail during the initial route change");

        AarisMobileStreamingFrameGate.allowOptionalBuild = false;
        Frame(manager, target, 3.2f, -24f);
        Check(SceneManager.unloadCount == 0, "reclaim yields when another native system owns the frame");
        AarisMobileStreamingFrameGate.allowOptionalBuild = true;
#if UNITY_6000_0_OR_NEWER
        if (retryHz > 0)
        {
            var stage = AarisChunkVisualStage.current;
            Check(stage.IsRetiring && stage.steps == 1, "first step must start retirement");
            if (turnBack) camera.transform.forward = new Vector3 { x = 1f };
            // Keep travelling west at the same speed through the 50 ms resample.
            Frame(manager, target, 3.2f + 1f / retryHz, -24f - 26f / retryHz);
            Frame(manager, target, 3.2f + 2f / retryHz, -24f - 52f / retryHz);
            if (turnBack)
                Check(stage.cancellations == 1 && !stage.IsRetiring && SceneManager.unloadCount == 0,
                    "a real turn back must cancel even on a short frame");
            else
                Check(stage.cancellations == 0 && stage.steps == 3 && SceneManager.unloadCount == 1,
                    "steady camera cancelled multi-frame retirement at " + retryHz + " Hz");
            return;
        }
#endif
        Frame(manager, target, 3.5f, -28f);
        if (reachedRequired)
        {
            Check(SceneManager.unloadCount == 0 && SceneManager.loadCount == 1,
                "a physically visited district retains normal residency after leaving the entry margin");
            Frame(manager, target, 3.9f, -36f);
            Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == westPath,
                "urgent west still loads through a full speculative budget");
            return;
        }
        Check(SceneManager.unloadCount == 1 && SceneManager.loadCount == 1 && SceneManager.pendingPath == eastPath,
            "an unused camera scene yields its full slot to actual predicted movement");
        SceneManager.Finish();
        Frame(manager, target, 3.6f, -28f);
        Frame(manager, target, 3.9f, -32f);
        Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == westPath,
            "the new route warms when the released slot becomes available");
        Set(manager, "previousViewForward", new Vector3 { x = .7141428f, y = .7f });
        var visibility = typeof(AarisAdditiveChunkStreamer).GetMethod("CameraWarmMayBeVisible",
            BindingFlags.NonPublic | BindingFlags.Instance);
        var tiltedScene = new AarisAdditiveChunkStreamer.Chunk {
            center = new Vector2(-150, 0), halfExtents = new Vector2(20, 20)
        };
        Check((bool)visibility.Invoke(manager, new object[] {
            tiltedScene, new Vector3(), new Vector2(1f, 0f), 1f
        }), "steep camera whose projected view can reach behind must keep its warm cell");
    }

    private static void CheckCameraUnloadRetry()
    {
        ResetScene();
        var camera = new Camera();
        camera.transform.forward = new Vector3 { x = 1f };
        var target = new Transform { component = new AarisThirdPersonPlayer { AimCamera = camera } };
        var manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = Path, center = new Vector2(150, 0), halfExtents = new Vector2(20, 20)
            },
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = "Assets/CellOpposite.unity", center = new Vector2(-205, 0),
                halfExtents = new Vector2(20, 20)
            });
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 1.4f, 0f);
        camera.transform.forward = new Vector3 { x = -1f };
        SceneManager.refuseNext = true;
        Frame(manager, target, 1.7f, -55f);
        Check(SceneManager.unloadCount == 1 && SceneManager.pending == null, "first unload refused");
        Frame(manager, target, 2f, -55f);
        Check(SceneManager.loadCount == 1, "an unload retry must retain the single camera slot");
        Frame(manager, target, 2.3f, -55f);
        Check(SceneManager.unloadCount == 2 && SceneManager.pendingPath == Path, "retry retires original view");
        SceneManager.Finish();
        Frame(manager, target, 2.4f, -55f);
        Frame(manager, target, 2.7f, -55f);
        Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == "Assets/CellOpposite.unity",
            "completed retirement frees the camera slot");
    }

#if UNITY_6000_0_OR_NEWER
    private static void CheckArrivalBeforePrefetch(bool cross, bool disabled)
    {
        ResetScene();
        var camera = new Camera();
        camera.transform.forward = new Vector3 { x = 1f };
        var target = new Transform { component = new AarisThirdPersonPlayer { AimCamera = camera } };
        const string next = "Assets/CellEast.unity";
        var manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk { scenePath = Path, center = new Vector2(0, 0),
                halfExtents = new Vector2(32, 32) },
            new AarisAdditiveChunkStreamer.Chunk { scenePath = next, center = new Vector2(155, 0),
                halfExtents = new Vector2(40, 40) });
        Frame(manager, target, 1f, 0f);
        var stage = AarisChunkVisualStage.current =
            new AarisChunkVisualStage { Ready = false, isActiveAndEnabled = !disabled };
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        Frame(manager, target, 1.5f, 0f);
        Check(SceneManager.loadCount == (disabled ? 2 : 1), "prefetch conflicted with arrival or was stranded");
        if (disabled) return;
        stage.Ready = !cross;
        Frame(manager, target, 1.8f, cross ? 30f : 0f);
        Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == next &&
            AarisMobileStreamingFrameGate.requiredClaims == (cross ? 2 : 1),
            "actual entry or subsequent camera warmup did not resume");
    }

    private static void CheckCameraPressure()
    {
        ResetScene();
        var camera = new Camera();
        camera.transform.forward = new Vector3 { x = 1f };
        var target = new Transform { component = new AarisThirdPersonPlayer { AimCamera = camera } };
        var manager = MakeMultiple(target, new AarisAdditiveChunkStreamer.Chunk {
            scenePath = Path, center = new Vector2(150, 0), halfExtents = new Vector2(20, 20)
        });
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 1.4f, 0f);
        AarisAndroidMemoryPressure.RecentPressure = true;
        Frame(manager, target, 2.6f, 0f);
        Check(SceneManager.unloadCount == 0, "memory pressure cannot evict visible detail");
        camera.transform.forward = new Vector3 { x = -1f };
        Frame(manager, target, 2.9f, 0f);
        Frame(manager, target, 3.2f, 0f);
        Check(SceneManager.unloadCount == 0, "camera grace still applies during memory pressure");
        AarisMobileStreamingFrameGate.allowRetirement = false;
        Frame(manager, target, 4f, 0f);
        Check(SceneManager.unloadCount == 0, "memory retirement must respect native admission");
        AarisMobileStreamingFrameGate.allowRetirement = true;
        AarisMobileStreamingFrameGate.allowOptionalBuild = false;
        Frame(manager, target, 4.1f, 0f);
        Check(SceneManager.unloadCount == 1 && SceneManager.pendingPath == Path,
            "memory pressure frees stale offscreen camera detail without another travel request");
    }
#endif

    private static void CheckTravelPrefetchYield(bool reachedRequired)
    {
        ResetScene();
        const string eastPath = "Assets/CellEast.unity", westPath = "Assets/CellWest.unity";
        var target = new Transform();
        var manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = eastPath, center = new Vector2(150f, 0f), halfExtents = new Vector2(20f, 20f)
            },
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = westPath, center = new Vector2(-145f, 0f), halfExtents = new Vector2(20f, 20f)
            });
        Set(manager, "maxSpeculativeResidentCells", 1);
        Frame(manager, target, 1f, -10f);
        Frame(manager, target, 1.3f, 0f);
        Check(SceneManager.loadCount == 1 && SceneManager.pendingPath == eastPath,
            "the forecast can use the only speculative slot");
        SceneManager.Finish();
        Frame(manager, target, 1.4f, 0f);
        Frame(manager, target, 1.7f, reachedRequired ? 45f : 0f);
        Frame(manager, target, 2f, -8f);
        Frame(manager, target, 2.3f, -16f);
        Check(SceneManager.unloadCount == 0, "travel prefetch survives a brief reversal");
        AarisMobileStreamingFrameGate.allowOptionalBuild = false;
        Frame(manager, target, 2.6f, -20f);
        Check(SceneManager.unloadCount == 0, "routine retirement waits for native admission");
        AarisMobileStreamingFrameGate.allowOptionalBuild = true;
        Frame(manager, target, 2.9f, -24f);
        if (reachedRequired)
        {
            Check(SceneManager.unloadCount == 0 && SceneManager.loadCount == 1,
                "entering the district promotes it to normal residency");
            Frame(manager, target, 3.3f, -36f);
            Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == westPath,
                "required detail can load even while normal residency uses the slot");
            return;
        }
        Check(SceneManager.unloadCount == 1 && SceneManager.pendingPath == eastPath,
            "an unused and expired travel district yields to the new route");
        SceneManager.Finish();
        Frame(manager, target, 3f, -24f);
        Frame(manager, target, 3.3f, -30f);
        Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == westPath,
            "replacement prefetch starts before entering its required range");
    }
#endif

    private static void CheckTurnDuringCooldown()
    {
        // Native completion offsets polling from movement samples. At 1.36 s
        // the latest periodic velocity still points east from the 1.25 s sample.
        foreach (float x in new[] { 5f, 8f, 11f })
        {
            ResetScene();
            var target = new Transform();
            const string next = "Assets/CellAfterTurn.unity";
            var manager = MakeMultiple(target,
                new AarisAdditiveChunkStreamer.Chunk {
                    scenePath = Path, center = new Vector2(0, 0), halfExtents = new Vector2(20, 20)
                },
                new AarisAdditiveChunkStreamer.Chunk {
                    scenePath = next, center = new Vector2(148, 0), halfExtents = new Vector2(20, 20)
                });
            Frame(manager, target, 1f, 0f);
            SceneManager.Finish();
            Frame(manager, target, 1.10f, 3f);
            Frame(manager, target, 1.25f, 8f);
            Frame(manager, target, 1.36f, x);
            if (x > 8f)
                Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == next,
                    "continuing toward a district preserves lookahead");
            else
            {
                Check(SceneManager.loadCount == 1,
                    "reversing or stopping during cooldown must not load the abandoned route");
                Frame(manager, target, 1.65f, 40f);
                Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == next,
                    "actual entry after a turn still loads required detail");
            }
        }
    }

    private static void CheckDrivingPrefetch()
    {
        // Both endpoints miss the curved corner, but the swept road passes it.
        float first = AarisChunkStreamingPolicy.FirstApproach(60, 127, 80, 0, 100, 100, 10, 10, 20);
        Check(first > .243f && first < .244f, "approach finds the first rounded-corner intersection");
        Check(float.IsPositiveInfinity(AarisChunkStreamingPolicy.FirstApproach(
            70, 130, 5, 0, 100, 100, 10, 10, 20)), "a bounding-square corner miss stays a miss");
        Check(AarisChunkStreamingPolicy.FirstApproach(140, 100, -80, 0, 100, 100, 10, 10, 20) == .125f,
            "negative axial driving reaches the same straight margin");
        Check(float.IsPositiveInfinity(AarisChunkStreamingPolicy.FirstApproach(
            62, 100, 0, 0, 100, 100, 10, 10, 20)), "stationary position does not speculate");

        const string nextPath = "Assets/CellAfterBend.unity";
        var target = new Transform();
        ResetScene();
        var manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = nextPath, center = new Vector2(145, 0), halfExtents = new Vector2(20, 20)
            },
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = Path, center = new Vector2(120, 0), halfExtents = new Vector2(8, 20)
            });
        Set(manager, "lookaheadSeconds", 5f);
        Frame(manager, target, 1f, 0f);
        Frame(manager, target, 1.3f, 8f);
        Check(SceneManager.loadCount == 1 && SceneManager.pendingPath == Path,
            "the first district on the route wins even when the projection ends inside a later one");

        ResetScene();
        manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = Path, center = new Vector2(0, 0), halfExtents = new Vector2(20, 20)
            },
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = nextPath, center = new Vector2(190, 0), halfExtents = new Vector2(20, 20)
            });
        Frame(manager, target, 1f, 0f);
        for (int i = 1; i <= 7; i++) Frame(manager, target, 1f + .3f * i, 8f * i);
        Check(SceneManager.loadCount == 1, "sampling while busy cannot start parallel loads");
        SceneManager.Finish();
        Frame(manager, target, 3.2f, 57f);
        Frame(manager, target, 3.3f, 60f);
        Check(SceneManager.loadCount == 1, "operation completion still gets its full cooldown");
        Frame(manager, target, 3.46f, 64f);
        Check(SceneManager.loadCount == 2 && SceneManager.pendingPath == nextPath,
            "fresh driving samples warm the next scene at the end of cooldown after a long native load");
    }

    private static void CheckInterruptedLoadTiming()
    {
        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        Frame(manager, target, 1f, 0f);
        SceneManager.Finish();
        // Completion happened with Update disabled, so the first observation
        // after resuming must settle ownership without estimating IO duration.
        Time.unscaledTime = 8f;
        Invoke(manager, "OnEnable");
        Frame(manager, target, 8f, 0f);
        Check(ResidentCount(manager) == 1 && State<float>(manager, 0, "readyTailSeconds") == 0f,
            "disabled time must not enter measured load latency");
        Frame(manager, target, 8.4f, 300f);
        SceneManager.Finish();
        Frame(manager, target, 8.5f, 300f);
        Frame(manager, target, 9f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 9.5f, 0f);
        Check(State<float>(manager, 0, "readyTailSeconds") == .5f,
            "the next uninterrupted load is still timed");
    }

#if UNITY_6000_0_OR_NEWER
    private static void CheckRetirementLookups(int heldFrames)
    {
        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        Frame(manager, target, 1f, 0f);
        // ClockTowerTown has eleven staged roots. Each hidden root yields
        // until the next poll, then one final poll dispatches the unload.
        const int roots = 11;
        var stage = AarisChunkVisualStage.current = new AarisChunkVisualStage { remainingRoots = roots };
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        int start = SceneManager.pathLookups;
        for (int i = 0; i <= heldFrames + roots; i++)
        {
            stage.holdRetirement = i < heldFrames;
            Frame(manager, target, 1.5f + i / 60f, 300f);
            Check(SceneManager.pathLookups - start == i + 1 + SceneManager.unloadCount,
                "expected one live owner lookup per poll plus the dispatch check");
        }
        Check(stage.steps == roots + 1 && SceneManager.unloadCount == 1 &&
            SceneManager.pendingHandle == SceneManager.handle, "retirement lost its owned scene");
        Console.WriteLine("retirement held={0} lookups={1}", heldFrames, SceneManager.pathLookups - start);
    }

    private static void CheckRetirementInvalidation()
    {
        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        Frame(manager, target, 1f, 0f);
        var stage = AarisChunkVisualStage.current = new AarisChunkVisualStage();
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        Frame(manager, target, 1.5f, 500f);
        SceneManager.handle++;
        Frame(manager, target, 1.6f, 500f);
        Check(stage.steps == 1 && SceneManager.unloadCount == 0 &&
            State<bool>(manager, 0, "externallyOwned"), "retired a replaced scene using stale ownership");

        // Both cells are ours. The rolling check verifies the first, while
        // the second has disappeared since its load completed.
        ResetScene();
        const string other = "Assets/CellEast.unity";
        manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk { scenePath = Path },
            new AarisAdditiveChunkStreamer.Chunk { scenePath = other, center = new Vector2(500f, 0f) });
        Frame(manager, target, 1f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        Frame(manager, target, 1.5f, 500f);
        stage = AarisChunkVisualStage.current = new AarisChunkVisualStage();
        SceneManager.Finish();
        Frame(manager, target, 1.6f, 500f);
        Check(ResidentCount(manager) == 2, "second district did not load");
        SceneManager.loaded[other] = false;
        Frame(manager, target, 2f, 0f);
        Check(stage.steps == 0 && SceneManager.unloadCount == 0 && ResidentCount(manager) == 1 &&
            State<bool>(manager, 0, "loadedByThisStreamer"), "another district's check authorized retirement");
    }

    private static void CheckInterruptedReadiness(bool leftDuringLoad)
    {
        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        Frame(manager, target, 1f, 0f);
        var stage = AarisChunkVisualStage.current = new AarisChunkVisualStage { Ready = false };
        SceneManager.Finish();
        Frame(manager, target, 1.2f, leftDuringLoad ? 300f : 0f);
        if (!leftDuringLoad) Frame(manager, target, 1.5f, 300f);
        Check(stage.IsRetiring, "stage paused for retirement");
        Frame(manager, target, 9f, 0f);
        stage.Ready = true;
        Frame(manager, target, 9.3f, 0f);
        Check(!stage.IsRetiring && State<float>(manager, 0, "readyTailSeconds") == 0f,
            "abandoned activation must not add time away to the measured load tail");
    }

    private static void CheckStagedLoadTiming(bool reenabled, bool interrupted = false)
    {
        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        Frame(manager, target, 1f, 0f);
        var stage = AarisChunkVisualStage.current = new AarisChunkVisualStage { Ready = false };
        SceneManager.Finish();
        Frame(manager, target, 1.2f, 0f);
        if (reenabled) Invoke(manager, "OnEnable");
        stage.ActivationInterrupted = interrupted;
        stage.Ready = true;
        Frame(manager, target, 2f, 0f);
        Check(State<float>(manager, 0, "readyTailSeconds") == (reenabled || interrupted ? 0f : 1f),
            "only continuously observed staged loads should train the predictor");
        Check(State<float>(manager, 0, "readinessStartedAt") < 0f, "completed sample not cleared");
    }
#endif

    public static int Main()
    {
        CheckInterruptedLoadTiming();
#if UNITY_6000_0_OR_NEWER
        CheckRetirementLookups(0);
        CheckRetirementLookups(60);
        CheckRetirementInvalidation();
        CheckInterruptedReadiness(true);
        CheckInterruptedReadiness(false);
        CheckStagedLoadTiming(true);
        CheckStagedLoadTiming(false);
        CheckStagedLoadTiming(false, interrupted: true);
#endif
#if UNITY_ANDROID && !UNITY_EDITOR && UNITY_6000_0_OR_NEWER
        CheckArrivalBeforePrefetch(false, false);
        CheckArrivalBeforePrefetch(true, false);
        CheckArrivalBeforePrefetch(false, true);
        CheckCameraPressure();
        foreach (int hz in new[] { 30, 45, 60, 90, 120 })
        {
            CheckCameraWarmYield(false, hz);
            CheckCameraWarmYield(false, hz, true);
        }
#endif
        CheckOperationOutcomes();
        CheckDispatchOwnershipAndAccounting();
        CheckUnavailableScene();
        CheckCameraPrefetch();
        CheckDrivingPrefetch();
        CheckTurnDuringCooldown();
#if UNITY_ANDROID && !UNITY_EDITOR
        CheckOverloadedDistrict();
        CheckRequiredTransitionRetries();
        CheckViewBoundaryChurn();
        CheckCameraUnloadRetry();
        CheckCameraWarmYield(false);
        CheckCameraWarmYield(true);
        CheckTravelPrefetchYield(false);
        CheckTravelPrefetchYield(true);
#endif
        // Exact AABB bounds, strict entry/exit hysteresis, no GC in policy.
        Check(AarisChunkStreamingPolicy.OutsideDistanceSquared(100, 5, 0, 0, 100, 100) == 0f,
            "cell edge must stay inside");
        Check(AarisChunkStreamingPolicy.OutsideDistanceSquared(130, 140, 0, 0, 100, 100) == 2500f,
            "outside distance should include both axes");
        float px, pz;
        AarisChunkStreamingPolicy.SampleVelocity(200, 0, 210, 0, .3f, 35, 90, out px, out pz);
        Check(px < -30f && px >= -35f, "prefetch should follow observed movement");
        AarisChunkStreamingPolicy.SampleVelocity(-300, 0, 200, 0, .3f, 35, 90, out px, out pz);
        Check(px == 0f, "teleport cannot trigger predictive prefetch");
        AarisChunkStreamingPolicy.SampleVelocity(200, 0, 210, 0, 5f, 35, 90, out px, out pz);
        Check(px == 0f, "resume gap should disable extrapolation");

        ResetScene();
        var target = new Transform();
        var manager = Make(target);
        Frame(manager, target, 1f, 210f);
        Check(SceneManager.loadCount == 0, "no eager load outside the margin");
        Frame(manager, target, 1.3f, 200f);
        Check(SceneManager.loadCount == 1, "predictive prefetch should load one chunk");
        Check(SceneManager.pending.priority == -1, "lower native async priority");
#if UNITY_ANDROID && !UNITY_EDITOR
        Check(AarisMobileStreamingFrameGate.trackedSceneLoads == 1,
            "scene launch must register its native loading window");
#endif
        Frame(manager, target, 1.4f, 190f);
        Check(SceneManager.loadCount == 1, "never start concurrent loads");
        SceneManager.Finish();
        Frame(manager, target, 1.5f, 190f);
#if UNITY_ANDROID && !UNITY_EDITOR
        Check(AarisMobileStreamingFrameGate.physicsClaims == 1,
            "completed native scene integration reserves a separate frame");
#endif
        Frame(manager, target, 1.8f, 230f);
        Check(SceneManager.unloadCount == 0, "hysteresis retains the scene");
        Frame(manager, target, 2.1f, 300f);
        Check(SceneManager.unloadCount == 1, "unload beyond retention margin");
        SceneManager.Finish();
        Frame(manager, target, 2.2f, 300f);
#if UNITY_ANDROID && !UNITY_EDITOR
        Check(AarisMobileStreamingFrameGate.teardownClaims == 2,
            "native scene unload reserves start and completion frames");
        Check(AarisMobileStreamingFrameGate.retiredSceneNotifications == 1,
            "owned scene retirement must publish one reclamation signal");
#endif
        Check(SceneManager.loadCount == 1, "distant scene should remain unloaded");

        // A zero speculative residency budget blocks only optional prefetch.
        // A truly near chunk still loads at its original entry distance.
#if UNITY_ANDROID && !UNITY_EDITOR
        ResetScene();
        target = new Transform();
        manager = Make(target);
        Set(manager, "maxSpeculativeResidentCells", 0);
        Frame(manager, target, 3f, 210f);
        Frame(manager, target, 3.3f, 200f);
        Check(SceneManager.loadCount == 0, "speculative prefetch respects budget");
        Frame(manager, target, 3.6f, 180f);
        Check(SceneManager.loadCount == 1, "near-player scene bypasses speculative cap");

        // A path can enter the cell while the actual player remains outside
        // the entry margin. It must remain speculative and respect cap=0.
        ResetScene();
        target = new Transform();
        manager = Make(target);
        Set(manager, "maxSpeculativeResidentCells", 0);
        Set(manager, "lookaheadSeconds", 4f);
        Frame(manager, target, 5f, 230f);
        Frame(manager, target, 5.3f, 210f);
        Check(SceneManager.loadCount == 0,
            "predicted-inside cell must not bypass speculative budget on equality");
        Frame(manager, target, 5.6f, 180f);
        Check(SceneManager.loadCount == 1,
            "actual near-player distance still overrides speculative budget");
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
        // Thermal governor only stops forecast-only loads. The real-player
        // entry range and its geometry must NEVER be hidden under severe heat.
        ResetScene();
        target = new Transform();
        manager = Make(target);
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = true;
        Frame(manager, target, 30f, 210f);
        Frame(manager, target, 30.3f, 200f);
        Check(SceneManager.loadCount == 0,
            "severe thermal pressure should skip speculative future scene IO");
        Frame(manager, target, 30.6f, 180f);
        Check(SceneManager.loadCount == 1,
            "severe thermal pressure cannot skip near-player full detail");
        SceneManager.Finish();
        Frame(manager, target, 30.7f, 180f);
        Frame(manager, target, 31.1f, 300f);
        Check(SceneManager.unloadCount == 1,
            "thermal state must not block native distant scene retirement");

        // MODERATE caps *only* extra prediction residency and leaves urgent
        // geometry authoritative even after two stream transitions.
        ResetScene();
        target = new Transform();
        manager = Make(target);
        AarisAndroidThermalGovernor.ModerateThermalPressure = true;
        Frame(manager, target, 32f, 210f);
        Frame(manager, target, 32.3f, 200f);
        Check(SceneManager.loadCount == 1,
            "moderate heat must still admit the first predicted scene");
        SceneManager.Finish();
        Frame(manager, target, 32.4f, 200f);
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
        // Two independent scene managers must not start competing native
        // additive activations on the same low-end Android render frame.
        ResetScene();
        var parallelTarget = new Transform();
        var firstManager = Make(parallelTarget);
        var secondManager = MakeMultiple(parallelTarget,
            new AarisAdditiveChunkStreamer.Chunk
            {
                scenePath = "Assets/CellEast.unity",
                center = new Vector2(500, 0),
                halfExtents = new Vector2(100, 100)
            });
        Frame(firstManager, parallelTarget, 60f, 0f);
        Check(SceneManager.loadCount == 1, "first manager begins one scene operation");
        // Different manager Update in SAME rendered frame.
        parallelTarget.position = new Vector3 { x = 500, z = 0 };
        Invoke(secondManager, "Update");
        Check(SceneManager.loadCount == 1, "second manager must not start concurrent load");
        SceneManager.Finish();
        Frame(secondManager, parallelTarget, 60.3f, 500f);
        Check(SceneManager.loadCount == 1, "completion observation reserves its frame");
        Check(AarisMobileStreamingFrameGate.physicsClaims == 1, "peer must reserve integration immediately");
        Frame(firstManager, parallelTarget, 60.4f, 500f);
        Check(AarisMobileStreamingFrameGate.physicsClaims == 1, "later owner must not double reserve");
        Frame(secondManager, parallelTarget, 60.7f, 500f);
        Check(SceneManager.loadCount == 2, "second manager loads after first integration");
        SceneManager.Finish();
        Frame(secondManager, parallelTarget, 61f, 500f);
        Check(SceneManager.loadCount == 2, "no extra duplicate loads");
#endif

        // Externally loaded scenes are never retired or double-loaded.
        ResetScene();
        SceneManager.loaded[Path] = true;
        target = new Transform();
        manager = Make(target);
        Frame(manager, target, 4f, 600f);
        Frame(manager, target, 4.5f, 0f);
        Check(SceneManager.unloadCount == 0 && SceneManager.loadCount == 0,
            "only unload scenes owned by this manager");
        // One far resident scene must be retired before an optional
        // predicted-only cell is admitted: bounded peak resident memory.
        ResetScene();
        target = new Transform();
        manager = MakeMultiple(target,
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = Path, center = new Vector2(0, 0),
                halfExtents = new Vector2(100, 100)
            },
            new AarisAdditiveChunkStreamer.Chunk {
                scenePath = "Assets/CellEast.unity", center = new Vector2(570, 0),
                halfExtents = new Vector2(100, 100)
            });
        Frame(manager, target, 1f, 0f);
        Check(SceneManager.loadCount == 1, "current-position cell should load");
        SceneManager.Finish();
        Frame(manager, target, 1.1f, 0f);
        Set(manager, "previousSampleValid", true);
        Set(manager, "previousSample", new Vector3 { x = 333, z = 0 });
        Set(manager, "previousSampleAt", 1.0f);
        Set(manager, "nextPollAt", 0f);
        Set(manager, "nextTransitionAt", 0f);
        Frame(manager, target, 1.3f, 350f);
        Check(SceneManager.unloadCount == 1 && SceneManager.loadCount == 1,
            "stale resident should retire before speculative prefetch");
        SceneManager.Finish();
        Frame(manager, target, 1.4f, 350f);
        Frame(manager, target, 1.7f, 400f);
        Check(SceneManager.loadCount == 2,
            "actual-position urgent cell must still load next");

        // An external loader can win the race AFTER the streamer's Awake.
        // Never duplicate its load or later unload someone else's scene.
        ResetScene();
        target = new Transform();
        manager = Make(target);
        SceneManager.loaded[Path] = true;
        Frame(manager, target, 4f, 0f);
        Frame(manager, target, 4.5f, 700f);
        Check(SceneManager.loadCount == 0 && SceneManager.unloadCount == 0,
            "externally loaded cell must remain externally owned");

        // Another manager can retire a scene formerly loaded by us.
        // Avoid Unity's redundant unload and allow a later clean reload.
        ResetScene();
        target = new Transform();
        manager = Make(target);
        Frame(manager, target, 5f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 5.1f, 0f);
        SceneManager.loaded[Path] = false;
        Frame(manager, target, 5.5f, 500f);
        Check(SceneManager.unloadCount == 0,
            "already absent scene should not be unloaded again");
        Frame(manager, target, 5.8f, 0f);
        Check(SceneManager.loadCount == 2,
            "externally retired scene should be reloadable");

        // A different manager can unload a scene while the player stays
        // inside it. The next poll must reload that visible cell, not wait
        // for the player to leave the hysteresis zone and come back.
        ResetScene();
        target = new Transform();
        manager = Make(target);
        Frame(manager, target, 9f, 0f);
        SceneManager.Finish();
        Frame(manager, target, 9.1f, 0f);
        SceneManager.loaded[Path] = false;
        Frame(manager, target, 9.5f, 0f);
        Check(SceneManager.loadCount == 2,
            "externally retired near scene must be admitted again");

        // An externally owned scene can disappear too; ownership must be
        // rechecked before excluding it from the next near-player poll.
        ResetScene();
        SceneManager.loaded[Path] = true;
        target = new Transform();
        manager = Make(target);
        Frame(manager, target, 10f, 0f);
        Check(SceneManager.loadCount == 0, "externally owned scene stays untouched");
        SceneManager.loaded[Path] = false;
        Frame(manager, target, 10.4f, 0f);
        Check(SceneManager.loadCount == 1,
            "retired externally owned scene must become streamable");

        // A large chunk manifest uses an indexed duplicate check during Awake.
        // The original behavior rejected a valid path that repeated even an
        // earlier *invalid* cell, and treats paths with different case separately.
        ResetScene();
        target = new Transform();
        var duplicateCells = new AarisAdditiveChunkStreamer.Chunk[18];
        for (int i = 0; i < duplicateCells.Length; i++)
            duplicateCells[i] = new AarisAdditiveChunkStreamer.Chunk {
                scenePath = "Assets/CellUnique" + i + ".unity",
                center = new Vector2(i * 4000f, 0f),
                halfExtents = new Vector2(100f, 100f)
            };
        duplicateCells[0].scenePath = "Assets/CellInvalidFirst.unity";
        duplicateCells[0].halfExtents = new Vector2(0f, 100f);
        duplicateCells[1].scenePath = duplicateCells[0].scenePath;
        duplicateCells[2].scenePath = "Assets/CellShared.unity";
        duplicateCells[3].scenePath = "Assets/CellShared.unity";
        duplicateCells[4].scenePath = "Assets/CellCase.unity";
        duplicateCells[5].scenePath = "Assets/Cellcase.unity";
        SceneManager.loaded["Assets/CellShared.unity"] = true;
        SceneManager.loaded["Assets/CellCase.unity"] = true;
        SceneManager.loaded["Assets/Cellcase.unity"] = true;
        int warningsBeforeIndex = Debug.warnings.Count;
        manager = MakeMultiple(target, duplicateCells);
        Check(Debug.warnings.Count == warningsBeforeIndex + 3,
            "large-manifest index must preserve invalid and duplicate warnings");
        Check(ResidentCount(manager) == 3,
            "indexed dedupe must keep one resident owner plus case-distinct cells");
        ResetScene();
        const string alias = "Assets/CellBootAlias.unity";
        SceneManager.loaded[alias] = true;
        int warningsBeforeAlias = Debug.warnings.Count;
        manager = MakeMultiple(target, new AarisAdditiveChunkStreamer.Chunk {
            scenePath = alias, halfExtents = new Vector2(100f, 100f) });
        Check(ResidentCount(manager) == 0 && Debug.warnings.Count == warningsBeforeAlias + 1,
            "a host alias must not become an independently managed scene");

        // Real open worlds can contain thousands of authored subscenes.
        // Compare bucket retrieval against the EXACT outside-AABB oracle,
        // including large fallback cells, negative coordinates, and teleports.
        const int cellCount = 1025;
        var spatial = new AarisChunkSpatialIndex(cellCount);
        var random = new Random(20261121);
        var xs = new float[cellCount];
        var zs = new float[cellCount];
        var halfXs = new float[cellCount];
        var halfZs = new float[cellCount];
        for (int i = 0; i < cellCount; i++)
        {
            xs[i] = random.Next(-7000, 7000);
            zs[i] = random.Next(-7000, 7000);
            halfXs[i] = random.Next(20, 240);
            halfZs[i] = random.Next(20, 240);
            if (i == cellCount - 1)
            {
                xs[i] = 0f; zs[i] = 0f;
                halfXs[i] = 2000f; halfZs[i] = 1900f;
            }
            spatial.Add(i, xs[i], zs[i], halfXs[i], halfZs[i]);
        }
        var found = new bool[cellCount];
        for (int step = 0; step < 160; step++)
        {
            float x = random.Next(-8500, 8500);
            float z = random.Next(-8500, 8500);
            float radius = random.Next(1, 300);
            int hits = spatial.Query(x, z, radius);
            Check(hits >= 0 && hits <= cellCount,
                "ordinary large-world query must use bounded spatial bins");
            Array.Clear(found, 0, found.Length);
            for (int j = 0; j < hits; j++)
            {
                int index = spatial.CandidateAt(j);
                Check(index >= 0 && index < cellCount && !found[index],
                    "no duplicate or invalid cell from overlapping index bins");
                found[index] = true;
            }
            for (int i = 0; i < cellCount; i++)
            {
                float distance = AarisChunkStreamingPolicy.OutsideDistanceSquared(
                    x, z, xs[i], zs[i], halfXs[i], halfZs[i]);
                Check(distance > radius * radius || found[i],
                    "spatial index must never omit a near/urgent valid chunk");
            }
        }
        Check(spatial.Query(0f, 0f, 100000000f) == -1,
            "huge radius must fail open to the original complete scan");
        var pathological = new AarisChunkSpatialIndex(1);
        pathological.Add(0, 1e38f, 1e38f, 1e38f, 1e38f);
        Check(pathological.Query(0f, 0f, 150f) == -1,
            "extreme authored bounds must fail open to complete scan");

        // Supply positions share the broad phase with authored chunks.
        // A 64m bin query must retain the original source order even when
        // adjacent cells are visited in world order across negative seams.
        // Simulate incremental flight slices, then append the last roof after
        // publishing. A full grid should allocate only at construction time.
        const int supplySlots = 1024 + 96;
        var island = new AarisChunkSpatialIndex(supplySlots, 64d, islandPoints: true);
        // Fixed-size supplies have no sparse bounds. Retaining the fallback
        // containers would still pay their construction cost at touchdown.
        foreach (string field in new[] { "buckets", "largeCells" })
            Check(typeof(AarisChunkSpatialIndex).GetField(field,
                BindingFlags.NonPublic | BindingFlags.Instance).GetValue(island) == null,
                "point grid allocated unused sparse storage: " + field);
        var oracle = new AarisChunkSpatialIndex(supplySlots, 64d);
        for (int phase = 0; phase < 2; phase++)
        {
            int begin = phase == 0 ? 0 : 1024;
            int end = phase == 0 ? 1024 : supplySlots;
            long prior = GC.GetAllocatedBytesForCurrentThread();
            for (int i = begin; i < end; i++)
                island.Add(i, i < 1024 ? (i % 32 - 16) * 64f : -1f,
                    i < 1024 ? (i / 32 - 16) * 64f : 0f, 0f, 0f);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - prior;
            Check(bytes == 0, "island supply insertion allocated bucket storage");
            for (int i = begin; i < end; i++)
                oracle.Add(i, i < 1024 ? (i % 32 - 16) * 64f : -1f,
                    i < 1024 ? (i / 32 - 16) * 64f : 0f, 0f, 0f);
            for (int i = 0; i < 4096; i++)
            {
                float x = i < 2 ? -1f : (i % 64 - 32) * 36f;
                float z = i < 2 ? 0f : (i / 64 - 32) * 36f;
                bool sorted = (i & 1) == 0;
                int expected = oracle.Query(x, z, 50f, sorted);
                Check(island.Query(x, z, 50f, sorted) == expected, "supply count mismatch");
                for (int j = 0; j < expected; j++)
                    Check(island.CandidateAt(j) == oracle.CandidateAt(j), "supply order changed");
            }
        }
        Check(island.Query(0f, 0f, 8192f) == -1, "huge supply query must scan");
        // A moving player refreshes the 50 m supply window repeatedly. Use
        // reverse insertion order to force sorting, including equal-bin hits.
        foreach (int size in new[] { 2, 19, 63, 64, 65, 300 })
        {
            var window = new AarisChunkSpatialIndex(1085, 64d, islandPoints: true);
            for (int i = size - 1; i >= 0; --i) window.Add(i, 1f, 1f, 0f, 0f);
            window.Query(0f, 0f, 50f, true);
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            int foundCount = 0;
            for (int i = 0; i < 128; i++)
                foundCount = window.Query(i % 4 * 8f, 0f, 50f, true);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            Check(foundCount == size, "lost a supply while ordering the moving window");
            for (int i = 0; i < size; i++)
                Check(window.CandidateAt(i) == i, "supply source order changed");
            if (size <= 64)
                Check(allocated == 0, "small ordered queries allocated " + allocated + " bytes");
            Check(window.Query(0f, 0f, 50f) == size && window.CandidateAt(0) == size - 1,
                "ordered query changed bucket traversal");
        }
        var outside = new AarisChunkSpatialIndex(2, 64d, islandPoints: true);
        outside.Add(0, 1023.99f, -1024f, 0f, 0f);
        Check(outside.Query(1024f, -1024f, 2f) == 1, "boundary supply hidden");
        outside.Add(1, 1024f, -1024f, 0f, 0f);
        Check(outside.Query(1024f, -1024f, 2f) == -1, "off-grid supply must request full scan");

        foreach (float bad in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity,
            float.MaxValue, -1024.001f, 1024f })
        {
            var invalid = new AarisChunkSpatialIndex(1, 64d, islandPoints: true);
            invalid.Add(0, 0f, bad, 0f, 0f);
            Check(invalid.Query(0f, 0f, 1f) == -1, "invalid grid coordinate must request a full scan");
        }
        var seams = new AarisChunkSpatialIndex(5, 2.5d, islandPoints: true);
        seams.Add(0, -2.5001f, 0f, 0f, 0f);
        seams.Add(1, -2.5f, 0f, 0f, 0f);
        seams.Add(2, -0.0001f, 0f, 0f, 0f);
        seams.Add(3, -1f, 1f, .1f, .1f);
        Check(seams.Query(-1f, 0f, 0f) == 3 && seams.CandidateAt(0) == 1 &&
            seams.CandidateAt(1) == 2 && seams.CandidateAt(2) == 3, "negative seam or within-bin bounds");
        seams.Add(4, 0f, 0f, .1f, .1f);
        Check(seams.Query(0f, 0f, 0f) == -1, "multi-bin bounds must request full scan");

        var lastLink = new AarisChunkSpatialIndex(ushort.MaxValue, 64d, islandPoints: true);
        for (int i = 0; i < ushort.MaxValue; i++)
            lastLink.Add(i, i % 32 * 64 - 1024, i / 32 % 32 * 64 - 1024, 0f, 0f);
        int lastCount = lastLink.Query(896f, 960f, 0f);
        Check(lastCount == 64 && lastLink.CandidateAt(lastCount - 1) == ushort.MaxValue - 1,
            "highest compact link must not wrap to the empty sentinel");
        var wide = new AarisChunkSpatialIndex(ushort.MaxValue + 1, 64d, islandPoints: true);
        wide.Add(ushort.MaxValue, 0f, 0f, 0f, 0f);
        Check(wide.Query(0f, 0f, 0f) == 1 && wide.CandidateAt(0) == ushort.MaxValue,
            "larger inventories must retain full-width sparse indices");

        var supplies = new AarisChunkSpatialIndex(5, 64d);
        supplies.Add(0, 1f, 1f, 0f, 0f);
        supplies.Add(1, -64f, -64f, 0f, 0f);
        supplies.Add(2, 320f, 320f, 0f, 0f);
        supplies.Add(3, -15f, 2f, 0f, 0f);
        supplies.Add(4, 7f, -16f, 0f, 0f);
        int supplyCount = supplies.Query(-15f, -15f, 50f, preserveSourceOrder: true);
        Check(supplyCount == 4 && supplies.CandidateAt(0) == 0 &&
            supplies.CandidateAt(1) == 1 && supplies.CandidateAt(2) == 3 &&
            supplies.CandidateAt(3) == 4,
            "supply broad phase covers adjacent cells in source order");
        Check(supplies.Query(320f, 320f, 50f, preserveSourceOrder: true) == 1 &&
            supplies.CandidateAt(0) == 2,
            "teleport discards the previous supply candidate set");

        var dense = new AarisChunkSpatialIndex(64, 64d);
        for (int i = 63; i >= 0; i--)
            dense.Add(i, i % 2 == 0 ? 0f : 256f, 0f, 4f, 4f);
        for (int side = 0; side < 2; side++)
        {
            int hits = dense.Query(side * 256f, 0f, 16f, preserveSourceOrder: true);
            Check(hits == 32, "Dense ordered query must deduplicate multi-bucket records");
            for (int i = 0; i < hits; i++)
                Check(dense.CandidateAt(i) == i * 2 + side,
                    "Dense ordered query must discard old tags and retain source order");
        }

        // A 512-cell empty world used to scan every state on every poll.
        // Residency reconciliation must be independent of unloaded cell count.
        ResetScene();
        target = new Transform();
        var emptyCells = new AarisAdditiveChunkStreamer.Chunk[512];
        for (int i = 0; i < emptyCells.Length; i++)
            emptyCells[i] = new AarisAdditiveChunkStreamer.Chunk {
                scenePath = "Assets/CellEmpty" + i + ".unity",
                center = new Vector2(i * 4000f, 0f),
                halfExtents = new Vector2(100f, 100f)
            };
        manager = MakeMultiple(target, emptyCells);
        Check(ResidentCount(manager) == 0, "empty authored grid must have no resident entries");
        for (int i = 0; i < 20; i++)
            Frame(manager, target, 30f + i * .3f, -1000000f);
        Check(ResidentCount(manager) == 0 && SceneManager.loadCount == 0,
            "empty world reconciliation must stay inactive and allocation-free");
        Check(!(bool)typeof(AarisAdditiveChunkStreamer).GetField(
                "spatialReady", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(manager),
            "large spatial index must not allocate all 512 buckets in Awake");
        Frame(manager, target, 36.0f, -1000000f);
        Frame(manager, target, 36.3f, -1000000f);
        Check((bool)typeof(AarisAdditiveChunkStreamer).GetField(
                "spatialReady", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(manager),
            "24-cell frame slices must complete without dropping any valid cell");
        Frame(manager, target, 37.0f, 0f);
        Check(SceneManager.loadCount == 1,
            "near player detail must load from the finished spatial index");
        SceneManager.Finish();
        Frame(manager, target, 37.3f, 0f);
        Check(ResidentCount(manager) == 1,
            "indexed load must retain authoritative scene ownership");
        Frame(manager, target, 38.0f, -1000000f);
        Check(SceneManager.unloadCount == 1,
            "far resident must retire after indexed near/far travel");



        // Sparse externally owned scenes must reconcile in resident order,
        // not by scanning hundreds of inactive authored chunk definitions.
        ResetScene();
        SceneManager.loaded["Assets/CellEmpty2.unity"] = true;
        SceneManager.loaded["Assets/CellEmpty509.unity"] = true;
        manager = MakeMultiple(target, emptyCells);
        Check(ResidentCount(manager) == 2,
            "preloaded sparse scenes need both tracked resident slots");
        SceneManager.loaded["Assets/CellEmpty2.unity"] = false;
        Frame(manager, target, 50f, -1000000f);
        Check(ResidentCount(manager) == 1,
            "externally retired scene must leave the resident index");
        SceneManager.loaded["Assets/CellEmpty509.unity"] = false;
        Frame(manager, target, 50.3f, -1000000f);
        Check(ResidentCount(manager) == 0,
            "swap-remove must not skip the remaining external resident");
        Frame(manager, target, 50.6f, -1000000f);
        Check(SceneManager.unloadCount == 0,
            "an external scene must never be unloaded by this streamer");

        Console.WriteLine("PASS: " + checks + " checked assertions (real production sources)");
        return 0;
    }
}
