#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Temporary companion to AarisVehicleFleetVisualQA. No player build or asset writes.
    public static class AarisVehicleFleetAndroidShaderQA
    {
        const string Automotive = "_AARIS_AUTOMOTIVE_FINISH";
        const string AutomotiveShader = "Aaris/Mobile Automotive Lit";
        const string GlazingShader = "Aaris/Mobile Vehicle Glazing";
        static readonly string[] FleetIds = { "Hatchback", "SUV", "GT", "Utility", "Bike" };
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        static readonly Type Fixture = typeof(AarisVehicleFleetVisualQA);
        static readonly ShaderCompilerPlatform[] Platforms = { ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan };
        static readonly Dictionary<Shader, Forward> forwards = new Dictionary<Shader, Forward>();
        static readonly Dictionary<Shader, List<Forward>> glazingDepths = new Dictionary<Shader, List<Forward>>();
        static readonly Dictionary<Shader, List<Forward>> automotiveCompanions = new Dictionary<Shader, List<Forward>>();
        static readonly Dictionary<string, Request> requests = new Dictionary<string, Request>(StringComparer.Ordinal);
        static readonly HashSet<string> automotiveSubjects = new HashSet<string>(StringComparer.Ordinal);
        static readonly HashSet<string> glazingSubjects = new HashSet<string>(StringComparer.Ordinal);
        static Evidence evidence;
        static string directory;

        [Serializable] sealed class Evidence
        {
            public string result = "RUNNING", unity, activeBuildTarget;
            public string target = "Android";
            public string editorGraphicsAPI;
            public string srpBatcherScope = "Native current-Editor shader/subshader layout compatibility using Unity Shader Inspector semantics. This is not Android driver, renderer/property-block batching, draw-count, or performance evidence.";
            public string scope = "Native shader-only cross-compilation of production fleet forward-pass material variants, including cached car lamp on/off materials and declared instancing/linear-fog exercises, plus automotive ShadowCaster/DepthOnly/DepthNormals and opaque car glazing DepthOnly/DepthNormalsOnly programs. No Android player build, stripping verification, device rendering, or performance measurement.";
            public string opticalCoverageScope = "Real enabled/active car renderer bindings must include glazing. Every automotive paint binding must have finite positive effective normal-variance AA. Per-platform counts identify successful combined forward programs for the named glazing derivative path and automotive/lens keyword branches; they are compilation evidence, not Android pixel execution, derivative-quality measurements, or disassembly. Vendor lens mode2 is a runtime uniform/texture branch within the automotive+metallic-map program. Stock URP GT clear lenses are compiled as collected materials but do not acquire the custom automotive AA. Global lighting/shadow/Forward+ combinations, non-forward passes other than the named automotive companion and car glazing depth passes, player stripping and device drivers are outside this fixture.";
            public bool androidBuildSupport, requireAutomotive, androidShaderCompilationMeasured;
            public string[] configuredAndroidGraphicsAPIs;
            public int nativeErrorCount, nativeWarningCount, compilerWarningCount, importWarningCount;
            public int qualityAntiAliasingBefore, qualityAntiAliasingAfterProbe, qualityAntiAliasingRestored;
            public bool qualityLODCrossFadeBefore, qualityLODCrossFadeAfterProbe, qualityLODCrossFadeRestored;
            public bool runtimeGraphicsSettingsRestored;
            public string settingsPreservationScope = "Restores the in-memory graphics values observed at executeMethod entry. Unity import/exit serialization is outside this check; the external runner must preserve exact prelaunch ProjectSettings bytes after Editor exit.";
            public List<string> errors = new List<string>(), nativeErrors = new List<string>();
            public List<string> nativeWarnings = new List<string>(), importWarnings = new List<string>();
            public string automotiveInstancingScope = "Per-platform plain and classic INSTANCING_ON automotive programs and automotive-off controls for every collected production paint subject. Compilation does not establish indexed property-block instance values, automatic draw grouping, Android driver execution or frame time.";
            public List<AutomotiveInstancingCoverage> automotiveInstancingCoverage = new List<AutomotiveInstancingCoverage>();
            public string automotiveCompanionScope = "Automotive ShadowCaster, DepthOnly and DepthNormals programs retain each production material's valid pass keyword subset and recorded enabled state; plain and classic INSTANCING_ON variants are required for every collected automotive subject on both Android compiler platforms. Compiling a disabled material pass does not enable it. Additional global shadow/LOD/render-layer combinations, Meta lightmapping and actual draw grouping are outside this fixture.";
            public List<Declaration> automotiveCompanionDeclarations = new List<Declaration>();
            public List<AutomotiveCompanionBinding> automotiveCompanionBindings = new List<AutomotiveCompanionBinding>();
            public List<AutomotiveCompanionCoverage> automotiveCompanionCoverage = new List<AutomotiveCompanionCoverage>();
            public List<Capability> capabilities = new List<Capability>();
            public List<Subject> subjects = new List<Subject>();
            public List<Declaration> shaders = new List<Declaration>();
            public List<MaterialState> materials = new List<MaterialState>();
            public List<PaintBinding> paintBindings = new List<PaintBinding>();
            public string paintLifecycleScope = "Production cars retain original shared instancing-enabled materials and indexed per-instance pigment/finish. Native lifecycle probes check lamp-cache preservation, continuous damaged MPB values, calibrated scoped managed allocation, and unchanged source materials across same-paint reuse and repaint. No Android GPU grouping or frame-time claim.";
            public List<InstancedPaintLifecycle> paintLifecycles = new List<InstancedPaintLifecycle>();
            public List<GlazingBinding> glazingBindings = new List<GlazingBinding>();
            public List<OpticalCoverage> opticalCoverage = new List<OpticalCoverage>();
            public string glazingDepthScope = "Actual opaque car glazing bindings require enabled DepthOnly and DepthNormals passes. GLES3x/Vulkan compile plain and instanced depth programs plus both world-normal and octahedral-normal packing paths. This is compilation evidence; depth-priming visibility, raster depth agreement and driver execution require separate native captures.";
            public List<Declaration> glazingDepthDeclarations = new List<Declaration>();
            public List<GlazingDepthCoverage> glazingDepthCoverage = new List<GlazingDepthCoverage>();
            public List<ProgramResult> programs = new List<ProgramResult>();
        }
        [Serializable] sealed class Capability { public string platform, detail; public bool available; }
        [Serializable] sealed class Subject { public string id, actualBodyAsset, actualWheelAsset; public bool factoryBuilt, usedFallback; }
        [Serializable] sealed class Declaration
        {
            public string shader, assetPath, dependencyHash, pass, lightMode, nativeLightMode;
            public int subshader, passIndex;
            public bool vertexStage, fragmentStage;
            public string[] declaredKeywords, forwardKeywords;
            public SrpBatcherState srpBatcher;
        }
        [Serializable] sealed class SrpBatcherState
        {
            public string result = "NOT_MEASURED", reason = "", detail = "";
            public int activeSubshader = -1, nativeCode = -1;
            public bool setPassReturnedTrue, nativeCodeRead;
        }
        [Serializable] sealed class MaterialState
        {
            public string subject, material, shader, origin;
            public bool instancingConfigured;
            public string[] reportedKeywords, enabledKeywords, forwardKeywords, undeclaredKeywords, keywordsOutsideForwardPass;
        }
        [Serializable] sealed class PaintBinding
        {
            public string subject, renderer, material, shader, metallicMap;
            public int slot;
            public bool indexedPaintOverride, indexedFinishOverrides, classicInstancingConfigured;
            public bool sharedPalettePaint, propertyBlockFree;
            public bool indexedSpecularAAOverride, rendererSpecularAAOverride;
            public float maskMode, referenceLuma, effectiveSpecularAA;
            public Color paint;
        }
        [Serializable] sealed class InstancedPaintLifecycle
        {
            public string subject;
            public int slots;
            public long firstDamageManagedBytes = -1, repeatedWearManagedBytes = -1;
            public long firstDamageAllocationEvents = -1, repeatedWearAllocationEvents = -1;
            public bool allocationControlsPassed, firstDamageByteCounterSupported, repeatedWearByteCounterSupported;
            public bool pristineIndexedOverrides, lampsPreservePaint, continuousDamagePreserved;
            public bool samePaintReuseSharesMaterials, repaintPreservesSourceMaterials, sourceMaterialContentsUnchanged;
        }
        [Serializable] sealed class GlazingBinding
        {
            public string subject, renderer, material, shader;
            public int slot;
            public bool indexedTransmissionTintOverride, rendererTransmissionTintOverride;
            public int renderQueue;
            public string renderType;
            public bool depthOnlyEnabled, depthNormalsEnabled;
            public Color effectiveTransmissionTint;
        }
        [Serializable] sealed class OpticalCoverage
        {
            public string platform;
            public int glazingCombinedPrograms, automotiveCombinedPrograms, vendorAtlasLensCombinedPrograms;
            public bool glazingDerivativeBranchCompiled, automotiveDerivativeBranchCompiled, vendorLensBranchCompiled;
        }
        [Serializable] sealed class AutomotiveInstancingCoverage
        {
            public string platform;
            public string[] expectedSubjects, plainSubjects, instancedSubjects, plainControlSubjects, instancedControlSubjects;
        }
        [Serializable] sealed class AutomotiveCompanionBinding
        {
            public string subject, material, origin, pass, lightMode;
            public bool passEnabled, instancingConfigured;
            public string[] enabledKeywords, passKeywords, keywordsOutsidePass;
        }
        [Serializable] sealed class AutomotiveCompanionCoverage
        {
            public string platform, pass, lightMode;
            public int passIndex;
            public string[] expectedSubjects, plainSubjects, instancedSubjects;
        }
        [Serializable] sealed class GlazingDepthCoverage
        {
            public string platform;
            public int depthOnlyPrograms, depthNormalsPrograms;
            public bool instancedDepthOnly, instancedDepthNormals, plainNormalPacking, octahedralNormalPacking;
        }
        [Serializable] sealed class ProgramResult
        {
            public string shader, pass, lightMode, nativeLightMode, platform, stage = "Vertex (combined vertex and fragment)", payload, sha256;
            public string[] keywords, origins;
            public bool nativeSuccess, passed;
            public int payloadBytes, subshader, passIndex;
            public List<string> warnings = new List<string>(), errors = new List<string>(), messages = new List<string>();
        }
        sealed class Forward { public Shader shader; public ShaderData.Pass pass; public Declaration declaration; public HashSet<string> keywords; }
        sealed class Request { public Forward forward; public string[] keywords; public readonly List<string> origins = new List<string>(); }
        sealed class Blocked : Exception { public Blocked(string message) : base(message) { } }

        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static FieldInfo Field(Type type, string name) => type.GetField(name, All) ?? throw new MissingFieldException(type.FullName, name);
        static object Read(object instance, string name) => Field(instance.GetType(), name).GetValue(instance);
        static void Write(object instance, string name, object value) => Field(instance.GetType(), name).SetValue(instance, value);
        static object FixtureCall(string name, params object[] args) => Fixture.GetMethod(name, All).Invoke(null, args);
        static object FixtureRead(string name) => Field(Fixture, name).GetValue(null);
        static string[] Ordered(IEnumerable<string> names) => names.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        static void Save() => File.WriteAllText(Path.Combine(directory, "android-shader-evidence.json"), JsonUtility.ToJson(evidence, true));
        static void Log(string message, string trace, LogType type)
        {
            if (type == LogType.Warning)
            {
                evidence.nativeWarningCount++;
                if (evidence.nativeWarnings.Count < 32) evidence.nativeWarnings.Add(message + "\n" + trace);
                return;
            }
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            evidence.nativeErrorCount++;
            if (evidence.nativeErrors.Count < 32) evidence.nativeErrors.Add(type + ": " + message + "\n" + trace);
        }

        static void CheckCapabilities()
        {
            evidence.androidBuildSupport = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
            evidence.configuredAndroidGraphicsAPIs = evidence.androidBuildSupport
                ? PlayerSettings.GetGraphicsAPIs(BuildTarget.Android).Select(x => x.ToString()).ToArray() : Array.Empty<string>();
            // Exact overload verified in UnityCsReference tag 6000.3.26f1. Do not guess if unavailable.
            var method = typeof(ShaderUtil).GetMethod("CanBuildShadersFor", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(ShaderCompilerPlatform), typeof(BuildTarget) }, null);
            foreach (var platform in Platforms)
            {
                var item = new Capability { platform = platform.ToString() }; evidence.capabilities.Add(item);
                if (!evidence.androidBuildSupport) item.detail = "Android build support unavailable; native compiler probe skipped.";
                else if (method == null) item.detail = "Exact CanBuildShadersFor(ShaderCompilerPlatform, BuildTarget) API unavailable.";
                else
                {
                    try { item.available = (bool)method.Invoke(null, new object[] { platform, BuildTarget.Android }); item.detail = item.available ? "Native compiler reports available." : "Native compiler reports unavailable."; }
                    catch (Exception e) { item.detail = e.GetBaseException().ToString(); }
                }
            }
            if (!evidence.androidBuildSupport || evidence.capabilities.Any(x => !x.available))
                throw new Blocked("Required Android module/compiler availability is not established for both GLES3x and Vulkan.");
        }

        static Forward ForwardFor(Shader shader)
        {
            if (forwards.TryGetValue(shader, out var existing)) return existing;
            var data = ShaderUtil.GetShaderData(shader);
            Need(data.SubshaderCount > 0, "Shader has no subshader: " + shader.name);
            var subshader = data.GetSubshader(0); Forward found = null;
            for (int i = 0; i < subshader.PassCount; i++)
            {
                var pass = subshader.GetPass(i); string mode = pass.FindTagValue(new ShaderTagId("LightMode")).name;
                if (mode != "UniversalForward" && mode != "UniversalForwardOnly" && mode != "SRPDefaultUnlit") continue;
                Need(found == null, "Ambiguous forward passes; review shader explicitly: " + shader.name);
                var id = new PassIdentifier(0, (uint)i);
                var declaration = new Declaration { shader = shader.name, assetPath = AssetDatabase.GetAssetPath(shader),
                    subshader = 0, passIndex = i, pass = pass.Name, lightMode = mode, nativeLightMode = mode,
                    vertexStage = pass.HasShaderStage(ShaderType.Vertex), fragmentStage = pass.HasShaderStage(ShaderType.Fragment),
                    declaredKeywords = Ordered(shader.keywordSpace.keywordNames),
                    forwardKeywords = Ordered(ShaderUtil.GetPassKeywords(shader, id).Select(x => x.name)) };
                declaration.dependencyHash = AssetDatabase.GetAssetDependencyHash(declaration.assetPath).ToString();
                Need(declaration.vertexStage && declaration.fragmentStage, "Forward pass lacks vertex/fragment stages: " + shader.name);
                found = new Forward { shader = shader, pass = pass, declaration = declaration,
                    keywords = new HashSet<string>(declaration.forwardKeywords, StringComparer.Ordinal) };
            }
            Need(found != null, "No explicit forward pass in first subshader: " + shader.name);
            forwards.Add(shader, found); evidence.shaders.Add(found.declaration); return found;
        }

        static List<Forward> GlazingDepthFor(Shader shader)
        {
            if (glazingDepths.TryGetValue(shader, out var existing)) return existing;
            Need(shader.name == GlazingShader, "Depth companion is restricted to car glazing.");
            var data = ShaderUtil.GetShaderData(shader);
            Need(data.SubshaderCount > 0, "Glazing has no subshader.");
            var subshader = data.GetSubshader(0);
            var found = new List<Forward>();
            foreach (string mode in new[] { "DepthOnly", "DepthNormalsOnly" })
            {
                Forward selected = null;
                for (int i = 0; i < subshader.PassCount; i++)
                {
                    var pass = subshader.GetPass(i);
                    if (pass.FindTagValue(new ShaderTagId("LightMode")).name != mode) continue;
                    Need(selected == null, "Ambiguous glazing depth pass: " + mode);
                    var id = new PassIdentifier(0, (uint)i);
                    var declaration = new Declaration { shader = shader.name, assetPath = AssetDatabase.GetAssetPath(shader),
                        subshader = 0, passIndex = i, pass = pass.Name, lightMode = mode, nativeLightMode = mode,
                        vertexStage = pass.HasShaderStage(ShaderType.Vertex), fragmentStage = pass.HasShaderStage(ShaderType.Fragment),
                        declaredKeywords = Ordered(shader.keywordSpace.keywordNames),
                        forwardKeywords = Ordered(ShaderUtil.GetPassKeywords(shader, id).Select(x => x.name)) };
                    declaration.dependencyHash = AssetDatabase.GetAssetDependencyHash(declaration.assetPath).ToString();
                    Need(declaration.vertexStage && declaration.fragmentStage, "Glazing depth pass lacks vertex/fragment stages: " + mode);
                    selected = new Forward { shader = shader, pass = pass, declaration = declaration,
                        keywords = new HashSet<string>(declaration.forwardKeywords, StringComparer.Ordinal) };
                }
                Need(selected != null, "Required glazing depth pass is missing: " + mode);
                found.Add(selected); evidence.glazingDepthDeclarations.Add(selected.declaration);
            }
            glazingDepths.Add(shader, found);
            return found;
        }

        static string NativePassInventory(Shader shader, ShaderData.Subshader subshader)
        {
            var observed = new List<string>();
            int runtimeCount = shader.subshaderCount > 0 ? shader.GetPassCountInSubshader(0) : 0;
            var tag = new ShaderTagId("LightMode");
            for (int i = 0; i < subshader.PassCount; i++)
            {
                var pass = subshader.GetPass(i);
                string runtimeTag = i < runtimeCount ? shader.FindPassTagValue(0, i, tag).name : "<no runtime pass>";
                observed.Add(i + ": name='" + pass.Name + "' editorTag='" + pass.FindTagValue(tag).name +
                    "' runtimeTag='" + runtimeTag + "' vertex=" + pass.HasShaderStage(ShaderType.Vertex) +
                    " fragment=" + pass.HasShaderStage(ShaderType.Fragment));
            }
            return " asset=" + AssetDatabase.GetAssetPath(shader) + " activeSubshader=" +
                ShaderUtil.GetShaderData(shader).ActiveSubshaderIndex + " editorPassCount=" + subshader.PassCount +
                " runtimePassCount=" + runtimeCount + " observed=[" + string.Join("; ", observed) + "]";
        }

        static List<Forward> AutomotiveCompanionsFor(Shader shader)
        {
            if (automotiveCompanions.TryGetValue(shader, out var existing)) return existing;
            Need(shader.name == AutomotiveShader, "Automotive companion lookup received another shader.");
            var data = ShaderUtil.GetShaderData(shader);
            Need(data.SubshaderCount > 0, "Automotive shader has no subshader.");
            var subshader = data.GetSubshader(0);
            var found = new List<Forward>();
            foreach (string mode in new[] { "ShadowCaster", "DepthOnly", "DepthNormals" })
            {
                Forward selected = null;
                for (int i = 0; i < subshader.PassCount; i++)
                {
                    var pass = subshader.GetPass(i);
                    string nativeMode = pass.FindTagValue(new ShaderTagId("LightMode")).name;
                    // Unity6000.3 canonicalizes its built-in ShadowCaster tag to
                    // SHADOWCASTER; retain the actual native value in the receipt.
                    // Other companion tags and every pass Name still match exactly.
                    if (nativeMode != mode && !(mode == "ShadowCaster" && nativeMode == "SHADOWCASTER")) continue;
                    Need(selected == null, "Ambiguous automotive companion pass: " + mode);
                    Need(pass.Name == mode, "Unexpected automotive companion pass name: " + pass.Name);
                    var id = new PassIdentifier(0, (uint)i);
                    var declaration = new Declaration { shader = shader.name, assetPath = AssetDatabase.GetAssetPath(shader),
                        subshader = 0, passIndex = i, pass = pass.Name, lightMode = mode, nativeLightMode = nativeMode,
                        vertexStage = pass.HasShaderStage(ShaderType.Vertex), fragmentStage = pass.HasShaderStage(ShaderType.Fragment),
                        declaredKeywords = Ordered(shader.keywordSpace.keywordNames),
                        forwardKeywords = Ordered(ShaderUtil.GetPassKeywords(shader, id).Select(x => x.name)) };
                    declaration.dependencyHash = AssetDatabase.GetAssetDependencyHash(declaration.assetPath).ToString();
                    Need(declaration.vertexStage && declaration.fragmentStage, "Automotive companion pass lacks vertex/fragment stages: " + mode);
                    selected = new Forward { shader = shader, pass = pass, declaration = declaration,
                        keywords = new HashSet<string>(declaration.forwardKeywords, StringComparer.Ordinal) };
                }
                Need(selected != null, "Required automotive companion pass is missing: " + mode + NativePassInventory(shader, subshader));
                Need(selected.keywords.Contains("INSTANCING_ON"), "Automotive companion pass lacks classic instancing: " + mode);
                found.Add(selected); evidence.automotiveCompanionDeclarations.Add(selected.declaration);
            }
            automotiveCompanions.Add(shader, found);
            return found;
        }

        static void CollectAutomotiveCompanionRequests(Material material, string subject, string[] enabled, string origin)
        {
            Need(material.enableInstancing, "Production automotive companion material disables instancing: " + origin);
            Need(!enabled.Contains("DOTS_INSTANCING_ON"), "Production automotive companion selected DOTS: " + origin);
            foreach (var companion in AutomotiveCompanionsFor(material.shader))
            {
                var actual = enabled.Where(companion.keywords.Contains).ToArray();
                evidence.automotiveCompanionBindings.Add(new AutomotiveCompanionBinding {
                    subject = subject, material = material.name, origin = origin, pass = companion.pass.Name,
                    lightMode = companion.declaration.lightMode,
                    passEnabled = material.GetShaderPassEnabled(companion.declaration.lightMode),
                    instancingConfigured = material.enableInstancing, enabledKeywords = enabled, passKeywords = actual,
                    keywordsOutsidePass = enabled.Where(x => !companion.keywords.Contains(x)).ToArray() });
                // Keep the production pass keyword subset, including normal-map
                // and alpha-clip state. Only instance selection differs in the pair.
                AddRequest(companion, actual, origin + ": automotive companion material");
                var plain = actual.Where(x => x != "INSTANCING_ON").ToArray();
                AddRequest(companion, plain, origin + ": plain automotive companion");
                AddRequest(companion, plain.Concat(new[] { "INSTANCING_ON" }), origin + ": classic instanced automotive companion");
            }
        }

        static void CollectGlazingDepthRequests(Material material, string origin)
        {
            foreach (var depth in GlazingDepthFor(material.shader))
            {
                Need(material.GetShaderPassEnabled(depth.declaration.lightMode), "Production glazing depth pass is disabled: " + depth.declaration.lightMode);
                var actual = material.enabledKeywords.Where(x => x.isValid).Select(x => x.name).Where(depth.keywords.Contains);
                AddRequest(depth, actual, origin + ": depth material");
                var exercised = new HashSet<string>(actual, StringComparer.Ordinal);
                Need(material.enableInstancing && depth.keywords.Contains("INSTANCING_ON"),
                    "Production glazing depth pass must retain declared instancing: " + depth.pass.Name);
                exercised.Add("INSTANCING_ON");
                AddRequest(depth, exercised, origin + ": instanced depth exercise");
                if (depth.declaration.lightMode == "DepthNormalsOnly")
                {
                    Need(depth.keywords.Contains("_GBUFFER_NORMALS_OCT"), "Glazing depth normals lack URP packing variant.");
                    exercised.Remove("_GBUFFER_NORMALS_OCT");
                    AddRequest(depth, exercised, origin + ": world-normal packing exercise");
                    exercised.Add("_GBUFFER_NORMALS_OCT");
                    AddRequest(depth, exercised, origin + ": octahedral-normal packing exercise");
                }
            }
        }

        static void AddRequest(Forward forward, IEnumerable<string> keywords, string origin)
        {
            string[] sorted = Ordered(keywords);
            Need(sorted.All(forward.keywords.Contains), "Requested keyword missing from pass: " + origin);
            string key = forward.shader.GetInstanceID() + "|" + forward.declaration.passIndex + "|" + string.Join(" ", sorted);
            if (!requests.TryGetValue(key, out var request))
            { request = new Request { forward = forward, keywords = sorted }; requests.Add(key, request); }
            if (!request.origins.Contains(origin)) request.origins.Add(origin);
        }

        static MaterialPropertyBlock EffectiveBlock(Renderer renderer, int slot, out bool indexed)
        {
            // Unity uses the per-material block when present, otherwise the
            // per-renderer block. It does not merge the two blocks.
            var block = new MaterialPropertyBlock(); renderer.GetPropertyBlock(block, slot);
            indexed = !block.isEmpty; if (!indexed) renderer.GetPropertyBlock(block);
            return block;
        }

        static void CollectPaintBinding(Renderer renderer, Material material, int slot, string subject)
        {
            if (!material.IsKeywordEnabled(Automotive)) return;
            Need(material.shader.name == AutomotiveShader, "Unexpected shader owns automotive keyword: " + material.shader.name);
            foreach (string property in new[] { "_AarisPaintColor", "_AarisPaintMaskMode", "_AarisPaintReferenceLuma",
                "_AarisPaintMetallic", "_AarisPaintSmoothness", "_AarisSpecularAA" })
                Need(material.HasProperty(property), "Automotive material lacks " + property + ": " + material.name);
            MaterialPropertyBlock block = EffectiveBlock(renderer, slot, out bool indexedBlock);
            float mode = block.HasProperty("_AarisPaintMaskMode") ? block.GetFloat("_AarisPaintMaskMode") : material.GetFloat("_AarisPaintMaskMode");
            float reference = block.HasProperty("_AarisPaintReferenceLuma") ? block.GetFloat("_AarisPaintReferenceLuma") : material.GetFloat("_AarisPaintReferenceLuma");
            bool overrideAA = block.HasProperty("_AarisSpecularAA");
            float aa = overrideAA ? block.GetFloat("_AarisSpecularAA") : material.GetFloat("_AarisSpecularAA");
            bool dedicated = subject == "GT" || subject == "Bike";
            Need(Mathf.Approximately(mode, dedicated ? 0f : 2f), "Unexpected production paint mask mode: " + subject + "/" + material.name);
            Need(reference > 0f && !float.IsNaN(reference) && !float.IsInfinity(reference), "Invalid paint reference luminance.");
            Need(aa > 0f && !float.IsNaN(aa) && !float.IsInfinity(aa),
                "Production automotive normal-variance AA must be finite and positive: " + subject + "/" + material.name);
            Texture metallicMap = material.GetTexture("_MetallicGlossMap");
            if (!dedicated) Need(metallicMap != null && material.IsKeywordEnabled("_METALLICSPECGLOSSMAP"),
                "Mixed atlas paint requires its existing metallic-map G mask: " + subject);
            bool indexed = indexedBlock && block.HasColor("_AarisPaintColor");
            bool indexedFinish = indexedBlock && block.HasProperty("_AarisPaintMetallic") &&
                block.HasProperty("_AarisPaintSmoothness") && block.HasProperty("_ClearCoatMask");
            bool classicInstancing = material.enableInstancing && ForwardFor(material.shader).keywords.Contains("INSTANCING_ON");
            Need(classicInstancing, "Production automotive material must declare and enable classic GPU instancing: " + subject);
            bool sharedPalette = material.name.StartsWith("Aaris Shared Vehicle Paint ", StringComparison.Ordinal);
            bool propertyBlockFree = !renderer.HasPropertyBlock();
            if (subject != "Bike") Need(!sharedPalette && !propertyBlockFree && indexed && indexedFinish,
                "Pristine car paint must preserve its original shared source and all four indexed per-instance finish overrides: " + subject);
            evidence.paintBindings.Add(new PaintBinding { subject = subject, renderer = renderer.name,
                material = material.name, shader = material.shader.name, slot = slot, maskMode = mode,
                referenceLuma = reference, indexedPaintOverride = indexed, indexedFinishOverrides = indexedFinish,
                classicInstancingConfigured = classicInstancing, sharedPalettePaint = sharedPalette,
                propertyBlockFree = propertyBlockFree, indexedSpecularAAOverride = indexedBlock && overrideAA,
                rendererSpecularAAOverride = !indexedBlock && overrideAA, effectiveSpecularAA = aa,
                paint = block.HasColor("_AarisPaintColor") ? block.GetColor("_AarisPaintColor") : material.GetColor("_AarisPaintColor"),
                metallicMap = metallicMap == null ? null : AssetDatabase.GetAssetPath(metallicMap) });
            automotiveSubjects.Add(subject);
        }

        static void CollectGlazingBinding(Renderer renderer, Material material, int slot, string subject)
        {
            if (subject == "Bike" || material.shader.name != GlazingShader) return;
            Need(material.HasProperty("_TransmissionTint"), "Production glazing tint property is missing: " + subject);
            string renderType = material.GetTag("RenderType", false);
            bool depthOnlyEnabled = material.FindPass("DepthOnly") >= 0 && material.GetShaderPassEnabled("DepthOnly");
            bool depthNormalsEnabled = material.FindPass("DepthNormals") >= 0 && material.GetShaderPassEnabled("DepthNormalsOnly");
            Need(renderType == "Opaque" && material.renderQueue >= (int)RenderQueue.Geometry &&
                material.renderQueue <= (int)RenderQueue.GeometryLast && !material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"),
                "Production car glazing must render opaque: " + subject);
            Need(depthOnlyEnabled && depthNormalsEnabled, "Production car glazing lacks an enabled depth companion: " + subject);
            MaterialPropertyBlock block = EffectiveBlock(renderer, slot, out bool indexedBlock);
            bool overrideTint = block.HasColor("_TransmissionTint");
            evidence.glazingBindings.Add(new GlazingBinding { subject = subject, renderer = renderer.name,
                material = material.name, shader = material.shader.name, slot = slot, indexedTransmissionTintOverride = indexedBlock && overrideTint,
                rendererTransmissionTintOverride = !indexedBlock && overrideTint,
                renderQueue = material.renderQueue, renderType = renderType,
                depthOnlyEnabled = depthOnlyEnabled, depthNormalsEnabled = depthNormalsEnabled,
                effectiveTransmissionTint = overrideTint ? block.GetColor("_TransmissionTint") : material.GetColor("_TransmissionTint") });
            glazingSubjects.Add(subject);
        }

        static void CollectMaterial(Material material, string subject, string binding)
        {
            Need(material != null && material.shader != null, "Missing material/shader: " + subject + "/" + binding);
            var shader = material.shader; var forward = ForwardFor(shader);
            var raw = Ordered(material.shaderKeywords);
            var enabled = Ordered(material.enabledKeywords.Where(x => x.isValid).Select(x => x.name));
            Need(Ordered(raw.Where(x => shader.keywordSpace.FindKeyword(x).isValid)).SequenceEqual(enabled),
                "Material keyword APIs disagree: " + subject + "/" + material.name);
            var actual = enabled.Where(forward.keywords.Contains).ToArray();
            string origin = subject + "/" + binding + "/" + material.name;
            var state = new MaterialState { subject = subject, material = material.name, shader = shader.name, origin = origin,
                instancingConfigured = material.enableInstancing, reportedKeywords = raw, enabledKeywords = enabled,
                forwardKeywords = actual, undeclaredKeywords = raw.Where(x => !shader.keywordSpace.FindKeyword(x).isValid).ToArray(),
                keywordsOutsideForwardPass = enabled.Where(x => !forward.keywords.Contains(x)).ToArray() };
            evidence.materials.Add(state);
            Need(!enabled.Contains(Automotive) || actual.Contains(Automotive), "Automotive keyword is not in material's forward pass.");
            AddRequest(forward, actual, origin + ": material");
            if (shader.name == GlazingShader) CollectGlazingDepthRequests(material, origin);
            var exercised = new HashSet<string>(actual, StringComparer.Ordinal);
            if (forward.keywords.Contains("FOG_LINEAR"))
            { exercised.Remove("FOG_EXP"); exercised.Remove("FOG_EXP2"); exercised.Add("FOG_LINEAR"); }
            if (material.enableInstancing && forward.keywords.Contains("INSTANCING_ON")) exercised.Add("INSTANCING_ON");
            AddRequest(forward, exercised, origin + ": declared instancing/linear-fog exercise");
            if (actual.Contains(Automotive))
            {
                Need(material.enableInstancing && forward.keywords.Contains("INSTANCING_ON"),
                    "Automotive material lacks enabled classic instancing: " + origin);
                Need(!actual.Contains("DOTS_INSTANCING_ON"), "Production MeshRenderer paint unexpectedly selected DOTS: " + origin);
                CollectAutomotiveCompanionRequests(material, subject, enabled, origin);
                // Compile the unmodified lighting/fog state with and without
                // classic per-instance values, as well as the existing fog exercise.
                var plain = actual.Where(x => x != "INSTANCING_ON").ToArray();
                AddRequest(forward, plain, origin + ": plain automotive paint");
                AddRequest(forward, plain.Concat(new[] { "INSTANCING_ON" }), origin + ": classic instanced automotive paint");
                var control = plain.Where(x => x != Automotive).ToArray();
                AddRequest(forward, control, origin + ": automotive-off control");
                AddRequest(forward, control.Concat(new[] { "INSTANCING_ON" }), origin + ": automotive-off classic instancing control");
                exercised.Remove(Automotive);
                AddRequest(forward, exercised, origin + ": automotive-off instancing/fog control");
            }
        }

        static void CollectMotorLampMaterials(GameObject root, string subject)
        {
            var motor = root.GetComponent<AarisVehicleMotor>();
            Need(motor != null, "Missing production car motor for lamp collection: " + subject);
            // Parked authored cars hide their extra lens renderers. Read the actual
            // cached materials without enabling renderers, driving inputs or keywords.
            foreach (string field in new[] { "headlampGlass", "headlampOn", "taillampGlass", "brakeLamp" })
            {
                var material = Read(motor, field) as Material;
                CollectMaterial(material, subject, "motor." + field);
            }
            var reversing = Read(motor, "reversingLamps") as Renderer;
            Need(reversing != null, "Missing production reverse-lamp renderer: " + subject);
            CollectMaterial(reversing.sharedMaterial, subject, "motor.reversingLamps.sharedMaterial");
        }

        static void Collect(GameObject root, string subject)
        {
            var seen = new HashSet<Material>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy ||
                    !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                Material[] materials = renderer.sharedMaterials;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    Material material = materials[slot];
                    if (material == null) continue;
                    Need(material.shader != null, "Missing shader: " + subject + "/" + material.name);
                    CollectPaintBinding(renderer, material, slot, subject);
                    CollectGlazingBinding(renderer, material, slot, subject);
                    if (!seen.Add(material)) continue;
                    CollectMaterial(material, subject, "visible." + renderer.name + ".slot" + slot);
                }
            }
            Need(seen.Count > 0, "No visible production materials: " + subject);
            if (subject != "Bike") CollectMotorLampMaterials(root, subject);
        }

        static bool SameColor(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < .00001f && Mathf.Abs(a.g - b.g) < .00001f &&
            Mathf.Abs(a.b - b.b) < .00001f && Mathf.Abs(a.a - b.a) < .00001f;

        static Vector3 ExpectedCarFinish(string id)
        {
            switch (id)
            {
                case "Hatchback": return new Vector3(.22f, .59f, .44f);
                case "SUV": return new Vector3(.25f, .61f, .49f);
                case "GT": return new Vector3(.31f, .59f, .51f);
                case "Utility": return new Vector3(.17f, .58f, .42f);
                default: throw new InvalidOperationException("Unknown production paint finish: " + id);
            }
        }

        static void NeedFinish(Material material, MaterialPropertyBlock block, bool automotive,
            Vector3 expected, string scope)
        {
            string metal = automotive ? "_AarisPaintMetallic" : "_Metallic";
            string smooth = automotive ? "_AarisPaintSmoothness" : "_Smoothness";
            Need(Mathf.Approximately(block != null ? block.GetFloat(metal) : material.GetFloat(metal), expected.x) &&
                Mathf.Approximately(block != null ? block.GetFloat(smooth) : material.GetFloat(smooth), expected.y) &&
                (!automotive || Mathf.Approximately(block != null ? block.GetFloat("_ClearCoatMask") :
                    material.GetFloat("_ClearCoatMask"), expected.z)), "Paint finish changed: " + scope);
        }

        static Color ExpectedSlotPaint(object slot, Color paint)
        {
            return (Color)typeof(AarisVehicleWorld).GetMethod("SelectPaintTint", All).Invoke(null,
                new object[] { Read(slot, "material"), paint, Read(slot, "atlas"), Read(slot, "civilian") });
        }

        static Material[] VerifyPristinePaint(AarisVehicleMotor motor, Color paint, Vector3 finish,
            Material[] expectedReferences = null)
        {
            var slots = (IList)Read(motor, "bodyPaintSlots");
            Need(slots.Count > 0, "No production paint slots");
            var result = new Material[slots.Count];
            for (int i = 0; i < slots.Count; i++)
            {
                object slot = slots[i];
                var renderer = (Renderer)Read(slot, "renderer");
                var source = (Material)Read(slot, "material");
                int index = (int)Read(slot, "index");
                bool automotive = (bool)Read(slot, "automotive");
                Material shared = renderer.sharedMaterials[index]; result[i] = shared;
                Need(shared != null && shared == source && shared.enableInstancing,
                    "Pristine paint must retain its original instancing-enabled shared material");
                var block = new MaterialPropertyBlock(); renderer.GetPropertyBlock(block, index);
                string pigment = automotive ? "_AarisPaintColor" : "_BaseColor";
                Need(renderer.HasPropertyBlock() && block.HasColor(pigment) &&
                    SameColor(block.GetColor(pigment), ExpectedSlotPaint(slot, paint)),
                    "Original indexed paint pigment changed");
                NeedFinish(shared, block, automotive, finish, motor.VehicleId + "/pristine");
                foreach (string texture in new[] { "_BaseMap", "_BumpMap", "_MetallicGlossMap", "_EmissionMap" })
                    if (source.HasProperty(texture)) Need(shared.GetTexture(texture) == source.GetTexture(texture),
                        "Shared paint replaced an original texture: " + texture);
                if (expectedReferences != null) Need(shared == expectedReferences[i],
                    "Paint reuse allocated/replaced an original shared material");
            }
            return result;
        }

        static void VerifyInstancedPaintLifecycle(GameObject root, AarisVehicleWorld world, string id, int colorIndex)
        {
            var motor = root.GetComponent<AarisVehicleMotor>();
            Need(motor != null && motor.Damage01 == 0f, "Expected a pristine production car");
            var colors = (Color[])typeof(AarisVehicleWorld).GetField("BodyPaintColours", All).GetValue(null);
            Color paint = colors[colorIndex], nextPaint = colors[(colorIndex + 1) % colors.Length];
            Vector3 finish = ExpectedCarFinish(id);
            var entry = new InstancedPaintLifecycle { subject = id };
            evidence.paintLifecycles.Add(entry);
            Material[] pristine = VerifyPristinePaint(motor, paint, finish);
            var originalMaterialJson = new string[pristine.Length];
            for (int i = 0; i < pristine.Length; i++) originalMaterialJson[i] = EditorJsonUtility.ToJson(pristine[i]);
            entry.slots = pristine.Length;
            entry.pristineIndexedOverrides = true;
            // GT lamps use a cached full-slot array. Toggling a lens must not
            // put the original unpainted body material back into another slot.
            foreach (string method in new[] { "SetHeadlampSurface", "SetBrakeLampSurface" })
                foreach (bool active in new[] { true, false })
                {
                    typeof(AarisVehicleMotor).GetMethod(method, All).Invoke(motor, new object[] { active });
                    VerifyPristinePaint(motor, paint, finish, pristine);
                }
            entry.lampsPreservePaint = true;
            var refresh = (Action)Delegate.CreateDelegate(typeof(Action), motor,
                typeof(AarisVehicleMotor).GetMethod("RefreshBodyWear", All));
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                // The first transition itself stays cold; only the native
                // allocation probe is warmed and positively calibrated.
                entry.allocationControlsPassed = true;
                entry.firstDamageByteCounterSupported = allocation.ByteCounterSupported;
                allocation.Start();
                motor.RestoreStreamedDamage(.425f); refresh();
                AarisCombatSoakAllocationScope.Measurement measured = allocation.Stop();
                entry.firstDamageAllocationEvents = measured.events;
                entry.firstDamageManagedBytes = allocation.ByteCounterSupported ? measured.bytes : -1;
                Need(measured.events == 0 && (!allocation.ByteCounterSupported || measured.bytes == 0),
                    "First damage paint transition allocated managed memory");
            }
            var slots = (IList)Read(motor, "bodyPaintSlots");
            var block = new MaterialPropertyBlock();
            foreach (float damage in new[] { .17f, .425f, .85f })
            {
                motor.RestoreStreamedDamage(damage); refresh();
                foreach (object slot in slots)
                {
                    var renderer = (Renderer)Read(slot, "renderer");
                    var source = (Material)Read(slot, "material");
                    int index = (int)Read(slot, "index");
                    bool automotive = (bool)Read(slot, "automotive");
                    block.Clear(); renderer.GetPropertyBlock(block, index);
                    string pigment = automotive ? "_AarisPaintColor" : "_BaseColor";
                    Color fresh = ExpectedSlotPaint(slot, paint);
                    float darkness = Mathf.Lerp(1f, (bool)Read(slot, "atlas") ? .73f : .52f, damage / .85f);
                    Color worn = new Color(fresh.r * darkness, fresh.g * darkness, fresh.b * darkness, fresh.a);
                    Need(renderer.sharedMaterials[index] == source && block.HasColor(pigment) &&
                        SameColor(block.GetColor(pigment), worn), "Continuous damaged indexed paint changed");
                    NeedFinish(source, block, automotive, finish, id + "/damage");
                }
            }
            entry.continuousDamagePreserved = true;
            // Exercise the actual warmed update delegate, excluding reflection,
            // assertion formatting and fixture collections from this scope.
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                entry.repeatedWearByteCounterSupported = allocation.ByteCounterSupported;
                allocation.Start();
                for (int i = 0; i < 64; i++)
                { motor.RestoreStreamedDamage((i & 1) == 0 ? .2f : .6f); refresh(); }
                AarisCombatSoakAllocationScope.Measurement measured = allocation.Stop();
                entry.repeatedWearAllocationEvents = measured.events;
                entry.repeatedWearManagedBytes = allocation.ByteCounterSupported ? measured.bytes : -1;
                Need(measured.events == 0 && (!allocation.ByteCounterSupported || measured.bytes == 0),
                    "Warmed damage paint updates allocated managed memory");
            }
            var reactivate = typeof(AarisVehicleMotor).GetMethod("ReactivateParkedVehicle", All);
            Vector3 position = root.transform.position; Quaternion rotation = root.transform.rotation;
            root.SetActive(false);
            reactivate.Invoke(motor, new object[] { position, rotation, 0f, paint });
            VerifyPristinePaint(motor, paint, finish, pristine);
            entry.samePaintReuseSharesMaterials = true;
            root.SetActive(false);
            reactivate.Invoke(motor, new object[] { position, rotation, 0f, nextPaint });
            Material[] repainted = VerifyPristinePaint(motor, nextPaint, finish, pristine);
            root.SetActive(false);
            reactivate.Invoke(motor, new object[] { position, rotation, 0f, nextPaint });
            VerifyPristinePaint(motor, nextPaint, finish, repainted);
            root.SetActive(false);
            reactivate.Invoke(motor, new object[] { position, rotation, 0f, paint });
            VerifyPristinePaint(motor, paint, finish, pristine);
            entry.repaintPreservesSourceMaterials = true;
            for (int i = 0; i < pristine.Length; i++)
                Need(EditorJsonUtility.ToJson(pristine[i]) == originalMaterialJson[i],
                    "Paint wear/reuse changed original shared material contents");
            entry.sourceMaterialContentsUnchanged = true;
        }

        static void CollectProductionFleet()
        {
            object oldEvidence = FixtureRead("evidence");
            object oldFloor = FixtureRead("floor");
            object fixtureEvidence = Activator.CreateInstance(Fixture.GetNestedType("Evidence", BindingFlags.NonPublic), true);
            Field(Fixture, "evidence").SetValue(null, fixtureEvidence);
            Type subjectType = Fixture.GetNestedType("Subject", BindingFlags.NonPublic);
            AarisVehicleWorld world = null; AarisRoadsideBikeScenery bike = null;
            SimulationMode oldMode = Physics.simulationMode; GameObject floor = null;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                // Match the capture fixture's 40 m physical floor; no camera or render-pipeline override is needed.
                floor = GameObject.CreatePrimitive(PrimitiveType.Plane); floor.name = "Android shader QA ground";
                floor.transform.localScale = Vector3.one * 4f;
                // BuildCar now records real wheel-to-floor geometry evidence.
                // Give it this fixture's existing physical receiver, then restore
                // the previous static reference alongside its evidence object.
                Need(floor.GetComponent<Collider>() != null, "Android shader QA floor collider is missing");
                Field(Fixture, "floor").SetValue(null, floor);
                Physics.SyncTransforms();
                world = new GameObject("Android shader QA production factory").AddComponent<AarisVehicleWorld>(); world.enabled = false;
                Need((bool)typeof(AarisVehicleWorld).GetMethod("Setup", All, null, Type.EmptyTypes, null).Invoke(world, null), "Vehicle Setup failed.");
                string[] ids = FleetIds; int[] colours = { 0, 2, 3, 5, 0 };
                for (int i = 0; i < ids.Length; i++)
                {
                    object subject = Activator.CreateInstance(subjectType, true);
                    Write(subject, "id", ids[i]); Write(subject, "paintVariant", colours[i]);
                    Write(subject, "pointId", FixtureCall("PaintPoint", ids[i], colours[i]));
                    GameObject root = null;
                    try
                    {
                        if (ids[i] == "Bike")
                        { bike = new GameObject("Android shader QA bike factory").AddComponent<AarisRoadsideBikeScenery>(); bike.enabled = false; root = (GameObject)FixtureCall("BuildBike", bike, subject); }
                        else root = (GameObject)FixtureCall("BuildCar", world, subject);
                        evidence.subjects.Add(new Subject { id = ids[i], actualBodyAsset = (string)Read(subject, "actualBodyAsset"),
                            actualWheelAsset = (string)Read(subject, "actualWheelAsset"), factoryBuilt = (bool)Read(subject, "factoryBuilt"), usedFallback = (bool)Read(subject, "usedFallback") });
                        if (ids[i] != "Bike") VerifyInstancedPaintLifecycle(root, world, ids[i], colours[i]);
                        Collect(root, ids[i]);
                    }
                    finally
                    { FixtureCall("DestroySubject", root); if (world != null) while (world.transform.childCount > 0) FixtureCall("DestroySubject", world.transform.GetChild(0).gameObject); }
                }
                var errors = (IList)Read(fixtureEvidence, "errors");
                Need(errors.Count == 0, "Production factory fixture reported errors: " + string.Join(" | ", errors.Cast<object>()));
                Need(evidence.subjects.Count == 5 && evidence.subjects.All(x => x.factoryBuilt && !x.usedFallback), "Incomplete production fleet.");
                Need(FleetIds.Where(x => x != "Bike").All(glazingSubjects.Contains),
                    "Actual enabled car renderer glazing is missing: " +
                    string.Join(", ", FleetIds.Where(x => x != "Bike" && !glazingSubjects.Contains(x))));
                if (evidence.requireAutomotive)
                    Need(FleetIds.All(automotiveSubjects.Contains),
                        "Automotive mode requires real paint bindings on all five selected subjects. Missing: " +
                        string.Join(", ", FleetIds.Where(x => !automotiveSubjects.Contains(x))));
            }
            finally
            {
                try
                {
                    FixtureCall("DisposeFactory", bike); FixtureCall("DisposeFactory", world);
                    if (floor != null) Object.DestroyImmediate(floor);
                }
                finally
                {
                    Physics.simulationMode = oldMode;
                    Field(Fixture, "floor").SetValue(null, oldFloor);
                    Field(Fixture, "evidence").SetValue(null, oldEvidence);
                }
            }
        }

        static void CollectSrpBatcherCompatibility()
        {
            var camera = new GameObject("Android shader SRP probe camera").AddComponent<Camera>();
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var target = RenderTexture.GetTemporary(64, 64, 24);
            bool previousBatcher = GraphicsSettings.useScriptableRenderPipelineBatching;
            try
            {
                GraphicsSettings.useScriptableRenderPipelineBatching = true;
                camera.enabled = false;
                camera.targetTexture = target;
                camera.allowHDR = false;
                camera.allowMSAA = false;
                camera.transform.position = new Vector3(0f, 0f, -3f);
                var sample = sphere.GetComponent<Renderer>();
                sample.shadowCastingMode = ShadowCastingMode.Off;
                CollectSrpBatcherLayout(camera, sample);
            }
            finally
            {
                GraphicsSettings.useScriptableRenderPipelineBatching = previousBatcher;
                camera.targetTexture = null;
                Object.DestroyImmediate(sphere);
                Object.DestroyImmediate(camera.gameObject);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        static void CollectSrpBatcherLayout(Camera camera, Renderer sample)
        {
            // UnityCsReference 6000.3.26f1 ShaderInspector: refresh with SetPass(0),
            // query the active subshader, code 0 is compatible; ask a reason only
            // for nonzero codes. Record facts without adding a batching gate.
            var codeMethod = typeof(ShaderUtil).GetMethod("GetSRPBatcherCompatibilityCode", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(Shader), typeof(int) }, null);
            var reasonMethod = typeof(ShaderUtil).GetMethod("GetSRPBatcherCompatibilityIssueReason", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(Shader), typeof(int), typeof(int) }, null);
            foreach (var forward in forwards.Values.OrderBy(x => x.shader.name, StringComparer.Ordinal))
            {
                var item = new SrpBatcherState(); forward.declaration.srpBatcher = item;
                Material check = null;
                try
                {
                    if (GraphicsSettings.currentRenderPipeline == null)
                    { item.detail = "No current SRP; Unity Shader Inspector does not perform this check."; continue; }
                    if (codeMethod == null || reasonMethod == null)
                    { item.detail = "Exact native SRP compatibility API signatures unavailable."; continue; }
                    check = new Material(forward.shader) { hideFlags = HideFlags.HideAndDontSave };
                    sample.sharedMaterial = check;
                    camera.Render();
                    item.setPassReturnedTrue = check.SetPass(0);
                    item.activeSubshader = ShaderUtil.GetShaderData(forward.shader).ActiveSubshaderIndex;
                    if (item.activeSubshader != forward.declaration.subshader)
                    { item.detail = "Collected subshader is not current in this Editor; the Inspector refresh does not establish its compatibility."; continue; }
                    item.nativeCode = (int)codeMethod.Invoke(null, new object[] { forward.shader, item.activeSubshader });
                    item.nativeCodeRead = true;
                    if (item.nativeCode == 1)
                    { item.detail = "Native shader layout was not initialized by the probe."; continue; }
                    item.result = item.nativeCode == 0 ? "compatible" : "not compatible";
                    if (item.nativeCode != 0)
                        item.reason = (string)reasonMethod.Invoke(null, new object[] { forward.shader, item.activeSubshader, item.nativeCode });
                }
                catch (Exception e) { item.detail = e.GetBaseException().ToString(); }
                finally
                {
                    sample.sharedMaterial = null;
                    if (check != null) Object.DestroyImmediate(check);
                }
            }
            Save();
        }

        static void CompilePrograms()
        {
            Need(requests.Count > 0, "No material variants collected.");
            Need(automotiveSubjects.Count == 0 || evidence.automotiveCompanionDeclarations.Count == 3,
                "Expected exactly three automotive companion pass declarations.");
            foreach (var request in requests.Values.OrderBy(x => x.forward.shader.name, StringComparer.Ordinal).ThenBy(x => x.forward.declaration.passIndex).ThenBy(x => string.Join(" ", x.keywords), StringComparer.Ordinal))
            foreach (var platform in Platforms)
            {
                var result = new ProgramResult { shader = request.forward.shader.name, pass = request.forward.pass.Name,
                    lightMode = request.forward.declaration.lightMode, nativeLightMode = request.forward.declaration.nativeLightMode,
                    subshader = request.forward.declaration.subshader,
                    passIndex = request.forward.declaration.passIndex,
                    platform = platform.ToString(), keywords = request.keywords, origins = request.origins.ToArray() };
                evidence.programs.Add(result);
                try
                {
                    // Both platforms bundle stages here. A separate Fragment call may legitimately return no bytes.
                    var compiled = request.forward.pass.CompileVariant(ShaderType.Vertex, request.keywords, platform, BuildTarget.Android);
                    result.nativeSuccess = compiled.Success; result.payloadBytes = compiled.ShaderData == null ? 0 : compiled.ShaderData.Length;
                    if (compiled.Messages != null) foreach (var message in compiled.Messages)
                    {
                        string text = message.severity + ": " + message.message; result.messages.Add(text);
                        if (message.severity == ShaderCompilerMessageSeverity.Error) result.errors.Add(text);
                        else if (message.severity == ShaderCompilerMessageSeverity.Warning)
                        { result.warnings.Add(text); evidence.compilerWarningCount++; }
                    }
                    if (result.payloadBytes > 0)
                    {
                        result.payload = "program-" + evidence.programs.Count.ToString("D3") + "-" + platform + ".bin";
                        File.WriteAllBytes(Path.Combine(directory, result.payload), compiled.ShaderData);
                        using (var hash = SHA256.Create()) result.sha256 = BitConverter.ToString(hash.ComputeHash(compiled.ShaderData)).Replace("-", "").ToLowerInvariant();
                    }
                    result.passed = compiled.Success && result.payloadBytes > 0 && result.errors.Count == 0 && result.warnings.Count == 0;
                    if (!result.passed) evidence.errors.Add("Compile failed, empty, or warned: " + result.shader + "/" + result.platform + " [" + string.Join(" ", result.keywords) + "]");
                }
                catch (Exception e) { result.errors.Add(e.GetBaseException().ToString()); evidence.errors.Add("Compile exception: " + result.shader + "/" + result.platform); }
                Save();
            }
            foreach (var shader in forwards.Keys) foreach (var message in ShaderUtil.GetShaderMessages(shader))
            {
                if (message.severity == ShaderCompilerMessageSeverity.Error) evidence.errors.Add("Shader import/compiler error: " + shader.name + ": " + message.message);
                else if (message.severity == ShaderCompilerMessageSeverity.Warning)
                {
                    evidence.importWarningCount++;
                    evidence.importWarnings.Add(shader.name + ": " + message.message);
                }
            }
            Need(evidence.programs.Count == requests.Count * Platforms.Length && evidence.programs.All(x => x.passed), "One or more required combined programs failed or warned.");
            Need(evidence.importWarningCount == 0, "Shader import/compiler warnings were reported.");
            foreach (ShaderCompilerPlatform platform in Platforms)
            {
                string name = platform.ToString();
                var instancing = new AutomotiveInstancingCoverage { platform = name, expectedSubjects = Ordered(automotiveSubjects) };
                var plainSubjects = new HashSet<string>(StringComparer.Ordinal);
                var instancedSubjects = new HashSet<string>(StringComparer.Ordinal);
                var plainControls = new HashSet<string>(StringComparer.Ordinal);
                var instancedControls = new HashSet<string>(StringComparer.Ordinal);
                foreach (ProgramResult program in evidence.programs.Where(x => x.passed && x.platform == name &&
                    x.shader == AutomotiveShader && x.lightMode == "UniversalForwardOnly" && !x.keywords.Contains("DOTS_INSTANCING_ON")))
                {
                    bool enabled = program.keywords.Contains(Automotive), instanced = program.keywords.Contains("INSTANCING_ON");
                    var seen = enabled ? (instanced ? instancedSubjects : plainSubjects) : (instanced ? instancedControls : plainControls);
                    foreach (string subject in automotiveSubjects)
                        if (program.origins.Any(x => x.StartsWith(subject + "/", StringComparison.Ordinal))) seen.Add(subject);
                }
                instancing.plainSubjects = Ordered(plainSubjects); instancing.instancedSubjects = Ordered(instancedSubjects);
                instancing.plainControlSubjects = Ordered(plainControls); instancing.instancedControlSubjects = Ordered(instancedControls);
                evidence.automotiveInstancingCoverage.Add(instancing);
                Need(automotiveSubjects.All(x => plainSubjects.Contains(x) && instancedSubjects.Contains(x) &&
                    plainControls.Contains(x) && instancedControls.Contains(x)),
                    "Plain/instanced automotive paint and control coverage is incomplete for " + name);
                foreach (var companion in automotiveCompanions.Values.SelectMany(x => x).OrderBy(x => x.declaration.passIndex))
                {
                    var plainCompanion = new HashSet<string>(StringComparer.Ordinal);
                    var instancedCompanion = new HashSet<string>(StringComparer.Ordinal);
                    foreach (ProgramResult program in evidence.programs.Where(x => x.passed && x.platform == name &&
                        x.shader == AutomotiveShader && x.pass == companion.pass.Name &&
                        x.lightMode == companion.declaration.lightMode && !x.keywords.Contains("DOTS_INSTANCING_ON")))
                    {
                        var seen = program.keywords.Contains("INSTANCING_ON") ? instancedCompanion : plainCompanion;
                        foreach (string subject in automotiveSubjects)
                            if (program.origins.Any(x => x.StartsWith(subject + "/", StringComparison.Ordinal))) seen.Add(subject);
                    }
                    evidence.automotiveCompanionCoverage.Add(new AutomotiveCompanionCoverage { platform = name,
                        pass = companion.pass.Name, lightMode = companion.declaration.lightMode, passIndex = companion.declaration.passIndex,
                        expectedSubjects = Ordered(automotiveSubjects), plainSubjects = Ordered(plainCompanion),
                        instancedSubjects = Ordered(instancedCompanion) });
                    Need(automotiveSubjects.All(x => plainCompanion.Contains(x) && instancedCompanion.Contains(x)),
                        "Plain/instanced automotive companion coverage is incomplete: " + name + "/" + companion.pass.Name);
                }
                var coverage = new OpticalCoverage { platform = name };
                foreach (ProgramResult program in evidence.programs.Where(x => x.passed && x.platform == name))
                {
                    if (program.shader == GlazingShader && program.lightMode == "UniversalForwardOnly")
                        coverage.glazingCombinedPrograms++;
                    if (program.shader != AutomotiveShader || program.lightMode != "UniversalForwardOnly" || !program.keywords.Contains(Automotive) || program.keywords.Contains("DEBUG_DISPLAY")) continue;
                    coverage.automotiveCombinedPrograms++;
                    if (program.keywords.Contains("_METALLICSPECGLOSSMAP") && !program.keywords.Contains("_SPECULAR_SETUP"))
                        coverage.vendorAtlasLensCombinedPrograms++;
                }
                var depthCoverage = new GlazingDepthCoverage { platform = name };
                foreach (ProgramResult program in evidence.programs.Where(x => x.passed && x.platform == name && x.shader == GlazingShader))
                {
                    if (program.lightMode == "DepthOnly")
                    {
                        depthCoverage.depthOnlyPrograms++;
                        depthCoverage.instancedDepthOnly |= program.keywords.Contains("INSTANCING_ON");
                    }
                    else if (program.lightMode == "DepthNormalsOnly")
                    {
                        depthCoverage.depthNormalsPrograms++;
                        depthCoverage.instancedDepthNormals |= program.keywords.Contains("INSTANCING_ON");
                        depthCoverage.octahedralNormalPacking |= program.keywords.Contains("_GBUFFER_NORMALS_OCT");
                        depthCoverage.plainNormalPacking |= !program.keywords.Contains("_GBUFFER_NORMALS_OCT");
                    }
                }
                evidence.glazingDepthCoverage.Add(depthCoverage);
                Need(depthCoverage.depthOnlyPrograms > 0 && depthCoverage.depthNormalsPrograms > 0 &&
                    depthCoverage.instancedDepthOnly && depthCoverage.instancedDepthNormals &&
                    depthCoverage.plainNormalPacking && depthCoverage.octahedralNormalPacking,
                    "Required opaque glazing depth/normal program coverage is incomplete for " + name);
                coverage.glazingDerivativeBranchCompiled = coverage.glazingCombinedPrograms > 0;
                coverage.automotiveDerivativeBranchCompiled = coverage.automotiveCombinedPrograms > 0;
                coverage.vendorLensBranchCompiled = coverage.vendorAtlasLensCombinedPrograms > 0;
                evidence.opticalCoverage.Add(coverage);
                Need(coverage.glazingDerivativeBranchCompiled, "No glazing forward program compiled for " + name);
                if (evidence.requireAutomotive)
                    Need(coverage.automotiveDerivativeBranchCompiled && coverage.vendorLensBranchCompiled,
                        "Required automotive/lens forward branch missing for " + name);
            }
        }

        public static void Run()
        {
            string requested = Environment.GetEnvironmentVariable("AARIS_FLEET_ANDROID_QA_DIR");
            Need(!string.IsNullOrWhiteSpace(requested), "AARIS_FLEET_ANDROID_QA_DIR must explicitly name a /tmp directory.");
            directory = Path.GetFullPath(requested); Need(directory.StartsWith("/tmp/", StringComparison.Ordinal), "Output must stay under /tmp.");
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "Batch Editor with native graphics required for production material selection.");
            Directory.CreateDirectory(directory); forwards.Clear(); glazingDepths.Clear(); automotiveCompanions.Clear(); requests.Clear(); automotiveSubjects.Clear(); glazingSubjects.Clear();
            evidence = new Evidence { unity = Application.unityVersion, activeBuildTarget = EditorUserBuildSettings.activeBuildTarget.ToString(),
                editorGraphicsAPI = SystemInfo.graphicsDeviceType.ToString(),
                requireAutomotive = Environment.GetEnvironmentVariable("AARIS_FLEET_REQUIRE_AUTOMOTIVE") == "1" };
            bool oldAsync = ShaderUtil.allowAsyncCompilation; int exit = 1;
            int oldAntiAliasing = QualitySettings.antiAliasing;
            bool oldCrossFade = QualitySettings.enableLODCrossFade;
            bool oldBatcher = GraphicsSettings.useScriptableRenderPipelineBatching;
            bool oldLinearLights = GraphicsSettings.lightsUseLinearIntensity;
            bool oldColorTemperature = GraphicsSettings.lightsUseColorTemperature;
            evidence.qualityAntiAliasingBefore = oldAntiAliasing;
            evidence.qualityLODCrossFadeBefore = oldCrossFade;
            Application.logMessageReceived += Log;
            try
            {
                CheckCapabilities(); ShaderUtil.allowAsyncCompilation = false; CollectProductionFleet(); CollectSrpBatcherCompatibility(); CompilePrograms();
                Need(evidence.errors.Count == 0 && evidence.nativeErrorCount == 0 && evidence.nativeWarningCount == 0,
                    "Native compiler/factory errors or warnings were logged.");
                evidence.androidShaderCompilationMeasured = true; evidence.result = "PASS"; exit = 0;
            }
            catch (Blocked e) { evidence.result = "BLOCKED"; evidence.errors.Add(e.Message); exit = 2; }
            catch (Exception e) { evidence.result = "FAIL"; evidence.errors.Add(e.GetBaseException().ToString()); }
            finally
            {
                try
                {
                    try
                    {
                        // Camera.Render can construct URP, whose constructor
                        // synchronizes QualitySettings with the selected asset.
                        // Restore runtime state only: saving here would persist
                        // Unity's schema migration and cannot preserve file bytes.
                        evidence.qualityAntiAliasingAfterProbe = QualitySettings.antiAliasing;
                        evidence.qualityLODCrossFadeAfterProbe = QualitySettings.enableLODCrossFade;
                        QualitySettings.antiAliasing = oldAntiAliasing;
                        QualitySettings.enableLODCrossFade = oldCrossFade;
                        GraphicsSettings.useScriptableRenderPipelineBatching = oldBatcher;
                        GraphicsSettings.lightsUseLinearIntensity = oldLinearLights;
                        GraphicsSettings.lightsUseColorTemperature = oldColorTemperature;
                        evidence.qualityAntiAliasingRestored = QualitySettings.antiAliasing;
                        evidence.qualityLODCrossFadeRestored = QualitySettings.enableLODCrossFade;
                        evidence.runtimeGraphicsSettingsRestored = QualitySettings.antiAliasing == oldAntiAliasing &&
                            QualitySettings.enableLODCrossFade == oldCrossFade &&
                            GraphicsSettings.useScriptableRenderPipelineBatching == oldBatcher &&
                            GraphicsSettings.lightsUseLinearIntensity == oldLinearLights &&
                            GraphicsSettings.lightsUseColorTemperature == oldColorTemperature;
                        Need(evidence.runtimeGraphicsSettingsRestored, "Android shader QA runtime graphics settings were not restored.");
                    }
                    catch (Exception restoreError)
                    {
                        evidence.result = "FAIL"; evidence.androidShaderCompilationMeasured = false; exit = 1;
                        evidence.errors.Add("Runtime graphics restoration: " + restoreError.GetBaseException());
                    }
                    ShaderUtil.allowAsyncCompilation = oldAsync;
                    if (evidence.nativeErrorCount > 0 || evidence.nativeWarningCount > 0) { evidence.result = "FAIL"; evidence.androidShaderCompilationMeasured = false; exit = 1; }
                    Save();
                }
                finally { Application.logMessageReceived -= Log; }
            }
            Debug.Log("AARIS_FLEET_ANDROID_SHADER_QA_" + evidence.result + " programs=" + evidence.programs.Count +
                " nativeErrors=" + evidence.nativeErrorCount + " nativeWarnings=" + evidence.nativeWarningCount +
                " compilerWarnings=" + evidence.compilerWarningCount + " importWarnings=" + evidence.importWarningCount);
            EditorApplication.Exit(exit);
        }
    }
}
#endif

