#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    // A private, finite set of authoring/verification commands for the persistent native Editor.
    // No command text, arbitrary reflection target or shell program is accepted from the request.
    [InitializeOnLoad]
    public static class AarisArtUpgradeCommands
    {
        const string DirectoryPath = "/tmp/aaris-world-upgrade";
        const string RequestPath = DirectoryPath + "/authoring-request.json";
        static double nextPoll;
        static bool steepSoilBatchRunning;
        [Serializable] sealed class Request { public string operation, run; }
        [Serializable] sealed class ReviewStatus { public string status; }
        [Serializable] sealed class Result
        {
            public string operation, run, status, reason, unityVersion, completedUtc;
        }
        static AarisArtUpgradeCommands() { EditorApplication.update += Tick; }
        static void Tick()
        {
            if (steepSoilBatchRunning || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorApplication.timeSinceStartup < nextPoll) return;
            nextPoll = EditorApplication.timeSinceStartup + 1;
            if (!File.Exists(RequestPath)) return;
            // Do not mutate a capture in progress, including the between-frame delay.
            string review = DirectoryPath + "/review-status.json";
            if (File.Exists(review))
            {
                ReviewStatus current = JsonUtility.FromJson<ReviewStatus>(File.ReadAllText(review));
                if (current != null && (current.status == "capturing" || current.status == "loading")) return;
            }
            var result = new Result { status = "failed", unityVersion = Application.unityVersion };
            try
            {
                Request request = JsonUtility.FromJson<Request>(File.ReadAllText(RequestPath));
                File.Delete(RequestPath);
                if (request == null) throw new InvalidOperationException("Missing request.");
                result.operation = request.operation; result.run = request.run;
                switch (request.operation)
                {
                    case "refresh": AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport); break;
                    case "materials": AarisArchitectureMaterials.Prepare(); break;
                    case "preview": Invoke("Aaris.MapReview.Editor.AarisBattleRoyaleHouseBaker", "Preview"); break;
                    case "apply": Invoke("Aaris.MapReview.Editor.AarisBattleRoyaleHouseBaker", "Apply"); break;
                    case "cover_qa": Invoke("Aaris.MapReview.Editor.AarisArchitecturalCoverQA", "Run"); break;
                    case "traversal_qa": Invoke("Aaris.MapReview.Editor.AarisHouseTraversalQA", "Run"); break;
                    case "vault_qa": Invoke("Aaris.MapReview.Editor.AarisArchitecturalVaultQA", "Run"); break;
                    case "player_motor_qa": Invoke("Aaris.MapReview.Editor.AarisPlayerHouseMotorQA", "Begin"); break;
                    case "movement_qa": Invoke("Aaris.MapReview.Editor.AarisArchitecturalMovementQA", "Run"); break;
                    case "ambient_qa": Invoke("Aaris.MapReview.Editor.AarisArchitectureAmbientVisibilityQA", "Run"); break;
                    case "bot_qa": Invoke("Aaris.MapReview.Editor.AarisBotCombatIntegrationQA", "Run"); break;
                    case "expansion_bake": Invoke("Aaris.MapReview.Editor.AarisArchitectureExpansionBaker", "Bake"); break;
                    case "occlusion_bake": Invoke("Aaris.MapReview.Editor.AarisArchitectureOcclusionBaker", "Begin"); break;
                    case "occlusion_compare": Invoke("Aaris.MapReview.Editor.AarisArchitectureOcclusionBaker", "Compare"); break;
                    case "occlusion_review": Invoke("Aaris.MapReview.Editor.AarisArchitectureOcclusionBaker", "RecordReviewedComparison"); break;
                    case "grounding_preview": Invoke("Aaris.MapReview.Editor.AarisArchitectureGroundingBaker", "Preview"); break;
                    case "grounding_apply": Invoke("Aaris.MapReview.Editor.AarisArchitectureGroundingBaker", "Apply"); break;
                    case "ground_preview": Invoke("Aaris.MapReview.Editor.AarisGroundedSurfaceBaker", "Preview"); break;
                    case "ground_apply": Invoke("Aaris.MapReview.Editor.AarisGroundedSurfaceBaker", "Apply"); break;
                    case "ground_qa": Invoke("Aaris.MapReview.Editor.AarisGroundedSurfaceQA", "Run"); break;
                    case "ground_batcher_qa": Invoke("Aaris.MapReview.Editor.AarisGroundedSurfaceQA", "AuditBatcherEligibility"); break;
                    case "ground_bindings_audit": Invoke("Aaris.MapReview.Editor.AarisGroundedSurfaceQA", "AuditBindings"); break;
                    case "tree_ground_audit": Invoke("Aaris.MapReview.Editor.AarisTreeGroundContactAudit", "Run"); break;
                    case "tree_grounding_preview": Invoke("Aaris.MapReview.Editor.AarisTreeGroundContactBaker", "Preview"); break;
                    case "tree_grounding_apply": Invoke("Aaris.MapReview.Editor.AarisTreeGroundContactBaker", "Apply"); break;
                    case "tree_ground_before": Invoke("Aaris.MapReview.Editor.AarisTreeGroundContactVisualQA", "CaptureBefore"); break;
                    case "tree_ground_after": Invoke("Aaris.MapReview.Editor.AarisTreeGroundContactVisualQA", "CaptureAfter"); break;
                    case "environment_inventory": Invoke("Aaris.MapReview.Editor.AarisEnvironmentVisualQA", "InventorySavedWorld"); break;
                    case "terrain_inspect": Invoke("Aaris.MapReview.Editor.AarisTerrainCohesionBaker", "Inspect"); break;
                    case "terrain_preview": Invoke("Aaris.MapReview.Editor.AarisTerrainCohesionBaker", "Preview"); break;
                    case "terrain_apply": Invoke("Aaris.MapReview.Editor.AarisTerrainCohesionBaker", "Apply"); break;
                    case "road_regeneration_qa": Invoke("Aaris.MapReview.Editor.AarisNativeRoadStabilizer", "PreviewRegeneration"); break;
                    case "hlod_preview": Invoke("Aaris.MapReview.Editor.AarisArchitectureHlodRefresh", "Preview"); break;
                    case "hlod_apply": Invoke("Aaris.MapReview.Editor.AarisArchitectureHlodRefresh", "Apply"); break;
                    case "hlod_audit": Invoke("Aaris.MapReview.Editor.AarisArchitectureHlodAudit", "Run"); break;
                    case "native_audit": Invoke("Aaris.MapReview.Editor.AarisArchitectureNativeAudit", "Run"); break;
                    case "terrain_backdrop_audit": Invoke("Aaris.MapReview.Editor.AarisTerrainBackdropDiagnostic", "Run"); break;
                    case "shadow_band_audit": Invoke("Aaris.MapReview.Editor.AarisTerrainBackdropDiagnostic", "RunShadowBand"); break;
                    case "partition_verify": Invoke("Aaris.MapReview.Editor.AarisDistrictWorldPartitionBatch", "Verify"); break;
                    default: throw new InvalidOperationException("Unknown authoring operation.");
                }
                // Begin is asynchronous. Its run-bound report alone can establish
                // the actual motor outcome after Play Mode and restoration.
                result.status = request.operation == "player_motor_qa" ? "started" : "completed";
            }
            catch (Exception error)
            {
                Exception cause = error is TargetInvocationException && error.InnerException != null ? error.InnerException : error;
                result.reason = cause.GetType().Name + ": " + cause.Message;
                Debug.LogError("AARIS_ART_COMMAND_FAILED: " + result.reason);
            }
            result.completedUtc = DateTime.UtcNow.ToString("o");
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(DirectoryPath + "/authoring-result.json", JsonUtility.ToJson(result, true));
        }

        const string SteepSoilWork = "/tmp/aaris-environment-visual/terrain-cohesion/steep-soil-v1";
        const string RootVisualWork = DirectoryPath + "/tree-ground-contact/visual";
        const string EnvironmentWork = "/tmp/aaris-environment-visual";
        const string NativeMain = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string NativeCaptureProfile = "software-reference-v1";
        [Serializable] sealed class BatchEvidence { public string path, sha256, status, run; }
        [Serializable] sealed class SteepSoilBatchReceipt
        {
            public string run, phase, status = "running", reason, startedUtc, finishedUtc, unityVersion;
            public bool captureRequested, terrainOperationStarted, terrainOperationCompleted, capturesCompleted;
            public BatchEvidence terrain, audit, roots, world;
        }

        // Finite -executeMethod entrypoint. All work is synchronous; the required -quit
        // lets Unity exit normally after this method returns. No watcher request is created.
        public static void RunSteepSoilBatch()
        {
            DateTime started = DateTime.UtcNow;
            var receipt = new SteepSoilBatchReceipt { run = started.ToString("yyyyMMddTHHmmssfffffffZ") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                startedUtc = started.ToString("O"), unityVersion = Application.unityVersion };
            string receiptPath = DirectoryPath + "/steep-soil-batch/" + receipt.run + ".json";
            bool ownsBatch = false;
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                BatchNeed(Application.isBatchMode && !steepSoilBatchRunning && !EditorApplication.isPlayingOrWillChangePlaymode &&
                    !EditorApplication.isCompiling && !EditorApplication.isUpdating, "IDLE_BATCH_EDITOR_REQUIRED");
                BatchNeed(args.Count(a => a == "-quit") == 1, "EXPLICIT_QUIT_REQUIRED");
                receipt.phase = BatchArgument(args, "-aarisSteepSoilPhase", true);
                BatchNeed(receipt.phase == "inspect" || receipt.phase == "preview" || receipt.phase == "apply", "INVALID_STEEP_SOIL_PHASE");
                BatchNeed(args.Count(a => a == "-aarisSteepSoilCapture") <= 1 &&
                    args.Where(a => a.StartsWith("-aarisSteepSoil", StringComparison.Ordinal)).All(a =>
                        a == "-aarisSteepSoilPhase" || a == "-aarisSteepSoilCapture"), "INVALID_OR_DUPLICATE_STEEP_SOIL_FLAG");
                int captureIndex = Array.IndexOf(args, "-aarisSteepSoilCapture");
                receipt.captureRequested = captureIndex >= 0;
                BatchNeed(captureIndex < 0 || captureIndex == args.Length - 1 || args[captureIndex + 1].StartsWith("-", StringComparison.Ordinal), "CAPTURE_FLAG_TAKES_NO_VALUE");
                string environmentPhase = BatchArgument(args, "-aarisEnvironmentPhase", receipt.captureRequested);
                string environmentProfile = BatchArgument(args, "-aarisEnvironmentProfile", receipt.captureRequested);
                BatchNeed(receipt.captureRequested ? receipt.phase != "preview" && environmentPhase == "after" && environmentProfile == NativeCaptureProfile :
                    environmentPhase == null && environmentProfile == null, "INVALID_CAPTURE_PHASE_OR_PROFILE");
                foreach (string path in new[] { RequestPath, DirectoryPath + "/review-request.json", EnvironmentWork + "/request.json" })
                    BatchNeed(!File.Exists(path), "PENDING_EDITOR_REQUEST:" + path);
                if (receipt.captureRequested)
                {
                    BatchNeed(!args.Contains("-nographics") && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null, "NATIVE_GRAPHICS_REQUIRED");
                    ValidateBatchCameraPlans();
                }
                steepSoilBatchRunning = true; ownsBatch = true;
                WriteBatchReceipt(receiptPath, receipt);
                AarisWorldArtReview.PrepareSavedMainForReview();
                receipt.terrainOperationStarted = true;
                WriteBatchReceipt(receiptPath, receipt);
                switch (receipt.phase)
                {
                    case "inspect": AarisTerrainCohesionBaker.InspectSteepSoil(); break;
                    case "preview": AarisTerrainCohesionBaker.PreviewSteepSoil(); break;
                    case "apply": AarisTerrainCohesionBaker.ApplySteepSoil(); break;
                }
                receipt.terrainOperationCompleted = true;
                receipt.terrain = ValidateBatchTerrain(receipt.phase, started);
                receipt.status = receipt.captureRequested ? "terrain_completed_capture_pending" : "completed";
                WriteBatchReceipt(receiptPath, receipt);
                if (receipt.captureRequested)
                {
                    AarisTreeGroundContactAudit.Run();
                    string auditPath = DirectoryPath + "/tree-ground-contact/result.json";
                    var audit = ReadBatchReport<AarisTreeGroundContactAudit.Report>(auditPath);
                    BatchNeed(FreshBatchReport(audit.utc, started) && audit.status == "audited_no_sampled_root_airgaps" &&
                        audit.sourceFilesUnchanged && audit.savedScenesRemainClean && audit.treeInstances > 0 && audit.measuredTrees == audit.treeInstances &&
                        audit.unmeasuredTrees == 0 && audit.potentialAirGaps == 0 && audit.exposedRims == 0 && audit.holePivots == 0 &&
                        audit.tiles != null && audit.tiles.Length == 4 && audit.tiles.All(t => t.beforeHash == t.afterHash && BatchHash(t.data) == t.afterHash), "NATIVE_TREE_AUDIT_FAILED");
                    receipt.audit = BatchRecord(auditPath, audit.status, "");
                    AarisTreeGroundContactVisualQA.CaptureAfter();
                    var roots = ReadBatchReport<AarisTreeGroundContactVisualQA.Report>(RootVisualWork + "/status.json");
                    BatchNeed(FreshBatchReport(roots.startedUtc, started) && FreshBatchReport(roots.finishedUtc, started) && roots.phase == "after" &&
                        roots.status == "captured_pending_visual_review" && roots.captureProfile == NativeCaptureProfile &&
                        roots.sourceBytesUnchanged && roots.settingsUnchanged && roots.temporaryStateRestored && roots.sceneStateCaptured &&
                        roots.scenesUnchanged && roots.activeSceneUnchanged && roots.sceneDirtyFlagsUnchanged && roots.errors != null && roots.errors.Length == 0 &&
                        roots.auditHash == receipt.audit.sha256 && roots.planHash == BatchHash(RootVisualWork + "/camera-plan.json") &&
                        roots.directory == RootVisualWork + "/after/" + roots.run && roots.frames != null && roots.frames.Length == 2 &&
                        roots.frames.All(f => f.validation == "valid" && f.settingsUnchanged && f.renderCount == 1 && f.targetSamples == 1), "NATIVE_ROOT_CAPTURE_FAILED");
                    foreach (var frame in roots.frames) VerifyBatchFrame(roots.directory, frame.file, frame.sha256);
                    receipt.roots = BatchRecord(roots.directory + "/report.json", roots.status, roots.run);
                    AarisEnvironmentVisualQA.Run();
                    var world = ReadBatchReport<AarisEnvironmentVisualQA.Report>(EnvironmentWork + "/status.json");
                    BatchNeed(FreshBatchReport(world.startedUtc, started) && FreshBatchReport(world.finishedUtc, started) && world.phase == "after" &&
                        world.status == "passed" && world.captureProfile == NativeCaptureProfile && world.targetSamples == 1 && world.terrainTiles == 4 &&
                        world.completedFrames == 5 && world.sourceSceneBytesUnchanged && world.temporaryStateRestored &&
                        world.observedErrors != null && world.observedErrors.Length == 0 && world.outputDirectory == EnvironmentWork + "/after/" + world.run &&
                        world.frames != null && world.frames.Length == 5 && world.frames.All(f => f.validation == "valid" && f.settingsUnchanged &&
                            f.renderCount == 1 && f.warmupRenders == 0 && f.targetMSAA == 1 && f.cameraHDR && f.cameraMSAA && !f.postProcessing && f.postAntialiasing == "None"), "NATIVE_WORLD_CAPTURE_FAILED");
                    foreach (var frame in world.frames) VerifyBatchFrame(world.outputDirectory, frame.file, frame.sha256);
                    receipt.world = BatchRecord(world.outputDirectory + "/report.json", world.status, world.run);
                    receipt.capturesCompleted = true;
                    receipt.status = "completed_pending_visual_review";
                }
            }
            catch (Exception error) { receipt.status = "failed"; receipt.reason = error.GetType().Name + ": " + error.Message; throw; }
            finally
            {
                receipt.finishedUtc = DateTime.UtcNow.ToString("O");
                WriteBatchReceipt(receiptPath, receipt);
                if (ownsBatch) steepSoilBatchRunning = false;
                Debug.Log("AARIS_STEEP_SOIL_BATCH_RECEIPT " + receiptPath + " status=" + receipt.status);
            }
        }

        static void ValidateBatchCameraPlans()
        {
            var root = ReadBatchReport<AarisTreeGroundContactVisualQA.Plan>(RootVisualWork + "/camera-plan.json");
            var world = ReadBatchReport<AarisEnvironmentVisualQA.Plan>(EnvironmentWork + "/before/camera-plan.json");
            BatchNeed(root.schema == 1 && root.width == 960 && root.height == 540 && root.targetSamples == 1 && root.captureProfile == NativeCaptureProfile &&
                root.cameraHDR && root.cameraMSAA && !root.postProcessing && root.sceneHash == BatchHash(NativeMain) && !string.IsNullOrEmpty(root.settings) &&
                root.shots != null && root.shots.Select(s => s.id).SequenceEqual(new[] { "root-downhill", "root-side" }), "INVALID_RESTORED_ROOT_PLAN");
            BatchNeed(world.schema == 2 && world.width == 960 && world.height == 540 && world.targetSamples == 1 && world.captureProfile == NativeCaptureProfile &&
                world.cameraHDR && world.cameraMSAA && !world.postProcessing && world.postAntialiasing == "None" && world.authoredSettings != null &&
                world.authoredSettings.gpu == SystemInfo.graphicsDeviceName && world.authoredSettings.graphicsApi == SystemInfo.graphicsDeviceType.ToString() &&
                world.shots != null && world.shots.Select(s => s.id).SequenceEqual(new[] { "town-main-fallback", "native-tree-leaf", "native-tree-root", "forest-field-wide", "town-native-detail" }), "INVALID_RESTORED_WORLD_PLAN");
        }
        static BatchEvidence ValidateBatchTerrain(string phase, DateTime started)
        {
            string path = SteepSoilWork + (phase == "inspect" ? "/inventory.json" : phase == "preview" ? "/preview.json" : "/receipt.json");
            var report = ReadBatchReport<AarisTerrainCohesionBaker.Report>(path);
            string expected = phase == "inspect" ? "inventory_only" : phase == "preview" ? "preview_only_no_native_assets_changed" : "painted_pending_native_visual_review";
            BatchNeed(FreshBatchReport(report.observedUtc, started) && report.status == expected && report.recipe == "steep-soil-v1" &&
                !string.IsNullOrEmpty(report.sourceFingerprint) && report.sceneHash == BatchHash(NativeMain) && report.tiles != null && report.tiles.Length == 4 &&
                report.tiles.All(t => BatchHash(t.path) == (phase == "apply" ? t.savedHash : t.fileHash) && BatchHash(t.path + ".meta") == t.metaHash), "INVALID_NATIVE_STEEP_SOIL_REPORT");
            if (phase != "inspect") BatchNeed(report.changedPixels > 0 && report.packedGroupByteSumsUnchanged && !string.IsNullOrEmpty(report.previewFingerprint) &&
                report.tiles.All(t => t.cloneRoundTripPassed && t.steepSoilScopePassed && t.secondaryGrassPixels == 0 && t.rockPixels == 0 && t.changedPixels == t.soilPixels), "STEEP_SOIL_PREVIEW_SCOPE_FAILED");
            if (phase == "apply") BatchNeed(report.scenesUnchanged && report.heightsTreesDetailsLayersUnchanged && report.tiles.All(t => t.nativeReadbackPassed), "STEEP_SOIL_APPLY_READBACK_FAILED");
            return BatchRecord(path, report.status, "");
        }
        static string BatchArgument(string[] args, string flag, bool required)
        {
            int count = args.Count(a => a == flag), index = Array.IndexOf(args, flag);
            BatchNeed(count <= 1 && (!required || count == 1), "MISSING_OR_DUPLICATE_ARGUMENT:" + flag);
            if (count == 0) return null;
            BatchNeed(index + 1 < args.Length && !args[index + 1].StartsWith("-", StringComparison.Ordinal), "ARGUMENT_VALUE_REQUIRED:" + flag);
            return args[index + 1];
        }
        static bool FreshBatchReport(string utc, DateTime started) => DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime value) &&
            value.ToUniversalTime() >= started && value.ToUniversalTime() <= DateTime.UtcNow;
        static T ReadBatchReport<T>(string path) where T : class
        { BatchNeed(File.Exists(path), "NATIVE_EVIDENCE_MISSING:" + path); T result = JsonUtility.FromJson<T>(File.ReadAllText(path)); BatchNeed(result != null, "INVALID_NATIVE_EVIDENCE:" + path); return result; }
        static BatchEvidence BatchRecord(string path, string status, string run) => new BatchEvidence { path = path, sha256 = BatchHash(path), status = status, run = run };
        static void VerifyBatchFrame(string folder, string file, string hash)
        { BatchNeed(!string.IsNullOrEmpty(file) && Path.GetFileName(file) == file && file.EndsWith(".png", StringComparison.Ordinal) && BatchHash(Path.Combine(folder, file)) == hash, "NATIVE_FRAME_HASH_MISMATCH"); }
        static string BatchHash(string path)
        { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static void WriteBatchReceipt(string path, SteepSoilBatchReceipt receipt)
        { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, JsonUtility.ToJson(receipt, true)); }
        static void BatchNeed(bool ok, string reason) { if (!ok) throw new InvalidOperationException("AARIS_STEEP_SOIL_BATCH_" + reason); }
        static void Invoke(string typeName, string methodName)
        {
            Type type = typeof(AarisArtUpgradeCommands).Assembly.GetType(typeName);
            MethodInfo method = type == null ? null : type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
            if (method == null) throw new InvalidOperationException("Required reviewed Editor entry point is not imported: " + typeName + "." + methodName);
            method.Invoke(null, null);
        }
    }
}
#endif
