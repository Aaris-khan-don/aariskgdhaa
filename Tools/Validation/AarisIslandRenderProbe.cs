// Copy into Assets/AarisWorld/Editor in a disposable hydrated project.
// Run with a graphics device and -batchmode -executeMethod AarisIslandRenderProbe.Run.
#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Aaris.MapReview;

public static class AarisIslandRenderProbe
{
    private const string Scene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
    private static Camera view;
    private static Terrain[] tiles;
    private static UniversalRenderPipelineAsset pipeline;
    private static Vector3 start;
    private static Quaternion rotation;
    private static int sample;
    private static float previousShadowDistance, previousLodBias;
    private static Renderer[] proxies;
    private static Action<bool, Vector3> limit;
    private static string output;
    private static string[] cases = { "critical", "limited" };
    private static bool forest, severe, compareSingles, singlesActive, compareTreeLod;
    private static bool isolateFoliage, compareGrass, mobileDetails, compareCadence;
    private static bool compareGround, previousAsync;
    private static AarisDistantGrass meadow;
    private static float previousFade;
    private static AarisChunkFallbackVisibility[] singles;
    private static MethodInfo enableSingle, disableSingle;
    private static int warmedView = -1;

#if UNITY_EDITOR_LINUX
    // The isolated Linux Editor can return empty UnityStats even when the
    // camera rendered. GL_ARB_pipeline_statistics_query counts actual work
    // between the two markers on a direct (single graphics thread) context.
    private const string Lib = "libGL.so.1";
    [System.Runtime.InteropServices.DllImport(Lib)] private static extern IntPtr glGetString(uint name);
    [System.Runtime.InteropServices.DllImport(Lib)] private static extern void glGetQueryiv(uint target, uint name, out int value);
    [System.Runtime.InteropServices.DllImport(Lib)] private static extern void glGenQueries(int count, out uint id);
    [System.Runtime.InteropServices.DllImport(Lib)] private static extern void glBeginQuery(uint target, uint id);
    [System.Runtime.InteropServices.DllImport(Lib)] private static extern void glEndQuery(uint target);
    [System.Runtime.InteropServices.DllImport(Lib)] private static extern void glGetQueryObjectui64v(uint id, uint name, out ulong result);
    [System.Runtime.InteropServices.DllImport(Lib)] private static extern void glDeleteQueries(int count, ref uint id);
    private static readonly uint[] targets = { 0x82EF, 0x82F0, 0x82F4 };
    private static readonly uint[] ids = new uint[3];
    private static readonly ulong[] values = new ulong[3];

    private static void RenderForest(int pose, string mode)
    {
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.OpenGLCore ||
            glGetString(0x1F02) == IntPtr.Zero)
            throw new InvalidOperationException("Use Linux GLCore with -force-gfx-direct");
        int started = 0;
        try
        {
            foreach (uint target in targets)
            {
                glGetQueryiv(target, 0x8864, out int bits);
                glGetQueryiv(target, 0x8865, out int active);
                if (bits <= 0 || active != 0)
                    throw new InvalidOperationException("Pipeline query unavailable or already active");
                glGenQueries(1, out ids[started]);
                glBeginQuery(target, ids[started]);
                ++started;
            }
            view.Render();
        }
        finally
        {
            while (started > 0)
            {
                --started;
                glEndQuery(targets[started]);
                glGetQueryObjectui64v(ids[started], 0x8866, out values[started]);
                glDeleteQueries(1, ref ids[started]);
            }
        }
        if (values[0] == 0 || values[1] == 0 || values[2] == 0)
            throw new InvalidOperationException("Empty OpenGL counters");
        Debug.Log($"ISLAND_FOREST pose={pose} mode={mode} primitives={values[0]} vertex={values[1]} fragment={values[2]}");
    }
