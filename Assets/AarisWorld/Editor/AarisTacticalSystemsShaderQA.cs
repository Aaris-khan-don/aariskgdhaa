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
    /// <summary>Compile selected production shaders using both native Android shader compilers. No player build.</summary>
    public static class AarisTacticalSystemsShaderQA
    {
        private const string ShaderPath = "Assets/Resources/AarisAirdropSmoke.shader";
        private const string ShaderName = "Aaris/TacticalAirdropSmoke";
        private const string OverlayPath = "Assets/Resources/AarisHUDOverlay.shader";
        private const string OverlayName = "Aaris/UI/MobileOverlay";
        private const string SubjectPath = "Assets/Resources/AarisMobileSubjectLit.shader";
        private const string SubjectName = "Aaris/Mobile Subject Lit";
        private const string RivalPrefabPath =
            "Assets/Resources/AarisCharacters/Primary/TacticalSoldier/TacticalSoldier.fbx";
        private const string WardrobeMaterialPath =
            "Assets/Resources/AarisCharacters/Primary/TacticalSoldier/Vanguard/AarisVanguardCoat.mat";
        private static readonly ShaderCompilerPlatform[] Platforms =
            { ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan };
        private static Evidence evidence;
        private static string folder;

        [Serializable] private sealed class Evidence
        {
            public string result = "RUNNING", unity, sourceCommit, utcStarted, utcFinished;
            public string shaderPath, shaderName, shaderSha256, dependencyHash, editorGraphicsAPI;
            public string subjectPrefabPath, subjectPrefabDependencyHash;
            public List<MaterialProfile> materialProfiles = new List<MaterialProfile>();
            public List<PassDeclaration> passDeclarations = new List<PassDeclaration>();
            public int distinctInstancingPayloadPairs;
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

        [Serializable] private sealed class MaterialProfile
        {
            public string path, name, sha256, dependencyHash;
            public string[] keywords;
            public bool instancingEnabled;
            public int renderQueue;
        }

        [Serializable] private sealed class PassDeclaration
        {
            public string pass, keywordShaderPath, keywordShaderName, keywordShaderSha256, keywordDependencyHash;
            public string usePass;
            public int consumerPassIndex, keywordSubshader, keywordPassIndex;
            public int ownerSubshaderCount, matchingOwnerPassCount;
            public string[] consumerKeywords, declaredKeywords, ownerPassLayout;
        }

        [Serializable] private sealed class Program
        {
            public string platform, pass, payloadFile, sha256;
            public string materialPath, scenario;
            public string[] omittedMaterialKeywords;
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

        private static List<MaterialProfile> RivalMaterialProfiles(Shader shader)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RivalPrefabPath);
            Require(prefab != null, "Actual TacticalSoldier FBX prefab is unavailable.");
            evidence.subjectPrefabPath = RivalPrefabPath;
            evidence.subjectPrefabDependencyHash = AssetDatabase.GetAssetDependencyHash(RivalPrefabPath).ToString();
            var unique = new HashSet<Material>();
            foreach (SkinnedMeshRenderer renderer in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            foreach (Material material in renderer.sharedMaterials)
            {
                if (material == null || !unique.Add(material)) continue;
                Require(material.shader == shader,
                    "Actual rival material uses an unexpected shader: " + AssetDatabase.GetAssetPath(material));
                string path = AssetDatabase.GetAssetPath(material);
                Require(!string.IsNullOrEmpty(path) && File.Exists(path), "Rival material must be a serialized asset.");
                string[] keywords = material.shaderKeywords;
                Array.Sort(keywords, StringComparer.Ordinal);
                evidence.materialProfiles.Add(new MaterialProfile {
                    path = path, name = material.name, sha256 = Hash(File.ReadAllBytes(path)),
                    dependencyHash = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                    keywords = keywords, instancingEnabled = material.enableInstancing, renderQueue = material.renderQueue });
            }
            evidence.materialProfiles.Sort((left, right) => StringComparer.Ordinal.Compare(left.path, right.path));
            Require(evidence.materialProfiles.Count == 5,
                "Expected the actual rival's five authored material profiles; review coverage if the rig changes.");
            bool hasFace = false, hasGear = false;
            foreach (MaterialProfile profile in evidence.materialProfiles)
            {
                hasFace |= Array.IndexOf(profile.keywords, "_AARIS_HERO_FACE") >= 0;
                hasGear |= Array.IndexOf(profile.keywords, "_AARIS_HERO_GEAR") >= 0;
            }
            Require(hasFace && hasGear, "Actual rival face and gear keyword profiles must both be covered.");
            return evidence.materialProfiles;
        }

        private static List<MaterialProfile> WardrobeMaterialProfiles(Shader shader)
        {
            Material material = AssetDatabase.LoadAssetAtPath<Material>(WardrobeMaterialPath);
            Require(material != null && material.shader == shader,
                "Actual wardrobe source material must use the production subject shader.");
            Require(AssetDatabase.GetAssetPath(material) == WardrobeMaterialPath && File.Exists(WardrobeMaterialPath),
                "Wardrobe source material must be the serialized coat asset.");
            string[] keywords = material.shaderKeywords;
            Array.Sort(keywords, StringComparer.Ordinal);
            Require(keywords.Length == 3 && new HashSet<string>(keywords, StringComparer.Ordinal).SetEquals(
                new[] { "_AARIS_HERO_GEAR", "_METALLICSPECGLOSSMAP", "_NORMALMAP" }),
                "Wardrobe source keyword profile changed; review its native shader coverage.");
            evidence.materialProfiles.Add(new MaterialProfile {
                path = WardrobeMaterialPath, name = material.name,
                sha256 = Hash(File.ReadAllBytes(WardrobeMaterialPath)),
                dependencyHash = AssetDatabase.GetAssetDependencyHash(WardrobeMaterialPath).ToString(),
                keywords = keywords, instancingEnabled = material.enableInstancing, renderQueue = material.renderQueue });
            Require(evidence.materialProfiles.Count == 1, "Expected one actual wardrobe source material profile.");
            return evidence.materialProfiles;
        }

        private static void CompileRivalProgram(ShaderData.Pass pass, int passIndex,
            MaterialProfile profile, string scenario, string[] keywords, string[] omitted,
            ShaderCompilerPlatform platform)
        {
            var item = new Program { platform = platform.ToString(), pass = pass.Name,
                subshader = 0, passIndex = passIndex, materialPath = profile.path,
                scenario = scenario, keywords = keywords, omittedMaterialKeywords = omitted };
            evidence.programs.Add(item);
            try
            {
                // These Android targets return a combined vertex/fragment
                // payload from Vertex. A separate fragment payload can be empty.
                var compiled = pass.CompileVariant(ShaderType.Vertex, keywords, platform, BuildTarget.Android);
                item.nativeSuccess = compiled.Success;
                item.payloadBytes = compiled.ShaderData == null ? 0 : compiled.ShaderData.Length;
                if (compiled.Messages != null) foreach (var message in compiled.Messages)
                {
                    if (message.severity == ShaderCompilerMessageSeverity.Error) item.errors.Add(message.message);
                    else if (message.severity == ShaderCompilerMessageSeverity.Warning) item.warnings.Add(message.message);
                }
                if (item.payloadBytes > 0)
                {
                    item.payloadFile = "program-" + evidence.programs.Count.ToString("D3") + "-" + platform + ".bin";
                    item.sha256 = Hash(compiled.ShaderData);
                    File.WriteAllBytes(Path.Combine(folder, item.payloadFile), compiled.ShaderData);
                }
                item.passed = item.nativeSuccess && item.payloadBytes > 0 && item.errors.Count == 0 && item.warnings.Count == 0;
            }
            catch (Exception error) { item.errors.Add(error.GetBaseException().ToString()); }
            Save();
        }

        private static HashSet<string> RivalPassKeywords(Shader consumer, int consumerIndex,
            ShaderData.Pass consumerPass, bool forward)
        {
            var declaration = new PassDeclaration { pass = consumerPass.Name, consumerPassIndex = consumerIndex };
            // Keep partial resolution diagnostics even when a later gate fails.
            evidence.passDeclarations.Add(declaration);
            var consumerKeywords = new List<string>();
            foreach (var keyword in ShaderUtil.GetPassKeywords(consumer, new PassIdentifier(0, (uint)consumerIndex)))
                consumerKeywords.Add(keyword.name);
            consumerKeywords.Sort(StringComparer.Ordinal);
            declaration.consumerKeywords = consumerKeywords.ToArray();
            Shader keywordShader = consumer;
            string keywordPath = SubjectPath;
            string physicalPath = SubjectPath;
            int keywordSubshader = 0, keywordIndex = consumerIndex;
            if (!forward)
            {
                // Unity's imported UsePass entry can omit the owner's keyword
                // declarations. Resolve that exact owner rather than dropping
                // instancing or normal-map variants from the native gate.
                keywordPath = "Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader";
                keywordShader = AssetDatabase.LoadAssetAtPath<Shader>(keywordPath);
                Require(keywordShader != null, "Production UsePass shader owner is unavailable.");
                declaration.usePass = keywordShader.name + "/" + consumerPass.Name.ToUpperInvariant();
                Require(File.ReadAllText(SubjectPath).IndexOf("UsePass \"" + declaration.usePass + "\"", StringComparison.Ordinal) >= 0,
                    "Subject pass does not reference the reviewed URP owner: " + consumerPass.Name);
                var ownerData = ShaderUtil.GetShaderData(keywordShader);
                declaration.ownerSubshaderCount = ownerData.SubshaderCount;
                var layout = new List<string>();
                keywordIndex = -1;
                // ShaderData includes fallback subshaders. Inspect all of them
                // instead of equating the source file's SubShader count with
                // the imported layout. A unique match makes UsePass selection
                // unambiguous; multiple matches need explicit support review.
                for (int sub = 0; sub < ownerData.SubshaderCount; sub++)
                {
                    var owner = ownerData.GetSubshader(sub);
                    layout.Add("subshader=" + sub + "; passes=" + owner.PassCount);
                    for (int index = 0; index < owner.PassCount; index++)
                    {
                        var candidate = owner.GetPass(index);
                        layout.Add(sub + "/" + index + ":" + candidate.Name);
                        if (!string.Equals(candidate.Name, consumerPass.Name, StringComparison.OrdinalIgnoreCase)) continue;
                        declaration.matchingOwnerPassCount++;
                        keywordSubshader = sub;
                        keywordIndex = index;
                    }
                }
                declaration.ownerPassLayout = layout.ToArray();
                Require(declaration.matchingOwnerPassCount == 1,
                    "Expected one unambiguous imported pass owner for " + consumerPass.Name +
                    "; matches=" + declaration.matchingOwnerPassCount + "; " + string.Join(", ", declaration.ownerPassLayout));
                var selected = ownerData.GetSubshader(keywordSubshader).GetPass(keywordIndex);
                Require(selected.HasShaderStage(ShaderType.Vertex) && selected.HasShaderStage(ShaderType.Fragment),
                    "Imported pass owner is missing a shader stage: " + consumerPass.Name);
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(keywordPath);
                Require(package != null, "Installed URP package source cannot be resolved.");
                physicalPath = Path.Combine(package.resolvedPath, "Shaders/Lit.shader");
            }
            Require(File.Exists(physicalPath), "Keyword owner source is unavailable: " + physicalPath);
            declaration.keywordShaderPath = keywordPath;
            declaration.keywordShaderName = keywordShader.name;
            declaration.keywordShaderSha256 = Hash(File.ReadAllBytes(physicalPath));
            declaration.keywordDependencyHash = AssetDatabase.GetAssetDependencyHash(keywordPath).ToString();
            declaration.keywordSubshader = keywordSubshader;
            declaration.keywordPassIndex = keywordIndex;
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var keyword in ShaderUtil.GetPassKeywords(keywordShader, new PassIdentifier((uint)keywordSubshader, (uint)keywordIndex)))
                declared.Add(keyword.name);
            var sorted = new List<string>(declared);
            sorted.Sort(StringComparer.Ordinal);
            declaration.declaredKeywords = sorted.ToArray();
            return declared;
        }

        private static void CompileRivalSubject(Shader shader)
        {
            CompileSubjectProfiles(shader, RivalMaterialProfiles(shader));
            Require(evidence.programs.Count == 120,
                "Five material profiles must produce all 120 selected native Android subject programs.");
            Require(evidence.distinctInstancingPayloadPairs == 60,
                "All sixty ordinary/instanced native payload pairs must remain distinguishable.");
        }

        private static void CompileWardrobeSubject(Shader shader)
        {
            CompileSubjectProfiles(shader, WardrobeMaterialProfiles(shader));
            Require(evidence.programs.Count == 24,
                "One wardrobe profile must produce all 24 selected native Android subject programs.");
            Require(evidence.distinctInstancingPayloadPairs == 12,
                "All twelve wardrobe ordinary/instanced native payload pairs must remain distinguishable.");
        }

        private static void CompileSubjectProfiles(Shader shader, List<MaterialProfile> profiles)
        {
            var data = ShaderUtil.GetShaderData(shader);
            Require(data.SubshaderCount == 1, "Reviewed subject shader must have one production subshader.");
            var subshader = data.GetSubshader(0);
            var found = new HashSet<string>(StringComparer.Ordinal);
            int expectedPrograms = 0;
            for (int index = 0; index < subshader.PassCount; index++)
            {
                var pass = subshader.GetPass(index);
                bool forward = pass.Name == "SubjectForward";
                bool covered = forward || pass.Name == "ShadowCaster" || pass.Name == "DepthOnly" || pass.Name == "DepthNormals";
                // Meta/lightmap baking is not part of this moving rival gate.
                if (!covered) continue;
                Require(found.Add(pass.Name), "Ambiguous production subject pass: " + pass.Name);
                Require(pass.HasShaderStage(ShaderType.Vertex) && pass.HasShaderStage(ShaderType.Fragment),
                    "Subject pass must have vertex and fragment stages: " + pass.Name);
                HashSet<string> declared = RivalPassKeywords(shader, index, pass, forward);
                Require(declared.Contains("INSTANCING_ON"), "Ordinary instancing is missing from " + pass.Name);
                string[][] lighting = forward ? new[] {
                    new string[0],
                    new[] { "_MAIN_LIGHT_SHADOWS" },
                    new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT_LOW", "FOG_LINEAR" }
                } : new[] { new string[0] };
                string[] scenarios = forward ? new[] { "base", "main-light-shadow", "cascade-soft-low-linear-fog" }
                    : new[] { pass.Name == "ShadowCaster" ? "directional-shadow" : "depth" };
                foreach (string[] additions in lighting)
                    foreach (string keyword in additions)
                        Require(declared.Contains(keyword), "Selected mobile keyword is absent from " + pass.Name + ": " + keyword);
                foreach (MaterialProfile profile in profiles)
                {
                    var materialKeywords = new List<string>();
                    var omitted = new List<string>();
                    foreach (string keyword in profile.keywords)
                    {
                        if (declared.Contains(keyword)) materialKeywords.Add(keyword);
                        else omitted.Add(keyword);
                    }
                    // Authored features all belong to the production forward
                    // pass. Depth/shadow UsePass programs deliberately omit
                    // face, gear and other surface-only material keywords.
                    if (forward) Require(omitted.Count == 0,
                        "Uncovered forward material keyword on " + profile.path + ": " + string.Join(",", omitted));
                    for (int scenario = 0; scenario < lighting.Length; scenario++)
                    for (int instanced = 0; instanced < 2; instanced++)
                    {
                        var keywords = new List<string>(materialKeywords);
                        foreach (string keyword in lighting[scenario])
                            if (!keywords.Contains(keyword)) keywords.Add(keyword);
                        if (instanced != 0 && !keywords.Contains("INSTANCING_ON")) keywords.Add("INSTANCING_ON");
                        keywords.Sort(StringComparer.Ordinal);
                        foreach (var platform in Platforms)
                        {
                            expectedPrograms++;
                            CompileRivalProgram(pass, index, profile,
                                scenarios[scenario] + (instanced != 0 ? "/instanced" : "/ordinary"),
                                keywords.ToArray(), omitted.ToArray(), platform);
                        }
                    }
                }
            }
            Require(found.SetEquals(new[] { "SubjectForward", "ShadowCaster", "DepthOnly", "DepthNormals" }),
                "Required production subject forward, shadow and depth passes were not all found.");
            foreach (var message in ShaderUtil.GetShaderMessages(shader))
            {
                if (message.severity == ShaderCompilerMessageSeverity.Error) evidence.errors.Add(message.message);
                else if (message.severity == ShaderCompilerMessageSeverity.Warning) evidence.warnings.Add(message.message);
            }
            Require(evidence.programs.Count == expectedPrograms,
                "Material profiles must produce every selected native Android subject program.");
            foreach (var item in evidence.programs)
                Require(item.passed, "Native subject program failed: " + item.platform + "/" + item.pass + "/" + item.materialPath + "/" + item.scenario);
            foreach (var instanced in evidence.programs)
            {
                if (!instanced.scenario.EndsWith("/instanced", StringComparison.Ordinal)) continue;
                string ordinaryScenario = instanced.scenario.Substring(0, instanced.scenario.Length - 10) + "/ordinary";
                Program ordinary = evidence.programs.Find(item => item.platform == instanced.platform && item.pass == instanced.pass &&
                    item.materialPath == instanced.materialPath && item.scenario == ordinaryScenario);
                Require(ordinary != null && ordinary.sha256 != instanced.sha256,
                    "Native subject pass did not produce distinct ordinary/instanced payloads: " +
                    instanced.platform + "/" + instanced.pass + "/" + instanced.materialPath + "/" + instanced.scenario);
                evidence.distinctInstancingPayloadPairs++;
            }
            Require(evidence.distinctInstancingPayloadPairs * 2 == expectedPrograms,
                "All selected ordinary/instanced native payload pairs must remain distinguishable.");
            Require(evidence.errors.Count == 0 && evidence.warnings.Count == 0, "Subject shader import contains diagnostics.");
        }

        public static void Run() => RunShader(ShaderPath, ShaderName, false);

        public static void RunMobileOverlay() => RunShader(OverlayPath, OverlayName, true);

        public static void RunRivalSubject() => RunShader(SubjectPath, SubjectName, false, true);

        public static void RunWardrobeSubject() => RunShader(SubjectPath, SubjectName, false, false, true);

        private static void RunShader(string shaderPath, string shaderName, bool overlay,
            bool rivalSubject = false, bool wardrobeSubject = false)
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
            if (rivalSubject) evidence.scope = "Native Android GLES3x and Vulkan compilation of the actual TacticalSoldier prefab's " +
                "five authored material keyword profiles. Covers SubjectForward base, main-light shadow, and cascade/soft-low/linear-fog " +
                "scenarios, plus directional ShadowCaster, DepthOnly and DepthNormals; each with ordinary instancing disabled and enabled. " +
                "UsePass keyword declarations are resolved from the hashed installed URP owner; native variants still compile on the " +
                "consuming subject pass, with distinct ordinary/instanced payloads required. Only pass-declared keywords are sent to " +
                "the native compiler. This is selected material/pass coverage, not all shader " +
                "combinations, player stripping, driver pipeline-state warmup, device pixels, or handset performance.";
            if (wardrobeSubject) evidence.scope = "Native Android GLES3x and Vulkan compilation of the actual serialized Vanguard coat source " +
                "material and its exact hero-gear, normal and metallic-map keywords. The wardrobe colourways inherit this shader and " +
                "keyword profile while replacing textures. Covers SubjectForward base, main-light shadow and cascade/soft-low/linear-fog, " +
                "plus directional ShadowCaster, DepthOnly and DepthNormals, with ordinary instancing disabled and enabled. " +
                "UsePass ownership, native diagnostics and distinct ordinary/instanced payload checks are unchanged. " +
                "This does not verify portrait UI pixels, texture appearance, player stripping or handset frame timing.";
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
                if (rivalSubject) CompileRivalSubject(shader);
                else if (wardrobeSubject) CompileWardrobeSubject(shader);
                else Compile(shader, overlay);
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
                    "\nMATERIAL_PROFILES=" + evidence.materialProfiles.Count +
                    "\nANDROID_PLAYER_BUILT=false\nANDROID_DEVICE_TESTED=false\n");
            }
            Debug.Log("AARIS_TACTICAL_SHADER_QA_" + evidence.result + " programs=" + evidence.programs.Count);
            EditorApplication.Exit(exit);
        }
    }
}
#endif
