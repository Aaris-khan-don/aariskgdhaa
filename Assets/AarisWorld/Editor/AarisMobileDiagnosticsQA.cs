#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    // Checks native recorder units and the mobile settings on a disposable
    // pipeline instance. No Play Mode or saved asset edits.
    public static class AarisMobileDiagnosticsQA
    {
        [MenuItem("Aaris/CI/Verify mobile diagnostics counter units")]
        public static void Verify()
        {
            const BindingFlags instanceFlags = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags staticFlags = BindingFlags.Static | BindingFlags.NonPublic;
            string output = Path.Combine(Path.GetTempPath(), "aaris-mobile-diagnostics-qa.txt");
            var evidence = new StringBuilder("Unity " + Application.unityVersion + "\n");
            GameObject host = null;
            AarisMobilePerfOverlay overlay = null;
            ProfilerRecorder oldMarker = default;
            ProfilerRecorder timing = default;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                host = new GameObject("Temporary mobile diagnostics QA");
                host.hideFlags = HideFlags.DontSave;
                host.SetActive(false);
                overlay = host.AddComponent<AarisMobilePerfOverlay>();
                Type type = typeof(AarisMobilePerfOverlay);
                type.GetField("overlayVisible", instanceFlags).SetValue(overlay, true);
                type.GetMethod("UpdateRecorders", instanceFlags).Invoke(overlay, null);
                var bytes = (ProfilerRecorder)type.GetField("gcAllocRecorder", instanceFlags).GetValue(overlay);
                Require(bytes.Valid, "native whole-frame allocation counter exists");
                Require(bytes.UnitType == ProfilerMarkerDataUnit.Bytes, "native allocation counter reports Bytes");
                evidence.AppendLine("GC_ALLOCATED_IN_FRAME_UNIT=" + bytes.UnitType);

                MethodInfo read = type.GetMethod("ReadGcAllocatedBytes", staticFlags);
                Require((long)read.Invoke(null, new object[] { default(ProfilerRecorder) }) == -1L,
                    "unavailable counter is not reported as zero bytes");
                evidence.AppendLine("INVALID_RECORDER=unavailable");
                if (bytes.Count == 0)
                {
                    Require((long)read.Invoke(null, new object[] { bytes }) == -1L,
                        "unsampled counter is not reported as zero bytes");
                    evidence.AppendLine("UNSAMPLED_COUNTER=unavailable");
                }

                timing = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread");
                Require(timing.Valid && timing.UnitType != ProfilerMarkerDataUnit.Bytes,
                    "native timing counter has non-memory units");
                Require((long)read.Invoke(null, new object[] { timing }) == -1L,
                    "timing data cannot be labelled GC bytes");
                evidence.AppendLine("TIMING_COUNTER_REJECTED=" + timing.UnitType);

                oldMarker = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC.Alloc");
                evidence.AppendLine("PREVIOUS_GC_ALLOC_MARKER_UNIT=" +
                    (oldMarker.Valid ? oldMarker.UnitType.ToString() : "unavailable"));
                VerifyGripArc(evidence);
                VerifyFrameGroups(evidence);
                VerifyAdreno610Profile(evidence);
                VerifyWorldBudget();
                evidence.AppendLine("FLIGHT_TERRAIN_AND_SEVERE_RECOVERY=PASS");
                evidence.AppendLine("RESULT=PASS");
                Debug.Log("AARIS_MOBILE_DIAGNOSTICS_QA_PASS native GC bytes unit verified");
            }
            catch (Exception e)
            {
                evidence.AppendLine("RESULT=FAIL " + e.GetType().Name + ": " + e.Message);
                throw;
            }
            finally
            {
                if (oldMarker.Valid) oldMarker.Dispose();
                if (timing.Valid) timing.Dispose();
                // The inactive temporary component never runs Awake/Update;
                // release its native recorders explicitly before disposal.
                if (overlay != null)
                {
                    Type type = typeof(AarisMobilePerfOverlay);
                    type.GetField("overlayVisible", instanceFlags).SetValue(overlay, false);
                    type.GetMethod("UpdateRecorders", instanceFlags).Invoke(overlay, null);
                }
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
                File.WriteAllText(output, evidence.ToString());
            }
        }

        private static void VerifyFrameGroups(StringBuilder evidence)
        {
            const BindingFlags hidden = BindingFlags.NonPublic;
            const BindingFlags instance = BindingFlags.Instance | hidden;
            var runtime = typeof(AarisMobileRuntime);
            Type historyType = runtime.GetNestedType("FrameInterval", hidden);
            Type sampleType = runtime.GetNestedType("Sample", hidden);
            object history = Activator.CreateInstance(historyType, true);
            var presented = historyType.GetField("PresentedPhase", instance);
            var add = historyType.GetMethod("Add", instance);
            foreach (AarisOfflineDrop.DropPhase phase in Enum.GetValues(typeof(AarisOfflineDrop.DropPhase)))
            {
                presented.SetValue(history, phase);
                add.Invoke(history, new object[] { phase == AarisOfflineDrop.DropPhase.Gliding ? .25f : .025f });
            }
            object interval = historyType.GetMethod("Finish", instance).Invoke(history, new object[] { 0 });
            var sample = Activator.CreateInstance(sampleType, true);
            var field = sampleType.GetField("interval");
            field.SetValue(sample, interval);
            string json = JsonUtility.ToJson(sample);
            var decoded = field.GetValue(JsonUtility.FromJson(json, sampleType));
            int Count(string group, string counter)
            {
                object value = decoded.GetType().GetField(group).GetValue(decoded);
                return (int)value.GetType().GetField(counter).GetValue(value);
            }
            Require(Count("plane", "frames") == 1 && Count("freefall", "frames") == 1 &&
                Count("canopy", "frames") == 3 && Count("ground", "frames") == 1 &&
                Count("canopy", "atLeast100Ms") == 1 && Count("ground", "atLeast50Ms") == 0,
                "flight timing groups survive the complete Unity JSON round trip");
            Require(json.Length < 32 * 1024, "sample fits the diagnostic writer");
            evidence.AppendLine($"FRAME_GROUPS phases=6 sampleChars={json.Length}");
        }

        private static void VerifyGripArc(StringBuilder evidence)
        {
            var method = typeof(AarisWeaponInventory).GetMethod("GripRotation",
                BindingFlags.NonPublic | BindingFlags.Static);
            var solve = (Func<Quaternion, Vector3, Vector3, float, float, Quaternion>)
                method.CreateDelegate(typeof(Func<Quaternion, Vector3, Vector3, float, float, Quaternion>));
            var random = new System.Random(610);
            float Component() => (float)(random.NextDouble() * 2.0 - 1.0);
            Vector3 Direction() => new Vector3(Component(), Component(), Component()).normalized;
            float largest = 0f;
            const int cases = 16384;
            for (int i = 0; i < cases; i++)
            {
                Vector3 unit = Direction();
                Vector3 aim = Direction();
                // Cover both singular axes and the boundary of the fallback.
                if (i % 8 < 3)
                {
                    float wobble = i % 8 == 0 ? 0f : (i % 8 == 1 ? .009f : .012f);
                    aim = ((i & 8) == 0 ? unit : -unit) + wobble * aim;
                }
                var current = Quaternion.AngleAxis(180f * Component(), Direction());
                float fraction = (i & 16) == 0 ? .42f : .58f;
                float limit = 1f + 60f * (1f + Component());
                Vector3 segment = unit * (.035f + .03f * Component());
                Vector3 toward = aim * (.09f + .08f * Component());
                // Reference the original three-stage Unity rotation at this pose.
                Vector3 desired = Vector3.Slerp(segment.normalized, toward.normalized, fraction);
                Quaternion target = Quaternion.FromToRotation(segment.normalized, desired) * current;
                Quaternion expected = Quaternion.RotateTowards(current, target, limit);
                Quaternion actual = solve(current, segment, toward, fraction, limit);
                // Quaternion.Angle rounds small differences to zero. Measure
                // the chord on the same hemisphere instead.
                float sign = Quaternion.Dot(actual, expected) < 0f ? -1f : 1f;
                var difference = new Vector4(actual.x - sign * expected.x, actual.y - sign * expected.y,
                    actual.z - sign * expected.z, actual.w - sign * expected.w);
                float error = 4f * Mathf.Asin(difference.magnitude * .5f) * Mathf.Rad2Deg;
                if (!(error <= .1f))
                    throw new InvalidOperationException($"Grip rotation case {i} differs by {error} degrees");
                largest = Mathf.Max(largest, error);
            }
            evidence.AppendLine($"GRIP_ROTATION cases={cases} maxDegrees={largest:F6}");
        }

        private static void VerifyAdreno610Profile(StringBuilder evidence)
        {
            var source = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Require(source != null, "production URP asset available");
            var pipeline = UnityEngine.Object.Instantiate(source);
            var originalSun = RenderSettings.sun;
            var fixture = new GameObject("Temporary shadow light QA");
            fixture.hideFlags = HideFlags.DontSave;
            try
            {
                Light sun = fixture.AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.shadows = LightShadows.Soft;
                RenderSettings.sun = sun;
                pipeline.renderScale = 1f;
                pipeline.msaaSampleCount = 4;
                pipeline.shadowDistance = 120f;
                pipeline.shadowCascadeCount = 2;
                pipeline.mainLightShadowmapResolution = 4096;
                pipeline.supportsHDR = true;
                bool depth = pipeline.supportsCameraDepthTexture;
                bool color = pipeline.supportsCameraOpaqueTexture;
                Type type = typeof(AarisMobileRuntime).Assembly.GetType(
                    "Aaris.MapReview.AarisAdreno610RenderSettings", true);
                object saved = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { pipeline }, null);
                Require(Mathf.Approximately(pipeline.renderScale, .80f) &&
                    pipeline.msaaSampleCount == 1 && !pipeline.supportsHDR,
                    "Adreno 610 uses a single-sample SDR render target at eighty percent scale");
                Require(pipeline.shadowCascadeCount == 1 && pipeline.shadowDistance == 80f &&
                    pipeline.mainLightShadowmapResolution == 1024 && sun.shadows == LightShadows.Hard,
                    "Adreno 610 keeps nearby main-light shadows within one small atlas");
                Require(pipeline.supportsCameraDepthTexture == depth &&
                    pipeline.supportsCameraOpaqueTexture == color,
                    "camera texture requirements survive the profile");
                pipeline.renderScale = .91f;
                type.GetMethod("Restore", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(saved, null);
                Require(Mathf.Approximately(pipeline.renderScale, .91f) && pipeline.msaaSampleCount == 4 &&
                    pipeline.shadowCascadeCount == 2 && pipeline.shadowDistance == 120f &&
                    pipeline.mainLightShadowmapResolution == 4096 && pipeline.supportsHDR &&
                    sun.shadows == LightShadows.Soft, "teardown restores its own settings and keeps a later scale change");
                evidence.AppendLine("ADRENO_610_PROFILE_AND_RESTORE=PASS");
                pipeline.renderScale = 1f;
                saved = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { pipeline, true }, null);
                Require(pipeline.renderScale >= .55f && pipeline.renderScale <= .65f &&
                    pipeline.msaaSampleCount == 1 && !pipeline.supportsHDR &&
                    pipeline.supportsCameraDepthTexture == depth && pipeline.supportsCameraOpaqueTexture == color,
                    "Low load selects a bounded single-sample target");
                type.GetMethod("Restore", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(saved, null);
                Require(pipeline.renderScale == 1f && pipeline.msaaSampleCount == 4 && pipeline.supportsHDR &&
                    sun.shadows == LightShadows.Soft, "Low load settings leaked into the lobby");
                pipeline.renderScale = .5f;
                saved = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { pipeline, true }, null);
                Require(pipeline.renderScale == .5f, "Low load enlarged an existing smaller target");
                pipeline.renderScale = .72f;
                type.GetMethod("Restore", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(saved, null);
                Require(pipeline.renderScale == .72f, "Low load overwrote a newer owner");
                evidence.AppendLine("LOW_LOAD_PROFILE_AND_RESTORE=PASS");
            }
            finally
            {
                RenderSettings.sun = originalSun;
                UnityEngine.Object.DestroyImmediate(fixture);
                UnityEngine.Object.DestroyImmediate(pipeline);
            }
        }

        public static void VerifyWorldBudget()
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var source = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Require(source != null, "URP settings unavailable");
            var pipeline = UnityEngine.Object.Instantiate(source);
            var data = new TerrainData { heightmapResolution = 33 };
            var host = Terrain.CreateTerrainGameObject(data);
            float lod = QualitySettings.lodBias;
            int fade = Shader.PropertyToID("_AarisGrassInvRangeSq");
            float originalFade = Shader.GetGlobalFloat(fade);
            try
            {
                var tile = host.GetComponent<Terrain>();
                tile.treeDistance = 850f;
                tile.treeLODBiasMultiplier = 1f;
                tile.treeBillboardDistance = 175f;
                tile.detailObjectDistance = 145f;
                tile.basemapDistance = 500f;
                tile.heightmapPixelError = 3f;
                pipeline.shadowDistance = 120f;
                pipeline.renderScale = 1f;
                var type = typeof(AarisMobileRuntime).Assembly.GetType("Aaris.MapReview.AarisMobileWorldBudget", true);
                object Create(bool preview, bool adreno610 = false) => Activator.CreateInstance(type, hidden, null,
                    new object[] { pipeline, new Terrain[] { tile, null }, preview, adreno610 }, null);
                void Call(object policy, string name, params object[] args) =>
                    type.GetMethod(name, hidden).Invoke(policy, args);
                object lowTier = Create(false, adreno610: true);
                Require(tile.basemapDistance == 85f && tile.heightmapPixelError == 10f,
                    "Adreno 610 terrain profile missing");
                Call(lowTier, "SetPressureWithRecovery", true, false, true);
                Call(lowTier, "SetPressureWithRecovery", false, true, false);
                Require(tile.basemapDistance == 85f && tile.heightmapPixelError == 10f &&
                    tile.treeDistance == 850f && tile.detailObjectDistance == 145f,
                    "Adreno 610 recovery lost its terrain profile or vegetation range");
                Call(lowTier, "Restore");
                Require(tile.basemapDistance == 500f && tile.heightmapPixelError == 3f &&
                    Mathf.Approximately(tile.treeLODBiasMultiplier, 1f) &&
                    Mathf.Approximately(QualitySettings.lodBias, lod) && pipeline.shadowDistance == 120f,
                    "Adreno 610 teardown left temporary terrain or lighting settings");
                object flight = Create(true);
                Call(flight, "SetPressure", true);
                Call(flight, "SetResolutionPressure", false, true);
                Call(flight, "LimitGroundVegetation");
                Require(tile.treeDistance == 280f && tile.detailObjectDistance == 40f &&
                    Mathf.Approximately(Shader.GetGlobalFloat(fade), 1f / (40f * 40f)) &&
                    pipeline.shadowDistance == 0f && Mathf.Approximately(pipeline.renderScale, .8f),
                    "Aerial preview did not bound the terrain and shadows");
                Require(tile.basemapDistance == 72f && tile.heightmapPixelError == 12f,
                    "Overflight terrain was not simplified");
                Call(flight, "SetPressure", false);
                Require(tile.basemapDistance == 150f && tile.heightmapPixelError == 7f &&
                    Mathf.Approximately(pipeline.renderScale, .8f),
                    "Approach must restore terrain detail while keeping the flight target");
                Call(flight, "SetResolutionPressure", false, false);
                Require(Mathf.Approximately(pipeline.renderScale, 1f),
                    "After landing the preview must restore the authored resolution");
                Call(flight, "SetPressure", true);
                Call(flight, "SetResolutionPressure", false, true);
                Call(flight, "Restore");
                Require(tile.treeDistance == 850f && tile.detailObjectDistance == 145f &&
                    Shader.GetGlobalFloat(fade) == originalFade &&
                    tile.basemapDistance == 500f && tile.heightmapPixelError == 3f &&
                    pipeline.shadowDistance == 120f && Mathf.Approximately(QualitySettings.lodBias, lod) &&
                    Mathf.Approximately(pipeline.renderScale, 1f),
                    "Flight preview left stale settings");
                pipeline.renderScale = .8f;
                object ground = Create(false);
                Call(ground, "SetPressure", true);
                Call(ground, "SetResolutionPressure", true, true);
                Require(Mathf.Approximately(pipeline.renderScale, .65f), "Severe tier missing");
                Call(ground, "SetPressureWithRecovery", false, false, false);
                Call(ground, "SetResolutionPressureWithRecovery", false, false, false, .65f);
                Require(Mathf.Approximately(pipeline.renderScale, .65f) && pipeline.shadowDistance == 0f &&
                    tile.basemapDistance == 72f && tile.heightmapPixelError == 12f,
                    "Denied native-work admission expanded the world budget");
                Call(ground, "SetResolutionPressure", false, false);
                Require(Mathf.Approximately(pipeline.renderScale, .8f) && pipeline.shadowDistance == 0f,
                    "Restoring clarity must not also restore shadows");
                Call(ground, "SetResolutionPressureWithRecovery", true, false, false, .65f);
                Require(Mathf.Approximately(pipeline.renderScale, .65f),
                    "A recovery reservation delayed urgent pressure relief");
                Call(ground, "LimitGroundVegetation");
                Call(ground, "SetPressureWithRecovery", true, false, true);
                Require(tile.treeDistance == 510f && tile.treeBillboardDistance == 85f &&
                    tile.detailObjectDistance == 68f && tile.basemapDistance == 48f &&
                    tile.heightmapPixelError == 16f, "Temporary critical limits missing");
                // Match the real wide-lens calls. Reflection cannot omit
                // the optional paceGrowth argument. Growth completes after
                // a separate pass over the remaining (here null) tile.
                var rangeTier = type.GetProperty("GroundRangeTier", hidden);
                Call(ground, "SetGroundRangeTier", 2, true);
                Require(tile.treeDistance == 240f && tile.treeBillboardDistance == 40f &&
                    tile.detailObjectDistance == 40f && (int)rangeTier.GetValue(ground) == 2,
                    "Critical wide ground limits missing");
                Call(ground, "SetGroundRangeTier", 1, true);
                Require(tile.treeDistance == 360f && tile.treeBillboardDistance == 55f &&
                    tile.detailObjectDistance == 40f, "Intermediate ground range missing");
                Require((int)rangeTier.GetValue(ground) == 2, "Partially restored tiles published a larger range");
                Call(ground, "SetGroundRangeTier", 1, true);
                Require((int)rangeTier.GetValue(ground) == 1, "Empty tile blocked range recovery");
                Call(ground, "SetGroundRangeTier", 0, false);
                Require(tile.treeDistance == 510f && tile.treeBillboardDistance == 85f &&
                    tile.detailObjectDistance == 68f &&
                    Mathf.Approximately(Shader.GetGlobalFloat(fade), 1f / (64f * 64f)),
                    "Scope or grass range did not recover");
                float groundBias = Mathf.Min(lod, .68f);
                Require(Mathf.Approximately(tile.treeLODBiasMultiplier * QualitySettings.lodBias, groundBias),
                    "Critical pressure moved the SpeedTree boundaries");
                Call(ground, "SetPressureWithRecovery", true, false, false);
                Require(Mathf.Approximately(tile.treeLODBiasMultiplier * QualitySettings.lodBias, groundBias),
                    "Denied recovery shifted SpeedTree detail");
                Require(tile.basemapDistance == 48f && tile.heightmapPixelError == 16f,
                    "Critical terrain recovery bypassed admission");
                Call(ground, "SetPressureWithRecovery", true, true, false);
                Require(tile.basemapDistance == 72f && tile.heightmapPixelError == 12f,
                    "Admitted terrain did not recover");
                Require(Mathf.Approximately(tile.treeLODBiasMultiplier * QualitySettings.lodBias, groundBias),
                    "An intermediate terrain recovery shifted SpeedTree detail");
                Call(ground, "SetPressureWithRecovery", true, false, true);
                tile.treeBillboardDistance = 65f;
                pipeline.renderScale = .72f;
                tile.basemapDistance = 110f;
                tile.heightmapPixelError = 9f;
                Call(ground, "Restore");
                Require(tile.treeDistance == 850f && tile.detailObjectDistance == 145f &&
                    tile.treeBillboardDistance == 65f, "Vegetation ownership lost on teardown");
                Require(Mathf.Approximately(tile.treeLODBiasMultiplier, 1f),
                    "SpeedTree LOD lost on teardown");
                Require(tile.basemapDistance == 110f && tile.heightmapPixelError == 9f,
                    "Budget teardown overwrote external terrain changes");
                Require(Mathf.Approximately(pipeline.renderScale, .72f) && pipeline.shadowDistance == 120f,
                    "Budget teardown overwrote an external change");

                // Exercise the deferred target change against a real URP
                // asset, including the wait before a second native resize.
                pipeline.renderScale = 1f;
                pipeline.msaaSampleCount = 4;
                object staged = Create(false);
                Call(staged, "SetResolutionPressure", true, false);
                Require(Mathf.Approximately(pipeline.renderScale, .65f) && pipeline.msaaSampleCount == 1,
                    "Severe pressure left the multisampled target active");
                Call(staged, "SetResolutionPressureWithRecovery", false, false, true, .65f);
                Require(Mathf.Approximately(pipeline.renderScale, 1f) && pipeline.msaaSampleCount == 1,
                    "MSAA returned on the resolution recovery frame");
                var settling = type.GetMethod("SettlingTarget", hidden);
                for (int i = 1; i <= 8; i++)
                    Require((bool)settling.Invoke(staged, new object[] { 1f / 30f, false }) == (i < 8),
                        "Unexpected MSAA stabilization duration");
                Call(staged, "SetResolutionPressureWithRecovery", false, false, false, .65f);
                Require(pipeline.msaaSampleCount == 1, "MSAA returned without admission");
                Call(staged, "SetResolutionPressureWithRecovery", false, false, true, .65f);
                Require(pipeline.msaaSampleCount == 4, "Stabilized target lost the original MSAA setting");
                Call(staged, "Restore");
                Debug.Log("AARIS_WORLD_BUDGET_RESTORE_PASS");
            }
            finally
            {
                QualitySettings.lodBias = lod;
                Shader.SetGlobalFloat(fade, originalFade);
                UnityEngine.Object.DestroyImmediate(host);
                UnityEngine.Object.DestroyImmediate(data);
                UnityEngine.Object.DestroyImmediate(pipeline);
            }
        }

        // Batch-only, in a disposable project. Use the real authored island
        // and the production floor test, not a synthetic horizontal plane.
        public static void VerifyLandingResources()
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,
                "Use an idle batch editor");
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var scene = EditorSceneManager.OpenScene("Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity",
                OpenSceneMode.Additive);
            var host = new GameObject("Leaf pool validation");
            host.SetActive(false);
            Mesh mesh = null;
            Material material = null;
            try
            {
                Physics.SyncTransforms();
                var type = typeof(AarisArchitecturalTraversal);
                var prepare = type.GetMethod("PrepareCachedGeometry", hidden);
                var find = type.GetMethod("TryRoofLanding", hidden);
                var support = typeof(AarisOfflineTacticalHUD).GetMethod("TryRoofFloor",
                    BindingFlags.Static | BindingFlags.NonPublic);
                int count = 0;
                foreach (var root in scene.GetRootGameObjects())
                foreach (var house in root.GetComponentsInChildren<AarisArchitecturalTraversal>())
                {
                    if (!(bool)prepare.Invoke(house, new object[] { house.transform.localToWorldMatrix })) continue;
                    object[] point = { null };
                    if (!(bool)find.Invoke(house, point)) continue;
                    var check = new object[] { house, point[0], null, null };
                    Require((bool)support.Invoke(null, check), "Unsupported roof " + house.name);
                    Vector3 centre = (Vector3)check[2] + Vector3.up * .34f;
                    Require(!Physics.CheckBox(centre, new Vector3(.31f, .16f, .24f), Quaternion.identity,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore), "Blocked roof " + house.name);
                    count++;
                }
                Require(count >= 12, "Expected the twelve authored roof stairs");
                var materialAsset = Resources.Load<Material>("Foliage/falling_leaf_instanced");
                var leaves = host.AddComponent<AarisFallingLeaves>();
                typeof(AarisFallingLeaves).GetMethod("CreateLeafMesh", hidden).Invoke(leaves, new object[] { materialAsset });
                var renderers = host.GetComponentsInChildren<MeshRenderer>(true);
                Require(renderers.Length == 1, "Expected one pooled renderer");
                mesh = renderers[0].GetComponent<MeshFilter>().sharedMesh;
                material = renderers[0].sharedMaterial;
                Require(mesh.vertexCount == 128 && mesh.GetIndexCount(0) == 192 &&
                    mesh.HasVertexAttribute(VertexAttribute.TexCoord1), "Missing leaf slot geometry");
                Require(material != materialAsset && !material.enableInstancing &&
                    !ShaderUtil.ShaderHasError(material.shader), "Invalid batch material");
                Debug.Log("AARIS_LANDING_RESOURCES_PASS roofs=" + count + " leafRenderers=1 cards=32");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                if (mesh != null && !EditorUtility.IsPersistent(mesh)) UnityEngine.Object.DestroyImmediate(mesh);
                if (material != null && !EditorUtility.IsPersistent(material)) UnityEngine.Object.DestroyImmediate(material);
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void Require(bool passed, string requirement)
        {
            if (!passed) throw new InvalidOperationException(requirement);
        }
    }

    // Native pixels from the production helper, with the shipped renderer
    // masks left intact. The temporary scene only bootstraps URP and provides
    // a light for the real shared casing materials; it has no substitute mesh
    // renderer, material, blit or duplicated warmup implementation.
    [InitializeOnLoad]
    public static class AarisShaderWarmupPlayQA
    {
        private const string Key = "AarisShaderWarmupPlayQA";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly string[] Cases = { "muzzle", "brass", "shotgun" };
        private static GameObject host;
        private static Component residency;
        private static Type residencyType;
        private static Camera drawCamera, bootstrapCamera;
        private static MeshRenderer drawRenderer;
        private static RenderTexture drawTarget, bootstrapTarget;
        private static Light originalSun;
        private static UniversalRenderPipelineAsset sourcePipeline;
        private static UnityEngine.Object sourceRenderer;
        private static string pipelineJson, rendererJson, nativeError;
        private static Mesh[] meshes;
        private static Material[] materials;
        private static bool shaderSettingCaptured, originalAsyncCompilation;
        private static int lastFrame = -1, setupFrame, drawIndex, completedDraws;
        private static Report report;

        [Serializable] private sealed class DrawResult
        {
            public string name, mesh, material, shader, photo;
            public int layer, frame, nativeCameraCompletions, nonBlackPixels, warmPixels, magentaPixels;
            public bool expectedVisible, rendererDisabledAfterRequest;
            public int meshInstanceId, materialInstanceId, meshVertices, meshSubmeshes, targetSamples;
            public Color materialBaseColor, materialLegacyColor;
            public Vector3 meshBoundsCenter, meshBoundsExtents, rendererBoundsCenter, rendererBoundsExtents;
            public Vector3 cameraRelativeBoundsCenter, displayScale;
        }

        [Serializable] private sealed class Report
        {
            public string scope = "Native Editor Play Mode, actual production DrawOffscreen helper, shared combat meshes/materials and active URP renderer. Layer-30 rejection and layer-2/restored visibility are checked from fresh native pixels. This is draw-submission evidence, not handset/GLES3/Vulkan timing or proof that every driver pipeline state is warm.";
            public string warmPixelPolicy = "Red/orange, or saturated yellow with near-equal red/green above blue. The real additive HDR muzzle can saturate both red and green in its SDR target; white, blue, green and magenta do not qualify.";
            public string unity, gpu, graphicsApi, pipelineAsset, rendererAsset, result, error;
            public int opaqueMask, transparentMask;
            public bool desktopStartupStayedDisabled, productionIsolationVerified, assetsUnchanged;
            public bool originallyAllowedAsyncCompilation, synchronousShaderCompilation, asyncCompilationRestored;
            public DrawResult[] draws = new DrawResult[9];
        }

        private static string Folder => SessionState.GetString(Key + ".Folder", "/tmp/aaris-shader-warmup-play");

        static AarisShaderWarmupPlayQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling, "BATCHMODE_IDLE_EDITOR_REQUIRED");
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "NATIVE_GRAPHICS_REQUIRED_NO_NOGRAPHICS");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Require(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_REQUIRES_PRESERVATION");
            string folder = Environment.GetEnvironmentVariable("AARIS_SHADER_WARMUP_QA_OUT");
            folder = Path.GetFullPath(string.IsNullOrEmpty(folder) ? "/tmp/aaris-shader-warmup-play" : folder);
            Require(folder.StartsWith("/tmp/", StringComparison.Ordinal), "QA_OUTPUT_MUST_BE_UNDER_TMP");
            Directory.CreateDirectory(folder);
            SessionState.SetString(Key + ".Folder", folder);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(Key + ".Finish", false);
            SessionState.SetFloat(Key + ".Deadline", (float)EditorApplication.timeSinceStartup + 300f);
            SessionState.SetInt(Key + ".Exit", 1);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        private static void Tick()
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (SessionState.GetBool(Key + ".Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key, false);
                EditorApplication.Exit(SessionState.GetInt(Key + ".Exit", 1));
                return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + ".Deadline", 0f))
            { Finish(false, "NATIVE_WARMUP_TIMEOUT"); return; }
            if (!EditorApplication.isPlaying || Time.frameCount <= 0 || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            try
            {
                if (report == null) { Begin(); return; }
                Require(string.IsNullOrEmpty(nativeError), "NATIVE_RENDER_ERROR: " + nativeError);
                if (drawCamera == null)
                {
                    if (Time.frameCount < setupFrame + 2 || RenderPipelineManager.currentPipeline == null) return;
                    PrepareProductionTargets();
                    return;
                }
                DrawAndRead();
                if (++drawIndex < report.draws.Length) return;
                report.assetsUnchanged = GraphicsSettings.currentRenderPipeline == sourcePipeline &&
                    EditorJsonUtility.ToJson(sourcePipeline) == pipelineJson &&
                    EditorJsonUtility.ToJson(sourceRenderer) == rendererJson;
                Require(report.assetsUnchanged, "PRODUCTION_PIPELINE_OR_RENDERER_WAS_MUTATED");
                Finish(true, null);
            }
            catch (Exception error)
            {
                if (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
                Finish(false, error.GetType().Name + ": " + error.Message);
            }
        }

        private static void Begin()
        {
            report = new Report { unity = Application.unityVersion, gpu = SystemInfo.graphicsDeviceName,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString() };
            originalAsyncCompilation = ShaderUtil.allowAsyncCompilation;
            shaderSettingCaptured = true;
            report.originallyAllowedAsyncCompilation = originalAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            originalSun = RenderSettings.sun;
            sourcePipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Require(sourcePipeline != null, "PRODUCTION_URP_ASSET_REQUIRED");
            var pipelineData = new SerializedObject(sourcePipeline);
            SerializedProperty renderers = pipelineData.FindProperty("m_RendererDataList");
            int rendererIndex = pipelineData.FindProperty("m_DefaultRendererIndex").intValue;
            Require(renderers != null && rendererIndex >= 0 && rendererIndex < renderers.arraySize,
                "PRODUCTION_DEFAULT_RENDERER_REQUIRED");
            sourceRenderer = renderers.GetArrayElementAtIndex(rendererIndex).objectReferenceValue;
            Require(sourceRenderer != null, "PRODUCTION_RENDERER_DATA_REQUIRED");
            var rendererData = new SerializedObject(sourceRenderer);
            report.opaqueMask = rendererData.FindProperty("m_OpaqueLayerMask").intValue;
            report.transparentMask = rendererData.FindProperty("m_TransparentLayerMask").intValue;
            Require((report.opaqueMask & (1 << 2)) != 0 && (report.transparentMask & (1 << 2)) != 0 &&
                (report.opaqueMask & (1 << 30)) == 0 && (report.transparentMask & (1 << 30)) == 0,
                "SHIPPED_MASKS_MUST_INCLUDE_LAYER2_AND_EXCLUDE_OLD_LAYER30");
            report.pipelineAsset = AssetDatabase.GetAssetPath(sourcePipeline);
            report.rendererAsset = AssetDatabase.GetAssetPath(sourceRenderer);
            Require(!string.IsNullOrEmpty(report.pipelineAsset) && !string.IsNullOrEmpty(report.rendererAsset),
                "TEST_MUST_USE_PRODUCTION_ASSETS_NOT_REPLACEMENT_RENDERER");
            pipelineJson = EditorJsonUtility.ToJson(sourcePipeline);
            rendererJson = EditorJsonUtility.ToJson(sourceRenderer);
            residencyType = typeof(AarisMobileRuntime).Assembly.GetType("Aaris.MapReview.AarisMobileShaderResidency", true);
            int before = Resources.FindObjectsOfTypeAll(residencyType).Length;
            residencyType.GetMethod("StartForMatch", Hidden).Invoke(null, null);
            report.desktopStartupStayedDisabled = Resources.FindObjectsOfTypeAll(residencyType).Length == before;
            Require(report.desktopStartupStayedDisabled, "EDITOR_MUST_NOT_ENABLE_ANDROID_AUTOSTART");

            host = new GameObject("Temporary production shader warmup QA") { hideFlags = HideFlags.DontSave };
            residency = host.AddComponent(residencyType);
            ((Behaviour)residency).enabled = false;
            var bootstrap = new GameObject("Empty URP bootstrap camera", typeof(Camera));
            bootstrap.transform.SetParent(host.transform, false);
            bootstrapCamera = bootstrap.GetComponent<Camera>();
            bootstrapCamera.cullingMask = 0;
            bootstrapCamera.clearFlags = CameraClearFlags.SolidColor;
            bootstrapCamera.backgroundColor = Color.black;
            bootstrapCamera.allowHDR = false;
            bootstrapCamera.GetUniversalAdditionalCameraData().renderShadows = false;
            bootstrapTarget = new RenderTexture(16, 16, 16) { name = "QA empty pipeline bootstrap", antiAliasing = 1 };
            Require(bootstrapTarget.Create(), "NATIVE_BOOTSTRAP_TARGET_UNAVAILABLE");
            bootstrapCamera.targetTexture = bootstrapTarget;
            var lightObject = new GameObject("QA white key for real lit casings", typeof(Light));
            lightObject.transform.SetParent(host.transform, false);
            lightObject.transform.rotation = Quaternion.Euler(20f, 0f, 0f);
            Light key = lightObject.GetComponent<Light>();
            key.type = LightType.Directional; key.color = Color.white; key.intensity = 2f;
            key.shadows = LightShadows.None; key.cullingMask = (1 << 2) | (1 << 30);
            RenderSettings.sun = key;
            Application.logMessageReceived += NativeLog;
            setupFrame = Time.frameCount;
        }

        private static void PrepareProductionTargets()
        {
            Require((bool)residencyType.GetMethod("CreateDrawTargets", Hidden).Invoke(residency, null),
                "PRODUCTION_SINGLE_CAMERA_REQUEST_UNAVAILABLE");
            drawCamera = (Camera)residencyType.GetField("warmupCamera", Hidden).GetValue(residency);
            drawRenderer = (MeshRenderer)residencyType.GetField("warmupRenderer", Hidden).GetValue(residency);
            drawTarget = (RenderTexture)residencyType.GetField("warmupTarget", Hidden).GetValue(residency);
            Require(drawCamera != null && drawRenderer != null && drawTarget != null && drawTarget.IsCreated(),
                "PRODUCTION_TARGETS_REQUIRED");
            report.productionIsolationVerified = drawRenderer.gameObject.layer == 2 && drawCamera.cullingMask == (1 << 2) &&
                Mathf.Approximately(drawCamera.transform.position.y, -10000f) &&
                Mathf.Approximately(drawCamera.farClipPlane, 5f) && !drawCamera.enabled && !drawRenderer.enabled &&
                drawTarget.width == 48 && drawTarget.height == 48;
            Require(report.productionIsolationVerified, "PRODUCTION_LAYER_OR_OFFSCREEN_ISOLATION_REGRESSED");
            Type gun = typeof(AarisEquippedGun);
            Mesh muzzle = (Mesh)gun.GetMethod("SharedMuzzleFlameMesh", Hidden).Invoke(null, null);
            Mesh casing = (Mesh)gun.GetMethod("SharedCasingMesh", Hidden).Invoke(null, null);
            meshes = new[] { muzzle, casing, casing };
            materials = new[] {
                (Material)gun.GetMethod("SharedGunfireGlowMaterial", Hidden).Invoke(null, null),
                (Material)gun.GetMethod("SharedCasingWarmupMaterial", Hidden).Invoke(null, new object[] { false }),
                (Material)gun.GetMethod("SharedCasingWarmupMaterial", Hidden).Invoke(null, new object[] { true })
            };
            RenderPipelineManager.endCameraRendering += EndCamera;
        }

        private static void DrawAndRead()
        {
            int item = drawIndex / 3, phase = drawIndex % 3;
            bool visible = phase != 1;
            int layer = visible ? 2 : 30;
            // The first positive uses untouched production setup. Later phases
            // vary only this temporary camera/object layer, never URP masks.
            if (drawIndex != 0)
            { drawCamera.cullingMask = 1 << layer; drawRenderer.gameObject.layer = layer; }
            Mesh mesh = meshes[item]; Material material = materials[item];
            Require(mesh != null && material != null && material.shader != null && material.shader.isSupported,
                "REAL_SHARED_COMBAT_MESH_AND_SUPPORTED_MATERIAL_REQUIRED");
            int before = completedDraws;
            // A cold Editor cache must compile the real shader synchronously;
            // a loading placeholder must neither pass nor fail the draw test.
            // This affects this QA scope only, never Android warmup scheduling.
            ShaderUtil.allowAsyncCompilation = false;
            report.synchronousShaderCompilation = !ShaderUtil.allowAsyncCompilation;
            residencyType.GetMethod("DrawOffscreen", Hidden).Invoke(residency, new object[] { mesh, material });
            string name = Cases[item] + (phase == 0 ? "-layer2" : phase == 1 ? "-old-layer30" : "-restored-layer2");
            var row = new DrawResult { name = name, mesh = mesh.name, material = material.name, shader = material.shader.name,
                layer = layer, frame = Time.frameCount, expectedVisible = visible, nativeCameraCompletions = completedDraws - before,
                rendererDisabledAfterRequest = !drawRenderer.enabled, photo = Path.Combine(Folder, name + ".png"),
                meshInstanceId = mesh.GetInstanceID(), materialInstanceId = material.GetInstanceID(),
                meshVertices = mesh.vertexCount, meshSubmeshes = mesh.subMeshCount, targetSamples = drawTarget.antiAliasing,
                materialBaseColor = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") : Color.clear,
                materialLegacyColor = material.HasProperty("_Color") ? material.GetColor("_Color") : Color.clear,
                meshBoundsCenter = mesh.bounds.center, meshBoundsExtents = mesh.bounds.extents,
                rendererBoundsCenter = drawRenderer.bounds.center, rendererBoundsExtents = drawRenderer.bounds.extents,
                cameraRelativeBoundsCenter = drawCamera.transform.InverseTransformPoint(drawRenderer.bounds.center),
                displayScale = drawRenderer.transform.lossyScale };
            report.draws[drawIndex] = row;
            Texture2D pixels = new Texture2D(drawTarget.width, drawTarget.height, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                RenderTexture.active = drawTarget;
                pixels.ReadPixels(new Rect(0, 0, drawTarget.width, drawTarget.height), 0, 0);
                pixels.Apply(false, false);
                Color32[] colors = pixels.GetPixels32();
                for (int i = 0; i < colors.Length; i++)
                {
                    Color32 color = colors[i];
                    if (color.r > 4 || color.g > 4 || color.b > 4) row.nonBlackPixels++;
                    // Real native pixels were (255,255,43), including darker
                    // antialiased yellow edges. Requiring red > green rejects
                    // valid SDR saturation of the shared HDR additive flame.
                    bool redOrange = color.r > color.g + 5 && color.r > color.b + 10;
                    bool yellow = Math.Abs(color.r - color.g) <= 5 && color.r > color.b + 10 && color.g > color.b + 10;
                    if (redOrange || yellow) row.warmPixels++;
                    if (color.r > 180 && color.b > 180 && color.g < 80) row.magentaPixels++;
                }
                File.WriteAllBytes(row.photo, pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.Destroy(pixels);
            }
            Require(string.IsNullOrEmpty(nativeError), "NATIVE_RENDER_ERROR: " + nativeError);
            Require(row.nativeCameraCompletions > 0 && row.rendererDisabledAfterRequest &&
                drawRenderer.sharedMaterial == material && drawRenderer.GetComponent<MeshFilter>().sharedMesh == mesh,
                "PRODUCTION_DRAW_MUST_COMPLETE_WITH_THE_REAL_PAIR_AND_HIDE_ITS_RENDERER");
            Require(!drawRenderer.HasPropertyBlock() && row.meshVertices > 0 && row.meshSubmeshes > 0 &&
                Mathf.Abs(row.cameraRelativeBoundsCenter.x) < .005f && Mathf.Abs(row.cameraRelativeBoundsCenter.y) < .005f &&
                row.cameraRelativeBoundsCenter.z > drawCamera.nearClipPlane && row.cameraRelativeBoundsCenter.z < drawCamera.farClipPlane,
                "PRODUCTION_MESH_MUST_REMAIN_CENTRED_IN_THE_REAL_CAMERA_WITHOUT_MATERIAL_OVERRIDES");
            Require(row.magentaPixels == 0, "ERROR_SHADER_PIXELS_" + name);
            Require(visible ? row.nonBlackPixels >= 8 && row.warmPixels >= 3 : row.nonBlackPixels == 0,
                "NATIVE_PIXEL_EXPECTATION_FAILED_" + name + " nonblack=" + row.nonBlackPixels + " warm=" + row.warmPixels);
            Debug.Log("AARIS_SHADER_WARMUP_DRAW " + name + " native=" + row.nativeCameraCompletions +
                " nonblack=" + row.nonBlackPixels + " warm=" + row.warmPixels);
        }

        private static void EndCamera(ScriptableRenderContext context, Camera camera)
        { if (camera == drawCamera) completedDraws++; }

        private static void NativeLog(string message, string stack, LogType kind)
        {
            if (string.IsNullOrEmpty(nativeError) &&
                (kind == LogType.Error || kind == LogType.Exception || kind == LogType.Assert)) nativeError = message;
        }

        private static void Finish(bool success, string error)
        {
            if (SessionState.GetBool(Key + ".Finish", false)) return;
            RenderPipelineManager.endCameraRendering -= EndCamera;
            Application.logMessageReceived -= NativeLog;
            if (report == null) report = new Report();
            report.result = success ? "PASS" : "FAIL"; report.error = error;
            try
            {
                if (residency != null)
                    residencyType.GetMethod("ReleaseDrawTargets", Hidden).Invoke(residency, null);
            }
            catch (Exception cleanup)
            { success = false; report.result = "FAIL"; report.error += " CLEANUP: " + cleanup.Message; }
            finally
            {
                if (shaderSettingCaptured)
                {
                    ShaderUtil.allowAsyncCompilation = originalAsyncCompilation;
                    report.asyncCompilationRestored = ShaderUtil.allowAsyncCompilation == originalAsyncCompilation;
                    if (!report.asyncCompilationRestored)
                    { success = false; report.result = "FAIL"; report.error += " ASYNC_COMPILATION_RESTORE_FAILED"; }
                }
                if (bootstrapCamera != null)
                { bootstrapCamera.enabled = false; bootstrapCamera.targetTexture = null; }
                if (host != null) { RenderSettings.sun = originalSun; UnityEngine.Object.Destroy(host); }
                if (bootstrapTarget != null)
                { bootstrapTarget.Release(); UnityEngine.Object.Destroy(bootstrapTarget); }
            }
            File.WriteAllText(Path.Combine(Folder, "report.json"), JsonUtility.ToJson(report, true));
            if (success) Debug.Log("AARIS_SHADER_WARMUP_PLAY_QA_PASS actual layer2 combat pixels; excluded layer30 blank");
            else Debug.LogError("AARIS_SHADER_WARMUP_PLAY_QA_FAIL " + report.error);
            SessionState.SetInt(Key + ".Exit", success ? 0 : 1);
            SessionState.SetBool(Key + ".Finish", true);
            EditorApplication.isPlaying = false;
        }

        private static void Require(bool passed, string requirement)
        { if (!passed) throw new InvalidOperationException(requirement); }
    }
}
#endif
