// Compile alongside AarisChunkVisualStage.cs. These counted stand-ins expose
// engine property reads and ordering, not the duration of a native Unity call.
using System;
using System.Collections.Generic;
using System.Reflection;
using Aaris.MapReview;
using UnityEngine;

namespace UnityEngine
{
    public class MonoBehaviour
    {
        public readonly GameObject gameObject = new GameObject("stage");
        public bool isActiveAndEnabled = true;
    }
    public class DisallowMultipleComponent : Attribute { }
    public class DefaultExecutionOrder : Attribute { public DefaultExecutionOrder(int order) { } }
    public class SerializeField : Attribute { }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public class RuntimeInitializeOnLoadMethod : Attribute
    { public RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType type) { } }
    public struct Scene { public int handle; }
    public struct Vector3
    {
        public float x, z;
        public static Vector3 operator -(Vector3 a, Vector3 b) =>
            new Vector3 { x = a.x - b.x, z = a.z - b.z };
    }
    public class Transform
    {
        private Vector3 value;
        public static int reads;
        public Vector3 position { get { reads++; return value; } set { this.value = value; } }
    }
    public class GameObject
    {
        public readonly string name;
        public readonly Transform transform = new Transform();
        public Scene scene;
        private bool active;
        public static int reads;
        public GameObject(string name) { this.name = name; }
        public bool activeSelf { get { reads++; return active; } }
        public void SetActive(bool value) { active = value; Events.Trace.Add(name + (value ? "+" : "-")); }
    }
    public static class Time { public static float unscaledTime; }
    public static class Mathf { public static float Min(float a, float b) => Math.Min(a,b); }
}
namespace Unity.Profiling
{
    public struct ProfilerMarker
    {
        public ProfilerMarker(string name) { }
        public Scope Auto() => new Scope();
        public struct Scope : IDisposable { public void Dispose() { } }
    }
}
namespace Aaris.MapReview
{
    internal static class AarisAndroidMemoryPressure { public static bool RecentPressure; }
    internal static class AarisAndroidThermalGovernor { public static bool SuspendSpeculativePrefetch; }
    internal static class AarisMobileStreamingFrameGate
    {
        public enum Work { VisualIn, VisualOut }
        public static bool allow, DistrictPrefetchHeld, ViewChanging, PaceOptionalWork = true, singleSlot;
        public static int requests;
        public static bool TryClaimMeasuredWork(Work work, bool due)
        {
            requests++;
            if (!allow) return false;
            if (singleSlot) allow = false;
            return true;
        }
        public static long Timestamp() => 1;
        public static void RecordMeasuredWork(Work work, long start) { }
    }
    internal static class AarisChunkFallbackVisibility
    {
        public static void RegisterStagedScene(int handle, HashSet<string> ready) { }
        public static void UnregisterStagedScene(int handle) { }
        public static void SetStagedVisual(int handle, string name, bool ready)
            => Events.Trace.Add(name + (ready ? " detail" : " proxy"));
    }
}
internal static class Events
{
    internal static readonly List<string> Trace = new List<string>();
}
public static class ChunkVisualStageBudgetTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
    private static AarisChunkVisualStage CreateStage(out GameObject[] roots, out Action update, int handle = 0)
    {
        var stage = new AarisChunkVisualStage();
        stage.gameObject.scene = new Scene { handle = handle };
        roots = new GameObject[11];
        for (int i = 0; i < roots.Length; i++)
        {
            roots[i] = new GameObject(i.ToString());
            roots[i].transform.position = new Vector3 { x = i };
        }
        var type = stage.GetType();
        type.GetField("visualRoots", Private).SetValue(stage, roots);
        type.GetMethod("Awake", Private).Invoke(stage, null);
        update = (Action)Delegate.CreateDelegate(typeof(Action), stage, type.GetMethod("Update", Private));
        return stage;
    }
    private static void DestroyStage(AarisChunkVisualStage stage)
    {
        stage.GetType().GetMethod("OnDestroy", Private).Invoke(stage, null);
        Events.Trace.Clear();
        Time.unscaledTime = 0f;
    }
