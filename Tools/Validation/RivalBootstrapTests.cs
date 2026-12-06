using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Aaris.MapReview;

namespace UnityEngine
{
    public class Object { }
    public class Transform : Object { }
    public class GameObject : Object
    {
        public T GetComponentInChildren<T>(bool includeInactive) where T : class { return null; }
    }
    public class AudioClip : Object { }
    public class TextAsset : Object { }
    public class AnimationClip : Object { public bool legacy; public bool humanMotion = true; public float length = 1f; }
    public class Avatar : Object { public bool isValid = true, isHuman = true; }
    public class Animator : Object { public Avatar avatar; }
    public class WaitForSecondsRealtime
    {
        public readonly float waitTime;
        public WaitForSecondsRealtime(float seconds) { waitTime = seconds; }
    }
    public class AsyncOperation { public bool isDone; public int priority; }
    public sealed class ResourceRequest : AsyncOperation
    {
        internal int createdFrame;
        internal Object completedAsset;
        public Object asset;
    }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType type) { }
    }
    public static class Time
    {
        public static int frameCount;
        public static float unscaledDeltaTime, unscaledTime, timeScale = 1f;
    }
    public static class Application { public static int targetFrameRate = 30; }
    public struct RefreshRate { public double value; }
    public struct Resolution { public RefreshRate refreshRateRatio; }
    public static class Screen
    {
        public static Resolution resolution;
        public static Resolution currentResolution { get { return resolution; } }
    }
    public static class SystemInfo
    {
        public static int ram = 4096;
        public static string gpu = "Adreno (TM) 610";
        public static int systemMemorySize { get { return ram; } }
        public static string graphicsDeviceName { get { return gpu; } }
    }
    public static class Debug
    {
        public static void LogWarning(string message) { Resources.warnings++; }
    }
    public static class Resources
    {
        public static readonly List<ResourceRequest> pending = new List<ResourceRequest>();
        public static readonly List<int> requestFrames = new List<int>();
        public static int requests, prefabRequests, inspections, avatars, clipReads, warnings;
        public static int prefabFailures;
        public static bool missingAsyncClips, missingPrimaryClips;
        public static void Reset()
        {
            pending.Clear(); requestFrames.Clear();
            requests = prefabRequests = inspections = avatars = clipReads = warnings = 0;
            prefabFailures = 0; missingAsyncClips = missingPrimaryClips = false;
        }
        public static void RequireNativeAdmission(string boundary)
        {
            var field = typeof(AarisMobileStreamingFrameGate).GetField("claimedFrame", BindingFlags.NonPublic | BindingFlags.Static);
            if ((int)field.GetValue(null) != Time.frameCount)
                throw new Exception("Native boundary lacked actual frame admission: " + boundary);
            if (AarisMobileStreamingFrameGate.IsInteractionFrame)
                throw new Exception("Native boundary crossed an interaction fence: " + boundary);
            foreach (ResourceRequest request in pending)
                if (!request.isDone)
                    throw new Exception("Native boundary overlapped an unfinished import: " + boundary);
        }
        public static ResourceRequest LoadAsync<T>(string path) where T : Object
        {
            RequireNativeAdmission("async " + path);
            requests++;
            requestFrames.Add(Time.frameCount);
            Object loaded = null;
            if (typeof(T) == typeof(GameObject))
            {
                prefabRequests++;
                if (prefabRequests > prefabFailures) loaded = new GameObject();
            }
            else if (typeof(T) == typeof(AnimationClip) && !missingAsyncClips)
                loaded = new AnimationClip();
            var result = new ResourceRequest { createdFrame = Time.frameCount, completedAsset = loaded };
            pending.Add(result);
            return result;
        }
        public static T[] LoadAll<T>(string path) where T : Object
        {
            RequireNativeAdmission("subassets " + path);
            if (typeof(T) == typeof(Avatar))
            {
                avatars++;
                return new[] { (T)(Object)new Avatar() };
            }
            if (typeof(T) == typeof(AnimationClip))
            {
                clipReads++;
                if (missingPrimaryClips && path.Contains("Primary/Animations")) return new T[0];
                return new[] { (T)(Object)new AnimationClip() };
            }
            return new T[0];
        }
        public static void CompletePreviousFrameRequests()
        {
            foreach (ResourceRequest request in pending)
                if (!request.isDone && request.createdFrame < Time.frameCount)
                { request.isDone = true; request.asset = request.completedAsset; }
        }
    }
}

