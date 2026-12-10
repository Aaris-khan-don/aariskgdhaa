#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview.Editor
{
    /// <summary>Editor-only Android shader compilation; never builds a player.</summary>
    public static class AarisCombatShaderQA
    {
        private const string ParticleShader = "Universal Render Pipeline/Particles/Unlit";
        private const string ParticleGuid = "0406db5a14f94604a8c57ccfbc9f3b46";
        private static readonly ShaderCompilerPlatform[] Platforms =
            { ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan };
        private static Evidence evidence;
        private static string directory;

        [Serializable]
        private sealed class Evidence
        {
            public string result = "RUNNING", unity, editorGraphicsAPI, activeBuildTarget;
            public string scope = "Unity native Android shader-only compilation of the retained impact particle forward pass. " +
                "Dust and metal use the same transparent shader program with different blend factors. " +
                "Exercises each declared fog mode with and without ordinary instancing. " +
                "Does not verify player stripping, GPU pipeline-state creation, device pixels, or performance.";
            public bool androidBuildSupport, androidShaderCompilationMeasured;
            public bool androidPlayerBuilt = false, androidDeviceTested = false;
            public string materialPath, materialDependencyHash, shaderPath, shaderGuid, shaderDependencyHash, pass;
            public string[] materialKeywords, ignoredLegacyMaterialKeywords, passKeywords;
            public int passIndex = -1, nativeWarningCount, nativeErrorCount;
            public List<Capability> capabilities = new List<Capability>();
            public List<ProgramResult> programs = new List<ProgramResult>();
            public List<string> warnings = new List<string>(), errors = new List<string>(), nativeMessages = new List<string>();
        }

        [Serializable]
        private sealed class Capability
        {
            public string platform, detail;
            public bool available;
        }

        [Serializable]
        private sealed class ProgramResult
        {
            public string platform, payload, sha256;
            public string stage = "Vertex (combined vertex and fragment)";
            public string[] keywords;
            public bool nativeSuccess, passed;
            public int payloadBytes;
            public List<string> warnings = new List<string>(), errors = new List<string>();
        }

        private sealed class Blocked : Exception
        {
            internal Blocked(string message) : base(message) { }
        }

        private static void Need(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Save() => File.WriteAllText(
            Path.Combine(directory, "android-shader-evidence.json"), JsonUtility.ToJson(evidence, true));

        private static void Log(string message, string trace, LogType type)
        {
            if (type == LogType.Warning) evidence.nativeWarningCount++;
            else if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                evidence.nativeErrorCount++;
            else return;
            if (evidence.nativeMessages.Count < 32) evidence.nativeMessages.Add(type + ": " + message);
        }

        private static void CheckCapabilities()
        {
            evidence.androidBuildSupport = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
            // Same exact native overload used by AarisVehicleFleetAndroidShaderQA.
            var probe = typeof(ShaderUtil).GetMethod("CanBuildShadersFor", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(ShaderCompilerPlatform), typeof(BuildTarget) }, null);
            foreach (ShaderCompilerPlatform platform in Platforms)
            {
                var capability = new Capability { platform = platform.ToString() };
                evidence.capabilities.Add(capability);
                if (!evidence.androidBuildSupport) capability.detail = "Android build support module unavailable.";
                else if (probe == null) capability.detail = "Exact native compiler capability API unavailable.";
                else
                {
                    try
                    {
                        capability.available = (bool)probe.Invoke(null, new object[] { platform, BuildTarget.Android });
                        capability.detail = capability.available ? "Native compiler available." : "Native compiler unavailable.";
                    }
                    catch (Exception ex) { capability.detail = ex.GetBaseException().ToString(); }
                }
            }
            if (!evidence.androidBuildSupport || evidence.capabilities.Any(item => !item.available))
                throw new Blocked("Both Android GLES3x and Vulkan native compilers are required; no player build was requested.");
        }

        private static void Compile()
        {
            Material template = Resources.Load<Material>("AarisCombatImpactTemplate");
            Need(template != null && template.shader != null && template.shader.name == ParticleShader,
                "Production Resources particle material is missing or references the wrong shader.");
            Shader shader = template.shader;
            evidence.materialPath = AssetDatabase.GetAssetPath(template);
            evidence.materialDependencyHash = AssetDatabase.GetAssetDependencyHash(evidence.materialPath).ToString();
            evidence.shaderPath = AssetDatabase.GetAssetPath(shader);
            evidence.shaderGuid = AssetDatabase.AssetPathToGUID(evidence.shaderPath);
            evidence.shaderDependencyHash = AssetDatabase.GetAssetDependencyHash(evidence.shaderPath).ToString();
            Need(evidence.shaderGuid == ParticleGuid, "Particle material does not reference the installed URP shader GUID.");
            string[] serializedKeywords = template.shaderKeywords;
            evidence.materialKeywords = serializedKeywords
                .Where(name => shader.keywordSpace.FindKeyword(name).isValid)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            evidence.ignoredLegacyMaterialKeywords = serializedKeywords
                .Where(name => !shader.keywordSpace.FindKeyword(name).isValid)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            // The Editor upgrader retains an inactive built-in-particle token.
            // Validate the actual URP keyword space rather than mistaking that
            // undeclared token for a second shader variant. Unknown tokens fail.
            Need(evidence.ignoredLegacyMaterialKeywords.All(name => name == "_FLIPBOOKBLENDING_OFF") &&
                evidence.materialKeywords.Length == 1 && evidence.materialKeywords[0] == "_SURFACE_TYPE_TRANSPARENT",
                "Production particle keyword set changed; update explicit compilation coverage.");
            Need(template.renderQueue == 3000 && template.GetFloat("_Surface") == 1f &&
                template.GetFloat("_ZWrite") == 0f, "Production particle template must be transparent without depth writes.");

            var data = ShaderUtil.GetShaderData(shader);
            Need(data.SubshaderCount > 0, "Particle shader has no subshader.");
            var subshader = data.GetSubshader(0);
            ShaderData.Pass forward = null;
            for (int i = 0; i < subshader.PassCount; i++)
            {
                var pass = subshader.GetPass(i);
                // URP 17.3's particle forward pass has no explicit LightMode;
                // identify its reviewed name instead of assuming a lit tag.
                if (pass.Name != "ForwardLit") continue;
                Need(forward == null, "Particle shader has ambiguous forward passes.");
                Need(pass.HasShaderStage(ShaderType.Vertex) && pass.HasShaderStage(ShaderType.Fragment),
                    "Particle forward pass must contain both vertex and fragment programs.");
                forward = pass;
                evidence.pass = pass.Name;
                evidence.passIndex = i;
                evidence.passKeywords = ShaderUtil.GetPassKeywords(shader, new PassIdentifier(0, (uint)i))
                    .Select(keyword => keyword.name).Distinct(StringComparer.Ordinal)
                    .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            }
            Need(forward != null, "Reviewed URP particle ForwardLit pass was not found.");
            var declared = new HashSet<string>(evidence.passKeywords, StringComparer.Ordinal);
            Need(evidence.materialKeywords.All(declared.Contains), "Material keyword is absent from the particle forward pass.");
            var fogModes = new List<string> { null };
            foreach (string fog in new[] { "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" })
                if (declared.Contains(fog)) fogModes.Add(fog);
            int instancingModes = template.enableInstancing && declared.Contains("INSTANCING_ON") ? 2 : 1;
            foreach (string fog in fogModes)
            for (int instancing = 0; instancing < instancingModes; instancing++)
            {
                var keywords = new List<string>(evidence.materialKeywords);
                if (fog != null) keywords.Add(fog);
                if (instancing != 0) keywords.Add("INSTANCING_ON");
                keywords.Sort(StringComparer.Ordinal);
                foreach (ShaderCompilerPlatform platform in Platforms)
                    CompileProgram(forward, keywords.ToArray(), platform);
            }
            foreach (var message in ShaderUtil.GetShaderMessages(shader))
            {
                if (message.severity == ShaderCompilerMessageSeverity.Error) evidence.errors.Add(message.message);
                else if (message.severity == ShaderCompilerMessageSeverity.Warning) evidence.warnings.Add(message.message);
            }
            Need(evidence.programs.Count == fogModes.Count * instancingModes * Platforms.Length &&
                evidence.programs.All(program => program.passed) && evidence.errors.Count == 0 && evidence.warnings.Count == 0 &&
                evidence.nativeErrorCount == 0 && evidence.nativeWarningCount == 0,
                "One or more required Android particle programs failed or produced diagnostics.");
        }

        private static void CompileProgram(ShaderData.Pass forward, string[] keywords, ShaderCompilerPlatform platform)
        {
            var item = new ProgramResult { platform = platform.ToString(), keywords = keywords };
            evidence.programs.Add(item);
            try
            {
                // GLES3x and Vulkan bundle both stages here. Asking for a
                // separate Fragment payload can legitimately return no bytes.
                var compiled = forward.CompileVariant(ShaderType.Vertex, keywords, platform, BuildTarget.Android);
                item.nativeSuccess = compiled.Success;
                item.payloadBytes = compiled.ShaderData == null ? 0 : compiled.ShaderData.Length;
                if (compiled.Messages != null) foreach (var message in compiled.Messages)
                {
                    if (message.severity == ShaderCompilerMessageSeverity.Error) item.errors.Add(message.message);
                    else if (message.severity == ShaderCompilerMessageSeverity.Warning) item.warnings.Add(message.message);
                }
                if (item.payloadBytes > 0)
                {
                    item.payload = "program-" + evidence.programs.Count.ToString("D2") + "-" + platform + ".bin";
                    File.WriteAllBytes(Path.Combine(directory, item.payload), compiled.ShaderData);
                    using (var hash = SHA256.Create())
                        item.sha256 = BitConverter.ToString(hash.ComputeHash(compiled.ShaderData)).Replace("-", "").ToLowerInvariant();
                }
                item.passed = item.nativeSuccess && item.payloadBytes > 0 && item.errors.Count == 0 && item.warnings.Count == 0;
            }
            catch (Exception ex) { item.errors.Add(ex.GetBaseException().ToString()); }
            Save();
        }

        public static void Run()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,
                "Dedicated batch Editor outside Play Mode is required.");
            string requested = Environment.GetEnvironmentVariable("AARIS_COMBAT_SHADER_QA_DIR");
            directory = Path.GetFullPath(string.IsNullOrWhiteSpace(requested) ? "/tmp/aaris-combat-shader-qa" : requested);
            Need(directory.StartsWith("/tmp/", StringComparison.Ordinal), "Shader QA output must remain under /tmp.");
            Directory.CreateDirectory(directory);
            evidence = new Evidence { unity = Application.unityVersion,
                editorGraphicsAPI = SystemInfo.graphicsDeviceType.ToString(),
                activeBuildTarget = EditorUserBuildSettings.activeBuildTarget.ToString() };
            bool oldAsync = ShaderUtil.allowAsyncCompilation;
            int exit = 1;
            Application.logMessageReceived += Log;
            try
            {
                CheckCapabilities();
                ShaderUtil.allowAsyncCompilation = false;
                Compile();
                evidence.androidShaderCompilationMeasured = true;
                evidence.result = "PASS";
                exit = 0;
            }
            catch (Blocked ex) { evidence.result = "BLOCKED"; evidence.errors.Add(ex.Message); exit = 2; }
            catch (Exception ex) { evidence.result = "FAIL"; evidence.errors.Add(ex.GetBaseException().ToString()); }
            finally
            {
                ShaderUtil.allowAsyncCompilation = oldAsync;
                Application.logMessageReceived -= Log;
                if (evidence.nativeErrorCount > 0 || evidence.nativeWarningCount > 0)
                {
                    evidence.result = "FAIL";
                    evidence.androidShaderCompilationMeasured = false;
                    exit = 1;
                }
                Save();
            }
            Debug.Log("AARIS_COMBAT_ANDROID_SHADER_QA_" + evidence.result + " programs=" + evidence.programs.Count +
                " nativeWarnings=" + evidence.nativeWarningCount + " nativeErrors=" + evidence.nativeErrorCount);
            EditorApplication.Exit(exit);
        }
    }
}
#endif