#if UNITY_ANDROID && !UNITY_EDITOR
    private static void CheckArrivalDuringRetirement(bool pressure)
    {
        var far = CreateStage(out var oldRoots, out var warm, 1);
        AarisMobileStreamingFrameGate.allow = true;
        far.SetFocus(default(Vector3), true);
        for (int i = 0; i < oldRoots.Length; i++) warm();
        Require(far.Ready, "departing district never became ready");
        var near = CreateStage(out var newRoots, out var enter, 2);
        near.SetFocus(new Vector3 { x = 8 }, true);
        far.BeginRetirement();
        Events.Trace.Clear();
        AarisMobileStreamingFrameGate.singleSlot = true;
        AarisAndroidMemoryPressure.RecentPressure = pressure;
        // The streamer (-95) polls retirement before stage Update (-94).
        // Repeated denials simulate a swipe interrupted by shots. Only
        // successful gate admissions should count towards either turn.
        for (int slot = 0; slot < 2 * oldRoots.Length; slot++)
        {
            for (int denied = 0; denied < 4; denied++)
            {
                AarisMobileStreamingFrameGate.allow = false;
                far.PrepareForUnload();
                enter();
            }
            AarisMobileStreamingFrameGate.allow = true;
            far.PrepareForUnload();
            enter();
            int arrived = Array.FindAll(newRoots, r => r.activeSelf).Length;
            int removed = Array.FindAll(oldRoots, r => !r.activeSelf).Length;
            if (slot == 0 || slot == 10)
                Console.WriteLine("pressure={0} slots={1} arrived={2} retired={3}",
                    pressure, slot + 1, arrived, removed);
            Require(arrived + removed == slot + 1, "missed or doubled a shared slot");
            int expected = pressure ? Math.Max(0, slot + 1 - oldRoots.Length) : (slot + 2) / 2;
            Require(arrived == expected, "remote teardown displaced a local activation or missed memory priority");
            if (slot == 0 && !pressure)
                Require(newRoots[8].activeSelf && oldRoots[10].activeSelf, "nearest building must arrive first");
        }
        Require(near.Ready && far.PrepareForUnload(), "arrival or retirement starved");
        AarisAndroidMemoryPressure.RecentPressure = false;
        AarisMobileStreamingFrameGate.singleSlot = false;
        AarisMobileStreamingFrameGate.allow = true;
        DestroyStage(near);
        DestroyStage(far);
    }

    private static void CheckArrivalPriority()
    {
        var early = CreateStage(out var background, out var warm, 1);
        var arrival = CreateStage(out var nearby, out var enter, 2);
        early.SetFocus(default(Vector3), false);
        arrival.SetFocus(new Vector3 { x = 10 }, true);
        // The older district gets Update first, long past the prefetch deadline.
        Time.unscaledTime = 2f;
        AarisMobileStreamingFrameGate.singleSlot = true;
        int before = AarisMobileStreamingFrameGate.requests;
        for (int i = 0; i < nearby.Length; i++)
        {
            AarisMobileStreamingFrameGate.allow = true;
            warm();
            enter();
        }
        AarisMobileStreamingFrameGate.singleSlot = false;
        AarisMobileStreamingFrameGate.allow = true;
        Console.WriteLine("arrival requests={0} required active={1} background active={2}",
            AarisMobileStreamingFrameGate.requests - before,
            Array.FindAll(nearby, r => r.activeSelf).Length, Array.FindAll(background, r => r.activeSelf).Length);
        Require(arrival.Ready && !background[0].activeSelf && early.ActivationInterrupted &&
            AarisMobileStreamingFrameGate.requests - before == nearby.Length,
            "a speculative neighbour competed for the single arrival slot");
        warm();
        Require(background[0].activeSelf, "completed district kept the slot");
        arrival.BeginRetirement();
        Require(!arrival.PrepareForUnload(), "retire one root");
        warm();
        Require(background[1].activeSelf, "retiring district held up the neighbouring stage");
        arrival.SetFocus(default(Vector3), true);
        warm();
        Require(!background[2].activeSelf, "return did not restore priority");
        arrival.isActiveAndEnabled = false;
        warm();
        Require(background[2].activeSelf, "disabled stage stranded the neighbour");
        DestroyStage(arrival);
        DestroyStage(early);
    }

    private static void CheckPressure(bool thermal, bool enter)
    {
        var stage = CreateStage(out var roots, out var update);
        stage.SetFocus(new Vector3(), false);
        AarisMobileStreamingFrameGate.allow = true;
        update();
        Require(string.Join(",", Events.Trace) == "0+,0 detail", "initial speculative detail");
        Events.Trace.Clear();
        int before = AarisMobileStreamingFrameGate.requests;
        AarisAndroidMemoryPressure.RecentPressure = !thermal;
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = thermal;
        for (int frame = 0; frame < 60; frame++)
        {
            Time.unscaledTime = 1f + frame / 30f;
            update();
        }
        int requests = AarisMobileStreamingFrameGate.requests - before;
        Console.WriteLine("thermal={0} enter={1} held claims={2} activations={3}",
            thermal, enter, requests, Events.Trace.Count / 2);
        Require(requests == 0 && Events.Trace.Count == 0 && !stage.Ready && roots[0].activeSelf,
            "pressure allowed expired speculative work or changed live detail");
        if (enter) stage.SetFocus(new Vector3 { x = 10 }, true);
        else
        {
            AarisAndroidMemoryPressure.RecentPressure = false;
            AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = false;
        }
        update();
        Require(string.Join(",", Events.Trace) == (enter ? "10+,10 detail" : "1+,1 detail"),
            "required entry or recovery did not resume nearest detail");
        for (int i = 2; i < roots.Length; i++) update();
        Require(stage.Ready && stage.ActivationInterrupted, "resumed stage starved or lost its hold");
        DestroyStage(stage);
        AarisAndroidMemoryPressure.RecentPressure = false;
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = false;
    }
