// Copy into Assets/AarisWorld/Editor in a disposable hydrated project.
// Run with a graphics device and -batchmode -executeMethod AarisIslandRenderProbe.Run.
#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Unity.Profiling;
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
    private static readonly ProfilerRecorder[] stats = new ProfilerRecorder[3];
    private static string output;
    private static readonly string[] Cases = { "critical", "lowerLod", "short", "noTrees", "near", "base" };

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
        pipeline.shadowDistance = 0f;
        // Retain the Editor's HDR intermediate on GLCore. The single-sample
        // color target matches the existing software-reference camera.
        UnityEngine.Profiling.Profiler.enabled = true;
        QualitySettings.lodBias = .5f;
        // Model the play-mode fallback at rest with no additive details.
        var bind = typeof(AarisChunkHlodGroup).GetMethod("OnEnable", BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (var group in UnityEngine.Object.FindObjectsByType<AarisChunkHlodGroup>(FindObjectsSortMode.None))
            bind.Invoke(group, null);
        stats[0] = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1);
        stats[1] = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count", 1);
        stats[2] = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 1);
        EditorApplication.update += Step;
    }

    private static void Step()
    {
        try
        {
            int pose = sample / (2 * Cases.Length);
            if (pose == 3) { Finish(0); return; }
            string mode = Cases[sample / 2 % Cases.Length];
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
            view.farClipPlane = mode == "near" ? 750f : 3500f;
            foreach (var tile in tiles)
            {
                tile.drawTreesAndFoliage = mode != "noTrees";
                tile.treeLODBiasMultiplier = mode == "lowerLod" ? .45f : .75f;
                tile.treeDistance = mode == "short" ? 180 : mode == "base" ? 510 : 240;
                tile.treeBillboardDistance = mode == "base" ? 85 : 40;
                tile.treeMaximumFullLODCount = 50;
                tile.detailObjectDistance = mode == "base" ? 68 : 20;
                tile.heightmapPixelError = 16f;
                tile.basemapDistance = 48f;
            }
            view.Render();
            if ((sample++ & 1) == 0) return;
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
            Debug.Log($"ISLAND_PROBE pose={pose} mode={mode} xyz={view.transform.position} " +
                $"draws={stats[0].LastValue} tris={stats[1].LastValue} passes={stats[2].LastValue} " +
                $"current={stats[0].CurrentValue}/{stats[1].CurrentValue} editor={UnityStats.drawCalls}/{UnityStats.triangles}");
        }
        catch (Exception error) { Debug.LogException(error); Finish(1); }
    }

    private static void Finish(int code)
    {
        EditorApplication.update -= Step;
        foreach (var counter in stats) counter.Dispose();
        RenderTexture.ReleaseTemporary(view.targetTexture);
        UnityEngine.Profiling.Profiler.enabled = false;
        EditorApplication.Exit(code);
    }
}
#endif
