#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview.Editor
{
    /// <summary>Compile the production supply smoke using both native Android shader compilers. No player build.</summary>
    public static class AarisTacticalSystemsShaderQA
    {
        private const string ShaderPath = "Assets/Resources/AarisAirdropSmoke.shader";
        private const string ShaderName = "Aaris/TacticalAirdropSmoke";
        private const string OverlayPath = "Assets/Resources/AarisHUDOverlay.shader";
        private const string OverlayName = "Aaris/UI/MobileOverlay";
        private static readonly ShaderCompilerPlatform[] Platforms =
            { ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan };
        private static Evidence evidence;
        private static string folder;

        [Serializable] private sealed class Evidence
        {
            public string result = "RUNNING", unity, sourceCommit, utcStarted, utcFinished;
            public string shaderPath, shaderName, shaderSha256, dependencyHash, editorGraphicsAPI;
            public string scope = "Native Unity Android GLES3x and Vulkan compilation of the actual supply-smoke shader. " +
                "All its passes and declared fog/ordinary-instancing combinations are compiled. " +
                "This does not measure phone pixels, GPU cost, overdraw, frame timing, or player shader stripping.";
            public bool androidBuildSupport, androidPlayerBuilt, androidDeviceTested;
            public List<Capability> capabilities = new List<Capability>();
            public List<Program> programs = new List<Program>();
            public List<string> errors = new List<string>(), warnings = new List<string>();
        }

        [Serializable] private sealed class Capability
        {
            public string platform, detail;
            public bool available;
        }

        [Serializable] private sealed class Program
        {
            public string platform, pass, payloadFile, sha256;
            public string stage = "Vertex (Android combined vertex and fragment payload)";
            public int subshader, passIndex, payloadBytes;
            public string[] keywords;
            public bool nativeSuccess, passed;
            public List<string> errors = new List<string>(), warnings = new List<string>();
        }

        private sealed class Blocked : Exception
        {
            internal Blocked(string message) : base(message) { }
        }

        private static void Require(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static void Save()
        {
            File.WriteAllText(Path.Combine(folder, "shader-evidence.json"), JsonUtility.ToJson(evidence, true));
        }

        private static void CheckCompilers()
        {
            evidence.androidBuildSupport = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
            var method = typeof(ShaderUtil).GetMethod("CanBuildShadersFor", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(ShaderCompilerPlatform), typeof(BuildTarget) }, null);
            bool allAvailable = evidence.androidBuildSupport && method != null;
            foreach (var platform in Platforms)
            {
                var item = new Capability { platform = platform.ToString() };
                evidence.capabilities.Add(item);
                if (!evidence.androidBuildSupport) item.detail = "Android Build Support module unavailable.";
                else if (method == null) item.detail = "Expected native capability API is unavailable.";
                else
                {
                    try
                    {
                        item.available = (bool)method.Invoke(null, new object[] { platform, BuildTarget.Android });
                        item.detail = item.available ? "Native compiler available." : "Native compiler unavailable.";
                    }
                    catch (Exception error) { item.detail = error.GetBaseException().Message; }
                }
                allAvailable &= item.available;
            }
            if (!allAvailable) throw new Blocked("Both Android GLES3x and Vulkan native compilers are required.");
        }

        private static bool Declares(Shader shader, int subshader, int pass, string keyword)
        {
            foreach (var item in ShaderUtil.GetPassKeywords(shader, new PassIdentifier((uint)subshader, (uint)pass)))
                if (item.name == keyword) return true;
            return false;
        }

        private static void Compile(Shader shader, bool overlay)
        {
            var data = ShaderUtil.GetShaderData(shader);
            Require(data.SubshaderCount > 0, "Production shader has no subshader.");
            for (int sub = 0; sub < data.SubshaderCount; sub++)
            {
                var subshader = data.GetSubshader(sub);
                for (int passIndex = 0; passIndex < subshader.PassCount; passIndex++)
                {
                    var pass = subshader.GetPass(passIndex);
                    // Unity includes the built-in fallback's passes in this
                    // data. Check the exact named production HUD pass.
                    if (overlay && pass.Name != "Mobile HUD Overlay") continue;
                    Require(pass.HasShaderStage(ShaderType.Vertex) && pass.HasShaderStage(ShaderType.Fragment),
                        "Pass must contain both vertex and fragment programs.");
                    var fogModes = new List<string> { null };
                    foreach (string fog in new[] { "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" })
                        if (Declares(shader, sub, passIndex, fog)) fogModes.Add(fog);
                    int instanceModes = Declares(shader, sub, passIndex, "INSTANCING_ON") ? 2 : 1;
                    string[] clipKeywords = { "UNITY_UI_CLIP_RECT", "UNITY_UI_ALPHACLIP" };
                    if (overlay)
                        foreach (string keyword in clipKeywords)
                            Require(Declares(shader, sub, passIndex, keyword), "Missing UI keyword " + keyword);
                    int clipModes = overlay ? 4 : 1;
                    foreach (string fog in fogModes)
                    for (int instanced = 0; instanced < instanceModes; instanced++)
                    for (int clipping = 0; clipping < clipModes; clipping++)
                    {
                        var keywords = new List<string>();
                        if (fog != null) keywords.Add(fog);
                        if (instanced != 0) keywords.Add("INSTANCING_ON");
                        for (int bit = 0; bit < clipKeywords.Length; bit++)
                            if ((clipping & (1 << bit)) != 0) keywords.Add(clipKeywords[bit]);
                        foreach (var platform in Platforms)
                        {
                            var item = new Program { platform = platform.ToString(), pass = pass.Name,
                                subshader = sub, passIndex = passIndex, keywords = keywords.ToArray() };
                            evidence.programs.Add(item);
                            try
                            {
                                var compiled = pass.CompileVariant(ShaderType.Vertex, item.keywords, platform, BuildTarget.Android);
                                item.nativeSuccess = compiled.Success;
                                item.payloadBytes = compiled.ShaderData == null ? 0 : compiled.ShaderData.Length;
                                if (compiled.Messages != null) foreach (var message in compiled.Messages)
                                {
                                    if (message.severity == ShaderCompilerMessageSeverity.Error) item.errors.Add(message.message);
                                    else if (message.severity == ShaderCompilerMessageSeverity.Warning) item.warnings.Add(message.message);
                                }
                                if (item.payloadBytes > 0)
                                {
                                    item.payloadFile = "program-" + evidence.programs.Count.ToString("D2") + "-" + platform + ".bin";
                                    item.sha256 = Hash(compiled.ShaderData);
                                    File.WriteAllBytes(Path.Combine(folder, item.payloadFile), compiled.ShaderData);
                                }
                                item.passed = item.nativeSuccess && item.payloadBytes > 0 && item.errors.Count == 0 && item.warnings.Count == 0;
                            }
                            catch (Exception error) { item.errors.Add(error.GetBaseException().ToString()); }
                            Save();
                        }
                    }
                }
            }
            foreach (var message in ShaderUtil.GetShaderMessages(shader))
            {
                if (message.severity == ShaderCompilerMessageSeverity.Error) evidence.errors.Add(message.message);
                else if (message.severity == ShaderCompilerMessageSeverity.Warning) evidence.warnings.Add(message.message);
            }
            int minimumPrograms = Platforms.Length * (overlay ? 4 : 1);
            Require(evidence.programs.Count >= minimumPrograms, "Required Android shader programs are missing.");
            foreach (var item in evidence.programs)
                Require(item.passed, "Required Android shader variant failed: " + item.platform + "/" + item.pass);
            Require(evidence.errors.Count == 0 && evidence.warnings.Count == 0, "Shader import contains errors or warnings.");
        }

        public static void Run() => RunShader(ShaderPath, ShaderName, false);

        public static void RunMobileOverlay() => RunShader(OverlayPath, OverlayName, true);

        private static void RunShader(string shaderPath, string shaderName, bool overlay)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,
                "Dedicated batch Editor outside Play Mode is required.");
            string requested = Environment.GetEnvironmentVariable("AARIS_TACTICAL_SHADER_QA_DIR");
            folder = Path.GetFullPath(string.IsNullOrWhiteSpace(requested) ? "/tmp/aaris-tactical-systems-shader-qa" : requested);
            Require(folder.StartsWith("/tmp/", StringComparison.Ordinal), "QA output must remain under /tmp.");
            Directory.CreateDirectory(folder);
            evidence = new Evidence { unity = Application.unityVersion, shaderPath = shaderPath,
                sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                utcStarted = DateTime.UtcNow.ToString("O"), editorGraphicsAPI = SystemInfo.graphicsDeviceType.ToString() };
            if (overlay) evidence.scope = "Native Android GLES3x and Vulkan compilation of the mobile UI overlay, " +
                "including rectangular clipping and alpha clip keyword combinations. No player build or handset profiling.";
            bool oldAsync = ShaderUtil.allowAsyncCompilation;
            int exit = 1;
            try
            {
                Require(Application.unityVersion == "6000.3.26f1", "Exact requested Unity version is required.");
                CheckCompilers();
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
                Require(shader != null && shader.name == shaderName, "Production shader is missing or renamed.");
                evidence.shaderName = shader.name;
                evidence.shaderSha256 = Hash(File.ReadAllBytes(shaderPath));
                evidence.dependencyHash = AssetDatabase.GetAssetDependencyHash(shaderPath).ToString();
                ShaderUtil.allowAsyncCompilation = false;
                Compile(shader, overlay);
                evidence.result = "PASS";
                exit = 0;
            }
            catch (Blocked error) { evidence.result = "BLOCKED"; evidence.errors.Add(error.Message); exit = 2; }
            catch (Exception error) { evidence.result = "FAIL"; evidence.errors.Add(error.GetBaseException().ToString()); }
            finally
            {
                ShaderUtil.allowAsyncCompilation = oldAsync;
                evidence.utcFinished = DateTime.UtcNow.ToString("O");
                Save();
                File.WriteAllText(Path.Combine(folder, "report.txt"), "RESULT=" + evidence.result +
                    "\nUNITY=" + evidence.unity + "\nPROGRAMS=" + evidence.programs.Count +
                    "\nANDROID_PLAYER_BUILT=false\nANDROID_DEVICE_TESTED=false\n");
            }
            Debug.Log("AARIS_TACTICAL_SHADER_QA_" + evidence.result + " programs=" + evidence.programs.Count);
            EditorApplication.Exit(exit);
        }
    }
}
#endif
