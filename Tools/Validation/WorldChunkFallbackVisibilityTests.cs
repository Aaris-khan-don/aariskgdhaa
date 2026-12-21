// Controlled Unity API substitute around the EXACT production component.
// Tests event-driven silhouette residency without requiring Unity Editor.
// Native Unity render/visibility, occlusion and APK testing remain mandatory.
using System;
using System.Collections.Generic;
using System.Reflection;
using Aaris.MapReview;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;

namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DisallowMultipleComponent : Attribute { }
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SerializeField : Attribute { }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }
    public class MonoBehaviour { public bool isActiveAndEnabled = true; }
    public class Transform { public Vector3 position; }
    public class Camera
    {
        public Transform transform = new Transform();
        public bool isActiveAndEnabled = true;
        public float fieldOfView = 60, aspect = 1.8f;
        public bool orthographic;
        public float facing = 1, offset;
    }
    public struct Plane { public Vector3 normal; public float distance; }
    public static class Mathf { public static float Abs(float v) => Math.Abs(v); }
    public static class GeometryUtility
    {
        public static int tests;
        // A one-dimensional slice of the view. Move its near edge or
        // reverse its normal without moving the camera.
        public static void CalculateFrustumPlanes(Camera view, Plane[] planes)
        {
            for (int i = 0; i < 6; ++i)
                planes[i] = new Plane { normal = new Vector3 { x = view.facing }, distance = view.offset };
        }
        public static bool TestPlanesAABB(Plane[] planes, Bounds bounds)
        {
            tests++;
            foreach (Plane p in planes)
                if (p.normal.x * bounds.nearest + p.distance < 0) return false;
            return true;
        }
    }
    public struct Vector3
    {
        public float x;
        public float sqrMagnitude => x * x;
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3 { x = a.x - b.x };
    }
    public struct Bounds
    {
        public float nearest;
        public float SqrDistance(Vector3 eye)
        {
            float dx = Math.Max(0, nearest - eye.x);
            return dx * dx;
        }
    }
    public sealed class Renderer
    {
        public bool forceRenderingOff;
        public Bounds bounds;
        private bool visible = true;
        public int reads;
        public bool enabled
        {
            get { reads++; return visible; }
            set { visible = value; }
        }
    }
}

namespace UnityEngine.Rendering
{
    public struct ScriptableRenderContext { }
    public static class RenderPipelineManager
    {
        public static event Action<ScriptableRenderContext, Camera> beginCameraRendering;
        public static int Subscribers => beginCameraRendering == null ? 0 : beginCameraRendering.GetInvocationList().Length;
        public static void Render(Camera view)
        {
            if (beginCameraRendering != null) beginCameraRendering(new ScriptableRenderContext(), view);
        }
    }
}

namespace UnityEngine.SceneManagement
{
    public enum LoadSceneMode { Additive }
    public struct Scene
    {
        public string path;
        public bool isLoaded;
        public int handle;
    }
    public static class SceneManager
    {
        private static readonly List<Scene> loaded = new List<Scene>();
        private static int nextHandle;
        public static event Action<Scene, LoadSceneMode> sceneLoaded;
        public static event Action<Scene> sceneUnloaded;
        public static int sceneCount { get { return loaded.Count; } }
        public static int loadSubscribers
        {
            get { return sceneLoaded == null ? 0 : sceneLoaded.GetInvocationList().Length; }
        }

        public static Scene GetSceneAt(int index) { return loaded[index]; }

        public static int RaiseLoad(string path, bool notify = true, Action<int> beforeNotify = null)
        {
            var scene = new Scene { path = path, isLoaded = true, handle = ++nextHandle };
            loaded.Add(scene);
            if (beforeNotify != null) beforeNotify(scene.handle);
            if (notify && sceneLoaded != null)
                sceneLoaded(scene, LoadSceneMode.Additive);
            return scene.handle;
        }
        public static void RaiseUnload(string path, bool pathKnown = true)
        {
            int index = loaded.FindIndex(s => s.path == path);
            if (index < 0) throw new Exception("Missing loaded fixture scene " + path);
            Scene scene = loaded[index];
            loaded.RemoveAt(index);
            scene.isLoaded = false;
            if (!pathKnown) scene.path = null;
            if (sceneUnloaded != null)
                sceneUnloaded(scene);
        }
        public static void Reset()
        {
            loaded.Clear();
            sceneLoaded = null;
            sceneUnloaded = null;
        }
    }
}