namespace Aaris.MapReview
{
    internal static class AarisAndroidThermalGovernor
    {
        internal static bool SuspendSpeculativePrefetch, ModerateThermalPressure;
    }
    internal static class AarisMobileRuntime { /* GPU_POLICY */ }
    internal sealed class AarisOfflineHealth { internal bool IsDead; }
    internal sealed class AarisOfflineMatchEnd { internal bool IsFinished; }
    internal sealed class AarisOfflineDrop { internal bool HasLanded = true; }

    // Only Unity objects/resource completion and heavyweight native boundaries
    // are fixtures. The coroutine, routing, clip validation/resolution and the
    // entire admission gate are copied verbatim from the selected source.
    internal sealed class RivalBootstrapProbe
    {
        internal bool isActiveAndEnabled = true;
        internal Transform player = new Transform();
        internal AarisOfflineHealth playerHealth = new AarisOfflineHealth();
        internal AarisOfflineMatchEnd matchEnd = new AarisOfflineMatchEnd();
        internal AarisOfflineDrop drop = new AarisOfflineDrop();
        private GameObject prewarmedRivalPrefab, rivalPrefab;
        private string prewarmedRivalPath;
        private bool rivalVisualPrewarmComplete, rivalAssetsResolved;
        private AnimationClip prewarmedRivalIdle, prewarmedRivalRun, rivalIdle, rivalRun;
        private Avatar rivalAvatar;
        /* PREFAB_PATHS */
        /* PRODUCTION_METHODS */

        private static bool HasRenderableRivalPrefab(GameObject candidate)
        {
            if (candidate == null) return false;
            Resources.RequireNativeAdmission("prefab renderer validation");
            Resources.inspections++;
            return true;
        }
        internal IEnumerator Start() { return PrewarmRivalVisuals(); }
        internal bool Complete { get { return rivalVisualPrewarmComplete; } }
        internal bool Resolved { get { return rivalAssetsResolved; } }
        internal bool Ready { get { return rivalPrefab != null && rivalAvatar != null && rivalIdle != null && rivalRun != null; } }
    }
}

