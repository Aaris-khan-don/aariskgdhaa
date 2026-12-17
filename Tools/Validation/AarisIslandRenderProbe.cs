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
    private static readonly string[] Cases = { "critical", "limited" };

    public static void Run()
    {
        output = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_OUT");
        if (!Application.isBatchMode || string.IsNullOrEmpty(output) || Directory.Exists(output) ||
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            throw new InvalidOperationException("Use an isolated graphical batch and a fresh output directory");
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
        EditorApplication.update += Step;
    }

    private static void Step()
    {
        try
        {
            int pose = sample / Cases.Length;
            if (pose == 3) { Finish(0); return; }
            string mode = Cases[sample % Cases.Length];
            if (pose == 0) view.transform.SetPositionAndRotation(start, rotation);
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
            foreach (var tile in tiles)
            {
                tile.drawTreesAndFoliage = true;
                tile.treeLODBiasMultiplier = .75f;
                tile.treeDistance = 240;
                tile.treeBillboardDistance = 40;
                tile.treeMaximumFullLODCount = 50;
                tile.detailObjectDistance = 20;
                tile.heightmapPixelError = 16f;
                tile.basemapDistance = 48f;
            }
            limit(mode == "limited", view.transform.position);
            view.Render();
            sample++;
            var previous = RenderTexture.active;
            var image = new Texture2D(640, 360, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = view.targetTexture;
                image.ReadPixels(new Rect(0, 0, 640, 360), 0, 0, false);
                image.Apply(false, false);
                var pixels = image.GetPixels32();
                int different = 0;
                foreach (var pixel in pixels)
                    if (Math.Abs(pixel.g - pixels[0].g) > 8) different++;
                if (different < pixels.Length / 100)
                    throw new InvalidOperationException("Empty render " + pose + "/" + mode);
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
        limit(false, default);
        QualitySettings.lodBias = previousLodBias;
        pipeline.shadowDistance = previousShadowDistance;
        RenderTexture.ReleaseTemporary(view.targetTexture);
        EditorApplication.Exit(code);
    }
}
#endif