#endif

    public static void Run()
    {
        output = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_OUT");
        if (!Application.isBatchMode || string.IsNullOrEmpty(output) || Directory.Exists(output) ||
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            throw new InvalidOperationException("Use an isolated graphical batch and a fresh output directory");
        string grass = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_GRASS");
        compareGrass = grass == "1";
        mobileDetails = grass == "mobile";
        isolateFoliage = mobileDetails || compareGrass || Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_FOLIAGE") == "1";
        compareTreeLod = isolateFoliage || Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_TREE_LOD") == "1";
        compareSingles = !compareTreeLod && Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_SINGLES") == "1";
        severe = compareTreeLod || compareSingles || Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_SEVERE") == "1";
        forest = severe || Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_FOREST") == "1";
        compareCadence = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_CADENCE") == "1";
        compareGround = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_GROUND") == "1";
        if (compareGround)
        {
            if (forest || compareCadence) throw new InvalidOperationException("Run the ground comparison on its own");
            forest = true;
            cases = new[] { "unlisted", "limited", "regular", "compact", "scaled", "repeat" };
        }
        else if (compareCadence)
        {
            if (severe) throw new InvalidOperationException("Run the cadence comparison on its own");
            forest = true;
            cases = new[] { "normal", "busy", "recovered" };
        }
        else if (mobileDetails) cases = new[] { "busyOld", "busy16", "busyRepeat", "criticalOld", "critical12", "criticalRepeat" };
        else if (compareGrass) cases = new[] { "base", "grass24", "grass20", "grass16", "thinGrass", "baseAgain" };
        else if (isolateFoliage) cases = new[] { "base", "noGrass", "noTrees", "nearTrees", "thinGrass", "baseAgain" };
        else if (compareTreeLod) cases = new[] { "base", "middle", "low", "baseAgain" };
        else if (compareSingles) cases = new[] { "groups", "singles", "groupsAgain", "singlesAgain" };
        else if (severe) cases = new[] { "severe", "limited", "reference", "limitedAgain" };
        else if (forest) cases = new[] { "temporary", "wide", "critical", "lod", "grass", "terrain", "repeat" };
        Directory.CreateDirectory(output);
        EditorSceneManager.OpenScene(Scene);
        var main = Camera.main;
        start = main.transform.position;
        rotation = main.transform.rotation;
        view = new GameObject("Island comparison camera").AddComponent<Camera>();
        view.enabled = false;
        view.fieldOfView = 60f;
        view.clearFlags = CameraClearFlags.Skybox;
        view.aspect = 640f / 360f;
        view.nearClipPlane = .15f;
        view.targetTexture = RenderTexture.GetTemporary(640, 360, 24, RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.sRGB, 1);
        tiles = Terrain.activeTerrains;
        if (tiles.Length != 4) throw new InvalidOperationException("Expected four terrains");
        if (compareGround || compareCadence)
        {
            previousAsync = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            previousFade = Shader.GetGlobalFloat("_AarisGrassInvRangeSq");
            meadow = Aaris.MapReview.Editor.AarisDistantGrassBake.Prepare(EditorSceneManager.GetActiveScene());
            if (!meadow || !SystemInfo.supportsInstancing) throw new InvalidOperationException("Grass layer unavailable");
            typeof(AarisDistantGrass).GetMethod("OnEnable", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(meadow, null);
        }
        pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
        previousShadowDistance = pipeline.shadowDistance;
        previousLodBias = QualitySettings.lodBias;
        pipeline.shadowDistance = 0f;
        // Retain the Editor's HDR intermediate on GLCore. The single-sample
        // color target matches the existing software-reference camera.
        QualitySettings.lodBias = .5f;
        // Model the play-mode fallback at rest with no additive details.
        var bind = typeof(AarisChunkHlodGroup).GetMethod("OnEnable", BindingFlags.NonPublic | BindingFlags.Instance);
        var groups = UnityEngine.Object.FindObjectsByType<AarisChunkHlodGroup>(FindObjectsSortMode.None);
        if (groups.Length == 0) throw new InvalidOperationException("Missing HLOD groups");
        var field = typeof(AarisChunkHlodGroup).GetField("proxy", BindingFlags.NonPublic | BindingFlags.Instance);
        proxies = new Renderer[groups.Length];
        for (int i = 0; i < groups.Length; ++i)
        {
            bind.Invoke(groups[i], null);
            proxies[i] = (Renderer)field.GetValue(groups[i]);
        }
        var method = typeof(AarisChunkHlodGroup).GetMethod("LimitDistantProxies", BindingFlags.NonPublic | BindingFlags.Static);
        limit = (Action<bool, Vector3>)method.CreateDelegate(typeof(Action<bool, Vector3>));
        // This edit-mode scene has no runtime OnEnable callbacks. Bind
        // only the members outside the bake to isolate their contribution.
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(AarisChunkFallbackVisibility);
        var group = type.GetField("hlod", flags);
        singles = Array.FindAll(UnityEngine.Object.FindObjectsByType<AarisChunkFallbackVisibility>(
            FindObjectsSortMode.None), member => group.GetValue(member) == null);
        enableSingle = type.GetMethod("OnEnable", flags);
        disableSingle = type.GetMethod("OnDisable", flags);
        if (compareSingles && singles.Length == 0) throw new InvalidOperationException("No standalone silhouettes");
        Debug.Log("ISLAND_SINGLE_COUNT " + singles.Length);
        EditorApplication.update += Step;
    }

    private static void BindSingles(bool active)
    {
        if (singlesActive == active) return;
        foreach (var member in singles)
            (active ? enableSingle : disableSingle).Invoke(member, null);
        singlesActive = active;
    }

    private static void Step()
    {
        try
        {
            int pose = sample / cases.Length + (compareGrass ? 3 : mobileDetails ? 1 : 0);
            if (pose == (compareGrass || mobileDetails || compareCadence || compareGround ? 5 : compareTreeLod ? 7 : 3)) { Finish(0); return; }
            string mode = cases[sample % cases.Length];
            if (pose == 0) view.transform.SetPositionAndRotation(start, rotation);
            else if (pose >= 3)
            {
                // Repeat a forest turn from one point, then two heights on
                // the fixed forest drop route with the same horizontal aim.
                bool flight = pose >= 5;
                Vector3 eye = flight ? new Vector3(-530f, pose == 5 ? 155f : 48f, -170f)
                    : new Vector3(-513.9745f, 17.1f, -136.9503f);
                view.transform.SetPositionAndRotation(eye, Quaternion.Euler(flight ? 35f : 4f,
                    flight ? 90f : pose == 3 ? -60f : 60f, 0f));
            }
            else
            {
                Vector3 point = pose == 1 ? new Vector3(-575, 0, -212) : new Vector3(65, 0, 100);
                foreach (Terrain tile in tiles)
                    if (tile.terrainData.bounds.Contains(point - tile.transform.position))
                        point.y = tile.SampleHeight(point) + tile.transform.position.y;
                point.y += pose == 1 ? 2 : 28;
                view.transform.SetPositionAndRotation(point, Quaternion.Euler(pose == 1 ? 3 : 8, pose == 1 ? 265 : 220, 0));
            }
            view.farClipPlane = 3500f;
            bool original = mode == "temporary" || mode == "repeat";
            bool busy = mode == "busy";
            bool compact = mode == "compact" || mode == "scaled";
            if (compareGround)
            {
                // Match the ratio of the two 720p world targets. The camera
                // draws to a texture, so vary that texture, not URP renderScale.
                int height = mode == "scaled" ? 312 : 360;
                if (view.targetTexture.height != height)
                {
                    var old = view.targetTexture;
                    view.targetTexture = RenderTexture.GetTemporary(Mathf.RoundToInt(height * 16f / 9f),
                        height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, 1);
                    RenderTexture.ReleaseTemporary(old);
                }
                float fade = compact ? 32f : 40f;
                Shader.SetGlobalFloat("_AarisGrassInvRangeSq", mode == "unlisted" ? 0f : 1f / (fade * fade));
            }
            if (compareCadence)
            {
                QualitySettings.lodBias = Mathf.Min(previousLodBias, busy ? .50f : .68f);
                Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / (40f * 40f));
            }
            foreach (var tile in tiles)
            {
                tile.drawTreesAndFoliage = true;
                if (compareGround)
                {
                    bool large = mode == "unlisted" || mode == "limited";
                    tile.treeLODBiasMultiplier = .68f / .50f;
                    tile.treeDistance = large ? (mode == "unlisted" ? 850f : 360f) : 240f;
                    tile.treeBillboardDistance = mode == "unlisted" ? 175f : 55f;
                    tile.treeMaximumFullLODCount = large ? 150 : 50;
                    tile.detailObjectDistance = mode == "unlisted" ? 145f : compact ? 32f : 40f;
                    tile.heightmapPixelError = compact ? 16f : 12f;
                    tile.basemapDistance = compact ? 48f : 72f;
                    continue;
                }
                if (compareCadence)
                {
                    // Constrained wide ground camera before, during and after
                    // reversible relief. Keep shadows off for all three draws
                    // and all distant building groups eligible throughout.
                    tile.treeLODBiasMultiplier = Mathf.Min(previousLodBias, .68f) / QualitySettings.lodBias;
                    tile.treeDistance = busy ? 240f : 360f;
                    tile.treeBillboardDistance = busy ? 55f : 85f;
                    tile.treeMaximumFullLODCount = 50;
                    tile.detailObjectDistance = busy ? 40f : 48f;
                    tile.heightmapPixelError = busy ? 12f : 10f;
                    tile.basemapDistance = busy ? 72f : 85f;
                    continue;
                }
                if (mobileDetails)
                {
                    // Replay the constrained profile on the slope, above
                    // town and at the two tree headings. Repeat the old
                    // radius at each tier to bound time-dependent variation.
                    bool critical = mode.StartsWith("critical", StringComparison.Ordinal);
                    tile.treeLODBiasMultiplier = critical ? .75f : 1f;
                    tile.treeDistance = 240f;
                    tile.treeBillboardDistance = critical ? 40f : 55f;
                    tile.treeMaximumFullLODCount = 50;
                    tile.detailObjectDistance = critical ? (mode == "critical12" ? 12f : 20f)
                        : mode == "busy16" ? 16f : 28f;
                    tile.heightmapPixelError = critical ? 16f : 12f;
                    tile.basemapDistance = critical ? 48f : 72f;
                    continue;
                }
                if (severe)
                {
                    // Hold the first overload tier constant. Only the group
                    // visibility changes between members of each pair.
                    tile.treeLODBiasMultiplier = mode == "middle" ? .85f : mode == "low" ? .75f : 1f;
                    tile.treeDistance = pose == 5 ? 280f : 240f;
                    tile.treeBillboardDistance = 55f;
                    tile.treeMaximumFullLODCount = 150;
                    tile.detailObjectDistance = pose == 5 ? 12f : 28f;
                    tile.heightmapPixelError = 12f;
                    tile.basemapDistance = 72f;
                    if (isolateFoliage)
                    {
                        // Change one native terrain range at a time. Zero
                        // ranges are controls, never gameplay settings.
                        if (mode == "noGrass") tile.detailObjectDistance = 0f;
                        if (mode == "noTrees") tile.treeDistance = 0f;
                        if (mode == "nearTrees") tile.treeDistance = 120f;
                        if (mode == "grass24") tile.detailObjectDistance = 24f;
                        if (mode == "grass20") tile.detailObjectDistance = 20f;
                        if (mode == "grass16") tile.detailObjectDistance = 16f;
                        if (mode == "thinGrass") tile.detailObjectDistance = 12f;
                    }
                    continue;
                }
                tile.treeLODBiasMultiplier = mode == "lod" ? .50f : .75f;
                tile.treeDistance = original ? 510 : 240;
                tile.treeBillboardDistance = original ? 85 : 40;
                tile.treeMaximumFullLODCount = original || mode == "wide" ? 150 : 50;
                tile.detailObjectDistance = original ? 68 : mode == "grass" ? 12 : 20;
                tile.heightmapPixelError = mode == "terrain" ? 32f : 16f;
                tile.basemapDistance = 48f;
            }
            bool limited = compareTreeLod || (severe ? mode == "limited" || mode == "limitedAgain" : forest || mode == "limited");
            BindSingles(!compareSingles || mode == "singles" || mode == "singlesAgain");
            limit(!compareCadence && (compareSingles || limited), view.transform.position);
            // Warm every visibility transition before comparing submissions.
            // The original forest sweep still warms once per camera pose.
            int viewKey = severe || compareCadence || compareGround ? sample : pose;
            if (forest && warmedView != viewKey)
            {
                view.Render();
                warmedView = viewKey;
                return;
            }
            if (!forest) view.Render();
#if UNITY_EDITOR_LINUX
            else RenderForest(pose, mode);
#else
            else throw new PlatformNotSupportedException("Forest counters require Linux GLCore");
#endif
            if (compareGround || compareCadence)
                Debug.Log($"ISLAND_MEADOW pose={pose} mode={mode} tufts={meadow.SubmittedTufts} batches={meadow.SubmittedBatches}");
            sample++;
            var previous = RenderTexture.active;
            var image = new Texture2D(view.targetTexture.width, view.targetTexture.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = view.targetTexture;
                image.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0, false);
                image.Apply(false, false);
                var pixels = image.GetPixels32();
                int different = 0;
                foreach (var pixel in pixels)
                    if (Math.Abs(pixel.g - pixels[0].g) > 8) different++;
                if (different < pixels.Length / 100)
                    throw new InvalidOperationException("Empty render " + pose + "/" + mode + " " + pixels[0]);
                File.WriteAllBytes(Path.Combine(output, pose + "-" + mode + ".png"), image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(image);
            }
            // Only candidates. Occlusion, batching, passes and terrain are
            // deliberately outside this count. Headless counters can read zero.
            var planes = GeometryUtility.CalculateFrustumPlanes(view);
            int visible = 0, slots = 0, hidden = 0;
            long triangles = 0;
            foreach (var proxy in proxies)
            {
                if (!proxy.enabled) continue;
                if (proxy.forceRenderingOff) { hidden++; continue; }
                if (!GeometryUtility.TestPlanesAABB(planes, proxy.bounds)) continue;
                visible++;
                slots += proxy.sharedMaterials.Length;
                var mesh = proxy.GetComponent<MeshFilter>().sharedMesh;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                    triangles += mesh.GetIndexCount(sub) / 3;
            }
            Debug.Log($"ISLAND_PROBE pose={pose} mode={mode} xyz={view.transform.position} " +
                $"total={proxies.Length} hidden={hidden} frustum={visible} slots={slots} triangles={triangles}");
        }
        catch (Exception error) { Debug.LogException(error); Finish(1); }
    }

    private static void Finish(int code)
    {
        EditorApplication.update -= Step;
        if (meadow)
        {
            typeof(AarisDistantGrass).GetMethod("OnDisable", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(meadow, null);
            typeof(AarisDistantGrass).GetMethod("OnDestroy", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(meadow, null);
            Shader.SetGlobalFloat("_AarisGrassInvRangeSq", previousFade);
            ShaderUtil.allowAsyncCompilation = previousAsync;
        }
        limit(false, default);
        BindSingles(false);
        QualitySettings.lodBias = previousLodBias;
        pipeline.shadowDistance = previousShadowDistance;
        RenderTexture.ReleaseTemporary(view.targetTexture);
        EditorApplication.Exit(code);
    }
}
#endif
