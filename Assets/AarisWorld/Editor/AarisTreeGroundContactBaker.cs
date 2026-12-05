#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Finite, preview-gated Y-only seating of the native trees whose cut bottom rims are exposed.</summary>
    public static class AarisTreeGroundContactBaker
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Work = "/tmp/aaris-world-upgrade/tree-grounding";
        const string AuditFolder = "/tmp/aaris-world-upgrade/tree-ground-contact";
        const string AuditSource = "Assets/AarisWorld/Editor/AarisTreeGroundContactAudit.cs";
        const string BakerSource = "Assets/AarisWorld/Editor/AarisTreeGroundContactBaker.cs";
        const string WindProofSource = "Assets/AarisWorld/Editor/AarisTreeGroundWindIndexProof.cs";
        const string Passes = "Assets/TerrainDemoScene_URP/ShaderGraphs/CustomFunctions/AarisSpeedTree8MobilePasses.hlsl";
        const string TreeShader = "Aaris/Nature/SpeedTree8Mobile";
        const string LeafPitchFunctionHash = "ab8c7400b54ec1e577cfb8dfab1e97de85395fefb3d37ad3f6f3105571f58155";
        const string RootShapeFunctionHash = "014ee588bf42a034a39b99c12810015ed291d68e6c19b0fa1b1a0006e2fb2129";
        const int ExpectedTrees = 1939, ExpectedInstances = 7508, MaximumChanges = 256, MaximumCanopyQueries = 2000000;
        const float MaximumDropMetres = 4f, MaximumDropHeightFraction = .18f, MaximumBuriedBaseHeightFraction = .30f;
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        static bool busy;

        [Serializable] public sealed class Request { public string previewFingerprint; }
        [Serializable] public sealed class Source { public string path, sha256; }
        [Serializable] public sealed class CompiledShaderState
        {
            public string path, name;
            public bool dirty;
            public int maximumLOD;
        }
        [Serializable] public sealed class Invariant
        {
            public string heights, holes, controls, details, prototypes, terrainLayers, configuration;
        }
        [Serializable] public sealed class Tile
        {
            public string terrain, path, guid, sourceHash, metaHash, treeHash, nonYHash, proposedTreeHash;
            public long localFileId;
            public Vector3 origin, size;
            public int count, changed;
            public Invariant invariant;
        }
        [Serializable] public sealed class Change
        {
            public string terrain, path, prefab, identityHash, proposedIdentityHash, reason;
            public int index, prototypeIndex, barkSamples, rimSamples, canopyVertices, upperCanopyVertices, newlyBuriedLowerCanopyVertices;
            public int indexedCanopyVertices, canopyRestVariants, fixedCardVertices, facingVertices, legacyNewlyBuriedLowerCanopyVertices, initialExactLowerCanopyBurials;
            public int[] canopyIndexedGeometryCounts = new int[4];
            public float oldY, newY, dropMetres, maximumDrop, scaledHeight, buriedBaseDepth, tolerance;
            public float maximumRimGapBefore, predictedMaximumRimGapAfter, minimumCanopyGapBefore, minimumCanopyGapAfter, minimumUpperCanopyGapAfter, fixedLeafPitchAllowance;
            public float minimumExactUpperCanopyGapAfter, standardDropMetres, seatingMarginFraction;
            public string canopyPoseScope;
            public Vector3 beforePosition, afterPosition;
            public bool safe, usedReducedSeatingMargin;
        }
        [Serializable] public sealed class Plan
        {
            public int schema = 1, treeInstances, nativeInstances, exposedRims, safeChanges, unsafeChanges, canopyQueries, windChangedYRecords, nativeCloneRoundTrips;
            public bool nativeCloneRoundTripsPassed;
            public string fingerprint, csvHash, windPath, windBeforeHash, windAfterHash, windMetaHash;
            public string scope = "Only measured exposed LOD0 cut rims; downward TreeInstance.position.y changes and matching wind-index pivot-Y bytes. No XZ, scale, rotation, prototype, color, order, count, mesh, material, heightmap, control, detail or collider-configuration edits. Geometry checks describe the current rest pose.";
            public string safety = "Unchanged caps: drop<=min(4m,18% height), buried bark<=30% height, upper clearance>=max(0.5m,2% height) retaining the previous conservative curl envelope, at most1% newly buried lower raw-unique groups, rim<=-0.5*tolerance. Lower geometry0/2 uses pinned exact rest deformation; any buried variant counts its raw group. Facing geometry retains the previous conservative handling. Standard seating margin1*tolerance; only an exact lower1% rejection with no facing vertices can retry0.75*tolerance. Every unsafe row blocks Apply. Matched native photos remain required; rest-pose checks do not certify wind, camera-facing animation or runtime LOD transitions.";
            public Source[] sources = Array.Empty<Source>();
            public CompiledShaderState[] compiledShaders = Array.Empty<CompiledShaderState>();
            public Tile[] tiles = Array.Empty<Tile>();
            public Change[] changes = Array.Empty<Change>();
        }
        [Serializable] sealed class IntermediatePlanning
        {
            public string status = "INCOMPLETE_NON_AUTHORIZING_NOT_A_PREVIEW", createdUtc;
            public string remaining = "Dependency preservation, canonical wind proof and unsaved native clone round-trips have not all passed. No apply fingerprint is issued.";
            public Plan partialPlan;
        }
        [Serializable] public sealed class SavedAsset { public string path, sha256, metaHash; }
        [Serializable] public sealed class Receipt
        {
            public string status = "failed", reason = "INCOMPLETE", startedUtc, finishedUtc, previewFingerprint, backupFolder;
            public bool scenesUnchanged, protectedSourcesUnchanged, terrainInvariantsUnchanged, exactTreeReadback, windReadback, postAuditComplete;
            public int changedTrees, postMeasuredTrees, postExposedRims, postAirGaps;
            public SavedAsset[] saved = Array.Empty<SavedAsset>();
            public string physicsScope = "Preserved enabled native TerrainCollider, enableTreeColliders and shared TerrainData/prototype inputs. No custom collider/index replacement; this receipt does not claim measured runtime physics or target-phone performance.";
        }
        sealed class Measurement
        {
            internal string terrain, prefab, classification, reason;
            internal int index, prototype, samples, rims, exposed;
            internal Vector3 position;
            internal float minGap, rimGap, tolerance;
            internal bool hole;
        }
        sealed class CanopyPoint { internal Vector3 raw, rest; internal int type; }
        sealed class CanopyGroup { internal Vector3 raw; internal CanopyPoint[] variants; }
        sealed class Canopy
        {
            internal CanopyGroup[] groups; internal float middleY, pitchAllowance;
            internal int indexedVertices, restVariants; internal int[] geometryCounts = new int[4];
        }
        sealed class Prepared
        {
            internal Plan plan;
            internal Dictionary<TerrainData, TreeInstance[]> proposed;
            internal AarisTreeGroundWindIndexProof.Result wind;
        }
        sealed class Context
        {
            internal Scene[] scenes; internal Scene active; internal bool[] dirty;
            internal Terrain[] terrains; internal string terrainState;
            internal Context()
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_MUST_BE_IDLE");
                scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray(); active = SceneManager.GetActiveScene(); dirty = scenes.Select(s => s.isDirty).ToArray();
                Need(scenes.All(s => s.IsValid() && s.isLoaded && !s.isDirty && !string.IsNullOrEmpty(s.path)), "CLEAN_SAVED_SCENES_REQUIRED");
                Scene main = SceneManager.GetSceneByPath(Main); Need(main.IsValid() && main.isLoaded && main.Equals(active), "SAVED_MAIN_MUST_ALREADY_BE_ACTIVE");
                terrains = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Terrain>(true)).OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
                Need(terrains.Length == 4 && terrains.All(t => t.terrainData != null) && terrains.Select(t => t.terrainData).Distinct().Count() == 4, "FOUR_DISTINCT_NATIVE_TERRAINS_REQUIRED");
                foreach (Terrain terrain in terrains) ValidateTerrain(terrain);
                terrainState = TerrainState(terrains);
            }
            internal void Validate()
            {
                Scene[] current = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                Need(scenes.SequenceEqual(current) && active.Equals(SceneManager.GetActiveScene()) && dirty.SequenceEqual(current.Select(s => s.isDirty)), "SCENE_IDENTITY_OR_DIRTY_FLAGS_CHANGED");
                Need(TerrainState(terrains) == terrainState, "TERRAIN_OR_NATIVE_COLLIDER_CONFIGURATION_CHANGED");
            }
        }

        [MenuItem("Aaris/World Art/Preview measured tree root seating")]
        public static void Preview() => Run(false);
        [MenuItem("Aaris/World Art/Apply reviewed tree root seating")]
        public static void Apply() => Run(true);

        static void Run(bool apply)
        {
            Need(!busy, "TREE_GROUNDING_ALREADY_RUNNING"); Directory.CreateDirectory(Work); busy = true;
            var receipt = new Receipt { startedUtc = DateTime.UtcNow.ToString("O") }; Context context = null; Prepared prepared = null;
            string receiptPath = Work + (apply ? "/receipt.json" : "/preview-status.json");
            try
            {
                context = new Context();
                Request request = null; Plan reviewed = null;
                if (apply)
                {
                    Need(File.Exists(Work + "/apply-request.json") && File.Exists(Work + "/preview.json"), "REVIEWED_PREVIEW_AND_EXACT_FINGERPRINT_REQUIRED");
                    request = JsonUtility.FromJson<Request>(File.ReadAllText(Work + "/apply-request.json"));
                    reviewed = JsonUtility.FromJson<Plan>(File.ReadAllText(Work + "/preview.json"));
                    Need(request != null && reviewed != null && !string.IsNullOrEmpty(request.previewFingerprint) && request.previewFingerprint == reviewed.fingerprint && Fingerprint(reviewed) == reviewed.fingerprint, "PREVIEW_FINGERPRINT_INVALID");
                }
                prepared = Prepare(context); Plan plan = prepared.plan; receipt.previewFingerprint = plan.fingerprint;
                Write(Work + "/candidate-" + plan.fingerprint + ".json", plan);
                if (!apply)
                {
                    Write(Work + "/preview.json", plan);
                    VerifyProtected(plan); VerifySourceTiles(context, plan); context.Validate();
                    receipt.status = plan.unsafeChanges == 0 ? "preview_ready_no_assets_changed" : "preview_blocked_unsafe_instances_no_assets_changed";
                    receipt.reason = plan.unsafeChanges == 0 ? "REVIEW_EXACT_PREVIEW_FINGERPRINT_BEFORE_APPLY" : "EVERY_UNSAFE_ROW_MUST_BE_RESOLVED_BEFORE_APPLY";
                    receipt.protectedSourcesUnchanged = true; receipt.terrainInvariantsUnchanged = true; receipt.exactTreeReadback = true; receipt.windReadback = true;
                }
                else
                {
                Need(plan.fingerprint == request.previewFingerprint && plan.fingerprint == reviewed.fingerprint, "LIVE_PREVIEW_CHANGED_REVIEW_AGAIN");
                Need(plan.unsafeChanges == 0 && plan.safeChanges == plan.exposedRims && plan.safeChanges > 0, "UNSAFE_OR_EMPTY_GROUNDING_PLAN");
                Need(plan.safeChanges <= MaximumChanges, "TREE_CHANGE_BOUND_EXCEEDED");
                VerifyProtected(plan); VerifySourceTiles(context, plan); context.Validate();
                string run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ"); receipt.backupFolder = Work + "/apply-" + run + "/backup";
                var backupPaths = plan.tiles.Where(t => t.changed > 0).Select(t => t.path).ToList();
                if (plan.windBeforeHash != plan.windAfterHash) backupPaths.Add(plan.windPath);
                foreach (string path in backupPaths) { Backup(path, receipt.backupFolder); Backup(path + ".meta", receipt.backupFolder); }
                Write(receipt.backupFolder + "/reviewed-plan.json", plan);
                receipt.status = "backed_up_pending_native_writes"; receipt.reason = "ALL_TARGET_BACKUPS_VERIFIED"; Write(receiptPath, receipt);
                // All validation and every backup precede the first write. These separate asset saves are not an atomic transaction.
                VerifyProtected(plan); VerifySourceTiles(context, plan); context.Validate();
                var saved = new List<SavedAsset>();
                foreach (Tile tile in plan.tiles.Where(t => t.changed > 0))
                {
                    Terrain terrain = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == tile.path); TerrainData data = terrain.terrainData;
                    Need(prepared.proposed.TryGetValue(data, out TreeInstance[] proposed), "PREPARED_TERRAIN_IDENTITY_CHANGED");
                    data.SetTreeInstances(proposed, false); // Explicitly retain reviewed normalized Y; never snap back to heightmap.
                    Need(TreeHash(data.treeInstances, false) == tile.proposedTreeHash && TreeHash(data.treeInstances, true) == tile.nonYHash, "NATIVE_TREE_ARRAY_WRITE_DIFFERED");
                    Need(SameInvariant(tile.invariant, Snapshot(data)), "SET_TREE_INSTANCES_CHANGED_OTHER_TERRAIN_DATA");
                    EditorUtility.SetDirty(data); AssetDatabase.SaveAssetIfDirty(data);
                    string savedHash = HashFile(tile.path);
                    AssetDatabase.ImportAsset(tile.path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    TerrainData reloaded = AssetDatabase.LoadAssetAtPath<TerrainData>(tile.path);
                    Need(reloaded != null && terrain.terrainData == reloaded && terrain.GetComponent<TerrainCollider>().terrainData == reloaded && !Dirty(reloaded), "SAVED_TERRAIN_READBACK_OR_BINDING_FAILED");
                    VerifyTileIdentity(reloaded, tile);
                    Need(HashFile(tile.path) == savedHash && HashFile(tile.path + ".meta") == tile.metaHash && TreeHash(reloaded.treeInstances, false) == tile.proposedTreeHash && TreeHash(reloaded.treeInstances, true) == tile.nonYHash && SameInvariant(tile.invariant, Snapshot(reloaded)), "SAVED_TERRAIN_EXACT_READBACK_FAILED");
                    terrain.Flush();
                    saved.Add(new SavedAsset { path = tile.path, sha256 = savedHash, metaHash = tile.metaHash }); receipt.saved = saved.ToArray();
                    receipt.status = "partial_native_assets_saved_pending_full_verification"; Write(receiptPath, receipt);
                }
                if (plan.windBeforeHash != plan.windAfterHash)
                {
                    Need(HashFile(plan.windPath) == plan.windBeforeHash && HashFile(plan.windPath + ".meta") == plan.windMetaHash, "WIND_SOURCE_CHANGED_BEFORE_SAVE");
                    File.WriteAllBytes(Absolute(plan.windPath), prepared.wind.afterBytes);
                    AssetDatabase.ImportAsset(plan.windPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    TextAsset wind = AssetDatabase.LoadAssetAtPath<TextAsset>(plan.windPath);
                    Need(wind != null && Hash(wind.bytes) == plan.windAfterHash && HashFile(plan.windPath) == plan.windAfterHash && HashFile(plan.windPath + ".meta") == plan.windMetaHash && AarisWindTreeIndex.Read(wind) != null, "WIND_SAVED_READBACK_FAILED");
                    saved.Add(new SavedAsset { path = plan.windPath, sha256 = plan.windAfterHash, metaHash = plan.windMetaHash }); receipt.saved = saved.ToArray(); Write(receiptPath, receipt);
                }
                foreach (Tile tile in plan.tiles)
                {
                    Terrain terrain = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == tile.path); TerrainData data = terrain.terrainData; ValidateTerrain(terrain); VerifyTileIdentity(data, tile);
                    Need(TreeHash(data.treeInstances, false) == tile.proposedTreeHash && TreeHash(data.treeInstances, true) == tile.nonYHash && SameInvariant(tile.invariant, Snapshot(data)), "FINAL_TERRAIN_INVARIANT_OR_TREE_READBACK_FAILED");
                    if (tile.changed == 0) Need(HashFile(tile.path) == tile.sourceHash, "UNTOUCHED_TERRAIN_ASSET_CHANGED");
                    Need(HashFile(tile.path + ".meta") == tile.metaHash, "TERRAIN_META_CHANGED");
                }
                VerifyProtected(plan); context.Validate(); receipt.protectedSourcesUnchanged = true; receipt.terrainInvariantsUnchanged = true; receipt.exactTreeReadback = true;
                Need(HashFile(plan.windPath) == plan.windAfterHash && HashFile(plan.windPath + ".meta") == plan.windMetaHash, "FINAL_WIND_READBACK_FAILED"); receipt.windReadback = true;
                AarisTreeGroundContactAudit.Run(); var audit = ReadCompleteAudit();
                receipt.postMeasuredTrees = audit.measuredTrees; receipt.postExposedRims = audit.exposedRims; receipt.postAirGaps = audit.potentialAirGaps;
                Need(audit.exposedRims == 0 && audit.potentialAirGaps == 0 && audit.holePivots == 0 && audit.measuredTrees == ExpectedTrees, "POST_AUDIT_HAS_REMAINING_CONTACT_FINDINGS");
                receipt.postAuditComplete = true; receipt.changedTrees = plan.safeChanges;
                receipt.status = "saved_y_only_grounding_pending_matched_native_photos"; receipt.reason = "ALL1939_REAUDITED_NO_SAMPLED_EXPOSED_RIMS_OR_AIRGAPS";
                VerifyProtected(plan); context.Validate();
                }
            }
            catch (Exception error)
            {
                receipt.status = string.IsNullOrEmpty(receipt.backupFolder) ? "failed_before_asset_writes" : "failed_after_backup_inspect_saved_assets_and_private_backups";
                receipt.reason = error.GetType().Name + ":" + error.Message; throw;
            }
            finally
            {
                try { if (context != null) { context.Validate(); receipt.scenesUnchanged = true; } }
                catch (Exception error) { receipt.status = "failed_scene_or_collider_state_check"; receipt.reason += "|" + error.Message; }
                receipt.finishedUtc = DateTime.UtcNow.ToString("O"); busy = false; Write(receiptPath, receipt);
            }
            Need(apply ? receipt.status == "saved_y_only_grounding_pending_matched_native_photos" : receipt.status.StartsWith("preview_", StringComparison.Ordinal), receipt.reason);
        }

        static Prepared Prepare(Context context)
        {
            AarisTreeGroundContactAudit.Run(); var audit = ReadCompleteAudit();
            Need(audit.rootFunctionHash == RootShapeFunctionHash, "ROOT_SHAPE_MODEL_REQUIRES_REVIEW");
            string passes = File.ReadAllText(Absolute(Passes)).Replace("\r\n", "\n"); int pitchStart = passes.IndexOf("void AarisPitchLeafCard(", StringComparison.Ordinal);
            Need(pitchStart >= 0, "LEAF_PITCH_FUNCTION_MISSING"); int pitchEnd = passes.IndexOf("\n}", pitchStart, StringComparison.Ordinal);
            Need(pitchEnd > pitchStart && HashText(passes.Substring(pitchStart, pitchEnd + 2 - pitchStart)) == LeafPitchFunctionHash, "LEAF_PITCH_BOUND_REQUIRES_REVIEW");
            Measurement[] rows = ReadMeasurements();
            Need(rows.Length == ExpectedInstances && rows.Count(r => r.classification == "native_tree_family") == ExpectedTrees, "CSV_INSTANCE_COUNTS_DIFFER");
            Need(rows.Select(r => r.terrain + "/" + r.index).Distinct(StringComparer.Ordinal).Count() == rows.Length, "DUPLICATE_AUDIT_TREE_IDENTITY");
            var rowById = rows.ToDictionary(r => r.terrain + "/" + r.index, StringComparer.Ordinal);
            var families = audit.families.Where(f => f.tree).ToDictionary(f => f.prefab, StringComparer.Ordinal);
            var plan = new Plan { treeInstances = audit.treeInstances, nativeInstances = audit.nativeInstances, exposedRims = audit.exposedRims, csvHash = HashFile(AuditFolder + "/instances.csv") };
            Need(plan.exposedRims <= MaximumChanges, "EXPOSED_RIM_BOUND_EXCEEDED");
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            var compiledShaders = new Dictionary<string, CompiledShaderState>(StringComparer.Ordinal);
            foreach (Scene scene in context.scenes) { Watch(scene.path, sources); Watch(scene.path + ".meta", sources); }
            foreach (string path in new[] { Passes, AuditSource, BakerSource, WindProofSource, "Assets/AarisWorld/Editor/AarisWindTreeIndexBaker.cs", "Assets/AarisWorld/Scripts/AarisWindTreeIndex.cs", "Assets/AarisWorld/Scripts/AarisTreeClearanceIndex.cs" }) Watch(path, sources);
            var proposed = new Dictionary<TerrainData, TreeInstance[]>(); var tiles = new List<Tile>(); var changes = new List<Change>(); var canopies = new Dictionary<string, Canopy>(StringComparer.Ordinal);
            foreach (Terrain terrain in context.terrains)
            {
                TerrainData data = terrain.terrainData; ValidateTerrain(terrain); string path = AssetDatabase.GetAssetPath(data); TreeInstance[] before = data.treeInstances;
                var next = (TreeInstance[])before.Clone(); proposed.Add(data, next);
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(data, out string guid, out long localId), "TERRAIN_GUID_FILE_ID_UNAVAILABLE");
                var tile = new Tile { terrain = terrain.name, path = path, guid = guid, localFileId = localId, sourceHash = HashFile(path), metaHash = HashFile(path + ".meta"),
                    origin = terrain.GetPosition(), size = data.size, count = before.Length, treeHash = TreeHash(before, false), nonYHash = TreeHash(before, true), invariant = Snapshot(data) };
                tiles.Add(tile); TreePrototype[] prototypes = data.treePrototypes;
                for (int i = 0; i < before.Length; i++)
                {
                    TreeInstance tree = before[i]; Need(rowById.TryGetValue(terrain.name + "/" + i, out Measurement row), "AUDIT_ROW_MISSING");
                    Need(tree.prototypeIndex >= 0 && tree.prototypeIndex < prototypes.Length, "INVALID_NATIVE_PROTOTYPE"); GameObject prefab = prototypes[tree.prototypeIndex].prefab;
                    string prefabPath = AssetDatabase.GetAssetPath(prefab); Vector3 world = terrain.GetPosition() + Vector3.Scale(tree.position, data.size);
                    Need(row.prototype == tree.prototypeIndex && row.prefab == prefabPath && (row.position - world).sqrMagnitude < .00000001f, "AUDIT_TREE_POSITION_OR_IDENTITY_MISMATCH");
                    if (row.classification != "native_tree_family") continue;
                    Need(families.TryGetValue(prefabPath, out var family) && family.modelAvailable && row.samples == family.lowerBarkSamples && row.rims == family.bottomRimSamples && row.reason == "SAMPLED_LOWER_BARK_CONTACTS_TERRAIN" && !row.hole && row.minGap <= row.tolerance, "AUDIT_TREE_MODEL_OR_CONTACT_NOT_SUPPORTED");
                    Need(Mathf.Abs(row.tolerance - Mathf.Max(.005f, data.size.y / 65535f)) < .0000001f, "AUDIT_TOLERANCE_CHANGED");
                    if (row.exposed == 0) { Need(row.rimGap <= row.tolerance, "AUDIT_RIM_COUNT_INCONSISTENT"); continue; }
                    Need(row.rimGap > row.tolerance, "AUDIT_RIM_THRESHOLD_INCONSISTENT");
                    var change = new Change { terrain = terrain.name, path = path, prefab = prefabPath, index = i, prototypeIndex = tree.prototypeIndex, oldY = tree.position.y,
                        newY = tree.position.y, identityHash = TreeHash(new[] { tree }, false), beforePosition = world, tolerance = row.tolerance, maximumRimGapBefore = row.rimGap,
                        barkSamples = row.samples, rimSamples = row.rims, scaledHeight = family.lod0Bounds.size.y * tree.heightScale };
                    changes.Add(change);
                    try
                    {
                        Need(Finite(change.scaledHeight) && change.scaledHeight > 2 && row.samples >= 3 && row.rims > 0, "SCALED_TREE_OR_ROOT_MODEL_INVALID");
                        change.maximumDrop = Mathf.Min(MaximumDropMetres, change.scaledHeight * MaximumDropHeightFraction);
                        TreeInstance candidate = ProposedSeat(terrain, tree, row, change, 1f); change.standardDropMetres = change.dropMetres;
                        if (!canopies.TryGetValue(prefabPath, out Canopy canopy)) { canopy = ReadCanopy(prefab, family.lod0Bounds, sources, compiledShaders); canopies.Add(prefabPath, canopy); }
                        try { CheckCanopy(context.terrains, tree, world, change, canopy, ref plan.canopyQueries); change.initialExactLowerCanopyBurials = change.newlyBuriedLowerCanopyVertices; }
                        catch (InvalidOperationException error) when (error.Message == "AARIS_TREE_GROUNDING_MORE_THAN1_PERCENT_NEWLY_BURIED_LOWER_FOLIAGE" && canopy.geometryCounts[3] == 0)
                        {
                            // One smaller placement within the unchanged buried-rim guard; never relax the1% or half-tolerance limits.
                            change.initialExactLowerCanopyBurials = change.newlyBuriedLowerCanopyVertices; change.usedReducedSeatingMargin = true;
                            candidate = ProposedSeat(terrain, tree, row, change, .75f);
                            CheckCanopy(context.terrains, tree, world, change, canopy, ref plan.canopyQueries);
                        }
                        Need(TreeHash(new[] { tree }, true) == TreeHash(new[] { candidate }, true), "PROPOSED_NON_Y_TREE_FIELD_CHANGED");
                        change.proposedIdentityHash = TreeHash(new[] { candidate }, false); change.safe = true; change.reason = "BOUNDED_Y_ONLY_RIM_SEATING"; next[i] = candidate; tile.changed++;
                    }
                    catch (Exception error) { change.safe = false; change.reason = error.Message; }
                }
                tile.proposedTreeHash = TreeHash(next, false);
                Need(TreeHash(next, true) == tile.nonYHash && next.Length == before.Length, "PROPOSED_ARRAY_NON_Y_FIELDS_CHANGED");
            }
            Need(changes.Count == audit.exposedRims, "EXPOSED_RIM_PLAN_COUNT_DIFFERS_FROM_FULL_AUDIT");
            plan.tiles = tiles.ToArray(); plan.changes = changes.OrderByDescending(c => c.maximumRimGapBefore).ThenBy(c => c.terrain, StringComparer.Ordinal).ThenBy(c => c.index).ToArray();
            plan.safeChanges = changes.Count(c => c.safe); plan.unsafeChanges = changes.Count - plan.safeChanges;
            Write(Work + "/planning-intermediate.json", new IntermediatePlanning { createdUtc = DateTime.UtcNow.ToString("O"), partialPlan = plan });
            foreach (var family in families.Values) WatchPrefabDependencies(family.prefab, sources, compiledShaders);
            var wind = AarisTreeGroundWindIndexProof.Prepare(context.terrains, proposed);
            TextAsset nativeWind = AssetDatabase.LoadAssetAtPath<TextAsset>(wind.path);
            Need(nativeWind != null && !EditorUtility.IsDirty(nativeWind) && Hash(nativeWind.bytes) == wind.beforeHash && AarisWindTreeIndex.Read(nativeWind) != null, "SAVED_NATIVE_WIND_ASSET_MISMATCH_OR_DIRTY");
            plan.windPath = wind.path; plan.windBeforeHash = wind.beforeHash; plan.windAfterHash = wind.afterHash; plan.windChangedYRecords = wind.changedYRecords; plan.windMetaHash = HashFile(wind.path + ".meta");
            plan.sources = sources.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new Source { path = p.Key, sha256 = p.Value }).ToArray();
            plan.compiledShaders = compiledShaders.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToArray();
            PreviewNativeRoundTrips(context, plan, proposed);
            plan.fingerprint = Fingerprint(plan); VerifyProtected(plan); VerifySourceTiles(context, plan); context.Validate();
            return new Prepared { plan = plan, proposed = proposed, wind = wind };
        }

        static TreeInstance ProposedSeat(Terrain terrain, TreeInstance tree, Measurement row, Change change, float marginFraction)
        {
            Need(marginFraction == 1f || marginFraction == .75f, "UNREVIEWED_SEATING_MARGIN"); TerrainData data = terrain.terrainData;
            change.seatingMarginFraction = marginFraction; change.newY = tree.position.y - (row.rimGap + row.tolerance * marginFraction) / data.size.y;
            Need(Finite(change.newY) && change.newY >= 0 && change.newY <= 1 && change.newY < change.oldY, "NORMALIZED_Y_OUTSIDE_SAVED_TERRAIN");
            TreeInstance candidate = tree; Vector3 position = candidate.position; position.y = change.newY; candidate.position = position;
            change.afterPosition = terrain.GetPosition() + Vector3.Scale(candidate.position, data.size); change.dropMetres = change.beforePosition.y - change.afterPosition.y;
            change.buriedBaseDepth = Mathf.Max(0, change.dropMetres - row.minGap); change.predictedMaximumRimGapAfter = row.rimGap - change.dropMetres;
            Need(change.dropMetres > 0 && change.dropMetres <= change.maximumDrop, "DROP_EXCEEDS4M_OR18_PERCENT_TREE_HEIGHT");
            Need(change.buriedBaseDepth <= change.scaledHeight * MaximumBuriedBaseHeightFraction, "LOWER_BARK_BURIAL_EXCEEDS30_PERCENT_TREE_HEIGHT");
            Need(change.predictedMaximumRimGapAfter <= -row.tolerance * .5f, "FLOAT_ROUNDING_DID_NOT_SEAT_RIM");
            return candidate;
        }

        static Canopy ReadCanopy(GameObject prefab, Bounds bounds, Dictionary<string, string> sources, Dictionary<string, CompiledShaderState> compiledShaders)
        {
            Need(prefab != null && !EditorUtility.IsDirty(prefab) && prefab.transform.localRotation == Quaternion.identity && Finite(prefab.transform.localPosition) && prefab.transform.localScale.x > 0 && prefab.transform.localScale.y > 0 && prefab.transform.localScale.z > 0, "CANOPY_PREFAB_TRANSFORM_UNSUPPORTED");
            var lod = prefab.GetComponent<LODGroup>(); Need(lod != null && lod.lodCount > 0, "CANOPY_LOD0_MISSING"); var points = new List<CanopyPoint>(); float pitchAllowance = 0; var geometryCounts = new int[4];
            foreach (Renderer renderer in lod.GetLODs()[0].renderers)
            {
                Need(renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null, "CANOPY_RENDERER_UNSUPPORTED");
                Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh; Need(!EditorUtility.IsDirty(mesh), "CANOPY_MESH_DIRTY");
                Matrix4x4 matrix = Matrix4x4.Scale(prefab.transform.localScale) * prefab.transform.worldToLocalMatrix * renderer.localToWorldMatrix;
                Need(Mathf.Abs(matrix.m01) < .00001f && Mathf.Abs(matrix.m21) < .00001f && Mathf.Abs(matrix.m10) < .00001f && Mathf.Abs(matrix.m12) < .00001f && matrix.m11 > 0, "CANOPY_CHILD_TRANSFORM_UNSUPPORTED");
                pitchAllowance = Mathf.Max(pitchAllowance, .20f * matrix.m11);
                Material[] materials = renderer.sharedMaterials; Need(materials.Length == mesh.subMeshCount, "CANOPY_MATERIAL_COUNT_MISMATCH");
                foreach (var attribute in new[] { VertexAttribute.TexCoord1, VertexAttribute.TexCoord2, VertexAttribute.TexCoord3 }) Need(mesh.HasVertexAttribute(attribute) && mesh.GetVertexAttributeDimension(attribute) == 4, "FOUR_COMPONENT_SPEEDTREE_UVS_REQUIRED");
                using (var read = MeshUtility.AcquireReadOnlyMeshData(mesh))
                using (var vertices = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                using (var uv1 = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                using (var uv2 = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                using (var uv3 = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                {
                    read[0].GetVertices(vertices); read[0].GetUVs(1, uv1); read[0].GetUVs(2, uv2); read[0].GetUVs(3, uv3); var used = new bool[mesh.vertexCount];
                    for (int s = 0; s < materials.Length; s++)
                    {
                        Material material = materials[s]; Need(material != null && material.shader != null && material.shader.name == TreeShader && !EditorUtility.IsDirty(material), "CANOPY_MATERIAL_UNSUPPORTED_OR_DIRTY");
                        if (!material.IsKeywordEnabled("EFFECT_SUBSURFACE")) continue;
                        Need(!material.IsKeywordEnabled("EFFECT_BILLBOARD"), "BILLBOARD_IN_CANOPY_LOD0"); var sub = read[0].GetSubMesh(s); Need(sub.topology == MeshTopology.Triangles, "CANOPY_TOPOLOGY_UNSUPPORTED");
                        using (var indices = new NativeArray<int>(sub.indexCount, Allocator.Temp)) { read[0].GetIndices(indices, s, true); foreach (int index in indices) { Need(index >= 0 && index < used.Length, "CANOPY_INDEX_OUT_OF_RANGE"); used[index] = true; } }
                    }
                    for (int v = 0; v < vertices.Length; v++) if (used[v])
                    {
                        Vector3 raw = vertices[v], anchor = new Vector3(uv1[v].z, uv1[v].w, uv2[v].w); Need(Finite(raw) && Finite(anchor) && Finite(uv3[v].w), "CANOPY_VERTEX_NONFINITE");
                        int encoded = (int)(uv3[v].w + .25f); bool alternate = encoded > 3; int type = alternate ? encoded - 2 : encoded; Need(type >= 0 && type <= 3, "CANOPY_GEOMETRY_TYPE_UNSUPPORTED");
                        Vector3 rest = raw;
                        if (type == 0) rest = ShapeRoot(rest);
                        else if (type == 2)
                        {
                            Vector2 hinge = new Vector2(raw.x - anchor.x, raw.z - anchor.z); float phaseValue = Vector3.Dot(anchor, new Vector3(.17f, .29f, .41f)); float phase = phaseValue - Mathf.Floor(phaseValue);
                            Vector2 tilt = new Vector2((phase - .5f) * .32f, alternate ? -.12f : .12f); float curl = .085f + .065f * phase;
                            rest.y += Mathf.Clamp(Vector2.Dot(hinge, tilt) - curl * Vector2.Dot(hinge, hinge), -.20f, .20f);
                        }
                        points.Add(new CanopyPoint { raw = matrix.MultiplyPoint3x4(raw), rest = matrix.MultiplyPoint3x4(rest), type = type }); geometryCounts[type]++;
                    }
                }
            }
            CanopyGroup[] groups = points.GroupBy(p => p.raw).OrderBy(g => g.Key.y).ThenBy(g => g.Key.x).ThenBy(g => g.Key.z)
                .Select(g => new CanopyGroup { raw = g.Key, variants = g.GroupBy(p => new { p.rest, p.type }).Select(v => v.First()).OrderBy(p => p.type).ThenBy(p => p.rest.y).ThenBy(p => p.rest.x).ThenBy(p => p.rest.z).ToArray() }).ToArray();
            Need(points.Count > 0 && points.Count <= 100000 && groups.Length <= 32768, "CANOPY_VERTEX_COUNT_UNSUPPORTED");
            WatchPrefabDependencies(AssetDatabase.GetAssetPath(prefab), sources, compiledShaders);
            return new Canopy { groups = groups, indexedVertices = points.Count, restVariants = groups.Sum(g => g.variants.Length), geometryCounts = geometryCounts,
                middleY = bounds.min.y + bounds.size.y * .5f, pitchAllowance = pitchAllowance };
        }
        static void CheckCanopy(Terrain[] terrains, TreeInstance tree, Vector3 root, Change change, Canopy canopy, ref int queries)
        {
            Matrix4x4 matrix = Matrix4x4.TRS(root, Quaternion.Euler(0, tree.rotation * Mathf.Rad2Deg, 0), new Vector3(tree.widthScale, tree.heightScale, tree.widthScale));
            change.fixedLeafPitchAllowance = canopy.pitchAllowance * tree.heightScale;
            float minBefore = float.PositiveInfinity, minAfter = float.PositiveInfinity, minUpper = float.PositiveInfinity, minExactUpper = float.PositiveInfinity; int upper = 0, newlyBuried = 0, legacyNew = 0;
            foreach (CanopyGroup group in canopy.groups)
            {
                Need(++queries <= MaximumCanopyQueries, "CANOPY_QUERY_BOUND_EXCEEDED"); Vector3 raw = matrix.MultiplyPoint3x4(group.raw); float rawGround = Ground(raw, terrains);
                float legacyBefore = raw.y - rawGround - change.fixedLeafPitchAllowance, legacyAfter = legacyBefore - change.dropMetres;
                bool isUpper = group.raw.y >= canopy.middleY, anyNew = false;
                if (isUpper) { upper++; minUpper = Mathf.Min(minUpper, legacyAfter); }
                else if (legacyBefore >= -change.tolerance && legacyAfter < -change.tolerance) legacyNew++;
                foreach (CanopyPoint point in group.variants)
                {
                    Vector3 rest = matrix.MultiplyPoint3x4(point.rest); float ground = rawGround;
                    if (rest.x != raw.x || rest.z != raw.z) { Need(++queries <= MaximumCanopyQueries, "CANOPY_QUERY_BOUND_EXCEEDED"); ground = Ground(rest, terrains); }
                    // Fixed cards and branches use the pinned actual rest deformation. Facing cards keep their previous conservative envelope.
                    float before = point.type == 3 ? legacyBefore : rest.y - ground, after = before - change.dropMetres;
                    minBefore = Mathf.Min(minBefore, before); minAfter = Mathf.Min(minAfter, after);
                    if (isUpper) { minExactUpper = Mathf.Min(minExactUpper, after); minUpper = Mathf.Min(minUpper, after); }
                    else if (before >= -change.tolerance && after < -change.tolerance) anyNew = true;
                }
                if (anyNew) newlyBuried++;
            }
            change.canopyVertices = canopy.groups.Length; change.upperCanopyVertices = upper; change.newlyBuriedLowerCanopyVertices = newlyBuried;
            change.indexedCanopyVertices = canopy.indexedVertices; change.canopyRestVariants = canopy.restVariants; change.canopyIndexedGeometryCounts = (int[])canopy.geometryCounts.Clone();
            change.fixedCardVertices = canopy.geometryCounts[2]; change.facingVertices = canopy.geometryCounts[3]; change.legacyNewlyBuriedLowerCanopyVertices = legacyNew;
            change.minimumExactUpperCanopyGapAfter = minExactUpper;
            change.canopyPoseScope = change.facingVertices == 0 ? "PINNED_BRANCH_AND_FIXED_CARD_REST_POSE_WITH_PREVIOUS_UPPER_ENVELOPE" : "PINNED_BRANCH_FIXED_CARD_REST_PLUS_UNCHANGED_CONSERVATIVE_FACING_ENVELOPE_REQUIRES_NATIVE_VISUAL_REVIEW";
            change.minimumCanopyGapBefore = minBefore; change.minimumCanopyGapAfter = minAfter; change.minimumUpperCanopyGapAfter = minUpper;
            Need(upper > 0 && Finite(minUpper) && minUpper >= Mathf.Max(.5f, change.scaledHeight * .02f), "UPPER_CANOPY_TOO_CLOSE_TO_TERRAIN_AFTER_DROP");
            Need(newlyBuried <= Mathf.FloorToInt(canopy.groups.Length * .01f), "MORE_THAN1_PERCENT_NEWLY_BURIED_LOWER_FOLIAGE");
        }
        static Vector3 ShapeRoot(Vector3 p)
        {
            if (p.y >= .90f) return p; float radius = Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.z)); if (radius >= .65f) return p;
            float shaft = Mathf.Clamp01((.65f - radius) * 5.555556f); shaft = shaft * shaft * (3 - 2 * shaft); float inverse = 1 / Mathf.Max(radius, .01f), ridge = Mathf.Min(Mathf.Abs(p.x), Mathf.Abs(p.z)) * inverse;
            float taper = Mathf.Clamp01(1 - p.y * 1.111111f), contact = taper * taper; float spread = Mathf.Min((.12f + .24f * ridge * ridge) * contact, .078f * inverse) * shaft;
            return new Vector3(p.x * (1 + spread), p.y - .092f * contact * shaft, p.z * (1 + spread));
        }
        static void PreviewNativeRoundTrips(Context context, Plan plan, Dictionary<TerrainData, TreeInstance[]> proposed)
        {
            foreach (Tile tile in plan.tiles.Where(t => t.changed > 0))
            {
                Terrain terrain = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == tile.path); TerrainData original = terrain.terrainData, clone = null;
                try
                {
                    clone = Object.Instantiate(original); clone.name = "__AarisTreeGroundingPreviewData"; clone.hideFlags = HideFlags.HideAndDontSave;
                    Need(clone != original && !EditorUtility.IsPersistent(clone) && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(clone)), "PREVIEW_CLONE_MUST_BE_DISTINCT_AND_UNSAVED");
                    Texture2D[] originalControls = original.alphamapTextures;
                    Need(clone.alphamapTextures.Length == originalControls.Length && clone.alphamapTextures.All(texture => !originalControls.Contains(texture)), "PREVIEW_CLONE_SHARES_NATIVE_CONTROLS");
                    Need(TreeHash(clone.treeInstances, false) == tile.treeHash && SameInvariant(tile.invariant, Snapshot(clone)), "PREVIEW_CLONE_DID_NOT_COPY_NATIVE_DATA");
                    clone.SetTreeInstances(proposed[original], false);
                    Need(TreeHash(clone.treeInstances, false) == tile.proposedTreeHash && TreeHash(clone.treeInstances, true) == tile.nonYHash && SameInvariant(tile.invariant, Snapshot(clone)), "UNSAVED_NATIVE_TREE_ROUNDTRIP_CHANGED_DATA");
                }
                finally
                {
                    if (clone != null) Object.DestroyImmediate(clone);
                    Need(!Dirty(original) && HashFile(tile.path) == tile.sourceHash && HashFile(tile.path + ".meta") == tile.metaHash && TreeHash(original.treeInstances, false) == tile.treeHash && SameInvariant(tile.invariant, Snapshot(original)), "PREVIEW_ORIGINAL_TERRAIN_CHANGED");
                    context.Validate();
                }
                plan.nativeCloneRoundTrips++;
            }
            plan.nativeCloneRoundTripsPassed = plan.nativeCloneRoundTrips == plan.tiles.Count(t => t.changed > 0);
        }
        static float Ground(Vector3 point, Terrain[] terrains)
        {
            foreach (Terrain terrain in terrains)
            {
                Vector3 local = point - terrain.GetPosition(), size = terrain.terrainData.size;
                if (local.x < 0 || local.z < 0 || local.x > size.x || local.z > size.z) continue;
                TerrainData data = terrain.terrainData; float u = local.x / size.x, v = local.z / size.z; int n = data.holesResolution;
                Need(n > 0 && !data.IsHole(Mathf.Clamp(Mathf.FloorToInt(u * n), 0, n - 1), Mathf.Clamp(Mathf.FloorToInt(v * n), 0, n - 1)), "CANOPY_OVER_TERRAIN_HOLE");
                return terrain.GetPosition().y + data.GetInterpolatedHeight(u, v);
            }
            throw new InvalidOperationException("CANOPY_OUTSIDE_SAVED_TERRAINS");
        }

        static AarisTreeGroundContactAudit.Report ReadCompleteAudit()
        {
            var audit = JsonUtility.FromJson<AarisTreeGroundContactAudit.Report>(File.ReadAllText(AuditFolder + "/result.json"));
            Need(audit != null && audit.status == "audited_no_sampled_root_airgaps" && audit.sourceFilesUnchanged && audit.savedScenesRemainClean && audit.measuredTrees == ExpectedTrees && audit.treeInstances == ExpectedTrees &&
                audit.nativeInstances == ExpectedInstances && audit.unmeasuredTrees == 0 && audit.potentialAirGaps == 0 && audit.holePivots == 0 && audit.tiles.Length == 4 && audit.sceneHash == HashFile(Main) && audit.shaderHash == HashFile(Passes), "CURRENT_COMPLETE1939_TREE_AUDIT_REQUIRED");
            foreach (var tile in audit.tiles) Need(tile.beforeHash == HashFile(tile.data) && tile.afterHash == tile.beforeHash, "AUDIT_TERRAIN_SOURCE_CHANGED");
            return audit;
        }
        static Measurement[] ReadMeasurements()
        {
            string[] lines = File.ReadAllLines(AuditFolder + "/instances.csv");
            Need(lines.Length > 1 && lines[0] == "terrain,index,prototype,prefab,class,x,y,z,pivot_offset,bounds_bottom_at_pivot,min_raw_root_gap,min_shaped_root_gap,max_shaped_root_gap,root_sink_reach,tolerance,slope,samples,contact_samples,rim_samples,exposed_rim_samples,max_shaped_rim_gap,hole,reason", "AUDIT_CSV_SCHEMA_CHANGED");
            return lines.Skip(1).Where(l => l.Length > 0).Select(line =>
            {
                string[] c = Csv(line); Need(c.Length == 23, "AUDIT_CSV_COLUMN_COUNT_CHANGED");
                return new Measurement { terrain = c[0], index = int.Parse(c[1], CI), prototype = int.Parse(c[2], CI), prefab = c[3], classification = c[4],
                    position = new Vector3(Parse(c[5]), Parse(c[6]), Parse(c[7])), minGap = Parse(c[11]), tolerance = Parse(c[14]), samples = int.Parse(c[16], CI), rims = int.Parse(c[18], CI), exposed = int.Parse(c[19], CI), rimGap = Parse(c[20]), hole = c[21] == "1", reason = c[22] };
            }).ToArray();
        }
        static string[] Csv(string line)
        {
            var columns = new List<string>(); var value = new StringBuilder(); bool quote = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"') { if (quote && i + 1 < line.Length && line[i + 1] == '"') { value.Append('"'); i++; } else quote = !quote; }
                else if (ch == ',' && !quote) { columns.Add(value.ToString()); value.Clear(); } else value.Append(ch);
            }
            Need(!quote, "AUDIT_CSV_UNBALANCED_QUOTE"); columns.Add(value.ToString()); return columns.ToArray();
        }
        static Invariant Snapshot(TerrainData data)
        {
            var details = new List<string>(); for (int i = 0; i < data.detailPrototypes.Length; i++) details.Add(HashArray(data.GetDetailLayer(0, 0, data.detailWidth, data.detailHeight, i)));
            var prototypes = new StringBuilder();
            foreach (TreePrototype p in data.treePrototypes) prototypes.Append(Identity(p.prefab)).Append('|').Append(F(p.bendFactor)).Append('|').Append(p.navMeshLod).Append('\n');
            prototypes.Append("DETAILS\n");
            foreach (DetailPrototype p in data.detailPrototypes) prototypes.Append(Identity(p.prototype)).Append('|').Append(Identity(p.prototypeTexture)).Append('|')
                .Append(string.Join(",", new[] { p.minWidth, p.maxWidth, p.minHeight, p.maxHeight, p.noiseSpread, p.holeEdgePadding, p.density, p.alignToGround, p.positionJitter, p.targetCoverage }.Select(F)))
                .Append('|').Append(JsonUtility.ToJson(p.healthyColor)).Append('|').Append(JsonUtility.ToJson(p.dryColor)).Append('|').Append(p.noiseSeed).Append('|').Append((int)p.renderMode)
                .Append('|').Append(p.useDensityScaling).Append('|').Append(p.useInstancing).Append('|').Append(p.usePrototypeMesh).Append('\n');
            return new Invariant { heights = HashArray(data.GetHeights(0, 0, data.heightmapResolution, data.heightmapResolution)), holes = HashArray(data.GetHoles(0, 0, data.holesResolution, data.holesResolution)),
                controls = HashArray(data.GetAlphamaps(0, 0, data.alphamapWidth, data.alphamapHeight)), details = HashText(string.Join("\n", details)), prototypes = HashText(prototypes.ToString()),
                terrainLayers = HashText(string.Join("\n", data.terrainLayers.Select(Identity))), configuration = HashText(string.Join("|", JsonUtility.ToJson(data.size), data.heightmapResolution, data.holesResolution, data.alphamapWidth, data.alphamapHeight,
                    data.alphamapLayers, data.alphamapTextureCount, data.baseMapResolution, data.detailWidth, data.detailHeight, data.detailResolutionPerPatch, data.detailScatterMode, data.enableHolesTextureCompression,
                    F(data.wavingGrassStrength), F(data.wavingGrassAmount), F(data.wavingGrassSpeed), JsonUtility.ToJson(data.wavingGrassTint))) };
        }
        static bool SameInvariant(Invariant a, Invariant b) => JsonUtility.ToJson(a) == JsonUtility.ToJson(b);
        static string TreeHash(TreeInstance[] trees, bool omitY)
        {
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream))
            {
                writer.Write(trees.Length);
                foreach (TreeInstance tree in trees)
                {
                    writer.Write(tree.position.x); writer.Write(omitY ? 0f : tree.position.y); writer.Write(tree.position.z); writer.Write(tree.widthScale); writer.Write(tree.heightScale); writer.Write(tree.rotation);
                    writer.Write(tree.color.r); writer.Write(tree.color.g); writer.Write(tree.color.b); writer.Write(tree.color.a); writer.Write(tree.lightmapColor.r); writer.Write(tree.lightmapColor.g); writer.Write(tree.lightmapColor.b); writer.Write(tree.lightmapColor.a); writer.Write(tree.prototypeIndex);
                }
                writer.Flush(); return Hash(stream.ToArray());
            }
        }
        static void ValidateTerrain(Terrain terrain)
        {
            TerrainData data = terrain.terrainData; TerrainCollider collider = terrain.GetComponent<TerrainCollider>();
            Need(data != null && !Dirty(data) && terrain.enabled && terrain.gameObject.activeInHierarchy && terrain.drawTreesAndFoliage && terrain.transform.rotation == Quaternion.identity && terrain.transform.lossyScale == Vector3.one, "CLEAN_UPRIGHT_ACTIVE_NATIVE_TERRAIN_REQUIRED");
            Need(collider != null && collider.enabled && TreeCollidersEnabled(collider) && collider.terrainData == data, "ENABLED_NATIVE_TREE_COLLIDER_BINDING_REQUIRED");
            Need(data.alphamapTextures.All(t => AssetDatabase.GetAssetPath(t) == AssetDatabase.GetAssetPath(data)), "CONTROL_TEXTURE_NOT_EMBEDDED_IN_TERRAIN_ASSET");
        }
        static bool TreeCollidersEnabled(TerrainCollider collider)
        {
            // Unity6000.3 stores this flag but exposes no public TerrainCollider getter.
            using (var serialized = new SerializedObject(collider))
            {
                SerializedProperty flag = serialized.FindProperty("m_EnableTreeColliders");
                Need(flag != null && flag.propertyType == SerializedPropertyType.Boolean, "NATIVE_TREE_COLLIDER_FLAG_UNAVAILABLE");
                return flag.boolValue;
            }
        }
        static string TerrainState(Terrain[] terrains)
        {
            return string.Join("\n", terrains.Select(t => { var c = t.GetComponent<TerrainCollider>(); return string.Join("|", t.name, Identity(t.terrainData), JsonUtility.ToJson(t.transform.position), JsonUtility.ToJson(t.transform.rotation), JsonUtility.ToJson(t.transform.lossyScale),
                t.enabled, t.gameObject.activeInHierarchy, t.drawHeightmap, t.drawTreesAndFoliage, t.drawInstanced, Identity(t.materialTemplate), F(t.treeDistance), F(t.treeBillboardDistance), F(t.treeCrossFadeLength), t.treeMaximumFullLODCount,
                c != null, c != null && c.enabled, c != null && TreeCollidersEnabled(c), c == null ? "null" : Identity(c.terrainData)); }));
        }
        static void VerifyTileIdentity(TerrainData data, Tile tile)
        {
            Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(data, out string guid, out long id) && guid == tile.guid && id == tile.localFileId && data.treeInstanceCount == tile.count && data.size == tile.size, "TERRAIN_IDENTITY_COUNT_OR_SIZE_CHANGED");
        }
        static void VerifySourceTiles(Context context, Plan plan)
        {
            foreach (Tile tile in plan.tiles)
            {
                Terrain terrain = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == tile.path); ValidateTerrain(terrain); VerifyTileIdentity(terrain.terrainData, tile);
                Need(HashFile(tile.path) == tile.sourceHash && HashFile(tile.path + ".meta") == tile.metaHash && TreeHash(terrain.terrainData.treeInstances, false) == tile.treeHash && SameInvariant(tile.invariant, Snapshot(terrain.terrainData)), "SOURCE_TERRAIN_OR_PLACEMENT_CHANGED_AFTER_PREVIEW");
            }
            Need(HashFile(plan.windPath) == plan.windBeforeHash && HashFile(plan.windPath + ".meta") == plan.windMetaHash, "SOURCE_WIND_INDEX_CHANGED");
        }
        static void WatchPrefabDependencies(string prefab, Dictionary<string, string> sources, Dictionary<string, CompiledShaderState> compiledShaders)
        {
            foreach (string path in AssetDatabase.GetDependencies(prefab, true).Where(p => p.StartsWith("Assets/", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal))
            {
                Object asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset is Shader shader && path.EndsWith(".shader", StringComparison.Ordinal))
                {
                    // A compiled Shader is an imported object; native compilation can leave it dirty.
                    // Preserve its observed state and exact source/meta bytes, without saving or clearing it.
                    var observed = new CompiledShaderState { path = path, name = shader.name, dirty = EditorUtility.IsDirty(shader), maximumLOD = shader.maximumLOD };
                    if (compiledShaders.TryGetValue(path, out CompiledShaderState previous)) Need(JsonUtility.ToJson(previous) == JsonUtility.ToJson(observed), "COMPILED_SHADER_STATE_CHANGED:" + path);
                    else compiledShaders.Add(path, observed);
                    Watch(path + ".meta", sources);
                }
                else Need(!EditorUtility.IsDirty(asset), "TREE_DEPENDENCY_DIRTY:" + path);
                Watch(path, sources); if (File.Exists(Absolute(path + ".meta"))) Watch(path + ".meta", sources);
            }
        }
        static void VerifyProtected(Plan plan)
        {
            foreach (Source source in plan.sources) Need(HashFile(source.path) == source.sha256, "PROTECTED_SOURCE_CHANGED:" + source.path);
            foreach (CompiledShaderState expected in plan.compiledShaders)
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(expected.path);
                Need(shader != null && shader.name == expected.name && shader.maximumLOD == expected.maximumLOD && EditorUtility.IsDirty(shader) == expected.dirty, "COMPILED_SHADER_STATE_CHANGED:" + expected.path);
            }
        }
        static void Backup(string path, string folder)
        {
            Need(path.StartsWith("Assets/", StringComparison.Ordinal) && !path.Contains(".."), "INVALID_BACKUP_SOURCE_PATH"); string destination = folder + "/" + path;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)); Need(!File.Exists(destination), "BACKUP_ALREADY_EXISTS"); File.Copy(Absolute(path), destination); Need(HashFile(destination) == HashFile(path), "BACKUP_HASH_MISMATCH");
        }
        static string Fingerprint(Plan plan) { string existing = plan.fingerprint; try { plan.fingerprint = null; return HashText(JsonUtility.ToJson(plan)); } finally { plan.fingerprint = existing; } }
        static bool Dirty(TerrainData data) => EditorUtility.IsDirty(data) || data.alphamapTextures.Any(EditorUtility.IsDirty);
        static string Identity(Object asset) { if (asset == null) return "null"; Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long id), "SAVED_ASSET_IDENTITY_UNAVAILABLE"); return guid + ":" + id.ToString(CI); }
        static void Watch(string path, Dictionary<string, string> sources) { Need(File.Exists(Absolute(path)), "PROTECTED_SOURCE_MISSING:" + path); if (!sources.ContainsKey(path)) sources.Add(path, HashFile(path)); }
        static string HashArray(Array array)
        {
            using (var sha = SHA256.Create())
            {
                int total = Buffer.ByteLength(array); byte[] buffer = new byte[Math.Min(65536, Math.Max(1, total))];
                for (int offset = 0; offset < total; offset += buffer.Length) { int count = Math.Min(buffer.Length, total - offset); Buffer.BlockCopy(array, offset, buffer, 0, count); sha.TransformBlock(buffer, 0, count, buffer, 0); }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return Hex(sha.Hash);
            }
        }
        static float Parse(string value) { float number = float.Parse(value, NumberStyles.Float, CI); Need(Finite(number), "AUDIT_NUMBER_NONFINITE"); return number; }
        static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        static bool Finite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
        static string F(float f) => f.ToString("R", CI);
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException("AARIS_TREE_GROUNDING_" + message); }
        static string Absolute(string path) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes)); }
        static string HashText(string value) => Hash(Encoding.UTF8.GetBytes(value));
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(Absolute(path))) return Hex(sha.ComputeHash(stream)); }
        static void Write(string path, object value) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, JsonUtility.ToJson(value, true)); }
    }
}
#endif