#endif
    public static int Main(string[] args)
    {
        bool baseline = Array.IndexOf(args, "--baseline") >= 0;
        var stage = CreateStage(out var roots, out var update);
        stage.SetFocus(new Vector3 { x = 7 }, true);

        Require(Transform.reads == 0, "position reads stacked onto scene integration");
        GameObject.reads = 0;
        for (int i = 0; i < 30; i++) update();
        int denied = GameObject.reads;
        Require(Events.Trace.Count == 0, "denied work changed the scene");
        Require(!stage.ActivationInterrupted, "normal gate pacing invalidated load timing");
        AarisMobileStreamingFrameGate.allow = true;
        int before = AarisMobileStreamingFrameGate.requests;
#if UNITY_ANDROID && !UNITY_EDITOR
        AarisMobileStreamingFrameGate.DistrictPrefetchHeld = true;
        stage.SetFocus(new Vector3 { x = 7 }, false);
        Time.unscaledTime = 5f;
        for (int i = 0; i < 60; i++) update();
        Require(AarisMobileStreamingFrameGate.requests == before && Events.Trace.Count == 0,
            "An expired speculative stage claimed native work during pressure");
#endif
        stage.BeginRetirement();
        for (int i = 0; i < 20; i++) update();
        Require(stage.IsRetiring && !stage.Ready && Events.Trace.Count == 0 &&
            AarisMobileStreamingFrameGate.requests == before, "late scene built after departure");
        Require(stage.PrepareForUnload(), "cold scene should need no root retirements");
        Require(Transform.reads == 0, "denied, sleeping or retiring stage read positions");
        stage.SetFocus(new Vector3 { x = 7 }, true);
        GameObject.reads = 0;
        update();
        Require(string.Join(",", Events.Trace) == "7+,7 detail", "nearest or detail handoff");
        stage.BeginRetirement();
        update();
        Require(string.Join(",", Events.Trace) == "7+,7 detail", "standby touched a live root");
        stage.SetFocus(new Vector3 { x = 1 }, false);
        AarisMobileStreamingFrameGate.DistrictPrefetchHeld = false;
        Events.Trace.Clear();
        for (int i = 1; i < roots.Length; i++) update();
        Console.WriteLine("activation position reads={0}, activeSelf reads={1}", Transform.reads, GameObject.reads);
        Require(string.Join(",", Events.Trace) ==
            "1+,1 detail,0+,0 detail,2+,2 detail,3+,3 detail,4+,4 detail,5+,5 detail,6+,6 detail,8+,8 detail,9+,9 detail,10+,10 detail",
            "focus change, equal-distance tie or proxy order");
        if (!baseline)
        {
            Require(Transform.reads == roots.Length, "static detail positions read repeatedly");
            Require(GameObject.reads <= 67, "noncompetitive candidates queried activeSelf");
        }
        Require(stage.Ready, "stage did not finish");
        GameObject.reads = 0;
        Events.Trace.Clear();
        AarisMobileStreamingFrameGate.allow = false;
        Require(!stage.PrepareForUnload() && Events.Trace.Count == 0, "denied retirement");
        AarisMobileStreamingFrameGate.allow = true;
        for (int i = roots.Length - 1; i >= 0; i--)
        {
            Events.Trace.Clear();
            stage.BeginRetirement();
            Require(!stage.PrepareForUnload(), "more than one retirement per step");
            Require(string.Join(",", Events.Trace) == i + " proxy," + i + "-", "retirement order");
        }
        Require(stage.PrepareForUnload(), "unload never finished");
        int retirement = GameObject.reads;
        stage.SetFocus(new Vector3 { x = 4 }, true);
        Events.Trace.Clear();
        update();
        Require(string.Join(",", Events.Trace) == "4+,4 detail", "return during unload");
        if (!baseline) Require(Transform.reads == roots.Length, "re-entry discarded unchanged poses");
        Events.Trace.Clear();
        Require(!stage.PrepareForUnload() && string.Join(",", Events.Trace) == "4 proxy,4-",
            "new retirement did not restart at the end");
        Console.WriteLine("gate-denied reads={0}, retirement reads={1}", denied, retirement);
        Require(denied == (baseline ? 330 : 0) && retirement == (baseline ? 78 : 12),
            "unexpected property-read budget");
#if UNITY_ANDROID && !UNITY_EDITOR
        DestroyStage(stage);
        AarisMobileStreamingFrameGate.DistrictPrefetchHeld = false;
        CheckArrivalPriority();
        CheckArrivalDuringRetirement(false);
        CheckArrivalDuringRetirement(true);
        var panning = CreateStage(out var details, out var tick);
        panning.SetFocus(default(Vector3), false);
        AarisMobileStreamingFrameGate.ViewChanging = true;
        Time.unscaledTime = 3f;
        int attempts = AarisMobileStreamingFrameGate.requests;
        for (int frame = 0; frame < 60; frame++) tick();
        Require(AarisMobileStreamingFrameGate.requests == attempts && panning.ActivationInterrupted &&
            !details[0].activeSelf, "expired distant visuals consumed a turn");
        panning.SetFocus(default(Vector3), true);
        tick();
        Require(details[0].activeSelf, "turn held up required detail");
        AarisMobileStreamingFrameGate.ViewChanging = false;
        DestroyStage(panning);
        foreach (bool thermal in new[] { false, true })
            foreach (bool enter in new[] { false, true })
                CheckPressure(thermal, enter);
#endif
        return 0;
    }
}
