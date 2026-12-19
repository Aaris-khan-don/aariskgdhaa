#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Native A/B readbacks of the real tree and grass prefabs. Fixed lighting,
    // projection, wind phase and background isolate coverage from exposure.
    // No transforms or quality settings in the saved world are changed.
    public static class AarisFoliageStabilityQA
    {
        const string Prefabs = "Assets/TerrainDemoScene_URP/Prefabs/";
        const int Size = 384;
        const int Steps = 8;
        static readonly string[] Trees = {
            "Conifer/Conifer", "Cypress/Cypress_Forest_Desktop",
            "Pines/Pine_A/Pine_A", "Pines/Pine_B/Pine_B",
            "Pines/Pine_C/Pine_C", "Pines/Pine_D/Pine_D"
        };

        public static void Run() => Measure(false);
        public static void RunWind() => Measure(true);

        static void Measure(bool wind)
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                throw new InvalidOperationException("Use a graphics-enabled idle batch Editor.");
            string output = Path.Combine(Path.GetTempPath(), "aaris-foliage-stability",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            var report = new StringBuilder("prefab,level,metres,frames,pixels,isolated,changes,reversals,solid,red,green,blue,dark\n");
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            Vector4 clock = Shader.GetGlobalVector("_AarisLandscapeWindClock");
            Vector4 direction = Shader.GetGlobalVector("_WindDir");
            RenderTexture previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(Size, Size, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Default, 1);
            Texture2D readback = null;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.48f, .52f, .56f);
                RenderSettings.fog = false;
                var sun = new GameObject("Daylight").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 1.5f;
                sun.color = new Color(1f, .965f, .88f);
                sun.transform.rotation = Quaternion.Euler(42f, 27f, 0f);
                RenderSettings.sun = sun;
                var eye = new GameObject("Foliage camera").AddComponent<Camera>();
                eye.enabled = false;
                eye.clearFlags = CameraClearFlags.SolidColor;
                eye.backgroundColor = Color.blue;
                eye.allowHDR = eye.allowMSAA = false;
                eye.fieldOfView = 58f;
                eye.aspect = 1f;
                eye.nearClipPlane = .025f;
                eye.targetTexture = target;
                Shader.SetGlobalVector("_WindDir", new Vector4(.8f, 0f, .6f, 0f));
                Shader.SetGlobalVector("_AarisLandscapeWindClock", new Vector4(.07f, .08f, 1f, 1f));

                foreach (string path in Trees)
                {
                    var tree = Spawn("Trees/" + path);
                    var group = tree.GetComponentInChildren<LODGroup>();
                    if (group == null || group.lodCount != 4) throw new InvalidDataException(path);
                    Bounds bounds = BoundsOf(group.GetLODs()[0].renderers);
                    foreach (int level in new[] { 0, 2, 3 })
                    {
                        group.ForceLOD(level);
                        float distance = level == 0 ? bounds.size.y * 1.1f : level == 2 ? 72f : 125f;
                        Capture(Path.GetFileName(path), level, distance, 14f, bounds.center,
                            wind ? 25 : (level == 0 ? 1 : Steps + 1));
                        if (level == 3)
                            Capture(Path.GetFileName(path), level, 210f, 22f, bounds.center, wind ? 25 : Steps + 1);
                    }
                    Object.DestroyImmediate(tree);
                }

                if (!wind)
                {
                    foreach (string path in new[] { "Grass_A", "Grass_B", "Grass_C", "Grass_D", "GrassDry_A", "Fern_A" })
                    {
                        var grass = Spawn("Details/" + path);
                        Bounds bounds = BoundsOf(grass.GetComponentsInChildren<Renderer>());
                        float distance = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) * 1.3f;
                        foreach (int yaw in new[] { 0, 90, 180, 270 })
                            Capture(path, yaw, distance, yaw, bounds.center, 1);
                        Object.DestroyImmediate(grass);
                    }
                }
                eye.targetTexture = null;
                File.WriteAllText(Path.Combine(output, "metrics.csv"), report.ToString());
                Debug.Log("AARIS_FOLIAGE_STABILITY_READBACKS " + output);

                void Capture(string id, int level, float distance, float yaw, Vector3 focus, int frames)
                {
                    var rotation = Quaternion.Euler(0f, yaw, 0f);
                    eye.transform.SetPositionAndRotation(focus - rotation * Vector3.forward * distance, rotation);
                    eye.ResetProjectionMatrix();
                    Matrix4x4 projection = eye.projectionMatrix;
                    // Warm the selected material and LOD before measuring. A first
                    // draw can otherwise include streaming placeholders.
                    eye.Render();
                    var samples = new Samples();
                    for (int i = 0; i < frames; i++)
                    {
                        if (wind)
                        {
                            // Sample the same 0.8 s of motion at 30 Hz with a
                            // stationary camera. No real-time clock dependency.
                            float t = i / 30f;
                            Shader.SetGlobalVector("_AarisLandscapeWindClock",
                                new Vector4(.07f + .30f * t, .08f + 1.04f * t, 1f, 1f));
                        }
                        else
                        {
                            // Move one pixel over eight steps with fixed wind.
                            Matrix4x4 shifted = projection;
                            shifted.m02 += (2f * i) / (Size * Steps);
                            eye.projectionMatrix = shifted;
                        }
                        eye.Render();
                        RenderTexture.active = target;
                        // The first URP render may unload unused native objects.
                        if (readback == null)
                            readback = new Texture2D(Size, Size, TextureFormat.RGB24, false)
                                { hideFlags = HideFlags.HideAndDontSave };
                        readback.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                        readback.Apply(false);
                        samples.Add(readback.GetPixels32());
                        if (i == 0)
                        {
                            string frame = FormattableString.Invariant($"{id}-{level}-{distance:F1}.png");
                            File.WriteAllBytes(Path.Combine(output, frame), readback.EncodeToPNG());
                        }
                    }
                    samples.Write(report, id, level, distance, frames);
                }
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                if (readback != null) Object.DestroyImmediate(readback);
                Shader.SetGlobalVector("_AarisLandscapeWindClock", clock);
                Shader.SetGlobalVector("_WindDir", direction);
            }
        }

        static GameObject Spawn(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + path + ".prefab");
            if (prefab == null) throw new InvalidDataException("Missing prefab " + path);
            var instance = Object.Instantiate(prefab);
            instance.transform.position = Vector3.zero;
            return instance;
        }

        static Bounds BoundsOf(Renderer[] renderers)
        {
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer renderer in renderers) bounds.Encapsulate(renderer.bounds);
            return bounds;
        }

        // CSV level is the forced tree LOD, or the viewing angle for details.
        // Counters accumulate over the row. Reversals count A/B/A mask flips
        // at the same pixel on three consecutive frames.
        sealed class Samples
        {
            bool[] previous, older;
            long red, green, blue, count, solid, dark, isolated, changes, reversals;
            int reads;

            public void Add(Color32[] pixels)
            {
                var mask = new bool[pixels.Length];
                long lastCount = count, lastSolid = solid, lastEnergy = red + green + blue;
                for (int j = 0; j < pixels.Length; j++)
                {
                    Color32 c = pixels[j];
                    if (c.r > 220 && c.b > 220 && c.g < 60)
                        throw new InvalidDataException("Error shader in foliage sample");
                    // Blue is the constant matte. Exclude edges dominated by
                    // the background from the silhouette, then remove even
                    // partially blue fringes from the pigment measurements.
                    if (c.b > 187) continue;
                    mask[j] = true;
                    count++;
                    if (c.b > Math.Max(c.g, c.r) + 4) continue;
                    solid++;
                    red += c.r;
                    green += c.g;
                    blue += c.b;
                    if (Math.Max(c.r, Math.Max(c.g, c.b)) < 55) dark++;
                }
                // An empty frame or black streaming placeholder must never
                // be averaged into otherwise usable measurements.
                if (count - lastCount < 20 || solid == lastSolid || red + green + blue == lastEnergy)
                    throw new InvalidDataException("Empty or unlit foliage frame " + reads);
                reads++;
                for (int y = 1; y < Size - 1; y++)
                for (int x = 1; x < Size - 1; x++)
                {
                    int j = y * Size + x;
                    bool value = mask[j];
                    if (value != mask[j + 1] && value != mask[j - 1] &&
                        value != mask[j + Size] && value != mask[j - Size]) isolated++;
                    if (previous == null || value == previous[j]) continue;
                    changes++;
                    if (older != null && value == older[j]) reversals++;
                }
                older = previous;
                previous = mask;
            }

            public void Write(StringBuilder report, string id, int level, float distance, int frames)
            {
                if (reads != frames) throw new InvalidDataException("Incomplete foliage sequence " + id);
                report.AppendFormat(CultureInfo.InvariantCulture,
                    "{0},{1},{2:F2},{3},{4},{5},{6},{7},{8},{9:F2},{10:F2},{11:F2},{12}\n",
                    id, level, distance, frames, count, isolated, changes, reversals, solid,
                    red / (double)solid, green / (double)solid, blue / (double)solid, dark);
            }
        }
    }
}
#endif