internal static class RivalBootstrapTests
{
    private static int checks, failures;
    private static void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    }
    private sealed class Driver : IDisposable
    {
        internal readonly RivalBootstrapProbe owner;
        private readonly IEnumerator routine;
        private object yielded;
        private float waitUntil;
        private int frame;
        internal double gpuMs = 40d;
        internal bool finished;
        internal Driver(RivalBootstrapProbe actor)
        {
            owner = actor; routine = actor.Start();
        }
        internal void Frame(bool protectInput = false)
        {
            Time.frameCount = ++frame;
            Time.unscaledTime = frame * .04f;
            Time.unscaledDeltaTime = .04f;
            AarisMobileStreamingFrameGate.BeginBudgetFrame();
            AarisMobileStreamingFrameGate.ObserveFrameTiming(12d, gpuMs, (ulong)frame);
            Resources.CompletePreviousFrameRequests();
            if (protectInput)
                AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Shot, 0);
            if (finished || Time.unscaledTime < waitUntil) return;
            var request = yielded as ResourceRequest;
            if (request != null && !request.isDone) return;
            if (!routine.MoveNext()) { finished = true; return; }
            yielded = routine.Current;
            var wait = yielded as WaitForSecondsRealtime;
            waitUntil = wait == null ? 0f : Time.unscaledTime + wait.waitTime;
        }
        internal void Pump(int frames, bool protectInput = false)
        {
            for (int i = 0; i < frames; i++) Frame(protectInput);
        }
        public void Dispose() { (routine as IDisposable)?.Dispose(); }
    }
    private static RivalBootstrapProbe Configure()
    {
        typeof(AarisMobileStreamingFrameGate).GetMethod("Reset", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
        Resources.Reset();
        Time.frameCount = 0; Time.unscaledTime = 0f; Time.unscaledDeltaTime = .04f; Time.timeScale = 1f;
        SystemInfo.ram = 4096; SystemInfo.gpu = "Adreno (TM) 610";
        Application.targetFrameRate = 30;
        Screen.resolution = new Resolution { refreshRateRatio = new RefreshRate { value = 60d } };
        AarisAndroidThermalGovernor.SuspendSpeculativePrefetch = false;
        AarisAndroidThermalGovernor.ModerateThermalPressure = false;
        return new RivalBootstrapProbe();
    }
    private static void Completion(string label, bool headroom, bool noDrop = false, bool fallback = false)
    {
        var owner = Configure();
        if (noDrop) owner.drop = null;
        if (fallback)
        { Resources.prefabFailures = 2; Resources.missingAsyncClips = true; Resources.missingPrimaryClips = true; }
        using (var driver = new Driver(owner))
        {
            driver.gpuMs = headroom ? 12d : 40d;
            driver.Pump(600);
            Check(driver.finished && owner.Complete && owner.Resolved && owner.Ready, label + " completes actual bootstrap");
            Check(Resources.requests == (fallback ? 5 : 3) && Resources.inspections == 1 && Resources.avatars == 1,
                label + " retains prefab/clip request and validation/avatar boundaries");
            Check(Resources.clipReads == (fallback ? 4 : 0), label + " retains actual primary/fallback clip resolution");
            Console.WriteLine("BOOTSTRAP_OBSERVED " + label + " requests=" + Resources.requests +
                " inspections=" + Resources.inspections + " avatarReads=" + Resources.avatars +
                " clipReads=" + Resources.clipReads + " complete=" + owner.Complete);
        }
    }
    private static void OptionalStates()
    {
        foreach (string state in new[] { "airborne", "dead", "paused", "finished", "disabled", "no-player", "no-health", "no-match" })
        {
            var owner = Configure();
            if (state == "airborne") owner.drop.HasLanded = false;
            if (state == "dead") owner.playerHealth.IsDead = true;
            if (state == "paused") Time.timeScale = 0f;
            if (state == "finished") owner.matchEnd.IsFinished = true;
            if (state == "disabled") owner.isActiveAndEnabled = false;
            if (state == "no-player") owner.player = null;
            if (state == "no-health") owner.playerHealth = null;
            if (state == "no-match") owner.matchEnd = null;
            using (var driver = new Driver(owner))
            {
                driver.Pump(300);
                Check(!owner.Complete && Resources.requests == 0, state + " prewarm remains optional under fresh GPU pressure");
            }
        }
    }
    private static void LandingTransition()
    {
        var owner = Configure(); owner.drop.HasLanded = false;
        using (var driver = new Driver(owner))
        {
            driver.Pump(150);
            Check(Resources.requests == 0, "airborne startup does not borrow required admission");
            owner.drop.HasLanded = true;
            driver.Pump(450);
            Check(owner.Complete && owner.Ready && Resources.requests == 3,
                "same pending coroutine resumes on actual landing without duplicate requests");
        }
    }
    private static void DeathAndRecovery()
    {
        var owner = Configure();
        using (var driver = new Driver(owner))
        {
            for (int i = 0; i < 200 && Resources.requests == 0; i++) driver.Frame();
            bool began = Resources.requests == 1;
            owner.playerHealth.IsDead = true;
            driver.Pump(150);
            Check(began && Resources.requests == 1 && Resources.inspections == 0 && !owner.Complete,
                "death after first import revokes required native validation and retains the loaded candidate");
            owner.playerHealth.IsDead = false;
            driver.Pump(450);
            Check(owner.Complete && owner.Ready && Resources.requests == 3,
                "restored live authority resumes existing coroutine without repeating the imported prefab");
        }
    }
    private static void NativeAndInputFences()
    {
        var owner = Configure();
        var essential = new ResourceRequest();
        AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(essential);
        using (var driver = new Driver(owner))
        {
            driver.Pump(150);
            Check(Resources.requests == 0, "required bootstrap respects active essential import");
            essential.isDone = true;
            driver.Frame();
            Check(Resources.requests == 0, "required bootstrap respects observed essential completion frame");
            driver.Pump(150, true);
            Check(Resources.requests == 0, "expired required retry respects every protected shot frame");
            driver.Pump(450);
            Check(owner.Complete && owner.Ready, "actual bootstrap resumes after native and input fences clear");
        }
    }
    public static int Main()
    {
        try
        {
            Completion("headroom-control", true);
            Completion("landed-pressure", false);
            Completion("no-drop-pressure", false, true);
            Completion("fallback-pressure", false, false, true);
            OptionalStates(); LandingTransition(); DeathAndRecovery(); NativeAndInputFences();
        }
        catch (Exception error) { failures++; Console.WriteLine("FAIL fixture exception: " + error); }
        Console.WriteLine("RIVAL_BOOTSTRAP_CHECKS=" + checks + " FAILURES=" + failures);
        Console.WriteLine("Actual production coroutine and admission gate with controlled resource completion. " +
            "No Unity native asset duration, Android driver, frame-time benefit or device performance measured.");
        return failures == 0 ? 0 : 1;
    }
}
