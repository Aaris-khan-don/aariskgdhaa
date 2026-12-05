#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Rendering;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Native GLES3/Vulkan shader bytecode, CPU bindings and SRP eligibility.
    /// Leaves authored assets, build target and scenes intact; reports stay in /tmp.
    /// This does not build an APK or measure a phone's rendering performance.
    /// </summary>
    public static class AarisGroundedSurfaceQA
    {
        const string ShaderPath = "Assets/AarisWorld/Surfaces/AarisGroundedSurface.shader";
        const string OutputDirectory = "/tmp/aaris-grounded-surface-qa";

        [Serializable] sealed class BindingFloat
        {
            public string name;
            public bool present;
            public float value;
        }
        [Serializable] sealed class BindingBlock
        {
            public bool empty, unityPerMaterialConstantBuffer, baseColorPresent, baseMapStPresent;
            public Color baseColor;
            public Vector4 baseMapSt;
            public BindingFloat[] floats;
        }
        [Serializable] sealed class BindingMaterial
        {
            public int slot, instanceId;
            public string path, name, shader, shaderPath;
            public bool supported, instancing, dirty;
            public BindingFloat[] authoredFloats;
            public BindingBlock slotBlock;
        }
        [Serializable] sealed class BindingAttribute
        {
            public string attribute, format;
            public int dimension, stream, offset, stride;
        }
        [Serializable] sealed class BindingVertex
        {
            public int index;
            public Vector3 position;
            public Vector4 uv1;
            public Color color;
        }
        [Serializable] sealed class BindingMesh
        {
            public string path, name, indexFormat;
            public int instanceId, vertices, submeshes, annotatedVertices, unannotatedVertices, nonfiniteValues;
            public bool present, readable, dirty, hasPosition, hasUv1, hasColor;
            public Bounds bounds;
            public BindingAttribute[] attributes;
            public Vector4 uv1Minimum, uv1Maximum, colorMinimum, colorMaximum;
            public BindingVertex[] representatives;
        }
        [Serializable] sealed class BindingRenderer
        {
            public string name, hierarchy, globalId, staticFlags, staticBatchRoot;
            public int instanceId, staticFirstSubmesh = -1, staticSubmeshCount = -1, subMeshStartIndex, lightmapIndex, realtimeLightmapIndex;
            public bool enabled, active, isPartOfStaticBatch, hasPropertyBlock, forceRenderingOff;
            public Vector3 position;
            public Matrix4x4 localToWorld;
            public Bounds bounds;
            public BindingMesh primary, additional, enlighten;
            public BindingBlock rendererBlock;
            public BindingMaterial[] materials;
        }
        [Serializable] sealed class BindingReport
        {
            public int schema = 1, renderers, staticBatchRenderers, additionalStreams, enlightenStreams, propertyBlockRenderers,
                expectedAnnotatedRenderers, expectedAnnotatedMissingMetadata;
            public string utc, unity, status = "failed", failure, mainSceneHash;
            public string scope = "Read-only current Main CPU renderer/mesh bindings, not GPU-buffer validation. No render, GetVertexBuffer, upload, refresh, import, scene reopening, property assignment or asset save. Static-batch flags in Edit Mode are diagnostic only; no Android-performance claim.";
            public bool sourceFilesUnchanged, scenesUnchanged, dirtyFlagsUnchanged;
            public bool sceneSnapshotCaptured, activeSceneEqual, sceneOrderEqual, sceneDirtyFlagsEqual;
            public BindingScene activeBefore, activeAfter;
            public BindingScene[] scenesBefore = Array.Empty<BindingScene>(), scenesAfter = Array.Empty<BindingScene>();
            public BindingDirtyChange[] dirtyChanges = Array.Empty<BindingDirtyChange>();
            public string[] changedSourcePaths = Array.Empty<string>();
            public BindingRenderer[] rows = Array.Empty<BindingRenderer>();
        }
        [Serializable] sealed class BindingScene
        {
            public string path, name;
            // Display only. Scene equality below compares Scene structs, never this hash or a handle's sign.
            public int displayHashCode;
            public bool valid, loaded, dirty;
        }
        [Serializable] sealed class BindingDirtyChange
        {
            public string type, name, path;
            public int instanceId;
            public bool existsAfter, dirtyBefore, dirtyAfter;
        }
        static readonly string[] BindingFloats = { "_DustWidth", "_EdgeBlend", "_WheelWear", "_SurfaceVariation", "_Smoothness", "_Cull" };

        [MenuItem("Aaris/CI/Audit grounded surface live bindings")]
        public static void AuditBindings()
        {
            const string mainPath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
            var report = new BindingReport { utc = DateTime.UtcNow.ToString("O"), unity = Application.unityVersion };
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var dirty = new Dictionary<UnityEngine.Object, bool>();
            Scene[] scenes = Array.Empty<Scene>(); bool[] sceneDirty = Array.Empty<bool>(); Scene active = default;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                    throw new InvalidOperationException("EDITOR_BUSY");
                Scene main = SceneManager.GetSceneByPath(mainPath);
                if (!main.IsValid() || !main.isLoaded) throw new InvalidOperationException("CURRENT_MAIN_MUST_ALREADY_BE_LOADED");
                scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                sceneDirty = scenes.Select(scene => scene.isDirty).ToArray(); active = SceneManager.GetActiveScene();
                report.activeBefore = DescribeBindingScene(active); report.scenesBefore = scenes.Select(DescribeBindingScene).ToArray();
                if (!active.IsValid() || !active.isLoaded || scenes.Any(scene => !scene.IsValid())) throw new InvalidOperationException("INVALID_LOADED_SCENE_IDENTITY");
                report.sceneSnapshotCaptured = true;
                if (sceneDirty.Any(value => value)) throw new InvalidOperationException("UNSAVED_SCENE_PRESERVED");
                for (int i = 0; i < SceneManager.sceneCount; i++) BindingWatchPath(SceneManager.GetSceneAt(i).path, files);
                BindingWatchPath(ShaderPath, files); report.mainSceneHash = files[mainPath];
                MeshRenderer[] renderers = main.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MeshRenderer>(true))
                    .Where(renderer => renderer.sharedMaterials.Any(material => material != null && material.shader != null &&
                        material.shader.name == "Aaris/Mobile Grounded Surface"))
                    .OrderBy(renderer => BindingHierarchy(renderer.transform), StringComparer.Ordinal).ToArray();
                if (renderers.Length == 0) throw new InvalidOperationException("NO_CURRENT_GROUNDED_SURFACE_RENDERERS");
                var rows = new List<BindingRenderer>();
                foreach (MeshRenderer renderer in renderers)
                {
                    BindingWatch(renderer, files, dirty);
                    renderer.TryGetComponent<MeshFilter>(out MeshFilter filter);
                    Mesh primary = filter != null ? filter.sharedMesh : null;
                    var rendererBlock = new MaterialPropertyBlock(); renderer.GetPropertyBlock(rendererBlock);
                    var row = new BindingRenderer { name = renderer.name, hierarchy = BindingHierarchy(renderer.transform),
                        globalId = GlobalObjectId.GetGlobalObjectIdSlow(renderer).ToString(), instanceId = renderer.GetInstanceID(),
                        enabled = renderer.enabled, active = renderer.gameObject.activeInHierarchy, forceRenderingOff = renderer.forceRenderingOff,
                        isPartOfStaticBatch = renderer.isPartOfStaticBatch, hasPropertyBlock = renderer.HasPropertyBlock(),
                        staticFlags = GameObjectUtility.GetStaticEditorFlags(renderer.gameObject).ToString(), subMeshStartIndex = renderer.subMeshStartIndex,
                        lightmapIndex = renderer.lightmapIndex, realtimeLightmapIndex = renderer.realtimeLightmapIndex,
                        position = renderer.transform.position, localToWorld = renderer.localToWorldMatrix, bounds = renderer.bounds,
                        primary = ReadBindingMesh(primary, files, dirty), additional = ReadBindingMesh(renderer.additionalVertexStreams, files, dirty),
                        enlighten = ReadBindingMesh(renderer.enlightenVertexStream, files, dirty), rendererBlock = ReadBindingBlock(rendererBlock) };
                    using (var serialized = new SerializedObject(renderer))
                    {
                        SerializedProperty first = serialized.FindProperty("m_StaticBatchInfo.firstSubMesh");
                        SerializedProperty count = serialized.FindProperty("m_StaticBatchInfo.subMeshCount");
                        SerializedProperty root = serialized.FindProperty("m_StaticBatchRoot");
                        if (first != null && first.propertyType == SerializedPropertyType.Integer) row.staticFirstSubmesh = first.intValue;
                        if (count != null && count.propertyType == SerializedPropertyType.Integer) row.staticSubmeshCount = count.intValue;
                        if (root != null && root.propertyType == SerializedPropertyType.ObjectReference && root.objectReferenceValue is Transform transform)
                            row.staticBatchRoot = BindingHierarchy(transform);
                    }
                    Material[] materials = renderer.sharedMaterials;
                    row.materials = new BindingMaterial[materials.Length];
                    for (int slot = 0; slot < materials.Length; slot++)
                    {
                        Material material = materials[slot]; var block = new MaterialPropertyBlock(); renderer.GetPropertyBlock(block, slot);
                        BindingWatch(material, files, dirty);
                        var item = new BindingMaterial { slot = slot, slotBlock = ReadBindingBlock(block) };
                        if (material != null)
                        {
                            BindingWatch(material.shader, files, dirty);
                            item.instanceId = material.GetInstanceID(); item.path = AssetDatabase.GetAssetPath(material); item.name = material.name;
                            item.shader = material.shader != null ? material.shader.name : null; item.shaderPath = AssetDatabase.GetAssetPath(material.shader);
                            item.supported = material.shader != null && material.shader.isSupported; item.instancing = material.enableInstancing; item.dirty = EditorUtility.IsDirty(material);
                            item.authoredFloats = BindingFloats.Select(name => new BindingFloat { name = name, present = material.HasProperty(name),
                                value = material.HasProperty(name) ? material.GetFloat(name) : 0 }).ToArray();
                        }
                        row.materials[slot] = item;
                    }
                    rows.Add(row); report.rows = rows.ToArray();
                }
                report.renderers = report.rows.Length;
                report.staticBatchRenderers = report.rows.Count(row => row.isPartOfStaticBatch || row.staticSubmeshCount > 0);
                report.additionalStreams = report.rows.Count(row => row.additional.present);
                report.enlightenStreams = report.rows.Count(row => row.enlighten.present);
                report.propertyBlockRenderers = report.rows.Count(row => row.hasPropertyBlock);
                var annotated = report.rows.Where(row => row.primary.present && Regex.IsMatch(Path.GetFileName(row.primary.path), @"^(?:Road_\d{2}|Apron_\d{3}|Foundation_\d{3})\.asset$")).ToArray();
                report.expectedAnnotatedRenderers = annotated.Length;
                report.expectedAnnotatedMissingMetadata = annotated.Count(row => !row.primary.hasUv1 || !row.primary.hasColor ||
                    row.primary.annotatedVertices != row.primary.vertices || row.primary.nonfiniteValues != 0);
                report.status = "audited_cpu_bindings_only";
            }
            catch (Exception exception) { report.failure = exception.GetType().Name + ": " + exception.Message; }
            finally
            {
                report.changedSourcePaths = files.Where(pair => !File.Exists(BindingAbsolute(pair.Key)) || BindingHash(pair.Key) != pair.Value).Select(pair => pair.Key).ToArray();
                report.sourceFilesUnchanged = report.changedSourcePaths.Length == 0;
                Scene currentActive = SceneManager.GetActiveScene();
                Scene[] currentScenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                report.activeAfter = DescribeBindingScene(currentActive); report.scenesAfter = currentScenes.Select(DescribeBindingScene).ToArray();
                report.activeSceneEqual = report.sceneSnapshotCaptured && active.Equals(currentActive);
                report.sceneOrderEqual = report.sceneSnapshotCaptured && scenes.SequenceEqual(currentScenes);
                report.sceneDirtyFlagsEqual = report.sceneSnapshotCaptured && sceneDirty.SequenceEqual(currentScenes.Select(scene => scene.isDirty));
                report.scenesUnchanged = report.sceneSnapshotCaptured && report.activeSceneEqual && report.sceneOrderEqual && report.sceneDirtyFlagsEqual;
                report.dirtyChanges = dirty.Where(pair => pair.Key == null || EditorUtility.IsDirty(pair.Key) != pair.Value)
                    .Select(pair => new BindingDirtyChange { instanceId = pair.Key.GetInstanceID(), type = pair.Key.GetType().FullName,
                        name = pair.Key != null ? pair.Key.name : "<destroyed watched object>", path = pair.Key != null ? AssetDatabase.GetAssetPath(pair.Key) : null,
                        existsAfter = pair.Key != null, dirtyBefore = pair.Value, dirtyAfter = pair.Key != null && EditorUtility.IsDirty(pair.Key) }).ToArray();
                report.dirtyFlagsUnchanged = report.dirtyChanges.Length == 0;
                if (!report.sourceFilesUnchanged || !report.scenesUnchanged || !report.dirtyFlagsUnchanged)
                { report.status = "failed"; report.failure += "|SOURCE_OR_LOADED_STATE_CHANGED"; }
                Directory.CreateDirectory(OutputDirectory); File.WriteAllText(OutputDirectory + "/bindings.json", JsonUtility.ToJson(report, true));
            }
            if (report.status != "audited_cpu_bindings_only") throw new InvalidOperationException("GROUND_BINDINGS_AUDIT_FAILED " + report.failure);
            Debug.Log("AARIS_GROUND_BINDINGS_AUDITED renderers=" + report.renderers + " annotated=" + report.expectedAnnotatedRenderers +
                " missingMetadata=" + report.expectedAnnotatedMissingMetadata + " staticBatches=" + report.staticBatchRenderers +
                " additionalStreams=" + report.additionalStreams + " enlightenStreams=" + report.enlightenStreams +
                " propertyBlocks=" + report.propertyBlockRenderers + " " + OutputDirectory + "/bindings.json");
        }

        static BindingBlock ReadBindingBlock(MaterialPropertyBlock block)
        {
            return new BindingBlock { empty = block.isEmpty, unityPerMaterialConstantBuffer = block.HasConstantBuffer("UnityPerMaterial"),
                baseColorPresent = block.HasColor("_BaseColor"), baseColor = block.HasColor("_BaseColor") ? block.GetColor("_BaseColor") : Color.clear,
                baseMapStPresent = block.HasVector("_BaseMap_ST"), baseMapSt = block.HasVector("_BaseMap_ST") ? block.GetVector("_BaseMap_ST") : Vector4.zero,
                floats = BindingFloats.Select(name => new BindingFloat { name = name, present = block.HasFloat(name), value = block.HasFloat(name) ? block.GetFloat(name) : 0 }).ToArray() };
        }
        static BindingScene DescribeBindingScene(Scene scene)
        {
            bool valid = scene.IsValid();
            return new BindingScene { path = valid ? scene.path : null, name = valid ? scene.name : null,
                displayHashCode = scene.GetHashCode(), valid = valid, loaded = valid && scene.isLoaded, dirty = valid && scene.isDirty };
        }
        static BindingMesh ReadBindingMesh(Mesh mesh, Dictionary<string, string> files, Dictionary<UnityEngine.Object, bool> dirty)
        {
            var row = new BindingMesh { present = mesh != null };
            if (mesh == null) return row;
            BindingWatch(mesh, files, dirty);
            row.path = AssetDatabase.GetAssetPath(mesh); row.name = mesh.name; row.instanceId = mesh.GetInstanceID(); row.vertices = mesh.vertexCount;
            row.submeshes = mesh.subMeshCount; row.indexFormat = mesh.indexFormat.ToString(); row.readable = mesh.isReadable;
            row.bounds = mesh.bounds; row.dirty = EditorUtility.IsDirty(mesh);
            row.attributes = mesh.GetVertexAttributes().Select(attribute => new BindingAttribute { attribute = attribute.attribute.ToString(),
                format = attribute.format.ToString(), dimension = attribute.dimension, stream = attribute.stream,
                offset = mesh.GetVertexAttributeOffset(attribute.attribute), stride = mesh.GetVertexBufferStride(attribute.stream) }).ToArray();
            row.hasPosition = mesh.HasVertexAttribute(VertexAttribute.Position); row.hasUv1 = mesh.HasVertexAttribute(VertexAttribute.TexCoord1); row.hasColor = mesh.HasVertexAttribute(VertexAttribute.Color);
            // Editor-only read access preserves native non-readable flags and does not request the GPU buffer.
            using (Mesh.MeshDataArray arrays = MeshUtility.AcquireReadOnlyMeshData(mesh))
            using (var positions = new NativeArray<Vector3>(row.vertices, Allocator.Temp))
            using (var uv1 = new NativeArray<Vector4>(row.vertices, Allocator.Temp))
            using (var colors = new NativeArray<Color>(row.vertices, Allocator.Temp))
            {
                Mesh.MeshData data = arrays[0];
                if (row.hasPosition) data.GetVertices(positions);
                if (row.hasUv1) data.GetUVs(1, uv1);
                if (row.hasColor) data.GetColors(colors);
                for (int i = 0; i < row.vertices; i++)
                {
                    Vector4 uv = uv1[i], color = colors[i];
                    if (uv.z >= .01f) row.annotatedVertices++; else row.unannotatedVertices++;
                    for (int component = 0; component < 4; component++)
                    {
                        if (float.IsNaN(uv[component]) || float.IsInfinity(uv[component]) || float.IsNaN(color[component]) || float.IsInfinity(color[component])) row.nonfiniteValues++;
                    }
                    if (i == 0) { row.uv1Minimum = row.uv1Maximum = uv; row.colorMinimum = row.colorMaximum = color; }
                    else { row.uv1Minimum = Vector4.Min(row.uv1Minimum, uv); row.uv1Maximum = Vector4.Max(row.uv1Maximum, uv);
                        row.colorMinimum = Vector4.Min(row.colorMinimum, color); row.colorMaximum = Vector4.Max(row.colorMaximum, color); }
                }
                int[] examples = new[] { 0, 1, 2, 3, row.vertices / 2, row.vertices - 4, row.vertices - 2, row.vertices - 1 }
                    .Where(index => index >= 0 && index < row.vertices).Distinct().OrderBy(index => index).ToArray();
                row.representatives = examples.Select(index => new BindingVertex { index = index, position = positions[index], uv1 = uv1[index], color = colors[index] }).ToArray();
            }
            return row;
        }
        static string BindingHierarchy(Transform transform) => transform.parent != null ? BindingHierarchy(transform.parent) + "/" + transform.name : transform.name;
        static void BindingWatch(UnityEngine.Object value, Dictionary<string, string> files, Dictionary<UnityEngine.Object, bool> dirty)
        {
            if (value == null) return;
            if (!dirty.ContainsKey(value)) dirty.Add(value, EditorUtility.IsDirty(value));
            BindingWatchPath(AssetDatabase.GetAssetPath(value), files);
        }
        static void BindingWatchPath(string path, Dictionary<string, string> files)
        {
            if (string.IsNullOrEmpty(path)) return;
            foreach (string candidate in new[] { path, path + ".meta" })
                if (!files.ContainsKey(candidate) && File.Exists(BindingAbsolute(candidate))) files.Add(candidate, BindingHash(candidate));
        }
        static string BindingAbsolute(string path) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
        static string BindingHash(string path) { using (SHA256 hash = SHA256.Create()) using (var stream = File.OpenRead(BindingAbsolute(path))) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }

        [Serializable] sealed class BatcherReport
        {
            public int schema = 1, activeSubshader = -1, compatibilityCode = int.MinValue;
            public string utc, unity, shader = ShaderPath, shaderSha256, status = "failed", failure, compatibilityReason;
            public string graphicsApi, graphicsDevice, pipelinePath, pass = "ForwardLit";
            public string scope = "Native Editor SRP Batcher shader eligibility only. Follows Unity ShaderInspector with one SetPass(0) on an unassigned transient material; this may compile/bind graphics state. No scene render, renderer assignment, GPU-buffer read/upload, asset import/save, Android draw-batch count or handset FPS measurement.";
            public bool setPassAttempted, setPassSucceeded, passCompiled, compatible, srpBatcherEnabled;
            public bool snapshotCaptured, sourceFilesUnchanged, scenesUnchanged, dirtyFlagsUnchanged, pipelineSettingsUnchanged, transientDestroyed;
            public bool activeSceneEqual, sceneOrderEqual, sceneDirtyFlagsEqual;
            public BindingScene activeBefore, activeAfter;
            public BindingScene[] scenesBefore = Array.Empty<BindingScene>(), scenesAfter = Array.Empty<BindingScene>();
            public BindingDirtyChange[] dirtyChanges = Array.Empty<BindingDirtyChange>();
            public string[] changedSourcePaths = Array.Empty<string>();
        }

        [MenuItem("Aaris/CI/Audit grounded surface SRP Batcher eligibility")]
        public static void AuditBatcherEligibility()
        {
            var report = new BatcherReport { utc = DateTime.UtcNow.ToString("O"), unity = Application.unityVersion,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString(), graphicsDevice = SystemInfo.graphicsDeviceName };
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var dirty = new Dictionary<UnityEngine.Object, bool>();
            Scene[] scenes = Array.Empty<Scene>(); bool[] sceneDirty = Array.Empty<bool>(); Scene active = default;
            RenderPipelineAsset currentPipeline = null, qualityPipeline = null, defaultPipeline = null;
            int qualityLevel = -1; bool batching = false; Material transient = null;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                    throw new InvalidOperationException("EDITOR_BUSY");
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) throw new InvalidOperationException("LIVE_GRAPHICS_DEVICE_REQUIRED");
                scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                sceneDirty = scenes.Select(scene => scene.isDirty).ToArray(); active = SceneManager.GetActiveScene();
                report.activeBefore = DescribeBindingScene(active); report.scenesBefore = scenes.Select(DescribeBindingScene).ToArray();
                currentPipeline = GraphicsSettings.currentRenderPipeline; qualityPipeline = QualitySettings.renderPipeline;
                defaultPipeline = GraphicsSettings.defaultRenderPipeline; qualityLevel = QualitySettings.GetQualityLevel();
                batching = GraphicsSettings.useScriptableRenderPipelineBatching; report.srpBatcherEnabled = batching;
                report.snapshotCaptured = true;
                if (!active.IsValid() || !active.isLoaded || scenes.Any(scene => !scene.IsValid() || !scene.isLoaded))
                    throw new InvalidOperationException("VALID_LOADED_SCENES_REQUIRED");
                if (sceneDirty.Any(value => value)) throw new InvalidOperationException("UNSAVED_SCENE_PRESERVED");
                if (currentPipeline == null) throw new InvalidOperationException("ACTIVE_SRP_REQUIRED");
                foreach (Scene scene in scenes) BindingWatchPath(scene.path, files);
                BindingWatchPath("ProjectSettings/GraphicsSettings.asset", files); BindingWatchPath("ProjectSettings/QualitySettings.asset", files);
                BindingWatch(currentPipeline, files, dirty); BindingWatch(qualityPipeline, files, dirty); BindingWatch(defaultPipeline, files, dirty);
                report.pipelinePath = AssetDatabase.GetAssetPath(currentPipeline);
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                if (shader == null || !shader.isSupported) throw new InvalidOperationException("SUPPORTED_GROUNDED_SHADER_REQUIRED");
                BindingWatch(shader, files, dirty); report.shaderSha256 = BindingHash(ShaderPath);
                foreach (string path in new[] { "Assets/AarisWorld/Surfaces/Asphalt.mat", "Assets/AarisWorld/Surfaces/Concrete.mat" })
                {
                    Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
                    if (material == null || material.shader != shader) throw new InvalidOperationException("GROUNDED_MATERIAL_BINDING_REQUIRED " + path);
                    BindingWatch(material, files, dirty);
                }
                if (dirty.Any(pair => pair.Value)) throw new InvalidOperationException("UNSAVED_ASSET_PRESERVED");
                // Exact methods used by Unity's ShaderInspector. No alternative/reset APIs are searched or invoked.
                MethodInfo activeMethod = BatcherMethod("GetShaderActiveSubshaderIndex", typeof(int), typeof(Shader));
                MethodInfo codeMethod = BatcherMethod("GetSRPBatcherCompatibilityCode", typeof(int), typeof(Shader), typeof(int));
                MethodInfo reasonMethod = BatcherMethod("GetSRPBatcherCompatibilityIssueReason", typeof(string), typeof(Shader), typeof(int), typeof(int));
                transient = new Material(shader) { name = "Aaris transient SRP eligibility", hideFlags = HideFlags.HideAndDontSave };
                if (transient.FindPass("ForwardLit") != 0) throw new InvalidOperationException("EXPECTED_FORWARD_PASS_ZERO");
                // Unity's Inspector forces compilation this way before reading the native compatibility code.
                report.setPassAttempted = true; report.setPassSucceeded = transient.SetPass(0);
                report.passCompiled = ShaderUtil.IsPassCompiled(transient, 0);
                if (!report.setPassSucceeded || !report.passCompiled) throw new InvalidOperationException("FORWARD_PASS_NOT_READY");
                report.activeSubshader = (int)activeMethod.Invoke(null, new object[] { shader });
                if (report.activeSubshader < 0 || report.activeSubshader >= ShaderUtil.GetShaderData(shader).SubshaderCount)
                    throw new InvalidOperationException("ACTIVE_SUBSHADER_UNAVAILABLE");
                report.compatibilityCode = (int)codeMethod.Invoke(null, new object[] { shader, report.activeSubshader });
                report.compatible = report.compatibilityCode == 0;
                report.compatibilityReason = report.compatible ? "compatible" :
                    (string)reasonMethod.Invoke(null, new object[] { shader, report.activeSubshader, report.compatibilityCode });
                report.status = report.compatible ? "eligible_editor_shader_only" : "ineligible_editor_shader";
            }
            catch (Exception exception)
            {
                Exception cause = exception is TargetInvocationException invocation && invocation.InnerException != null ? invocation.InnerException : exception;
                report.failure = cause.GetType().Name + ": " + cause.Message;
            }
            finally
            {
                if (transient != null) UnityEngine.Object.DestroyImmediate(transient);
                report.transientDestroyed = transient == null;
                report.changedSourcePaths = files.Where(pair => !File.Exists(BindingAbsolute(pair.Key)) || BindingHash(pair.Key) != pair.Value).Select(pair => pair.Key).ToArray();
                report.sourceFilesUnchanged = report.changedSourcePaths.Length == 0;
                Scene currentActive = SceneManager.GetActiveScene();
                Scene[] currentScenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                report.activeAfter = DescribeBindingScene(currentActive); report.scenesAfter = currentScenes.Select(DescribeBindingScene).ToArray();
                report.activeSceneEqual = report.snapshotCaptured && active.Equals(currentActive);
                report.sceneOrderEqual = report.snapshotCaptured && scenes.SequenceEqual(currentScenes);
                report.sceneDirtyFlagsEqual = report.snapshotCaptured && sceneDirty.SequenceEqual(currentScenes.Select(scene => scene.isDirty));
                report.scenesUnchanged = report.snapshotCaptured && report.activeSceneEqual && report.sceneOrderEqual && report.sceneDirtyFlagsEqual;
                report.dirtyChanges = dirty.Where(pair => pair.Key == null || EditorUtility.IsDirty(pair.Key) != pair.Value)
                    .Select(pair => new BindingDirtyChange { instanceId = pair.Key.GetInstanceID(), type = pair.Key.GetType().FullName,
                        name = pair.Key != null ? pair.Key.name : "<destroyed watched object>", path = pair.Key != null ? AssetDatabase.GetAssetPath(pair.Key) : null,
                        existsAfter = pair.Key != null, dirtyBefore = pair.Value, dirtyAfter = pair.Key != null && EditorUtility.IsDirty(pair.Key) }).ToArray();
                report.dirtyFlagsUnchanged = report.dirtyChanges.Length == 0;
                report.pipelineSettingsUnchanged = report.snapshotCaptured && GraphicsSettings.currentRenderPipeline == currentPipeline &&
                    QualitySettings.renderPipeline == qualityPipeline && GraphicsSettings.defaultRenderPipeline == defaultPipeline &&
                    QualitySettings.GetQualityLevel() == qualityLevel && GraphicsSettings.useScriptableRenderPipelineBatching == batching;
                if (!report.sourceFilesUnchanged || !report.scenesUnchanged || !report.dirtyFlagsUnchanged || !report.pipelineSettingsUnchanged || !report.transientDestroyed)
                { report.status = "failed"; report.failure += "|SOURCE_OR_LOADED_STATE_CHANGED"; }
                Directory.CreateDirectory(OutputDirectory); File.WriteAllText(OutputDirectory + "/batcher-eligibility.json", JsonUtility.ToJson(report, true));
            }
            if (report.status != "eligible_editor_shader_only") throw new InvalidOperationException("GROUND_BATCHER_ELIGIBILITY_FAILED " + report.compatibilityReason + " " + report.failure);
            Debug.Log("AARIS_GROUND_BATCHER_ELIGIBLE code=" + report.compatibilityCode + " activeSubshader=" + report.activeSubshader +
                " srpEnabled=" + report.srpBatcherEnabled + "; eligibility-only; no-frame-batch-or-FPS-claim " + OutputDirectory + "/batcher-eligibility.json");
        }

        static MethodInfo BatcherMethod(string name, Type returnType, params Type[] parameters)
        {
            MethodInfo method = typeof(ShaderUtil).GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, parameters, null);
            if (method == null || method.ReturnType != returnType) throw new NotSupportedException("EXACT_SHADER_INSPECTOR_API_UNAVAILABLE " + name);
            return method;
        }

        [Serializable] sealed class VariantRecord
        {
            public string platform, pass, label, status;
            public string[] keywords, diagnostics;
            public bool success, combinedFragmentStage;
            public int bytecodeBytes;
        }

        [Serializable] sealed class Report
        {
            public int schema = 1;
            public string utc, unity, shader, shaderSha256, status, failure;
            public string scope = "Native shader bytecode only; no APK, device render or FPS claim.";
            public bool androidPlayerBuildSupported;
            public int compiled, failed, unavailable, warnings;
            public List<VariantRecord> variants = new List<VariantRecord>();
        }

        sealed class Variant
        {
            internal string pass, label;
            internal string[] keywords;
            internal Variant(string pass, string label, params string[] keywords)
            { this.pass = pass; this.label = label; this.keywords = keywords; }
        }

        static IEnumerable<Variant> Variants(string source)
        {
            yield return new Variant("ForwardLit", "base");
            yield return new Variant("ForwardLit", "instanced", "INSTANCING_ON");
            yield return new Variant("ForwardLit", "main-shadow", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS");
            yield return new Variant("ForwardLit", "cascade-soft", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT");
            yield return new Variant("ForwardLit", "screen-shadow", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_SCREEN");
            yield return new Variant("ForwardLit", "vertex-additional", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS_VERTEX");
            yield return new Variant("ForwardLit", "pixel-additional", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS");
            yield return new Variant("ForwardLit", "fog-linear", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "FOG_LINEAR");
            yield return new Variant("ForwardLit", "fog-exp", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "FOG_EXP");
            yield return new Variant("ForwardLit", "fog-exp2", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "FOG_EXP2");
            if (Declares(source, "_ADDITIONAL_LIGHT_SHADOWS"))
                yield return new Variant("ForwardLit", "additional-shadows", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_ADDITIONAL_LIGHT_SHADOWS");
            if (Declares(source, "_CLUSTER_LIGHT_LOOP"))
                yield return new Variant("ForwardLit", "cluster-additional", "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_CLUSTER_LIGHT_LOOP");
            foreach (string soft in new[] { "_SHADOWS_SOFT_LOW", "_SHADOWS_SOFT_MEDIUM", "_SHADOWS_SOFT_HIGH" })
                if (Declares(source, soft))
                    yield return new Variant("ForwardLit", soft, "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", soft);
            foreach (string feature in new[] { "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION",
                "_REFLECTION_PROBE_ATLAS", "_SCREEN_SPACE_OCCLUSION" })
                if (Declares(source, feature))
                    yield return new Variant("ForwardLit", feature, "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", feature);
            var combined = new List<string> { "INSTANCING_ON", "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "FOG_EXP2" };
            foreach (string feature in new[] { "_SHADOWS_SOFT_LOW", "_ADDITIONAL_LIGHT_SHADOWS", "_CLUSTER_LIGHT_LOOP",
                "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION", "_REFLECTION_PROBE_ATLAS", "_SCREEN_SPACE_OCCLUSION" })
                if (Declares(source, feature)) combined.Add(feature);
            yield return new Variant("ForwardLit", "combined-pbr-lighting", combined.ToArray());

            yield return new Variant("ShadowCaster", "directional");
            yield return new Variant("ShadowCaster", "directional-instanced", "INSTANCING_ON");
            yield return new Variant("ShadowCaster", "punctual-instanced", "INSTANCING_ON", "_CASTING_PUNCTUAL_LIGHT_SHADOW");
            yield return new Variant("DepthOnly", "base");
            yield return new Variant("DepthOnly", "instanced", "INSTANCING_ON");
            yield return new Variant("DepthNormals", "base");
            yield return new Variant("DepthNormals", "instanced", "INSTANCING_ON");
            yield return new Variant("DepthNormals", "oct-instanced", "INSTANCING_ON", "_GBUFFER_NORMALS_OCT");
        }

        static bool Declares(string source, string keyword) => Regex.IsMatch(source,
            @"^\s*#pragma\s+(?:multi_compile|shader_feature)(?:_[A-Za-z]+)*\s+[^\r\n]*\b" +
            Regex.Escape(keyword) + @"\b", RegexOptions.Multiline);

        [MenuItem("Aaris/CI/Verify grounded surface Android shaders")]
        public static void Run()
        {
            var report = new Report {
                utc = DateTime.UtcNow.ToString("O"), unity = Application.unityVersion,
                shader = ShaderPath, status = "failed"
            };
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                    throw new InvalidOperationException("EDITOR_BUSY");
                string sourcePath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ShaderPath));
                byte[] sourceBytes = File.ReadAllBytes(sourcePath);
                using (SHA256 sha = SHA256.Create())
                    report.shaderSha256 = BitConverter.ToString(sha.ComputeHash(sourceBytes)).Replace("-", "").ToLowerInvariant();
                string source = Encoding.UTF8.GetString(sourceBytes);
                foreach (string keyword in new[] { "_MAIN_LIGHT_SHADOWS", "_MAIN_LIGHT_SHADOWS_CASCADE",
                    "_MAIN_LIGHT_SHADOWS_SCREEN", "_ADDITIONAL_LIGHTS_VERTEX", "_ADDITIONAL_LIGHTS",
                    "_SHADOWS_SOFT", "_CASTING_PUNCTUAL_LIGHT_SHADOW", "_GBUFFER_NORMALS_OCT" })
                    if (!Declares(source, keyword))
                        throw new InvalidOperationException("MISSING_VARIANT_DECLARATION " + keyword);
                if (!Regex.IsMatch(source, @"^\s*#pragma\s+multi_compile_instancing\b", RegexOptions.Multiline) ||
                    !Regex.IsMatch(source, @"^\s*#pragma\s+multi_compile_fog\b", RegexOptions.Multiline))
                    throw new InvalidOperationException("MISSING_INSTANCING_OR_FOG_DECLARATION");

                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                if (shader == null) throw new InvalidOperationException("SHADER_MISSING");
                ShaderData data = ShaderUtil.GetShaderData(shader);
                if (data.SubshaderCount != 1) throw new InvalidOperationException("EXPECTED_ONE_SUBSHADER");
                ShaderData.Subshader subshader = data.GetSubshader(0);
                var passes = new Dictionary<string, ShaderData.Pass>(StringComparer.Ordinal);
                for (int i = 0; i < subshader.PassCount; i++)
                {
                    ShaderData.Pass pass = subshader.GetPass(i);
                    passes.Add(pass.Name, pass);
                }
                if (passes.Count != 4 || !passes.ContainsKey("ForwardLit") || !passes.ContainsKey("ShadowCaster") ||
                    !passes.ContainsKey("DepthOnly") || !passes.ContainsKey("DepthNormals"))
                    throw new InvalidOperationException("EXPECTED_FOUR_SURFACE_PASSES");

                report.androidPlayerBuildSupported = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
                foreach (ShaderCompilerPlatform platform in new[] { ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan })
                    foreach (Variant variant in Variants(source)) Compile(platform, passes[variant.pass], variant, report);
                if (report.compiled > 0 && report.failed == 0 && report.unavailable == 0 && report.warnings == 0)
                    report.status = "passed";
            }
            catch (Exception exception)
            {
                report.failed++;
                report.failure = exception.GetType().Name + ": " + exception.Message;
            }

            Directory.CreateDirectory(OutputDirectory);
            string json = JsonUtility.ToJson(report, true);
            File.WriteAllText(Path.Combine(OutputDirectory, "result.json"), json);
            var text = new StringBuilder("UNITY=" + report.unity + "\nSHADER_SHA256=" + report.shaderSha256 +
                "\nANDROID_PLAYER_BUILD_SUPPORTED=" + report.androidPlayerBuildSupported + "\n");
            foreach (VariantRecord variant in report.variants)
            {
                text.AppendLine(variant.status + " " + variant.platform + "/" + variant.pass + "/" + variant.label +
                    " bytes=" + variant.bytecodeBytes + " keywords=" + string.Join(",", variant.keywords));
                foreach (string diagnostic in variant.diagnostics) text.AppendLine("  " + diagnostic);
            }
            if (report.failure != null) text.AppendLine("FAIL " + report.failure);
            text.AppendLine("COMPILED=" + report.compiled + " FAILED=" + report.failed + " UNAVAILABLE=" + report.unavailable +
                " WARNINGS=" + report.warnings + " STATUS=" + report.status);
            File.WriteAllText(Path.Combine(OutputDirectory, "result.txt"), text.ToString());
            if (report.status != "passed")
                throw new InvalidOperationException("AARIS_GROUNDED_SURFACE_QA_FAILED " + OutputDirectory + "/result.json");
            Debug.Log("AARIS_GROUNDED_SURFACE_QA_PASS " + OutputDirectory + "/result.json " +
                "compiled=" + report.compiled + " warnings=0; native-bytecode-only; no-device-performance-claim");
        }

        static void Compile(ShaderCompilerPlatform platform, ShaderData.Pass pass, Variant variant, Report report)
        {
            var item = new VariantRecord {
                platform = platform.ToString(), pass = variant.pass, label = variant.label,
                keywords = variant.keywords, status = "FAIL"
            };
            var diagnostics = new List<string>();
            try
            {
                // These backends compile both shader stages in the Vertex request.
                ShaderData.VariantCompileInfo native = pass.CompileVariant(ShaderType.Vertex, variant.keywords, platform, BuildTarget.Android);
                bool errors = false;
                if (native.Messages != null)
                    foreach (ShaderMessage message in native.Messages)
                    {
                        bool error = message.severity == ShaderCompilerMessageSeverity.Error;
                        errors |= error;
                        if (!error) report.warnings++;
                        diagnostics.Add(message.severity + " " + message.file + ":" + message.line + " " + message.message);
                    }
                item.success = native.Success;
                item.bytecodeBytes = native.ShaderData == null ? 0 : native.ShaderData.Length;
                item.combinedFragmentStage = platform != ShaderCompilerPlatform.GLES3x ||
                    (item.bytecodeBytes > 0 && Encoding.UTF8.GetString(native.ShaderData).Contains("#ifdef FRAGMENT"));
                if (!item.combinedFragmentStage)
                { errors = true; diagnostics.Add("GLES_COMBINED_FRAGMENT_PROGRAM_NOT_VERIFIED"); }
                if (native.Success && item.bytecodeBytes > 0 && !errors)
                { item.status = "PASS"; report.compiled++; }
                else report.failed++;
            }
            catch (NotSupportedException exception)
            { item.status = "UNAVAILABLE"; report.unavailable++; diagnostics.Add(exception.GetType().Name + ": " + exception.Message); }
            catch (Exception exception)
            { report.failed++; diagnostics.Add(exception.GetType().Name + ": " + exception.Message); }
            item.diagnostics = diagnostics.ToArray();
            report.variants.Add(item);
        }
    }
}
#endif
