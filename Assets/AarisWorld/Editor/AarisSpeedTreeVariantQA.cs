#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Compiles leaf, bark, and billboard variants through native shader backends.
    /// No material, shader, scene, build-target or graphics setting is modified.
    /// A bytecode success is shader validation, not an Android player build/device test.
    /// </summary>
    public static class AarisSpeedTreeVariantQA
    {
        private const string ShaderPath =
            "Assets/TerrainDemoScene_URP/ShaderGraphs/AarisSpeedTree8Mobile.shader";
        private static readonly string[] WindKeywords = {
            "_WINDQUALITY_NONE", "", "_WINDQUALITY_FAST", "_WINDQUALITY_BETTER",
            "_WINDQUALITY_BEST", "_WINDQUALITY_PALM"
        };
        private static readonly string[] PassNames = {
            "ForwardLit", "ShadowCaster", "DepthOnly", "DepthNormals"
        };

        private enum Surface { Leaf, DistantLeaf, Bark, Billboard, BillboardWithoutExtra }
        private static IEnumerable<(Surface surface, string wind, bool crossFade)> Variants()
        {
            foreach (string wind in WindKeywords)
            {
                yield return (Surface.Leaf, wind, false);
                yield return (Surface.Leaf, wind, true);
            }
            // The Fastest 3D canopy uses the default wind keyword and vertex normals.
            yield return (Surface.DistantLeaf, "", false);
            yield return (Surface.DistantLeaf, "", true);
            yield return (Surface.Bark, "", false);
            yield return (Surface.Bark, "", true);
            yield return (Surface.Billboard, "_WINDQUALITY_NONE", true);
            yield return (Surface.BillboardWithoutExtra, "_WINDQUALITY_NONE", true);
        }

        [MenuItem("Aaris/CI/Verify SpeedTree native wind variants")]
        public static void Run() => Verify(true, true);
        public static void RunDesktop() => Verify(true, false);
        public static void RunAndroid() => Verify(false, true);

        // Isolated native colour and movement controls. Never changes the
        // saved terrain, source materials or assets. All readbacks are QA-only.
        public static void CaptureCanopy()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("BATCH_IDLE_EDITOR_REQUIRED");
            string folder = Path.Combine(Path.GetTempPath(), "aaris-canopy-qa");
            Directory.CreateDirectory(folder);
            var report = new StringBuilder();
            int status = 1;
            Vector4 clock = Shader.GetGlobalVector("_AarisLandscapeWindClock");
            Vector4 direction = Shader.GetGlobalVector("_WindDir");
            try
            {
                if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                    throw new InvalidOperationException("GRAPHICS_REQUIRED");
                UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                    UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.48f, .52f, .56f);
                RenderSettings.fog = false;
                var sun = new GameObject("Controlled daylight").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 1.5f;
                sun.color = new Color(1f, .965f, .88f);
                sun.transform.rotation = Quaternion.Euler(42f, 27f, 0f);
                RenderSettings.sun = sun;
                var camera = new GameObject("Canopy camera").AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.45f, .69f, .96f);
                camera.allowHDR = camera.allowMSAA = false;
                camera.fieldOfView = 58f;
                camera.aspect = 1f;
                Shader.SetGlobalVector("_WindDir", new Vector4(.8f, 0f, .6f, 0f));
                foreach (string path in new[] { "Conifer/Conifer", "Cypress/Cypress_Forest_Desktop",
                    "Pines/Pine_A/Pine_A", "Pines/Pine_B/Pine_B", "Pines/Pine_C/Pine_C", "Pines/Pine_D/Pine_D" })
                {
                    var tree = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
                        "Assets/TerrainDemoScene_URP/Prefabs/Trees/" + path + ".prefab"));
                    tree.transform.position = Vector3.zero;
                    var group = tree.GetComponentInChildren<LODGroup>();
                    LOD[] levels = group.GetLODs();
                    Bounds bounds = levels[0].renderers[0].bounds;
                    foreach (Renderer renderer in levels[0].renderers) bounds.Encapsulate(renderer.bounds);
                    camera.transform.SetPositionAndRotation(bounds.center - Vector3.forward *
                        Mathf.Max(bounds.size.x, bounds.size.y) * 1.08f, Quaternion.identity);
                    string id = Path.GetFileName(path);
                    foreach (int level in new[] { 0, 2, levels.Length - 1 })
                    {
                        group.ForceLOD(level);
                        Shader.SetGlobalVector("_AarisLandscapeWindClock", new Vector4(.07f, .08f, 1f, 1f));
                        string key = id + "-lod" + level;
                        Color32[] first = ReadCanopy(camera, Path.Combine(folder, key + ".png"));
                        int count = 0, red = 0, green = 0, blue = 0, magenta = 0, motion = 0;
                        Color32 background = first[0];
                        foreach (Color32 c in first)
                        {
                            if (c.r > 220 && c.b > 220 && c.g < 60) magenta++;
                            if (Math.Abs(c.b - background.b) < 12 || c.b > c.g) continue;
                            count++; red += c.r; green += c.g; blue += c.b;
                        }
                        if (level == 0)
                        {
                            Shader.SetGlobalVector("_AarisLandscapeWindClock", new Vector4(.46f, .63f, 1f, 1f));
                            Color32[] second = ReadCanopy(camera, Path.Combine(folder, key + "-gust.png"));
                            for (int i = 0; i < first.Length; i++)
                                if (Math.Abs(first[i].g - second[i].g) > 12) motion++;
                        }
                        report.AppendLine(key + " foreground=" + count + " rgb=" +
                            red / Math.Max(1, count) + "/" + green / Math.Max(1, count) + "/" +
                            blue / Math.Max(1, count) + " magenta=" + magenta + " near-motion=" + motion);
                        if (count < 100 || magenta > 8 || (level == 0 && motion < 10))
                            throw new InvalidOperationException("CANOPY_RENDER_FAILED_" + key);
                    }
                    UnityEngine.Object.DestroyImmediate(tree);
                }
                status = 0;
            }
            catch (Exception ex) { report.AppendLine("FAIL " + ex); }
            finally
            {
                Shader.SetGlobalVector("_AarisLandscapeWindClock", clock);
                Shader.SetGlobalVector("_WindDir", direction);
                report.AppendLine(status == 0 ? "RESULT=PASS" : "RESULT=FAIL");
                File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
                EditorApplication.Exit(status);
            }
        }

        private static Color32[] ReadCanopy(Camera camera, string path)
        {
            const int side = 384;
            var target = RenderTexture.GetTemporary(side, side, 24, RenderTextureFormat.ARGB32);
            var image = new Texture2D(side, side, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0f, 0f, side, side), 0, 0, false);
                image.Apply(false);
                File.WriteAllBytes(path, image.EncodeToPNG());
                return image.GetPixels32();
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(image);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static void Verify(bool desktop, bool android)
        {
            var report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            int compiled = 0, failed = 0, unavailable = 0, warnings = 0;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                if (shader == null) throw new InvalidOperationException("SHADER_MISSING " + ShaderPath);
                ShaderData data = ShaderUtil.GetShaderData(shader);
                if (data.SubshaderCount < 1) throw new InvalidOperationException("SUBSHADER_MISSING");
                ShaderData.Subshader subshader = data.GetSubshader(0);
                var passes = new Dictionary<string, ShaderData.Pass>(StringComparer.Ordinal);
                for (int i = 0; i < subshader.PassCount; i++)
                {
                    ShaderData.Pass pass = subshader.GetPass(i);
                    passes[pass.Name] = pass;
                }

                if (desktop) CompilePlatform(ShaderCompilerPlatform.OpenGLCore,
                    BuildTarget.StandaloneLinux64, passes, report,
                    ref compiled, ref failed, ref unavailable, ref warnings);
                if (android)
                {
                    CompilePlatform(ShaderCompilerPlatform.GLES3x, BuildTarget.Android,
                        passes, report, ref compiled, ref failed, ref unavailable, ref warnings);
                    CompilePlatform(ShaderCompilerPlatform.Vulkan, BuildTarget.Android,
                        passes, report, ref compiled, ref failed, ref unavailable, ref warnings);
                }
            }
            catch (Exception exception)
            {
                failed++;
                report.AppendLine("FAIL " + exception);
            }

            report.AppendLine("COMPILED=" + compiled + " FAILED=" + failed +
                " UNAVAILABLE=" + unavailable + " WARNINGS=" + warnings);
            // Unavailable platforms are never represented as a successful run.
            bool passed = failed == 0 && unavailable == 0 && warnings == 0 && compiled > 0;
            report.AppendLine(passed ? "AARIS_SPEEDTREE_VARIANTS_PASS" : "AARIS_SPEEDTREE_VARIANTS_FAIL");
            string mode = desktop && android ? "all" : (desktop ? "desktop" : "android");
            string directory = Path.Combine(Path.GetTempPath(), "aaris-speedtree-variant-qa");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, mode + ".txt"), report.ToString());
            Debug.Log(report.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(passed ? 0 : 1);
        }

        private static void CompilePlatform(ShaderCompilerPlatform platform, BuildTarget target,
            Dictionary<string, ShaderData.Pass> passes, StringBuilder report,
            ref int compiled, ref int failed, ref int unavailable, ref int warnings)
        {
            bool playerModule = BuildPipeline.IsBuildTargetSupported(
                BuildPipeline.GetBuildTargetGroup(target), target);
            report.AppendLine("PLATFORM=" + platform + " TARGET=" + target +
                " PLAYER_BUILD_SUPPORTED=" + playerModule);
            // Unity can expose cross-platform shader compilers even when the
            // matching player module/SDK is absent. Attempt native bytecode and
            // report both facts; do not skip a broken shader as a missing SDK.
            foreach (string passName in PassNames)
            {
                if (!passes.TryGetValue(passName, out ShaderData.Pass pass))
                {
                    failed++;
                    report.AppendLine("FAIL missing-pass " + passName);
                    continue;
                }
                foreach (var (surface, wind, crossFade) in Variants())
                {
                    string label = platform + "/" + passName + "/" + surface + "/" +
                        (wind.Length == 0 ? "Fastest" : wind) + (crossFade ? "/CrossFade" : "/MeshLOD");
                    try
                    {
                        // GLCore/GLES/Vulkan combine vertex and fragment stages
                        // in the Vertex compile request (Unity ShaderData API).
                        ShaderData.VariantCompileInfo variant = pass.CompileVariant(
                            ShaderType.Vertex, Keywords(passName, surface, wind, crossFade), platform, target);
                        bool hasErrors = false;
                        if (variant.Messages != null)
                        {
                            foreach (ShaderMessage message in variant.Messages)
                            {
                                bool error = message.severity == ShaderCompilerMessageSeverity.Error;
                                if (error) hasErrors = true;
                                else warnings++;
                                report.AppendLine((error ? "ERROR " : "WARNING ") + label +
                                    " " + message.file + ":" + message.line + " " + message.message);
                            }
                        }
                        bool hasCode = variant.ShaderData != null && variant.ShaderData.Length > 0;
                        if (variant.Success && hasCode && !hasErrors)
                        {
                            compiled++;
                            report.AppendLine("PASS " + label + " bytes=" + variant.ShaderData.Length);
                        }
                        else
                        {
                            failed++;
                            report.AppendLine("FAIL " + label + " success=" + variant.Success +
                                " bytecode=" + hasCode);
                        }
                    }
                    catch (NotSupportedException exception)
                    {
                        unavailable++;
                        report.AppendLine("UNAVAILABLE " + label + " " + exception.Message);
                    }
                    catch (Exception exception)
                    {
                        failed++;
                        report.AppendLine("FAIL " + label + " " + exception);
                    }
                }
            }
        }

        private static string[] Keywords(string passName, Surface surface, string wind, bool crossFade)
        {
            bool billboard = surface == Surface.Billboard || surface == Surface.BillboardWithoutExtra;
            var keywords = new List<string> { "INSTANCING_ON" };
            if (crossFade) keywords.Add("LOD_FADE_CROSSFADE");
            if (!billboard) keywords.Add("LOD_FADE_PERCENTAGE");
            if (wind.Length != 0) keywords.Add(wind);
            if (billboard) keywords.Add("EFFECT_BILLBOARD");
            if (passName == "ForwardLit" || passName == "DepthNormals")
            {
                if (surface != Surface.DistantLeaf) keywords.Add("EFFECT_BUMP");
                if (surface != Surface.Bark) keywords.Add("EFFECT_SUBSURFACE");
            }
            if (passName == "ForwardLit")
            {
                if (surface != Surface.BillboardWithoutExtra) keywords.Add("EFFECT_EXTRA_TEX");
                if (surface != Surface.Bark) keywords.Add("EFFECT_HUE_VARIATION");
                keywords.Add("_MAIN_LIGHT_SHADOWS_CASCADE");
                keywords.Add("_SHADOWS_SOFT");
            }
            return keywords.ToArray();
        }
    }
}
#endif