internal static class WorldChunkFallbackVisibilityTests
{
    private static int checks;
    private static void Assert(bool value, string reason)
    {
        checks++;
        if (!value) throw new Exception(reason);
    }
    private static void Set(object instance, string name, object value)
    {
        FieldInfo field = instance.GetType().GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null) throw new Exception("Missing production field " + name);
        field.SetValue(instance, value);
    }
    private static void Call(object instance, string name)
    {
        MethodInfo method = instance.GetType().GetMethod(name,
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (method == null) throw new Exception("Missing lifecycle " + name);
        method.Invoke(instance, null);
    }
    public static int Main()
    {
        const string target = "Assets/AarisWorld/Scenes/Chunks/Aaris_ForestLookout_Detail.unity";
        const string other = "Assets/Other_Detail.unity";

        SceneManager.Reset();
        var originalFar = new Renderer();
        var secondFar = new Renderer();
        var c = new AarisChunkFallbackVisibility();
        Set(c, "chunkScenePath", target);
        Set(c, "silhouetteRenderers", new [] { originalFar, secondFar, null });
        Call(c, "OnEnable");
        Assert(originalFar.enabled && secondFar.enabled, "Unloaded chunk has no silhouette");

        SceneManager.RaiseLoad(other);
        Assert(originalFar.enabled && secondFar.enabled, "Unrelated scene affected silhouette");
        SceneManager.RaiseLoad(target);
        Assert(!originalFar.enabled && !secondFar.enabled,
               "Loaded high-detail chunk duplicated distant LOD");
        SceneManager.RaiseUnload(other);
        Assert(!originalFar.enabled && !secondFar.enabled,
               "Unrelated unload changed full-detail visibility");
        SceneManager.RaiseUnload(target);
        Assert(originalFar.enabled && secondFar.enabled,
               "Scene unloading left a distant silhouette hole");

        SceneManager.RaiseLoad(target);
        Assert(!originalFar.enabled && !secondFar.enabled,
               "Full detail was not restored on reload");
        SceneManager.RaiseUnload(target, pathKnown: false);
        Assert(originalFar.enabled && secondFar.enabled,
               "Native unload invalidated Scene.path and hid last-LOD silhouette");

        SceneManager.RaiseLoad(target);
        Call(c, "OnDisable");
        Assert(originalFar.enabled && secondFar.enabled,
               "Disabling pilot manager erased original distant landmark");
        SceneManager.RaiseUnload(target);
        SceneManager.RaiseLoad(target);
        Assert(originalFar.enabled, "Disabled manager still subscribed to scene events");

        Call(c, "OnEnable");
        Assert(!originalFar.enabled && !secondFar.enabled,
               "Re-enabled manager failed to detect already loaded chunk");
        SceneManager.RaiseUnload(target);
        Assert(originalFar.enabled && secondFar.enabled,
               "Re-enabled manager missed unload event");
        Call(c, "OnDisable");

        SceneManager.Reset();
        c = new AarisChunkFallbackVisibility();
        var emergencySilhouette = new Renderer { enabled = false };
        Set(c, "silhouetteRenderers", new [] { emergencySilhouette });
        Call(c, "OnEnable");
        Assert(emergencySilhouette.enabled, "Missing scene path must fail visibly, not invisibly");
        Call(c, "OnDisable");

        SceneManager.Reset();
        SceneManager.RaiseLoad(target, notify: false);
        c = new AarisChunkFallbackVisibility();
        var alreadyLoaded = new Renderer();
        Set(c, "chunkScenePath", target);
        Set(c, "silhouetteRenderers", new [] { alreadyLoaded });
        Call(c, "OnEnable");
        Assert(!alreadyLoaded.enabled, "Cold enable duplicated a resident full-detail chunk");
        Call(c, "OnDisable");
        Assert(alreadyLoaded.enabled, "Disable must release distant renderer");

        SceneManager.Reset();
        // Mirror the production manifest: 94 distant building components
        // across 13 scene paths. An unrelated load must visit no renderers.
        var members = new AarisChunkFallbackVisibility[94];
        var silhouettes = new Renderer[members.Length];
        SceneManager.RaiseLoad(target + 0, notify: false);
        SceneManager.RaiseLoad(target + 0, notify: false);
        for (int i = 0; i < members.Length; i++)
        {
            members[i] = new AarisChunkFallbackVisibility();
            silhouettes[i] = new Renderer();
            Set(members[i], "chunkScenePath", target + (i % 13));
            Set(members[i], "silhouetteRenderers", new [] { silhouettes[i] });
            Call(members[i], "OnEnable");
        }
        Assert(SceneManager.loadSubscribers == 1, "One registration per building is expensive");
        int beforeUnrelated = silhouettes[1].reads;
        SceneManager.RaiseLoad(other);
        SceneManager.RaiseUnload(other, pathKnown: false);
        Assert(silhouettes[1].reads == beforeUnrelated, "Unrelated event touched skyline");
        SceneManager.RaiseUnload(target + 0, pathKnown: false);
        Assert(!silhouettes[0].enabled, "First of two unloads duplicated a visible building");
        SceneManager.RaiseUnload(target + 0, pathKnown: false);
        Assert(silhouettes[0].enabled, "Last unload failed exact handle handoff");
        beforeUnrelated = silhouettes[1].reads;
        SceneManager.RaiseLoad(target + 2);
        Assert(!silhouettes[2].enabled && silhouettes[1].reads == beforeUnrelated,
               "Loading district two affected a different district");
        foreach (var member in members) Call(member, "OnDisable");
        Assert(SceneManager.loadSubscribers == 0, "Last registration failed to unsubscribe");

        SceneManager.Reset();
        var staged = new AarisChunkFallbackVisibility[2];
        var stagedRenderers = new Renderer[2];
        for (int i = 0; i < staged.Length; i++)
        {
            staged[i] = new AarisChunkFallbackVisibility();
            stagedRenderers[i] = new Renderer();
            Set(staged[i], "chunkScenePath", target);
            Set(staged[i], "stagedVisualName", "Building" + i);
            Set(staged[i], "silhouetteRenderers", new [] { stagedRenderers[i] });
            Call(staged[i], "OnEnable");
        }
        // Empty staged instances have no effect on fallback ownership. Check
        // both callback orders, including an instance drained before unload.
        foreach (bool destroyFirst in new[] { true, false })
        {
            int reads = stagedRenderers[0].reads + stagedRenderers[1].reads;
            int passive = SceneManager.RaiseLoad(target, beforeNotify: handle =>
                AarisChunkFallbackVisibility.RegisterStagedScene(handle, new HashSet<string>()));
            Assert(stagedRenderers[0].reads + stagedRenderers[1].reads == reads,
                "Passive scene integration rechecked every silhouette");
            AarisChunkFallbackVisibility.SetStagedVisual(passive, "Building0", true);
            Assert(!stagedRenderers[0].enabled && stagedRenderers[1].enabled,
                "Passive handle was not tracked for first activation");
            AarisChunkFallbackVisibility.SetStagedVisual(passive, "Building0", false);
            Assert(stagedRenderers[0].enabled, "Draining the stage left a hole");
            reads = stagedRenderers[0].reads + stagedRenderers[1].reads;
            if (destroyFirst) AarisChunkFallbackVisibility.UnregisterStagedScene(passive);
            SceneManager.RaiseUnload(target, pathKnown: false);
            if (!destroyFirst) AarisChunkFallbackVisibility.UnregisterStagedScene(passive);
            Assert(stagedRenderers[0].reads + stagedRenderers[1].reads == reads,
                "Empty stage teardown repeated the completed handoff");
        }

        // A second copy of the same scene can be waiting on its first root.
        int empty = SceneManager.RaiseLoad(target, beforeNotify: handle =>
            AarisChunkFallbackVisibility.RegisterStagedScene(handle, new HashSet<string>()));
        int seeded = SceneManager.RaiseLoad(target, beforeNotify: handle =>
            AarisChunkFallbackVisibility.RegisterStagedScene(handle, new HashSet<string> { "Building1" }));
        Assert(stagedRenderers[0].enabled && !stagedRenderers[1].enabled,
            "Initially active detail duplicated its fallback");
        AarisChunkFallbackVisibility.UnregisterStagedScene(empty);
        SceneManager.RaiseUnload(target, pathKnown: false);
        Assert(!stagedRenderers[1].enabled, "Empty unload uncovered detail from another instance");
        SceneManager.RaiseUnload(target, pathKnown: false);
        AarisChunkFallbackVisibility.UnregisterStagedScene(seeded);
        Assert(stagedRenderers[1].enabled, "Unexpected unload lost a fallback");

        int stageHandle = SceneManager.RaiseLoad(target, beforeNotify: handle =>
            AarisChunkFallbackVisibility.RegisterStagedScene(handle, new HashSet<string>()));
        Assert(stagedRenderers[0].enabled && stagedRenderers[1].enabled,
               "Passive scene integration must keep both fallback silhouettes");
        AarisChunkFallbackVisibility.SetStagedVisual(stageHandle, "Building0", true);
        Assert(!stagedRenderers[0].enabled && stagedRenderers[1].enabled,
               "First ready building must not change a different building's silhouette");
        AarisChunkFallbackVisibility.SetStagedVisual(stageHandle, "Building1", true);
        AarisChunkFallbackVisibility.SetStagedVisual(stageHandle, "Building0", false);
        Assert(stagedRenderers[0].enabled && !stagedRenderers[1].enabled,
               "Retiring one detail root must restore its fallback");
        AarisChunkFallbackVisibility.UnregisterStagedScene(stageHandle);
        SceneManager.RaiseUnload(target, pathKnown: false);
        Assert(stagedRenderers[0].enabled && stagedRenderers[1].enabled,
               "Retiring the staged scene must restore every silhouette");
#if UNITY_6000_0_OR_NEWER
        var single = new AarisChunkFallbackVisibility();
        var distant = new Renderer { bounds = new Bounds { nearest = 810f } };
        Set(single, "chunkScenePath", target);
        Set(single, "silhouetteRenderers", new [] { distant });
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        Call(single, "OnEnable");
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        Assert(distant.enabled && distant.forceRenderingOff, "A late single fallback escaped the distance limit");
        SceneManager.RaiseLoad(target);
        AarisChunkHlodGroup.LimitDistantProxies(false, default(Vector3));
        Assert(!distant.enabled && !distant.forceRenderingOff, "Zoom revealed a duplicated building");
        SceneManager.RaiseUnload(target);
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        AarisChunkHlodGroup.LimitDistantProxies(true, new Vector3 { x = 80 });
        Assert(distant.enabled && distant.forceRenderingOff, "Single fallback flickered at the boundary");
        AarisChunkHlodGroup.LimitDistantProxies(true, new Vector3 { x = 145 });
        Assert(!distant.forceRenderingOff, "Approach left a single building invisible");
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        Call(single, "OnDisable");
        Assert(distant.enabled && !distant.forceRenderingOff, "Single fallback stayed excluded on disable");
        distant.forceRenderingOff = true;
        Call(single, "OnEnable");
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        Call(single, "OnDisable");
        Assert(distant.forceRenderingOff, "Disabled fallback overwrote another renderer owner");
        AarisChunkHlodGroup.LimitDistantProxies(false, default(Vector3));

        var group = new AarisChunkHlodGroup();
        var proxy = new Renderer { bounds = new Bounds { nearest = 800f } };
        Set(group, "proxy", proxy);
        Set(group, "members", staged);
        Call(group, "OnEnable");
        Assert(proxy.enabled && !stagedRenderers[0].enabled && !stagedRenderers[1].enabled,
               "All-fallback group must submit only its combined proxy");
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        Assert(proxy.enabled && proxy.forceRenderingOff, "Far proxy must skip rendering without changing residency");
        AarisChunkHlodGroup.LimitDistantProxies(true, new Vector3 { x = 80 });
        Assert(proxy.forceRenderingOff, "Boundary jitter lifted a distant limit");
        AarisChunkHlodGroup.LimitDistantProxies(true, new Vector3 { x = 124 });
        Assert(!proxy.forceRenderingOff, "Approaching the nearest edge did not restore the group");
        AarisChunkHlodGroup.LimitDistantProxies(true, new Vector3 { x = 65 });
        Assert(!proxy.forceRenderingOff, "Reverse approach ignored the hysteresis band");
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        AarisChunkHlodGroup.LimitDistantProxies(false, default(Vector3));
        Assert(!proxy.forceRenderingOff, "Zoom or recovery left a district hidden");
        var lens = new Camera();
        var otherLens = new Camera { facing = -1 };
        AarisChunkHlodGroup.LimitOutsideView(lens);
        AarisChunkHlodGroup.LimitOutsideView(lens);
        Assert(RenderPipelineManager.Subscribers == 1, "Repeated pressure double-bound the camera");
        RenderPipelineManager.Render(lens);
        Assert(!proxy.forceRenderingOff, "Pressure deleted an on-screen building");
        RenderPipelineManager.Render(otherLens);
        Assert(!proxy.forceRenderingOff, "Warmup view changed the skyline");
        lens.facing = -1;
        RenderPipelineManager.Render(lens);
        Assert(proxy.forceRenderingOff, "Offscreen pressure limit lost");
        int scans = GeometryUtility.tests;
        for (int i = 0; i < 30; ++i)
        {
            lens.offset = i * .5f;
            RenderPipelineManager.Render(lens);
        }
        Assert(GeometryUtility.tests == scans, "Small camera jitter rescanned groups");
        lens.offset = 750;
        RenderPipelineManager.Render(lens);
        Assert(!proxy.forceRenderingOff, "Approaching edge did not reveal early");
        lens.offset = 0;
        RenderPipelineManager.Render(lens);
        Assert(proxy.forceRenderingOff, "Moving offscreen left a stale protected view");
        lens.facing = 1;
        RenderPipelineManager.Render(lens);
        Assert(!proxy.forceRenderingOff, "Turn in place did not restore the group before culling");
        AarisChunkHlodGroup.LimitOutsideView(otherLens);
        RenderPipelineManager.Render(otherLens);
        Assert(proxy.forceRenderingOff && RenderPipelineManager.Subscribers == 1, "Camera replacement failed");
        RenderPipelineManager.Render(lens);
        Assert(proxy.forceRenderingOff && RenderPipelineManager.Subscribers == 1,
               "An auxiliary view released the active gameplay camera's limit");
        // The gameplay camera can disappear between LateUpdate and culling.
        // The next camera must see the skyline even before another budget tick.
        otherLens.isActiveAndEnabled = false;
        RenderPipelineManager.Render(lens);
        Assert(!proxy.forceRenderingOff && !AarisChunkHlodGroup.Limited &&
               RenderPipelineManager.Subscribers == 0, "Inactive camera left a stale skyline exclusion");
        otherLens.isActiveAndEnabled = true;
        AarisChunkHlodGroup.LimitOutsideView(otherLens);
        RenderPipelineManager.Render(otherLens);
        Assert(proxy.forceRenderingOff && RenderPipelineManager.Subscribers == 1,
               "Could not resume exclusions on camera reactivation");
        otherLens.fieldOfView = 28;
        RenderPipelineManager.Render(otherLens);
        Assert(!proxy.forceRenderingOff && RenderPipelineManager.Subscribers == 0, "Late zoom kept exclusions");
        otherLens.fieldOfView = 60;
        AarisChunkHlodGroup.LimitOutsideView(otherLens);
        RenderPipelineManager.Render(otherLens);
        otherLens.offset = float.NaN;
        RenderPipelineManager.Render(otherLens);
        Assert(!proxy.forceRenderingOff && !AarisChunkHlodGroup.Limited, "Invalid planes did not fail open");
        AarisChunkHlodGroup.LimitOutsideView(lens);
        AarisChunkHlodGroup.LimitOutsideView(null);
        Assert(RenderPipelineManager.Subscribers == 0, "Lost camera retained callback");
        proxy.forceRenderingOff = true;
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        AarisChunkHlodGroup.LimitDistantProxies(false, default(Vector3));
        Assert(proxy.forceRenderingOff, "Overwrote an external renderer exclusion");
        proxy.forceRenderingOff = false;
        AarisChunkHlodGroup.LimitDistantProxies(true, default(Vector3));
        stageHandle = SceneManager.RaiseLoad(target, beforeNotify: handle =>
            AarisChunkFallbackVisibility.RegisterStagedScene(handle, new HashSet<string>()));
        AarisChunkFallbackVisibility.SetStagedVisual(stageHandle, "Building0", true);
        Assert(!proxy.enabled && !stagedRenderers[0].enabled && stagedRenderers[1].enabled,
               "First detail must expose the remaining individual silhouettes");
        int siblingReads = stagedRenderers[0].reads;
        AarisChunkFallbackVisibility.SetStagedVisual(stageHandle, "Building1", true);
        AarisChunkFallbackVisibility.SetStagedVisual(stageHandle, "Building1", false);
        Assert(stagedRenderers[0].reads == siblingReads && stagedRenderers[1].enabled,
               "Mixed-to-mixed transitions must leave unrelated renderers untouched");
        SceneManager.RaiseUnload(target, pathKnown: false);
        Assert(proxy.enabled && !stagedRenderers[0].enabled && !stagedRenderers[1].enabled,
               "Final retirement must reinstate the combined proxy");
        AarisChunkFallbackVisibility.UnregisterStagedScene(stageHandle);
        Call(group, "OnDisable");
        Assert(!proxy.enabled && !proxy.forceRenderingOff && stagedRenderers[0].enabled && stagedRenderers[1].enabled,
               "Unbinding must release individual silhouettes");
#endif
        foreach (var member in staged) Call(member, "OnDisable");

        Console.WriteLine("WORLD_CHUNK_FALLBACK_RUNTIME_PASS checks=" + checks);
        Console.WriteLine("Controlled API fixture only; no native Unity FPS or render screenshot claim.");
        return 0;
    }
}
