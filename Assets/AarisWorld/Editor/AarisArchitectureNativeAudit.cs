#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Read-only native asset budgets and Android GLES3/Vulkan shader programs for the authored
    /// houses. Work is bounded across Editor updates. This neither builds an APK
    /// nor measures Android frame time, GPU memory, thermals or battery use.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisArchitectureNativeAudit
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string ChunkFolder = "Assets/AarisWorld/Scenes/Chunks";
        const string Root = AarisArchitectureMaterials.Root;
        const string ShaderPath = "Assets/AarisWorld/Surfaces/AarisWeatheredArchitecture.shader";
        const string Folder = "/tmp/aaris-world-upgrade/mobile-audit";
        const string HouseReceiptPath = "/tmp/aaris-world-upgrade/house-apply-receipt.json";
        static readonly string[] MaterialNames = { "Wall", "Roof", "Trim", "Timber", "Brick" };
        static readonly string[] PassNames = { "ForwardLit", "ShadowCaster", "DepthOnly", "DepthNormals" };
        static readonly int[] TriangleLimits = { 8000, 3000, 1200 };
        const int KeywordPlanSize = 170;
        static readonly ShaderCompilerPlatform[] Platforms = { ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan };
        static int PlannedPrograms => KeywordPlanSize * Platforms.Length;

        [Serializable] public sealed class MaterialRecord
        {
            public string path, shader;
            public bool instancingEnabled;
        }
        [Serializable] public sealed class TextureRecord
        {
            public string path, importerType, androidFormat, currentEditorFormat;
            public int width, height, mipCount, sourceLimit, androidLimit;
            public bool readable, mipmapped, streaming, androidOverride, normalMap, sRGB;
            public long sourceFileBytes, currentEditorNativeBytes, estimatedAndroidBlockBytes;
        }
        [Serializable] public sealed class LodRecord
        {
            public string mesh;
            public long triangles;
            public int vertices, materialSlots, nonemptySubmeshes;
            public bool readable;
        }
        [Serializable] public sealed class HouseRecord
        {
            public string name, scene, colliderId, colliderMesh;
            public int solidBoxes, traversalRoutes, obstacleReferences, vaultLinks, expectedVaultLinks;
            public bool farMeshMatches, farMaterialsMatch, farPoseMatches;
            public bool colliderIdentityMatches, colliderMeshMatches, colliderPoseMatches, rootPoseMatches;
            public bool vaultMetadataMatches, lodMaterialsMatchStyle;
            public LodRecord[] lods;
        }
        [Serializable] public sealed class FoundationRecord
        {
            public string house, objectId, mesh;
            public int triangles;
            public bool identityMatches, poseMatches, referencesMatch, noncolliding;
        }
        [Serializable] public sealed class VariantRecord
        {
            public string pass, keywords, platform;
            public bool success, combinedFragmentStage;
            public int programBytes;
            public string[] errors, warnings;
        }
        [Serializable] public sealed class RenderContext
        {
            public string scope = "Last global Editor renderer counters; includes Editor views/other geometry, is not a camera-isolated draw audit or Android performance result.";
            public string graphicsDevice, graphicsApi, quality, pipeline;
            public float renderScale, shadowDistance;
            public int shadowCascades, msaa;
            public bool hdr;
            public long drawCalls, batches, setPassCalls, triangles, vertices;
            public string[] unavailableCounters;
        }
        [Serializable] public sealed class SourceRecord { public string path, sha256; }
        [Serializable] public sealed class Receipt
        {
            public string status, reason, run, unity, beganUtc, finishedUtc, reportPath, activeEditorTarget;
            public string scope = "Native saved-house budgets and explicit Android GLES3 and Vulkan shader programs. The audit does not measure target-device frame time.";
            public string memoryScope = "ASTC6x6 block payload estimate includes mip blocks only. Current Editor native-object bytes are not Android residency or process RAM.";
            public string variantScope = "170 explicit keyword permutations per compiler for pass, instancing, fog, shadow and normal encoding. Unity-injected stereo, DOTS and build stripping are outside this audit.";
            public bool androidPlayerModuleAvailable, automaticAndroidApis, assetGatePassed,
                shaderGatePassed, sourceFilesUnchanged;
            public string[] androidApis, failures, observedUnityErrors;
            public int homes, sharedMaterials, sharedTextures, plannedVariants, completedVariants,
                failedVariants, unavailableVariants, shaderWarnings, observedUnityErrorCount;
            public int totalVaultLinks, expectedVaultLinks;
            public int foundationPads, foundationHousesWithoutPads, foundationTriangles;
            public long[] totalTrianglesPerLod, nonemptySubmeshesPerLod;
            public int[] uniqueMeshesPerLod;
            public long totalEstimatedAndroidTextureBlockBytes;
            public MaterialRecord[] materials;
            public TextureRecord[] textures;
            public HouseRecord[] houses;
            public FoundationRecord[] foundations;
            public VariantRecord[] variants;
            public SourceRecord[] sources;
            public RenderContext beforeContext, afterContext;
        }
        sealed class Job
        {
            internal ShaderData.Pass pass;
            internal string[] keywords;
            internal ShaderCompilerPlatform platform;
        }
        static bool busy, finiteRunning;
        static Receipt receipt;
        static readonly List<string> failures = new List<string>();
        static readonly List<string> observed = new List<string>();
        static readonly List<VariantRecord> variants = new List<VariantRecord>();
        static readonly List<Job> jobs = new List<Job>(PlannedPrograms);
        static readonly Dictionary<string, string> sourceHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        static int cursor;
        static double nextTick;

        static AarisArchitectureNativeAudit()
        {
            EditorApplication.update += Tick;
            Application.logMessageReceived += OnLog;
            AssemblyReloadEvents.beforeAssemblyReload += Interrupted;
            EditorApplication.quitting += Interrupted;
        }

        [MenuItem("Aaris/CI/Audit authored houses and Android shader programs")]
        public static void Run()
        {
            if (busy) throw new InvalidOperationException("ARCHITECTURE_AUDIT_ALREADY_RUNNING");
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("EDITOR_BUSY");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("PRESERVE_UNSAVED_SCENE");
            string reviewPath = "/tmp/aaris-world-upgrade/review-status.json";
            if (File.Exists(reviewPath))
            {
                string review = File.ReadAllText(reviewPath);
                if (review.Contains("\"status\": \"capturing\"") || review.Contains("\"status\": \"loading\""))
                    throw new InvalidOperationException("PHOTO_CAPTURE_IN_PROGRESS");
            }
            failures.Clear(); observed.Clear(); variants.Clear(); jobs.Clear(); sourceHashes.Clear(); cursor = 0;
            string run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
            string directory = Folder + "/" + run;
            Directory.CreateDirectory(directory);
            receipt = new Receipt { status = "inspecting_native_assets", run = run,
                unity = Application.unityVersion, beganUtc = DateTime.UtcNow.ToString("O"),
                reportPath = directory + "/report.json", activeEditorTarget = EditorUserBuildSettings.activeBuildTarget.ToString(),
                beforeContext = Context() };
            busy = true;
            try
            {
                receipt.androidPlayerModuleAvailable = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
                receipt.automaticAndroidApis = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.Android);
                GraphicsDeviceType[] apis = PlayerSettings.GetGraphicsAPIs(BuildTarget.Android);
                receipt.androidApis = apis.Select(a => a.ToString()).ToArray();
                Check(!receipt.automaticAndroidApis && apis.Length == 1 && apis[0] == GraphicsDeviceType.OpenGLES3,
                    "EXPECTED_EXPLICIT_SHIPPED_OPENGLES3_API");
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                Check(shader != null && shader.name == "Aaris/Mobile Weathered Architecture", "EXPECTED_ARCHITECTURE_SHADER");
                TrackSource(ShaderPath);
                HashSet<Material> shared = InspectMaterials(shader);
                InspectHomes(shared, shader);
                receipt.assetGatePassed = failures.Count == 0;
                PrepareJobs(shader);
                receipt.status = "compiling_native_gles3_programs";
                receipt.plannedVariants = jobs.Count;
                Write();
            }
            catch (Exception error)
            {
                failures.Add(error.GetType().Name + ": " + error.Message);
                Finish();
            }
        }

        // Finite -executeMethod adapter for a batch Editor with -quit. Reuses the same
        // asset inspection, native job plan and receipt; no Editor-update wait is needed.
        public static void RunFinite()
        {
            Check(Application.isBatchMode, "FINITE_ARCHITECTURE_AUDIT_REQUIRES_BATCHMODE");
            Check(Environment.GetCommandLineArgs().Count(a => a == "-quit") == 1,
                "FINITE_ARCHITECTURE_AUDIT_REQUIRES_EXPLICIT_QUIT");
            Check(!busy && !finiteRunning, "ARCHITECTURE_AUDIT_ALREADY_RUNNING");
            Check(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling &&
                !EditorApplication.isUpdating, "EDITOR_BUSY");
            Receipt previousReceipt = receipt;
            finiteRunning = true;
            try
            {
                Run();
                Check(receipt != null && !ReferenceEquals(receipt, previousReceipt), "FINITE_AUDIT_REQUIRES_FRESH_RECEIPT");
                // Run records inspection failures and may already have called Finish.
                // Preserve that failure receipt; only an active owned run has jobs to drain.
                if (busy)
                {
                    Check(receipt.assetGatePassed && PlannedPrograms == 340 && jobs.Count == 340 &&
                        receipt.plannedVariants == 340 && cursor == 0 && variants.Count == 0,
                        "FINITE_AUDIT_NATIVE_PLAN_MISMATCH");
                    while (cursor < jobs.Count)
                    {
                        Check(busy && !EditorApplication.isPlayingOrWillChangePlaymode &&
                            !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                            "EDITOR_STATE_INTERRUPTED_FINITE_AUDIT");
                        Compile(jobs[cursor++]);
                        receipt.completedVariants = cursor;
                        if (cursor % 16 == 0) Write();
                    }
                    Check(busy && !EditorApplication.isPlayingOrWillChangePlaymode &&
                        !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                        "EDITOR_STATE_INTERRUPTED_FINITE_AUDIT");
                }
            }
            catch (Exception error)
            {
                if (busy && receipt != null && !ReferenceEquals(receipt, previousReceipt))
                    failures.Add("FINITE_AUDIT: " + error.GetType().Name + ": " + error.Message);
                throw;
            }
            finally
            {
                try
                {
                    if (busy && receipt != null && !ReferenceEquals(receipt, previousReceipt))
                    {
                        receipt.completedVariants = cursor;
                        Finish();
                    }
                }
                finally { finiteRunning = false; }
            }
            // Native compile failures are rows, and Run/Finish can report failure without
            // throwing. A batch process must not return successfully in either case.
            Check(receipt != null && !ReferenceEquals(receipt, previousReceipt) && !busy &&
                receipt.status == "passed" && receipt.assetGatePassed && receipt.shaderGatePassed &&
                receipt.sourceFilesUnchanged && receipt.plannedVariants == 340 && receipt.completedVariants == 340 &&
                receipt.failedVariants == 0 && receipt.unavailableVariants == 0 && receipt.shaderWarnings == 0 &&
                receipt.observedUnityErrorCount == 0 && receipt.failures != null && receipt.failures.Length == 0 &&
                receipt.variants != null && receipt.variants.Length == 340 && receipt.variants.All(v => v.success),
                "FINITE_ARCHITECTURE_AUDIT_FAILED:" + (receipt != null ? receipt.reportPath : "NO_FRESH_RECEIPT"));
        }

        static HashSet<Material> InspectMaterials(Shader shader)
        {
            var shared = new HashSet<Material>();
            var textures = new HashSet<Texture2D>();
            var normalTextures = new HashSet<Texture2D>();
            var materials = new List<MaterialRecord>();
            foreach (string name in MaterialNames)
            {
                string path = Root + "/" + name + ".mat";
                Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
                Check(material != null, "MISSING_SHARED_MATERIAL " + name);
                Check(material.shader == shader && material.enableInstancing, "MATERIAL_SHADER_OR_INSTANCING " + name);
                shared.Add(material); TrackSource(path);
                materials.Add(new MaterialRecord { path = path, shader = material.shader.name, instancingEnabled = material.enableInstancing });
                foreach (string property in new[] { "_BaseMap", "_BumpMap" })
                {
                    var texture = material.GetTexture(property) as Texture2D;
                    Check(texture != null, "MISSING_SURFACE_TEXTURE " + name + "/" + property);
                    var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) as TextureImporter;
                    bool normal = property == "_BumpMap";
                    Check(importer != null && importer.textureType == (normal ? TextureImporterType.NormalMap : TextureImporterType.Default) &&
                        importer.sRGBTexture == !normal, "TEXTURE_ROLE_OR_COLOR_SPACE " + name + "/" + property);
                    if (normal) normalTextures.Add(texture);
                    textures.Add(texture);
                }
            }
            Check(shared.Count == 5 && textures.Count == 8, "EXPECTED_FIVE_SHARED_MATERIALS_EIGHT_TEXTURES");
            var rows = new List<TextureRecord>();
            foreach (Texture2D texture in textures.OrderBy(t => AssetDatabase.GetAssetPath(t), StringComparer.Ordinal))
            {
                string path = AssetDatabase.GetAssetPath(texture);
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                Check(importer != null && path.StartsWith(Root + "/Textures/", StringComparison.Ordinal), "EXPECTED_ARCHITECTURE_TEXTURE_IMPORTER " + path);
                TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
                Check(texture.width <= 1024 && texture.height <= 1024 && importer.maxTextureSize <= 1024,
                    "TEXTURE_EXCEEDS_ONE_K " + path);
                Check(!importer.isReadable && !texture.isReadable && importer.mipmapEnabled &&
                    importer.streamingMipmaps && texture.mipmapCount > 1, "TEXTURE_RESIDENCY_POLICY " + path);
                Check(android.overridden && android.maxTextureSize <= 1024 && android.format == TextureImporterFormat.ASTC_6x6,
                    "ANDROID_ASTC6X6_OVERRIDE " + path);
                long blockBytes = AstcMipBytes(texture.width, texture.height, texture.mipmapCount);
                rows.Add(new TextureRecord { path = path, width = texture.width, height = texture.height,
                    mipCount = texture.mipmapCount, importerType = importer.textureType.ToString(),
                    sourceLimit = importer.maxTextureSize, androidLimit = android.maxTextureSize,
                    androidFormat = android.format.ToString(), currentEditorFormat = texture.format.ToString(),
                    readable = texture.isReadable, mipmapped = importer.mipmapEnabled, streaming = importer.streamingMipmaps,
                    normalMap = normalTextures.Contains(texture), sRGB = importer.sRGBTexture,
                    androidOverride = android.overridden, sourceFileBytes = new FileInfo(path).Length,
                    currentEditorNativeBytes = Profiler.GetRuntimeMemorySizeLong(texture), estimatedAndroidBlockBytes = blockBytes });
                receipt.totalEstimatedAndroidTextureBlockBytes += blockBytes;
                TrackSource(path);
            }
            receipt.sharedMaterials = shared.Count; receipt.sharedTextures = textures.Count;
            receipt.materials = materials.ToArray(); receipt.textures = rows.ToArray();
            return shared;
        }

        static void InspectHomes(HashSet<Material> shared, Shader shader)
        {
            string manifestPath = File.Exists(HouseReceiptPath) ? HouseReceiptPath : Root + "/AuthoringManifest.json";
            Check(File.Exists(manifestPath), "SAVED_HOUSE_APPLY_RECEIPT_REQUIRED");
            var manifest = JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(manifestPath));
            Check(manifest != null && manifest.status == "authored_pending_native_visual_and_traversal_review" &&
                manifest.residentialRoots == 83 && manifest.detailScenes == 13 && manifest.houses != null && manifest.houses.Length == 83 &&
                manifest.previewFingerprint != null && manifest.previewFingerprint.Length == 64 && manifest.previewFingerprint.All(Uri.IsHexDigit),
                "COMPLETE_HOUSE_APPLY_RECEIPT_REQUIRED");
            TrackSource(manifestPath);
            var authored = manifest.houses.ToDictionary(h => h.scene + "/" + h.name, StringComparer.Ordinal);
            string geometryFolder = Root + "/Geometry_" + manifest.previewFingerprint.Substring(0, 12);
            string[] chunks = Directory.GetFiles(ChunkFolder, "Aaris_*_Detail.unity").OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Check(chunks.Length == 13, "EXPECTED_THIRTEEN_CHUNKS");
            string[] paths = new[] { MainScene }.Concat(chunks).ToArray();
            var added = new List<Scene>();
            Scene previous = SceneManager.GetActiveScene();
            var homes = new List<HouseRecord>(83);
            var surfaces = shared.ToDictionary(m => Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(m)),
                m => m, StringComparer.Ordinal);
            var unique = new[] { new HashSet<Mesh>(), new HashSet<Mesh>(), new HashSet<Mesh>() };
            var totals = new long[3]; var submissions = new long[3];
            try
            {
                foreach (string path in paths)
                {
                    TrackSource(path);
                    Scene scene = SceneManager.GetSceneByPath(path);
                    if (!scene.IsValid() || !scene.isLoaded) added.Add(EditorSceneManager.OpenScene(path, OpenSceneMode.Additive));
                }
                Scene main = SceneManager.GetSceneByPath(MainScene);
                SceneManager.SetActiveScene(main);
                var transforms = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true))
                    .GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.ToArray());
                var nearby = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AarisNearbyColliders>(true)).ToArray();
                Check(nearby.Length == 1, "ONE_PERSISTENT_OBSTACLE_INDEX_REQUIRED");
                SerializedProperty obstacles = new SerializedObject(nearby[0]).FindProperty("obstacles");
                Check(obstacles != null && obstacles.isArray, "PERSISTENT_OBSTACLE_ARRAY_REQUIRED");
                var references = new Dictionary<UnityEngine.Object, int>();
                for (int i = 0; i < obstacles.arraySize; i++)
                {
                    UnityEngine.Object obstacle = obstacles.GetArrayElementAtIndex(i).objectReferenceValue;
                    if (obstacle == null) continue;
                    references.TryGetValue(obstacle, out int count);
                    references[obstacle] = count + 1;
                }
                foreach (string path in chunks)
                    foreach (GameObject root in SceneManager.GetSceneByPath(path).GetRootGameObjects())
                    {
                        var group = root.GetComponent<LODGroup>();
                        LOD[] levels = group != null ? group.GetLODs() : Array.Empty<LOD>();
                        MeshFilter filter = levels.Length > 0 && levels[0].renderers.Length == 1 && levels[0].renderers[0] != null
                            ? levels[0].renderers[0].GetComponent<MeshFilter>() : null;
                        bool recorded = authored.TryGetValue(path + "/" + root.name, out AarisBattleRoyaleHouseBaker.House saved);
                        bool generatedAsset = filter != null && filter.sharedMesh != null &&
                            AssetDatabase.GetAssetPath(filter.sharedMesh).StartsWith(Root + "/", StringComparison.Ordinal);
                        if (!recorded && !generatedAsset) continue;
                        // Receipt membership and exact asset paths survive Unity's
                        // imported mesh renaming; expected missing roots cannot be skipped.
                        Check(recorded, "HOUSE_RECEIPT_IDENTITY " + root.name);
                        Check(group != null && group.lodCount == 3, "THREE_NATIVE_LODS_REQUIRED " + root.name);
                        Check(filter != null && filter.sharedMesh != null, "SAVED_RECEIPT_HOUSE_MESH_MISSING " + root.name);
                        Check(saved.specification != null && saved.specification.style >= 0 && saved.specification.style < 8,
                            "HOUSE_RECEIPT_MATERIAL_STYLE " + root.name);
                        int style = saved.specification.style;
                        Material[] expectedMaterials = style == AarisBattleRoyaleHouseGeometry.BreachedMasonryStyle
                            ? new[] { surfaces["Brick"], surfaces["Trim"] }
                            : new[] { surfaces[style == 2 ? "Timber" : "Wall"], surfaces["Roof"], surfaces["Trim"] };
                        string coverName = "__AarisPersistentCover_" + root.name;
                        Check(transforms.TryGetValue(coverName, out Transform[] owners) && owners.Length == 1,
                            "PERSISTENT_COLLIDER_IDENTITY " + root.name);
                        var collider = owners[0].GetComponent<MeshCollider>();
                        var cover = owners[0].GetComponent<AarisArchitecturalCover>();
                        var traversal = owners[0].GetComponent<AarisArchitecturalTraversal>();
                        var fallback = owners[0].GetComponent<AarisChunkFallbackVisibility>();
                        Check(collider != null && collider.sharedMesh != null && cover != null &&
                            cover.ShapeCount > 0 && cover.ShapeCount <= AarisArchitecturalCover.MaximumShapes &&
                            traversal != null && traversal.RouteCount >= 2 && fallback != null,
                            "PERSISTENT_COLLISION_AND_ROUTES " + root.name);
                        var fallbackData = new SerializedObject(fallback);
                        SerializedProperty farProperty = fallbackData.FindProperty("silhouetteRenderers");
                        Check(farProperty != null && farProperty.arraySize == 1 &&
                            fallbackData.FindProperty("chunkScenePath").stringValue == path,
                            "FAR_PROXY_REFERENCE " + root.name);
                        var far = farProperty.GetArrayElementAtIndex(0).objectReferenceValue as MeshRenderer;
                        Check(far != null, "FAR_RENDERER_MISSING " + root.name);
                        var row = new HouseRecord { name = root.name, scene = path, solidBoxes = cover.ShapeCount,
                            traversalRoutes = traversal.RouteCount, vaultLinks = traversal.VaultLinkCount,
                            expectedVaultLinks = saved.vaultLinks != null ? saved.vaultLinks.Length : -1,
                            lods = new LodRecord[3] };
                        Check(saved.vaultLinks != null && row.vaultLinks == row.expectedVaultLinks,
                            "SAVED_VAULT_LINK_COUNT_MATCHES_RECEIPT " + root.name);
                        for (int link = 0; link < row.vaultLinks; link++)
                            Check(SameVaultLink(traversal.GetAuthoredVaultLink(link), saved.vaultLinks[link]),
                                "SAVED_VAULT_LINK_FIELDS_MATCH_RECEIPT " + root.name + "/" + link);
                        row.vaultMetadataMatches = true;
                        row.colliderId = GlobalObjectId.GetGlobalObjectIdSlow(collider).ToString();
                        row.colliderMesh = AssetDatabase.GetAssetPath(collider.sharedMesh);
                        references.TryGetValue(collider, out row.obstacleReferences);
                        row.colliderIdentityMatches = row.colliderId == saved.colliderId;
                        row.colliderMeshMatches = row.colliderMesh == geometryFolder + "/" + saved.style + "_" + saved.geometryKey + "_Collision.asset";
                        row.colliderPoseMatches = SamePose(collider.transform, root.transform);
                        row.rootPoseMatches = Vector3.Distance(root.transform.position, saved.position) < .001f &&
                            Quaternion.Angle(root.transform.rotation, saved.rotation) < .01f && Vector3.Distance(root.transform.lossyScale, saved.scale) < .001f;
                        Check(row.colliderIdentityMatches && row.colliderMeshMatches && row.colliderPoseMatches && row.rootPoseMatches && row.obstacleReferences == 1,
                            "COLLIDER_RECEIPT_POSE_AND_INDEX_IDENTITY " + root.name);
                        for (int l = 0; l < 3; l++)
                        {
                            Check(levels[l].renderers.Length == 1 && levels[l].renderers[0] is MeshRenderer,
                                "ONE_RENDERER_PER_LOD " + root.name);
                            var renderer = (MeshRenderer)levels[l].renderers[0];
                            Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                            Check(mesh != null, "LOD_MESH_MISSING " + root.name);
                            Check(SamePose(renderer.transform, root.transform) &&
                                AssetDatabase.GetAssetPath(mesh) == geometryFolder + "/" + saved.style + "_" + saved.geometryKey + "_LOD" + l + ".asset",
                                "LOD_RECEIPT_MESH_AND_POSE_IDENTITY " + root.name + "/" + l);
                            Material[] materials = renderer.sharedMaterials;
                            Check(materials.Length == expectedMaterials.Length &&
                                mesh.subMeshCount == expectedMaterials.Length &&
                                materials.All(m => m != null && shared.Contains(m) && m.shader == shader),
                                "SHARED_LOD_MATERIALS " + root.name);
                            Check(materials.SequenceEqual(expectedMaterials), "ROLE_SPECIFIC_LOD_MATERIAL_SLOTS " + root.name + "/" + l);
                            long triangles = 0; int nonempty = 0;
                            for (int s = 0; s < mesh.subMeshCount; s++)
                            {
                                Check(mesh.GetTopology(s) == MeshTopology.Triangles && mesh.GetIndexCount(s) % 3 == 0,
                                    "TRIANGLE_TOPOLOGY_REQUIRED " + root.name);
                                triangles += mesh.GetIndexCount(s) / 3;
                                if (mesh.GetIndexCount(s) > 0) nonempty++;
                            }
                            Check(triangles > 0 && triangles <= TriangleLimits[l], "LOD_TRIANGLE_BUDGET " + root.name + "/" + l);
                            row.lods[l] = new LodRecord { mesh = AssetDatabase.GetAssetPath(mesh), triangles = triangles,
                                vertices = mesh.vertexCount, materialSlots = materials.Length, nonemptySubmeshes = nonempty,
                                readable = mesh.isReadable };
                            unique[l].Add(mesh); totals[l] += triangles; submissions[l] += nonempty;
                            TrackSource(AssetDatabase.GetAssetPath(mesh));
                            if (l == 2)
                            {
                                row.farMeshMatches = far.GetComponent<MeshFilter>()?.sharedMesh == mesh;
                                row.farMaterialsMatch = far.sharedMaterials.SequenceEqual(materials);
                                row.farPoseMatches = SamePose(far.transform, renderer.transform);
                                Check(row.farMeshMatches && row.farMaterialsMatch && row.farPoseMatches,
                                    "FAR_LOD_MESH_MATERIAL_POSE_IDENTITY " + root.name);
                            }
                        }
                        row.lodMaterialsMatchStyle = true;
                        TrackSource(AssetDatabase.GetAssetPath(collider.sharedMesh));
                        homes.Add(row);
                    }
                Check(homes.Count == 83, "EXPECTED_ALL_EIGHTY_THREE_AUTHORED_HOMES");
                receipt.homes = homes.Count; receipt.houses = homes.ToArray();
                receipt.totalVaultLinks = homes.Sum(h => h.vaultLinks);
                receipt.expectedVaultLinks = manifest.houses.Sum(h => h.vaultLinks.Length);
                Check(receipt.totalVaultLinks == receipt.expectedVaultLinks, "ALL_SAVED_VAULT_LINKS_MATCH_RECEIPT_TOTAL");
                receipt.totalTrianglesPerLod = totals;
                receipt.nonemptySubmeshesPerLod = submissions;
                receipt.uniqueMeshesPerLod = unique.Select(s => s.Count).ToArray();
                InspectFoundationMargins(manifest, geometryFolder, transforms, surfaces["Trim"]);
            }
            finally
            {
                if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
                for (int i = added.Count - 1; i >= 0; i--)
                {
                    if (!added[i].IsValid() || !added[i].isLoaded) continue;
                    if (added[i].isDirty) failures.Add("UNEXPECTED_DIRTY_SCENE_PRESERVED " + added[i].path);
                    else EditorSceneManager.CloseScene(added[i], true);
                }
            }
        }

        static void InspectFoundationMargins(AarisBattleRoyaleHouseBaker.Manifest manifest, string geometryFolder,
            Dictionary<string, Transform[]> transforms, Material trim)
        {
            AarisArchitectureFoundationMargins.Evidence expected = manifest.foundationMargins;
            Check(expected != null && expected.pads != null && expected.existingPads > 0 &&
                expected.existingPads + expected.housesWithoutPads == 83 && expected.pads.Length == expected.existingPads &&
                expected.pads.Select(p => p.houseName).Distinct(StringComparer.Ordinal).Count() == expected.existingPads,
                "COMPLETE_RESIDENTIAL_FOUNDATION_RECEIPT_REQUIRED");
            var houseNames = new HashSet<string>(manifest.houses.Select(h => h.name), StringComparer.Ordinal);
            int mappedPads = manifest.houses.Count(h => transforms.ContainsKey(h.name + "_Foundation"));
            int nativeMargins = transforms.Values.SelectMany(t => t).Count(t => {
                var filter = t.GetComponent<MeshFilter>();
                return filter != null && filter.sharedMesh != null &&
                    AarisArchitectureFoundationMargins.IsGeneratedMarginPath(AssetDatabase.GetAssetPath(filter.sharedMesh));
            });
            Check(mappedPads == expected.existingPads && nativeMargins == expected.existingPads,
                "SAVED_FOUNDATION_NATIVE_COUNT_MATCHES_RECEIPT");
            var rows = new List<FoundationRecord>(mappedPads);
            int triangles = 0;
            foreach (AarisArchitectureFoundationMargins.PadEvidence pad in expected.pads)
            {
                Check(houseNames.Contains(pad.houseName), "FOUNDATION_RESIDENTIAL_RECEIPT_NAME " + pad.houseName);
                Check(transforms.TryGetValue(pad.houseName + "_Foundation", out Transform[] owners) &&
                    owners.Length == 1, "FOUNDATION_EXACT_RESIDENTIAL_NAME " + pad.houseName);
                Transform owner = owners[0];
                var filter = owner.GetComponent<MeshFilter>(); var renderer = owner.GetComponent<MeshRenderer>();
                var group = owner.GetComponent<LODGroup>();
                Check(filter != null && filter.sharedMesh != null && renderer != null && group != null,
                    "FOUNDATION_SAVED_COMPONENTS_MISSING " + pad.houseName);
                var row = new FoundationRecord { house = pad.houseName,
                    objectId = GlobalObjectId.GetGlobalObjectIdSlow(owner.gameObject).ToString(),
                    mesh = AssetDatabase.GetAssetPath(filter.sharedMesh) };
                row.identityMatches = row.objectId == pad.objectId &&
                    GlobalObjectId.GetGlobalObjectIdSlow(filter).ToString() == pad.filterId &&
                    GlobalObjectId.GetGlobalObjectIdSlow(renderer).ToString() == pad.rendererId &&
                    owner.parent != null && owner.parent.name == "FoundationsAndAprons" &&
                    GlobalObjectId.GetGlobalObjectIdSlow(owner.parent.gameObject).ToString() == pad.parentId;
                row.poseMatches = Vector3.Distance(owner.position, pad.position) < .001f &&
                    Quaternion.Angle(owner.rotation, pad.rotation) < .01f && Vector3.Distance(owner.lossyScale, pad.scale) < .001f;
                row.noncolliding = owner.GetComponentsInChildren<Collider>(true).Length == 0;
                LOD[] levels = group.GetLODs();
                row.referencesMatch = row.mesh == pad.mesh && row.mesh == geometryFolder + "/FoundationMargins/" + pad.houseName + ".asset" &&
                    renderer.sharedMaterials.Length == 1 && renderer.sharedMaterial == trim &&
                    renderer.shadowCastingMode == ShadowCastingMode.Off && renderer.receiveShadows &&
                    group.enabled && levels.Length == 1 && Mathf.Abs(levels[0].screenRelativeTransitionHeight - .008f) < .000001f &&
                    levels[0].renderers.Length == 1 && levels[0].renderers[0] == renderer;
                Check(row.identityMatches && row.poseMatches && row.noncolliding && row.referencesMatch,
                    "FOUNDATION_SAVED_IDENTITY_POSE_AND_RENDERER_REFERENCES " + pad.houseName);
                Mesh mesh = filter.sharedMesh;
                Check(mesh.subMeshCount == 1 && mesh.GetTopology(0) == MeshTopology.Triangles && mesh.GetIndexCount(0) % 3 == 0,
                    "FOUNDATION_TRIANGLE_MESH_REQUIRED " + pad.houseName);
                row.triangles = (int)mesh.GetIndexCount(0) / 3;
                Check(row.triangles > 0 && row.triangles <= 1536 && row.triangles == pad.triangles,
                    "FOUNDATION_TRIANGLE_BUDGET_AND_RECEIPT " + pad.houseName);
                triangles += row.triangles; TrackSource(row.mesh); rows.Add(row);
            }
            Check(triangles == expected.triangles, "FOUNDATION_NATIVE_TRIANGLE_TOTAL_MATCHES_RECEIPT");
            receipt.foundationPads = rows.Count; receipt.foundationHousesWithoutPads = 83 - rows.Count;
            receipt.foundationTriangles = triangles; receipt.foundations = rows.ToArray();
        }

        static void PrepareJobs(Shader shader)
        {
            ShaderData data = ShaderUtil.GetShaderData(shader);
            Check(data.SubshaderCount == 1, "EXPECTED_ONE_ARCHITECTURE_SUBSHADER");
            ShaderData.Subshader subshader = data.GetSubshader(0);
            var passes = new Dictionary<string, ShaderData.Pass>(StringComparer.Ordinal);
            for (int i = 0; i < subshader.PassCount; i++) passes.Add(subshader.GetPass(i).Name, subshader.GetPass(i));
            Check(PassNames.All(passes.ContainsKey), "EXPECTED_FOUR_SHADER_PASSES");
            foreach (bool instanced in new[] { false, true })
            {
                foreach (string fog in new[] { "", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" })
                foreach (string shadow in new[] { "", "_MAIN_LIGHT_SHADOWS", "_MAIN_LIGHT_SHADOWS_CASCADE", "_MAIN_LIGHT_SHADOWS_SCREEN" })
                foreach (string soft in new[] { "", "_SHADOWS_SOFT", "_SHADOWS_SOFT_LOW", "_SHADOWS_SOFT_MEDIUM", "_SHADOWS_SOFT_HIGH" })
                    JobFor(passes["ForwardLit"], instanced, fog, shadow, soft);
                JobFor(passes["ShadowCaster"], instanced);
                JobFor(passes["ShadowCaster"], instanced, "_CASTING_PUNCTUAL_LIGHT_SHADOW");
                JobFor(passes["DepthOnly"], instanced);
                JobFor(passes["DepthNormals"], instanced);
                JobFor(passes["DepthNormals"], instanced, "_GBUFFER_NORMALS_OCT");
            }
            Check(jobs.Count == PlannedPrograms, "EXPLICIT_SHADER_VARIANT_PLAN_INCOMPLETE");
        }
        static void JobFor(ShaderData.Pass pass, bool instanced, params string[] options)
        {
            var keywords = new List<string>(5);
            if (instanced) keywords.Add("INSTANCING_ON");
            keywords.AddRange(options.Where(s => !string.IsNullOrEmpty(s)));
            string[] variantKeywords = keywords.ToArray();
            foreach (ShaderCompilerPlatform platform in Platforms)
                jobs.Add(new Job { pass = pass, keywords = variantKeywords, platform = platform });
        }
        static void Tick()
        {
            if (finiteRunning || !busy || EditorApplication.timeSinceStartup < nextTick) return;
            nextTick = EditorApplication.timeSinceStartup + .1;
            if (EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode)
            { failures.Add("EDITOR_STATE_INTERRUPTED_AUDIT"); Finish(); return; }
            if (EditorApplication.isUpdating) return;
            try
            {
                double began = EditorApplication.timeSinceStartup;
                int count = 0;
                while (cursor < jobs.Count && count++ < 2)
                {
                    Compile(jobs[cursor++]);
                    if (EditorApplication.timeSinceStartup - began > .5) break;
                }
                receipt.completedVariants = cursor;
                if (cursor == jobs.Count) Finish(); else Write();
            }
            catch (Exception error) { failures.Add(error.GetType().Name + ": " + error.Message); Finish(); }
        }
        static void Compile(Job job)
        {
            var row = new VariantRecord { pass = job.pass.Name, keywords = string.Join("+", job.keywords),
                platform = job.platform + "/Android" };
            try
            {
                // Unity returns all stages in one Vertex request for both
                // GLES3x (source program) and Vulkan (native bytecode).
                ShaderData.VariantCompileInfo result = job.pass.CompileVariant(ShaderType.Vertex,
                    job.keywords, job.platform, BuildTarget.Android);
                var errors = new List<string>(); var warnings = new List<string>();
                if (result.Messages != null)
                    foreach (ShaderMessage message in result.Messages)
                    {
                        string text = message.file + ":" + message.line + " " + message.message;
                        if (message.severity == ShaderCompilerMessageSeverity.Error) errors.Add(text);
                        else warnings.Add(text);
                    }
                row.programBytes = result.ShaderData != null ? result.ShaderData.Length : 0;
                bool gles = job.platform == ShaderCompilerPlatform.GLES3x;
                row.combinedFragmentStage = row.programBytes > 0 && (!gles ||
                    System.Text.Encoding.UTF8.GetString(result.ShaderData).Contains("#ifdef FRAGMENT"));
                if (gles && !row.combinedFragmentStage) errors.Add("GLES_COMBINED_FRAGMENT_PROGRAM_NOT_VERIFIED");
                row.errors = errors.ToArray(); row.warnings = warnings.ToArray();
                receipt.shaderWarnings += warnings.Count;
                row.success = result.Success && row.combinedFragmentStage && errors.Count == 0 && warnings.Count == 0;
                if (!row.success) receipt.failedVariants++;
            }
            catch (NotSupportedException error)
            {
                receipt.unavailableVariants++;
                row.errors = new[] { "NATIVE_COMPILER_UNAVAILABLE: " + error.Message };
            }
            catch (Exception error)
            {
                receipt.failedVariants++;
                row.errors = new[] { error.GetType().Name + ": " + error.Message };
            }
            variants.Add(row);
        }
        static void Finish()
        {
            if (!busy) return;
            try
            {
                receipt.sourceFilesUnchanged = sourceHashes.All(p => File.Exists(p.Key) && HashFile(p.Key) == p.Value);
                if (!receipt.sourceFilesUnchanged) failures.Add("AUDITED_SOURCE_BYTES_CHANGED");
                receipt.shaderGatePassed = jobs.Count == PlannedPrograms && cursor == jobs.Count &&
                    receipt.failedVariants == 0 && receipt.unavailableVariants == 0 &&
                    receipt.shaderWarnings == 0 && variants.All(v => v.success);
                receipt.afterContext = Context();
                receipt.status = receipt.assetGatePassed && receipt.shaderGatePassed && failures.Count == 0 &&
                    receipt.observedUnityErrorCount == 0 ? "passed" : "failed";
                receipt.reason = receipt.status == "passed" ? "NATIVE_ASSET_BUDGETS_AND_ANDROID_GLES3_VULKAN_PROGRAMS_VERIFIED" :
                    "SEE_ASSET_FAILURES_NATIVE_COMPILER_RESULTS_AND_OBSERVED_ERRORS";
                receipt.finishedUtc = DateTime.UtcNow.ToString("O");
                Write();
            }
            finally { busy = false; }
            if (receipt.status == "passed") Debug.Log("AARIS_ARCHITECTURE_NATIVE_AUDIT_PASS " + receipt.reportPath);
            else Debug.LogError("AARIS_ARCHITECTURE_NATIVE_AUDIT_FAIL " + receipt.reportPath);
        }
        static void Interrupted()
        {
            if (!busy) return;
            failures.Add("EDITOR_RELOAD_OR_QUIT_INTERRUPTED_AUDIT");
            receipt.status = "interrupted"; receipt.finishedUtc = DateTime.UtcNow.ToString("O");
            Write(); busy = false;
        }
        static void OnLog(string message, string stack, LogType type)
        {
            if (!busy || receipt == null || type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            receipt.observedUnityErrorCount++;
            if (observed.Count < 64) observed.Add(message);
        }
        static void Write()
        {
            receipt.failures = failures.ToArray(); receipt.observedUnityErrors = observed.ToArray();
            receipt.variants = variants.ToArray();
            receipt.sources = sourceHashes.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new SourceRecord { path = p.Key, sha256 = p.Value }).ToArray();
            string json = JsonUtility.ToJson(receipt, true);
            File.WriteAllText(receipt.reportPath, json);
            File.WriteAllText(Folder + "/status.json", json);
        }
        static void Check(bool valid, string message)
        { if (!valid) throw new InvalidOperationException(message); }
        static bool SamePose(Transform a, Transform b)
        {
            return Vector3.Distance(a.position, b.position) < .001f && Quaternion.Angle(a.rotation, b.rotation) < .01f &&
                Vector3.Distance(a.lossyScale, b.lossyScale) < .001f;
        }
        static bool SameVaultLink(AarisArchitecturalTraversal.VaultLink actual,
            AarisArchitecturalTraversal.VaultLink expected)
        {
            // These are serialized collider-local fields, not transformed runtime
            // points. Compare every field, including quaternion components, within
            // ten micrometres/local units for text serialization roundoff only.
            const float epsilon = .00001f;
            return Vector3.Distance(actual.insideFeet, expected.insideFeet) <= epsilon &&
                Vector3.Distance(actual.outsideFeet, expected.outsideFeet) <= epsilon &&
                Vector3.Distance(actual.openingCenter, expected.openingCenter) <= epsilon &&
                Vector3.Distance(actual.openingSize, expected.openingSize) <= epsilon &&
                Mathf.Abs(actual.openingRotation.x - expected.openingRotation.x) <= epsilon &&
                Mathf.Abs(actual.openingRotation.y - expected.openingRotation.y) <= epsilon &&
                Mathf.Abs(actual.openingRotation.z - expected.openingRotation.z) <= epsilon &&
                Mathf.Abs(actual.openingRotation.w - expected.openingRotation.w) <= epsilon;
        }
        static void TrackSource(string path)
        {
            Check(!string.IsNullOrEmpty(path) && File.Exists(path), "NATIVE_ASSET_FILE_MISSING " + path);
            if (!sourceHashes.ContainsKey(path)) sourceHashes.Add(path, HashFile(path));
            if (File.Exists(path + ".meta") && !sourceHashes.ContainsKey(path + ".meta"))
                sourceHashes.Add(path + ".meta", HashFile(path + ".meta"));
        }
        static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        static long AstcMipBytes(int width, int height, int levels)
        {
            long bytes = 0;
            for (int level = 0; level < levels; level++)
            {
                bytes += (long)((width + 5) / 6) * ((height + 5) / 6) * 16;
                width = Math.Max(1, width / 2); height = Math.Max(1, height / 2);
            }
            return bytes;
        }
        static RenderContext Context()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            var urp = pipeline as UniversalRenderPipelineAsset;
            int quality = QualitySettings.GetQualityLevel();
            var result = new RenderContext { graphicsDevice = SystemInfo.graphicsDeviceName,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                quality = quality >= 0 && quality < QualitySettings.names.Length ? QualitySettings.names[quality] : "unknown",
                pipeline = pipeline != null ? pipeline.name : "builtin", renderScale = urp != null ? urp.renderScale : 1f,
                shadowDistance = urp != null ? urp.shadowDistance : QualitySettings.shadowDistance,
                shadowCascades = urp != null ? urp.shadowCascadeCount : QualitySettings.shadowCascades,
                msaa = urp != null ? urp.msaaSampleCount : QualitySettings.antiAliasing,
                hdr = urp != null && urp.supportsHDR, drawCalls = Stat("drawCalls"), batches = Stat("batches"),
                setPassCalls = Stat("setPassCalls"), triangles = Stat("triangles"), vertices = Stat("vertices") };
            var unavailable = new List<string>();
            if (result.drawCalls < 0) unavailable.Add("drawCalls");
            if (result.batches < 0) unavailable.Add("batches");
            if (result.setPassCalls < 0) unavailable.Add("setPassCalls");
            if (result.triangles < 0) unavailable.Add("triangles");
            if (result.vertices < 0) unavailable.Add("vertices");
            result.unavailableCounters = unavailable.ToArray();
            return result;
        }
        static long Stat(string name)
        {
            // Missing optional Editor counters remain -1, never a claimed zero.
            try
            {
                PropertyInfo property = typeof(UnityStats).GetProperty(name, BindingFlags.Public | BindingFlags.Static);
                object value = property != null ? property.GetValue(null) : null;
                return value != null ? Convert.ToInt64(value) : -1L;
            }
            catch (Exception) { return -1L; } // Explicitly unavailable optional counter.
        }
    }
}
#endif