#if UNITY_EDITOR
namespace Aaris.MapReview.Editor
{
    using Unity.Profiling;
    using UnityEngine.LowLevel;
    using UnityEngine.PlayerLoop;
    using UnityEngine.SceneManagement;
    using UnityEngine.Rendering.Universal;

    // Same production fleet and camera across each A/B. Native frame counters
    // and render-target pixels are required; headless zeros cannot pass.
    [InitializeOnLoad]
    public static class AarisVehiclePaletteBatchingQA
    {
        const string Key = "AarisVehiclePaletteBatchingQA";
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        const int CarCount = 10, SampleCount = 30;
        static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-vehicle-palette-batching-qa");
        static readonly string[] Ids = { "Hatchback", "SUV", "GT", "Utility" };
        static readonly string[] Cases = { "hidden_control", "mixed_mpb", "mixed_palette", "same_mpb", "same_palette" };
        static readonly Type Fixture = typeof(AarisVehicleFleetVisualQA);
        static readonly GameObject[] Cars = new GameObject[CarCount];
        static readonly AarisVehicleMotor[] Motors = new AarisVehicleMotor[CarCount];
        static readonly MaterialPropertyBlock[][] OriginalPaintBlocks = new MaterialPropertyBlock[CarCount][];
        static readonly Vector3[][] OriginalFinishes = new Vector3[CarCount][];
        static readonly List<PaletteVariant> CandidateMaterials = new List<PaletteVariant>(64);
        static readonly long[] Draws = new long[SampleCount], Passes = new long[SampleCount];
        static AarisVehicleWorld world;
        static GameObject floor, lightRoot;
        static Material floorMaterial;
        static Camera camera;
        static RenderTexture target;
        static UniversalRenderer renderer;
        static DepthPrimingMode originalDepth;
        static SimulationMode originalPhysics;
        static bool originalBatcher, originalAsync, setupStarted, fixtureBound, loopInstalled, caseComplete;
        static ProfilerRecorder drawCounter, passCounter;
        static Color32[] controlPixels;
        static int phase, built, currentCase, nextFrame, lastFrame = -1, samples;
        static int submittedFrame = -1, submittedCase = -1, cameraFrame = -1, mainCameraRenders, foreignCameraRenders;
        static int readFrame = -1, warmFrames;
        static object oldFixtureEvidence, oldFixtureFloor;
        static Vector3 oldFixtureOrigin;
        static string pendingFailure;
        static Report report;
        struct PublishedPaletteFrame { }
        struct RenderPaletteFrame { }
        sealed class PaletteVariant
        {
            internal Material source, material;
            internal Color pigment;
            internal Vector3 finish;
        }
        [Serializable] sealed class Result
        {
            public string name, screenshot;
            public int samples, changedPixels, nonUniformPixels, firstNativeFrame, lastNativeFrame, nativeCameraRenders;
            public long drawMedian, drawMin, drawMax, setPassMedian, setPassMin, setPassMax;
        }
        [Serializable] sealed class Report
        {
            public string result = "RUNNING", reason, unity, graphicsApi, gpu;
            public string scope = "Actual native Editor Play Mode draw/SetPass counter A/B for ten stationary production cars. Four models, fixed camera and geometry; mixed colors and repeated same-color meshes. This is not Adreno610 frame time, Android batching or handset evidence.";
            public string capturePath = "One synchronous URP SingleCameraRequest per accepted native frame from the disabled measurement camera. The same render target supplies the pixel control; counters are consumed at the next EarlyUpdate after that frame publishes. Other camera renders and stale samples are rejected.";
            public string productionPath = "original_indexed_instanced_mpb";
            public string candidateScope = "The palette legs use QA-owned temporary material variants only. They copy the rejected shared-palette pigment/finish binding for comparison, without installing a production palette, changing source assets or weakening original instanced paint lifecycle checks.";
            public bool srpBatcher, mixedNoDrawRegression, sameNoDrawRegression;
            public string recommendation;
            public Result[] cases = new Result[5];
        }

