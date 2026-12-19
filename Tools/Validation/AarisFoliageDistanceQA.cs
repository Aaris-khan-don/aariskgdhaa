// Copy to Assets/AarisWorld/Editor in a disposable hydrated checkout.
// Use -batchmode -force-glcore -executeMethod AarisFoliageDistanceQA.Run.
#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Aaris.MapReview;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

// A single native patch on a flat test tile makes the grass measurable.
// Keep the same clumps in frame by changing the lens as the camera retreats.
// The full-range reference and both mobile cases use the same lens at each stop.
public static class AarisFoliageDistanceQA
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private const int Width = 320, Height = 180;
    private static readonly int[] Stops = { 6, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 70 };
    private static readonly Type Budget = typeof(AarisMobileRuntime).Assembly.GetType(
        "Aaris.MapReview.AarisMobileWorldBudget", true);

    public static void Run()
    {
        if (!Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            throw new InvalidOperationException("Use a graphical batch in a disposable project");
        EditorSceneManager.OpenScene("Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity");
        EditorApplication.delayCall += Compare;
    }

    private static void Call(object target, string method, params object[] args) =>
        Budget.GetMethod(method, Private).Invoke(target, args);

    private static void Compare()
    {
        var source = Terrain.activeTerrains[0];
        var grass = Array.Find(source.terrainData.detailPrototypes, d => d.useInstancing &&
            d.prototype != null && d.prototype.name == "GrassDry_A");
        if (grass == null) throw new InvalidOperationException("Expected native instanced grass");
        var pipeline = Object.Instantiate((UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline);
        var data = new TerrainData { heightmapResolution = 33, size = new Vector3(125, 10, 125) };
        var target = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32);
        var image = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        var eye = new GameObject("Distance camera").AddComponent<Camera>();
        float saved = QualitySettings.lodBias;
        Vector4 wind = Shader.GetGlobalVector("_AarisLandscapeWindClock");
        var previous = RenderTexture.active;
        GameObject ground = null;
        object budget = null;
        int exit = 1;
        try
        {
            string output = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_OUT");
            if (!string.IsNullOrEmpty(output))
            {
                if (Directory.Exists(output)) throw new IOException("Use a fresh probe output directory");
                Directory.CreateDirectory(output);
            }
            // Fix the wind phase across all four sweeps.
            Shader.SetGlobalVector("_AarisLandscapeWindClock", new Vector4(.07f, .08f, 1f, 1f));
            data.SetDetailScatterMode(DetailScatterMode.InstanceCountMode);
            data.SetDetailResolution(128, 16);
            data.detailPrototypes = new[] { grass };
            var counts = new int[128, 128];
            for (int z = 70; z < 73; ++z)
                for (int x = 68; x < 76; ++x) counts[z, x] = 4;
            data.SetDetailLayer(0, 0, 0, counts);
            ground = Terrain.CreateTerrainGameObject(data);
            ground.transform.position = new Vector3(-2500, 300, 0);
            var tile = ground.GetComponent<Terrain>();
            tile.materialTemplate = source.materialTemplate;
            tile.drawHeightmap = false;
            tile.drawTreesAndFoliage = true;
            tile.detailObjectDensity = source.detailObjectDensity;
            tile.detailObjectDistance = source.detailObjectDistance;
            tile.Flush();

            eye.enabled = false;
            eye.targetTexture = target;
            eye.aspect = Width / (float)Height;
            eye.nearClipPlane = .1f;
            eye.farClipPlane = 180f;
            eye.clearFlags = CameraClearFlags.SolidColor;
            eye.backgroundColor = Color.black;
            var centre = ground.transform.position + new Vector3(72f * 125 / 128, .9f, 71.5f * 125 / 128);
            int[] Sample(string label)
            {
                var result = new int[Stops.Length];
                for (int index = 0; index < Stops.Length; ++index)
                {
                    int d = Stops[index];
                    eye.fieldOfView = 2f * Mathf.Atan(2.4f / d) * Mathf.Rad2Deg;
                    eye.transform.position = centre - Vector3.forward * d;
                    eye.Render();
                    eye.Render();
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                    if (!string.IsNullOrEmpty(output) && label != "restored" &&
                        (d == 15 || d == 20 || d == 30 || d == 40))
                        File.WriteAllBytes(Path.Combine(output, $"{label}-{d}.jpg"), image.EncodeToJPG(90));
                    foreach (var pixel in image.GetPixels32())
                    {
                        if (pixel.r > 240 && pixel.b > 240 && pixel.g < 16)
                            throw new InvalidOperationException("Shader error colour");
                        if (pixel.r + pixel.g + pixel.b > 36) result[index]++;
                    }
                }
                Debug.Log($"FOLIAGE_QA {label} cap={tile.detailObjectDistance} density={tile.detailObjectDensity} pixels={string.Join(",", result)}");
                return result;
            }

            Debug.Log($"FOLIAGE_QA {grass.prototype.name} metres={string.Join(",", Stops)}");
            float authored = tile.detailObjectDistance;
            int[] reference = Sample("reference");
            tile.detailObjectDistance = 12f;
            int[] old = Sample("oldCritical");
            tile.detailObjectDistance = authored;
            budget = Activator.CreateInstance(Budget, Private, null,
                new object[] { pipeline, new[] { tile }, false, true }, null);
            Call(budget, "SetPressureWithRecovery", true, true, true);
            Call(budget, "SetGroundRangeTier", 2, false);
            int[] candidate = Sample("critical");
            Call(budget, "Restore");
            budget = null;
            int[] restored = Sample("restored");
            float previousCoverage = 1.05f;
            for (int i = 0; i < Stops.Length; i++)
            {
                if (reference[i] < 100 || reference[i] > Width * Height * .95f)
                    throw new InvalidOperationException("Invalid reference at " + Stops[i]);
                float coverage = (float)candidate[i] / reference[i];
                if (Stops[i] <= 20 && coverage < .90f)
                    throw new InvalidOperationException("Lost close cover at " + Stops[i]);
                if (Stops[i] >= 25 && Stops[i] < 40 &&
                    (candidate[i] <= old[i] || coverage >= previousCoverage || previousCoverage - coverage > .5f))
                    throw new InvalidOperationException("Missing or abrupt grass transition at " + Stops[i]);
                if (Stops[i] >= 40 && coverage > .02f)
                    throw new InvalidOperationException("Visible geometry at the native cutoff");
                if (Mathf.Abs(restored[i] - reference[i]) > .05f * reference[i])
                    throw new InvalidOperationException("Restoration error at " + Stops[i]);
                previousCoverage = coverage;
            }
            Debug.Log("AARIS_FOLIAGE_DISTANCE_PASS");
            exit = 0;
        }
        catch (Exception problem) { Debug.LogException(problem); }
        finally
        {
            if (budget != null) Call(budget, "Restore");
            Shader.SetGlobalVector("_AarisLandscapeWindClock", wind);
            QualitySettings.lodBias = saved;
            RenderTexture.active = previous;
            eye.targetTexture = null;
            RenderTexture.ReleaseTemporary(target);
            Object.DestroyImmediate(image);
            Object.DestroyImmediate(eye.gameObject);
            if (ground != null) Object.DestroyImmediate(ground);
            Object.DestroyImmediate(data);
            Object.DestroyImmediate(pipeline);
            EditorApplication.Exit(exit);
        }
    }
}
#endif