        static AarisVehiclePaletteBatchingQA() { EditorApplication.update += Tick; }
        static object Read(object instance, string field) => instance.GetType().GetField(field, Flags).GetValue(instance);
        static void Write(object instance, string field, object value) => instance.GetType().GetField(field, Flags).SetValue(instance, value);
        static object CallFixture(string method, params object[] args) => Fixture.GetMethod(method, Flags).Invoke(null, args);
        static void Need(bool okay, string message) { if (!okay) throw new InvalidOperationException(message); }

        public static void Run()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling,
                "IDLE_BATCH_EDITOR_REQUIRED");
            Need(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "NATIVE_GRAPHICS_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_MUST_BE_PRESERVED");
            Directory.CreateDirectory(Folder);
            SessionState.SetBool(Key, true); SessionState.SetBool(Key + "Finish", false);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 240f);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        static void Setup()
        {
            report = new Report { unity = Application.unityVersion, graphicsApi = SystemInfo.graphicsDeviceType.ToString(), gpu = SystemInfo.graphicsDeviceName };
            Need(GraphicsSettings.currentRenderPipeline != null, "ACTUAL_URP_REQUIRED");
            originalPhysics = Physics.simulationMode;
            originalBatcher = GraphicsSettings.useScriptableRenderPipelineBatching;
            originalAsync = ShaderUtil.allowAsyncCompilation; setupStarted = true;
            Physics.simulationMode = SimulationMode.Script;
            GraphicsSettings.useScriptableRenderPipelineBatching = true; report.srpBatcher = true;
            ShaderUtil.allowAsyncCompilation = false;
            RenderSettings.skybox = null; RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.5f, .5f, .5f); RenderSettings.fog = false;
            lightRoot = new GameObject("Palette A/B fixed daylight");
            var light = lightRoot.AddComponent<Light>(); light.type = LightType.Directional;
            light.intensity = 1.2f; light.shadows = LightShadows.Soft;
            light.transform.rotation = Quaternion.Euler(48f, -30f, 0f); RenderSettings.sun = light;
            floor = GameObject.CreatePrimitive(PrimitiveType.Plane); floor.name = "Palette A/B fixed road";
            floor.transform.localScale = Vector3.one * 8f;
            floorMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            floorMaterial.SetColor("_BaseColor", new Color(.25f, .28f, .25f));
            floor.GetComponent<Renderer>().sharedMaterial = floorMaterial;
            oldFixtureEvidence = Fixture.GetField("evidence", Flags).GetValue(null);
            oldFixtureFloor = Fixture.GetField("floor", Flags).GetValue(null);
            oldFixtureOrigin = (Vector3)Fixture.GetField("stageOrigin", Flags).GetValue(null);
            fixtureBound = true;
            Fixture.GetField("evidence", Flags).SetValue(null, Activator.CreateInstance(Fixture.GetNestedType("Evidence", Flags), true));
            Fixture.GetField("floor", Flags).SetValue(null, floor);
            Fixture.GetField("stageOrigin", Flags).SetValue(null, Vector3.zero);
            world = new GameObject("Palette A/B production factory").AddComponent<AarisVehicleWorld>(); world.enabled = false;
            Need((bool)typeof(AarisVehicleWorld).GetMethod("Setup", Flags, null, Type.EmptyTypes, null).Invoke(world, null), "PRODUCTION_FACTORY_SETUP_FAILED");
            camera = new GameObject("Palette A/B fixed camera").AddComponent<Camera>();
            camera.enabled = false; camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.36f, .43f, .51f); camera.allowHDR = false; camera.allowMSAA = false;
            camera.nearClipPlane = .1f; camera.farClipPlane = 110f; camera.fieldOfView = 48f; camera.aspect = 16f / 9f;
            camera.transform.position = new Vector3(27f, 27f, -26f); camera.transform.LookAt(new Vector3(0f, 0f, 19f));
            target = new RenderTexture(960, 540, 24, RenderTextureFormat.ARGB32); target.Create(); camera.targetTexture = target;
            var additional = camera.GetUniversalAdditionalCameraData();
            additional.renderPostProcessing = false; additional.antialiasing = AntialiasingMode.None;
            additional.requiresDepthTexture = false; additional.requiresColorTexture = false;
            drawCounter = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1);
            passCounter = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 1);
            Need(drawCounter.Valid && passCounter.Valid && drawCounter.UnitType == ProfilerMarkerDataUnit.Count &&
                passCounter.UnitType == ProfilerMarkerDataUnit.Count, "NATIVE_DRAW_COUNTERS_UNAVAILABLE");
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            Need(EditLoop(ref loop, true) == 2, "NATIVE_PALETTE_RENDER_AND_PUBLISHED_FRAME_HOOKS_REQUIRED");
            PlayerLoop.SetPlayerLoop(loop); loopInstalled = true;
            RenderPipelineManager.endCameraRendering += RecordCamera;
        }

        static int EditLoop(ref PlayerLoopSystem group, bool install)
        {
            PlayerLoopSystem[] old = group.subSystemList;
            if (old == null) return 0;
            bool read = group.type == typeof(EarlyUpdate), render = group.type == typeof(PostLateUpdate);
            if (read || render)
            {
                var next = new List<PlayerLoopSystem>(old.Length + 1);
                if (install) next.Add(new PlayerLoopSystem {
                    type = read ? typeof(PublishedPaletteFrame) : typeof(RenderPaletteFrame),
                    updateDelegate = read ? (PlayerLoopSystem.UpdateFunction)ReadPublishedFrame : RenderNativeFrame });
                for (int i = 0; i < old.Length; i++)
                    if (old[i].type != typeof(PublishedPaletteFrame) && old[i].type != typeof(RenderPaletteFrame)) next.Add(old[i]);
                group.subSystemList = next.ToArray();
                return 1;
            }
            int found = 0;
            for (int i = 0; i < old.Length; i++) found += EditLoop(ref old[i], install);
            return found;
        }

        static void RecordCamera(ScriptableRenderContext context, Camera rendered)
        {
            if (!loopInstalled || phase != 2) return;
            if (cameraFrame != Time.frameCount)
            { cameraFrame = Time.frameCount; mainCameraRenders = foreignCameraRenders = 0; }
            if (rendered == camera) mainCameraRenders++; else foreignCameraRenders++;
        }

        static void PrepareCaptureRenderer()
        {
            // Loading authored resources can replace the active renderer after
            // Setup. Match the proven fleet capture path on each actual request.
            var active = camera.GetUniversalAdditionalCameraData().scriptableRenderer as UniversalRenderer;
            Need(active != null, "ACTUAL_UNIVERSAL_RENDERER_REQUIRED");
            if (!ReferenceEquals(active, renderer))
            {
                if (renderer != null) renderer.depthPrimingMode = originalDepth;
                renderer = active; originalDepth = active.depthPrimingMode;
            }
            active.depthPrimingMode = DepthPrimingMode.Disabled;
        }

        static void RenderNativeFrame()
        {
            if (!loopInstalled || phase != 2 || caseComplete || !string.IsNullOrEmpty(pendingFailure) ||
                Time.frameCount < nextFrame || submittedFrame == Time.frameCount) return;
            try
            {
                if (ShaderUtil.anythingCompiling) { warmFrames = 0; return; }
                Need(camera != null && !camera.enabled && camera.targetTexture == target && target.IsCreated(),
                    "FIXED_DISABLED_CAMERA_AND_RENDER_TARGET_REQUIRED");
                PrepareCaptureRenderer();
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                Need(RenderPipeline.SupportsRenderRequest(camera, request), "URP_SINGLE_CAMERA_REQUEST_REQUIRED");
                submittedFrame = Time.frameCount; submittedCase = currentCase;
                RenderPipeline.SubmitRenderRequest(camera, request);
                Need(cameraFrame == submittedFrame && mainCameraRenders == 1 && foreignCameraRenders == 0,
                    "EXACT_SUBMITTED_CAMERA_COMPLETION_REQUIRED");
            }
            catch (Exception error) { pendingFailure = error.GetBaseException().ToString(); }
        }

        static void ReadPublishedFrame()
        {
            if (!loopInstalled || phase != 2 || caseComplete || !string.IsNullOrEmpty(pendingFailure)) return;
            int completed = Time.frameCount - 1;
            if (readFrame == completed) return;
            readFrame = completed;
            if (submittedFrame != completed || submittedCase != currentCase || cameraFrame != completed) return;
            try
            {
                Need(mainCameraRenders == 1 && foreignCameraRenders == 0, "ISOLATED_NATIVE_CAMERA_FRAME_REQUIRED");
                Need(drawCounter.Valid && passCounter.Valid && drawCounter.IsRunning && passCounter.IsRunning &&
                    drawCounter.Count > 0 && passCounter.Count > 0 && drawCounter.LastValue > 0 && passCounter.LastValue > 0,
                    "NONZERO_PUBLISHED_NATIVE_DRAW_AND_SETPASS_COUNTERS_REQUIRED");
                if (ShaderUtil.anythingCompiling) { warmFrames = 0; return; }
                if (++warmFrames <= 20) return;
                Result result = report.cases[currentCase];
                if (samples == 0) result.firstNativeFrame = completed;
                result.lastNativeFrame = completed; result.nativeCameraRenders += mainCameraRenders;
                Draws[samples] = drawCounter.LastValue; Passes[samples] = passCounter.LastValue;
                caseComplete = ++samples == SampleCount;
            }
            catch (Exception error) { pendingFailure = error.GetBaseException().ToString(); }
        }

        static void BuildNext()
        {
            string id = Ids[built % Ids.Length]; int color = built % 8;
            object subject = Activator.CreateInstance(Fixture.GetNestedType("Subject", Flags), true);
            Write(subject, "id", id); Write(subject, "paintVariant", color);
            Write(subject, "pointId", CallFixture("PaintPoint", id, color));
            GameObject root = (GameObject)CallFixture("BuildCar", world, subject);
            Need((bool)Read(subject, "factoryBuilt") && !(bool)Read(subject, "usedFallback"), "ACTUAL_PRODUCTION_CAR_REQUIRED");
            var motor = root.GetComponent<AarisVehicleMotor>(); motor.enabled = false;
            CaptureOriginalPaint(motor, built);
            foreach (var body in root.GetComponentsInChildren<Rigidbody>()) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; body.isKinematic = true; }
            foreach (var wheel in root.GetComponentsInChildren<WheelCollider>()) wheel.enabled = false;
            root.transform.position += new Vector3((built % 3 - 1) * 8f, 0f, 8f + built / 3 * 8f);
            Cars[built] = root; Motors[built] = motor; built++;
            Physics.SyncTransforms();
        }

        static void CaptureOriginalPaint(AarisVehicleMotor motor, int car)
        {
            var slots = (IList)Read(motor, "bodyPaintSlots");
            Need(slots.Count > 0, "ACTUAL_PRODUCTION_PAINT_REQUIRED");
            var blocks = new MaterialPropertyBlock[slots.Count];
            var finishes = new Vector3[slots.Count];
            for (int i = 0; i < slots.Count; i++)
            {
                object slot = slots[i]; var owner = (Renderer)Read(slot, "renderer");
                var source = (Material)Read(slot, "material"); int index = (int)Read(slot, "index");
                var block = new MaterialPropertyBlock(); owner.GetPropertyBlock(block, index);
                Need((bool)Read(slot, "automotive") && source.enableInstancing && owner.sharedMaterials[index] == source &&
                    block.HasColor("_AarisPaintColor") && block.HasProperty("_AarisPaintMetallic") &&
                    block.HasProperty("_AarisPaintSmoothness") && block.HasProperty("_ClearCoatMask"),
                    "ORIGINAL_SHARED_SOURCE_AND_FOUR_INDEXED_INSTANCE_OVERRIDES_REQUIRED");
                blocks[i] = block;
                finishes[i] = new Vector3(block.GetFloat("_AarisPaintMetallic"), block.GetFloat("_AarisPaintSmoothness"),
                    block.GetFloat("_ClearCoatMask"));
            }
            OriginalPaintBlocks[car] = blocks; OriginalFinishes[car] = finishes;
        }

        static Material CandidatePaint(Material source, Color pigment, Vector3 finish)
        {
            // Exact material properties of the rejected proposal, owned only by
            // this Editor fixture. All lookup/allocation precedes warm frames.
            foreach (PaletteVariant item in CandidateMaterials)
                if (ReferenceEquals(item.source, source) && item.pigment.Equals(pigment) && item.finish.Equals(finish))
                    return item.material;
            var material = new Material(source) { name = "Aaris Shared Vehicle Paint " + source.name };
            material.SetColor("_AarisPaintColor", pigment);
            material.SetFloat("_AarisPaintMetallic", finish.x);
            material.SetFloat("_AarisPaintSmoothness", finish.y);
            material.SetFloat("_ClearCoatMask", finish.z);
            CandidateMaterials.Add(new PaletteVariant { source = source, material = material, pigment = pigment, finish = finish });
            return material;
        }

        static void BindPaint(int car, bool palette, bool sameColor)
        {
            var motor = Motors[car]; var slots = (IList)Read(motor, "bodyPaintSlots");
            Need(slots.Count > 0, "ACTUAL_PAINT_SLOTS_REQUIRED");
            var colors = (Color[])typeof(AarisVehicleWorld).GetField("BodyPaintColours", Flags).GetValue(null);
            Color paint = colors[sameColor ? 0 : car % 8];
            var cachedRenderer = Read(motor, "authoredHeadlampRenderer") as Renderer;
            var cachedMaterials = Read(motor, "authoredHeadlampMaterials") as Material[];
            for (int i = 0; i < slots.Count; i++)
            {
                object slot = slots[i]; var owner = (Renderer)Read(slot, "renderer");
                var source = (Material)Read(slot, "material"); int index = (int)Read(slot, "index");
                bool automotive = (bool)Read(slot, "automotive");
                Need(automotive && source.enableInstancing, "VERIFIED_INSTANCED_AUTOMOTIVE_SOURCE_REQUIRED");
                Color fresh = (Color)typeof(AarisVehicleWorld).GetMethod("SelectPaintTint", Flags).Invoke(null,
                    new object[] { source, paint, Read(slot, "atlas"), Read(slot, "civilian") });
                Write(slot, "fresh", fresh); slots[i] = slot;
                Material material = palette ? CandidatePaint(source, fresh, OriginalFinishes[car][i]) : source;
                Material[] layout = owner.sharedMaterials; layout[index] = material; owner.sharedMaterials = layout;
                if (owner == cachedRenderer && cachedMaterials != null) cachedMaterials[index] = material;
                // Restore the exact production block captured before any A/B
                // override. Only pigment changes between mixed/same-color legs.
                MaterialPropertyBlock block = OriginalPaintBlocks[car][i];
                block.SetColor("_AarisPaintColor", fresh);
                owner.SetPropertyBlock(palette ? null : block, index);
            }
            foreach (object slot in slots)
                Need(((Renderer)Read(slot, "renderer")).HasPropertyBlock() != palette, "A_B_BINDING_CONTROL_FAILED");
        }

        static void BeginCase()
        {
            bool hidden = currentCase == 0, palette = currentCase == 2 || currentCase == 4, same = currentCase >= 3;
            for (int i = 0; i < CarCount; i++)
            {
                if (!hidden) BindPaint(i, palette, same);
                Cars[i].SetActive(!hidden);
            }
            report.cases[currentCase] = new Result { name = Cases[currentCase] };
            samples = warmFrames = 0; caseComplete = false; nextFrame = Time.frameCount + 1;
        }

        static void FinishCase()
        {
            Result result = report.cases[currentCase]; result.samples = samples;
            Array.Sort(Draws); Array.Sort(Passes);
            result.drawMin = Draws[0]; result.drawMedian = Draws[SampleCount / 2]; result.drawMax = Draws[SampleCount - 1];
            result.setPassMin = Passes[0]; result.setPassMedian = Passes[SampleCount / 2]; result.setPassMax = Passes[SampleCount - 1];
            RenderTexture previous = RenderTexture.active; var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = target; image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
                Color32[] pixels = image.GetPixels32();
                for (int i = 1; i < pixels.Length; i++)
                    if (Math.Abs(pixels[i].r - pixels[0].r) + Math.Abs(pixels[i].g - pixels[0].g) + Math.Abs(pixels[i].b - pixels[0].b) > 12)
                        result.nonUniformPixels++;
                if (currentCase == 0) controlPixels = pixels;
                else for (int i = 0; i < pixels.Length; i++)
                    if (Math.Abs(pixels[i].r - controlPixels[i].r) + Math.Abs(pixels[i].g - controlPixels[i].g) + Math.Abs(pixels[i].b - controlPixels[i].b) > 12)
                        result.changedPixels++;
                result.screenshot = Path.Combine(Folder, result.name + ".png"); File.WriteAllBytes(result.screenshot, image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Object.Destroy(image); }
            Need(result.nonUniformPixels > 500, "NATIVE_FRAME_MUST_CONTAIN_VISIBLE_GEOMETRY_BEYOND_CAMERA_CLEAR");
            if (currentCase > 0) Need(result.changedPixels > 500 && result.drawMedian > report.cases[0].drawMedian,
                "VISIBLE_CAR_RENDER_POSITIVE_CONTROL_FAILED");
            File.WriteAllText(Path.Combine(Folder, "result.json"), JsonUtility.ToJson(report, true));
            currentCase++;
            if (currentCase < Cases.Length) { BeginCase(); return; }
            report.mixedNoDrawRegression = report.cases[2].drawMedian <= report.cases[1].drawMedian;
            report.sameNoDrawRegression = report.cases[4].drawMedian <= report.cases[3].drawMedian;
            report.recommendation = report.mixedNoDrawRegression && report.sameNoDrawRegression
                ? "No draw-count regression observed; Android CPU/GPU device comparison still required."
                : "Keep the original instanced MPB path; the shared palette increases native draw calls in a controlled case.";
            Finish(true, "NATIVE_A_B_MEASUREMENT_COMPLETE");
        }

        static void Tick()
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (SessionState.GetBool(Key + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key, false); EditorApplication.Exit(SessionState.GetInt(Key + "Exit", 1)); return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "Deadline", 0)) { Finish(false, "TIMEOUT"); return; }
            if (!EditorApplication.isPlaying || Time.frameCount < 3 || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            try
            {
                if (phase == 0) { Setup(); phase = 1; return; }
                if (phase == 1)
                {
                    if (built < CarCount) { BuildNext(); return; }
                    BeginCase(); phase = 2; return;
                }
                if (!string.IsNullOrEmpty(pendingFailure)) throw new InvalidOperationException(pendingFailure);
                if (caseComplete) FinishCase();
            }
            catch (Exception error) { Finish(false, error.GetBaseException().ToString()); }
        }

        static void Finish(bool passed, string reason)
        {
            if (SessionState.GetBool(Key + "Finish", false)) return;
            if (loopInstalled)
            {
                loopInstalled = false;
                RenderPipelineManager.endCameraRendering -= RecordCamera;
                try
                {
                    PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop(); EditLoop(ref loop, false); PlayerLoop.SetPlayerLoop(loop);
                }
                catch (Exception error)
                {
                    // Disabled delegates become no-ops even if Unity rejects a
                    // loop reset. Continue restoring every other owned value.
                    passed = false; reason = "PLAYER_LOOP_CLEANUP_FAILED: " + error.GetBaseException();
                }
            }
            if (camera != null) camera.enabled = false;
            if (drawCounter.Valid) drawCounter.Dispose(); if (passCounter.Valid) passCounter.Dispose();
            if (renderer != null) renderer.depthPrimingMode = originalDepth;
            if (setupStarted)
            {
                Physics.simulationMode = originalPhysics;
                GraphicsSettings.useScriptableRenderPipelineBatching = originalBatcher;
                ShaderUtil.allowAsyncCompilation = originalAsync;
            }
            if (fixtureBound)
            {
                Fixture.GetField("evidence", Flags).SetValue(null, oldFixtureEvidence);
                Fixture.GetField("floor", Flags).SetValue(null, oldFixtureFloor);
                Fixture.GetField("stageOrigin", Flags).SetValue(null, oldFixtureOrigin);
            }
            if (target != null) { if (camera != null) camera.targetTexture = null; target.Release(); Object.Destroy(target); }
            if (floorMaterial != null) Object.Destroy(floorMaterial);
            foreach (PaletteVariant item in CandidateMaterials) if (item.material != null) Object.Destroy(item.material);
            CandidateMaterials.Clear();
            for (int i = 0; i < CarCount; i++) { OriginalPaintBlocks[i] = null; OriginalFinishes[i] = null; }
            if (report == null) report = new Report { unity = Application.unityVersion };
            report.result = passed ? "PASS_MEASUREMENT" : "FAIL"; report.reason = reason;
            Directory.CreateDirectory(Folder); File.WriteAllText(Path.Combine(Folder, "result.json"), JsonUtility.ToJson(report, true));
            SessionState.SetInt(Key + "Exit", passed ? 0 : 1); SessionState.SetBool(Key + "Finish", true);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif
