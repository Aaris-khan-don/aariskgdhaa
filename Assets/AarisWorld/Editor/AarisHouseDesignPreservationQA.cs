#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Native preservation check before Apply. V5 intentionally narrows domestic
    /// apertures and adds structural porches/balconies, so full collider equality
    /// is neither expected nor reported as passed. Saved identities, footprint,
    /// exact stairs/landings and route points remain independently checked.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisHouseDesignPreservationQA
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Folder = "/tmp/aaris-world-upgrade/house-design-preservation";
        const string Request = "/tmp/aaris-world-upgrade/house-design-preservation.request";
        const string Receipt = "/tmp/aaris-world-upgrade/house-apply-receipt.json";
        const string Preview = "/tmp/aaris-world-upgrade/house-preview.json";
        const string ChunkFolder = "Assets/AarisWorld/Scenes/Chunks";
        // Same ordered authoring inputs as the baker's Preview fingerprint.
        static readonly string[] AuthoringCode = {
            "Assets/AarisWorld/Editor/AarisBattleRoyaleHouseBaker.cs",
            "Assets/AarisWorld/Editor/AarisBattleRoyaleHouseGeometry.cs",
            "Assets/AarisWorld/Editor/AarisArchitectureAmbientVisibility.cs",
            "Assets/AarisWorld/Surfaces/AarisWeatheredArchitecture.shader",
            "Assets/AarisWorld/Editor/AarisArchitecturalVaultBaker.cs",
            "Assets/AarisWorld/Scripts/AarisArchitecturalTraversal.cs",
            "Assets/AarisWorld/Editor/AarisArchitectureFoundationMargins.cs"
        };
        [Serializable] sealed class InputFile { public string path, sha256; }
        [Serializable] sealed class CaptureStatus { public string status; }
        [Serializable] sealed class PreviewRows
        {
            public AarisBattleRoyaleHouseBaker.House[] houses;
            public AarisArchitectureFoundationMargins.Evidence foundationMargins;
        }
        [Serializable] sealed class CheckResult
        {
            public string house, scene, style, colliderId, savedCollisionHash, candidateCollisionHash;
            public int variant, preservedSupportingSolids, checkedRoutes, changedEntryWidths, oldVaultLinks, candidateVaultLinks;
            public int[] savedLodTriangles, candidateLodTriangles;
            public bool collisionChanged, nativeColliderPoseMatches, coreFootprintAndPlacementEqual, stairGeometryEqual, routePointsEqual, apertureDesignValid;
        }
        [Serializable] sealed class Report
        {
            public string status, runId, startedUtc, completedUtc, unityVersion, candidateRevision, previewFingerprint, sourceFingerprint, inputsFingerprint, activeHouse, reason;
            public string scope = "Native candidate comparison against 83 identity-verified saved houses. Collision changes for narrower openings and structural porches/balconies are intentional. Exact stair/support solids, route points and core footprint/placement are preserved; porch projections may change. Capsule traversal, vault motion, visuals and device FPS require separate QA.";
            public int expectedHouses, completedHouses;
            public bool sceneStateUnchanged, pinnedInputsUnchanged;
            public InputFile[] inputs;
            public CheckResult[] checks;
        }
        static AarisBattleRoyaleHouseBaker.Manifest previous, preview;
        static Report report;
        static readonly List<CheckResult> checks = new List<CheckResult>();
        static readonly Dictionary<string,string> pinned = new Dictionary<string,string>(StringComparer.Ordinal);
        static string sceneBefore, directory;
        static int index;
        static bool busy;
        static double started, nextPoll;

        static AarisHouseDesignPreservationQA()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += Interrupt;
            EditorApplication.quitting += Interrupt;
        }
        [MenuItem("Aaris/CI/Verify house construction design preservation")]
        public static void Begin()
        {
            if (busy) { RejectStart("HOUSE_DESIGN_PRESERVATION_ALREADY_RUNNING"); return; }
            // Publish a fresh non-passing run before validation. A failed start
            // can never leave latest-report-path pointing to an older pass.
            sceneBefore = SceneState(); checks.Clear(); pinned.Clear(); index = 0;
            previous = preview = null; started = EditorApplication.timeSinceStartup;
            string runId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ") + "_" + Guid.NewGuid().ToString("N").Substring(0,8);
            directory = Folder + "/" + runId; Directory.CreateDirectory(directory);
            report = new Report { status = "starting", runId = runId, startedUtc = DateTime.UtcNow.ToString("o"),
                unityVersion = Application.unityVersion, candidateRevision = AarisBattleRoyaleHouseGeometry.Revision };
            WriteLatest(directory); Save();
            try { StartValidated(); }
            catch (Exception error) { Finish("failed", "START_FAILED: " + error.GetBaseException().Message); }
        }
        static void StartValidated()
        {
            Require(!EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode,
                "HOUSE_DESIGN_PRESERVATION_EDITOR_BUSY");
            string capture = "/tmp/aaris-world-upgrade/review-status.json";
            if (File.Exists(capture))
            {
                var state = JsonUtility.FromJson<CaptureStatus>(File.ReadAllText(capture));
                Require(state != null && state.status != "capturing" && state.status != "loading",
                    "HOUSE_DESIGN_PRESERVATION_CAPTURE_BUSY");
            }
            Scene main = SceneManager.GetSceneByPath(MainScene);
            Require(main.IsValid() && main.isLoaded && !main.isDirty, "CURRENT_SAVED_MAIN_MUST_BE_LOADED");
            for (int i = 0; i < SceneManager.sceneCount; i++) Require(!SceneManager.GetSceneAt(i).isDirty,"UNSAVED_SCENE_BLOCKED");
            Pin(Receipt); Pin(Preview);
            previous = JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(Receipt));
            preview = JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(Preview));
            Require(previous != null && previous.status == "authored_pending_native_visual_and_traversal_review" &&
                previous.houses != null && previous.residentialRoots == 83 && previous.houses.Length == 83 &&
                Regex.IsMatch(previous.previewFingerprint ?? "","^[0-9a-f]{64}$"),
                "CURRENT_AUTHORITATIVE_HOUSE_RECEIPT_REQUIRED");
            Require(preview != null && preview.status == "preview_only" && preview.houses != null && preview.houses.Length == 83 &&
                preview.revision == AarisBattleRoyaleHouseGeometry.Revision &&
                Regex.IsMatch(preview.previewFingerprint ?? "","^[0-9a-f]{64}$"),"FRESH_CANDIDATE_PREVIEW_REQUIRED");
            report.previewFingerprint = preview.previewFingerprint; report.sourceFingerprint = preview.sourceFingerprint;
            Require(previous.houses.Select(h => h.scene + "/" + h.name).OrderBy(x => x,StringComparer.Ordinal)
                .SequenceEqual(preview.houses.Select(h => h.scene + "/" + h.name).OrderBy(x => x,StringComparer.Ordinal)),
                "CURRENT_AND_PREVIEW_HOUSE_IDENTITIES_DIFFER");
            PinAndValidateInputs();
            report.status = "running"; report.previewFingerprint = preview.previewFingerprint;
            report.sourceFingerprint = preview.sourceFingerprint; report.expectedHouses = preview.houses.Length;
            report.inputs = pinned.OrderBy(p => p.Key,StringComparer.Ordinal).Select(p => new InputFile { path = p.Key, sha256 = p.Value }).ToArray();
            report.inputsFingerprint = HashText(string.Join("\n",report.inputs.Select(p => p.path + "\t" + p.sha256)));
            busy = true; Save();
        }
        static void Tick()
        {
            if (!busy)
            {
                if (EditorApplication.timeSinceStartup < nextPoll) return;
                nextPoll = EditorApplication.timeSinceStartup + .5;
                if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
                File.Delete(Request);
                try { Begin(); }
                catch (Exception error) { Debug.LogError("HOUSE_DESIGN_PRESERVATION_START_FAILED: " + error.Message); }
                return;
            }
            try
            {
                Require(!EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode,
                    "EDITOR_STATE_CHANGED_DURING_PARITY");
                Require(EditorApplication.timeSinceStartup - started < 1800, "BOUNDED_PARITY_DEADLINE_REACHED");
                Require(SceneState() == sceneBefore, "SCENE_STATE_CHANGED_DURING_PARITY");
                if (index >= preview.houses.Length) { Finish("passed", "ALL_IDENTITIES_FOOTPRINTS_STAIRS_AND_ROUTE_POINTS_PRESERVED"); return; }
                var house = preview.houses[index];
                var old = previous.houses.Single(h => h.scene == house.scene && h.name == house.name);
                Require(house.specification != null && old.colliderId == house.colliderId,"HOUSE_SOURCE_IDENTITY_CHANGED");
                Require(GlobalObjectId.TryParse(old.colliderId,out GlobalObjectId id),"INVALID_PERSISTENT_COLLIDER_ID");
                var collider = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as MeshCollider;
                Require(collider != null && collider.sharedMesh != null && collider.gameObject.scene.path == MainScene,
                    "SAVED_PERSISTENT_COLLIDER_NOT_LOADED");
                Require(SameNativePose(collider.transform,house),"LIVE_COLLIDER_POSE_DIFFERS_FROM_PREVIEW " + house.name);
                string oldMeshPath = AssetDatabase.GetAssetPath(collider.sharedMesh);
                string expected = AarisArchitectureMaterials.Root + "/Geometry_" + previous.previewFingerprint.Substring(0,12) +
                    "/" + old.style + "_" + old.geometryKey;
                Require(oldMeshPath == expected + "_Collision.asset", "SAVED_COLLIDER_RECEIPT_PATH_MISMATCH");
                var cover = collider.GetComponent<AarisArchitecturalCover>();
                var traversal = collider.GetComponent<AarisArchitecturalTraversal>();
                Require(cover != null && traversal != null,"SAVED_COVER_OR_ROUTE_COMPONENT_MISSING");
                report.activeHouse = house.name;
                AarisBattleRoyaleHouseGeometry.Result candidate = null;
                try
                {
                    candidate = AarisBattleRoyaleHouseGeometry.Build(house.specification);
                    var result = new CheckResult { house = house.name, scene = house.scene, style = house.style, variant = house.specification.variant,
                        colliderId = house.colliderId, savedCollisionHash = AarisArchitectureAmbientVisibility.Fingerprint(collider.sharedMesh,true),
                        candidateCollisionHash = AarisArchitectureAmbientVisibility.Fingerprint(candidate.collision,true) };
                    checks.Add(result);
                    result.nativeColliderPoseMatches = true;
                    result.collisionChanged = result.savedCollisionHash != result.candidateCollisionHash;
                    Require(old.name == house.name && old.scene == house.scene && old.style == house.style && old.floors == house.floors &&
                        old.sourceMesh == house.sourceMesh && old.position.Equals(house.position) && old.rotation.Equals(house.rotation) &&
                        old.scale.Equals(house.scale) && SameFootprint(old.specification,house.specification),"HOUSE_IDENTITY_OR_FOOTPRINT_CHANGED " + house.name);
                    result.coreFootprintAndPlacementEqual = true;
                    var shapes = new SerializedObject(cover).FindProperty("shapes");
                    Require(shapes != null && shapes.arraySize > 0 && candidate.solids.Length <= 192,"COVER_SHAPE_DATA_MISSING " + house.name);
                    var savedSolids = new List<AarisBattleRoyaleHouseGeometry.Solid>();
                    for (int s = 0; s < shapes.arraySize; s++)
                    {
                        var saved = shapes.GetArrayElementAtIndex(s);
                        savedSolids.Add(new AarisBattleRoyaleHouseGeometry.Solid { center = saved.FindPropertyRelative("center").vector3Value,
                            size = saved.FindPropertyRelative("size").vector3Value, rotation = saved.FindPropertyRelative("rotation").quaternionValue });
                    }
                    Require(old.stairs != null && old.stairs.Length == candidate.stairs.Length,"STAIR_COUNT_CHANGED " + house.name);
                    for (int s = 0; s < candidate.stairs.Length; s++)
                        Require(JsonUtility.ToJson(old.stairs[s]) == JsonUtility.ToJson(candidate.stairs[s]),"STAIR_RECIPE_CHANGED " + house.name + "/" + s);
                    result.preservedSupportingSolids = VerifySavedSupports(savedSolids,candidate,house.specification,house.name);
                    result.stairGeometryEqual = true;
                    var routes = new SerializedObject(traversal).FindProperty("routes");
                    Require(routes != null && routes.arraySize == candidate.traversalRoutes.Length,"ROUTE_COUNT_CHANGED " + house.name);
                    for (int r = 0; r < routes.arraySize; r++)
                    {
                        var saved = routes.GetArrayElementAtIndex(r); var made = candidate.traversalRoutes[r];
                        var points = saved.FindPropertyRelative("points");
                        Require(saved.FindPropertyRelative("kind").stringValue == made.kind && points.arraySize == made.points.Length,
                            "ROUTE_METADATA_CHANGED " + house.name + "/" + r);
                        bool entry = made.kind == "front_entry" || made.kind == "back_entry";
                        float expectedWidth = entry ? AarisBattleRoyaleHouseGeometry.DoorWidth / house.specification.scale :
                            saved.FindPropertyRelative("clearWidth").floatValue;
                        Require(expectedWidth.Equals(made.clearWidth),"ROUTE_WIDTH_OUTSIDE_APPROVED_DESIGN " + house.name + "/" + r);
                        if (entry && !saved.FindPropertyRelative("clearWidth").floatValue.Equals(made.clearWidth)) result.changedEntryWidths++;
                        for (int p = 0; p < points.arraySize; p++) Require(points.GetArrayElementAtIndex(p).vector3Value.Equals(made.points[p]),
                            "ROUTE_POINT_CHANGED " + house.name + "/" + r + "/" + p);
                        result.checkedRoutes++;
                    }
                    result.routePointsEqual = true;
                    Require(house.vaultLinks != null && house.vaultLinks.Length <= 2,"INVALID_CANDIDATE_VAULT_LINKS " + house.name);
                    result.oldVaultLinks = traversal.VaultLinkCount; result.candidateVaultLinks = house.vaultLinks.Length;
                    for (int v = 0; v < house.vaultLinks.Length; v++)
                    {
                        var link = house.vaultLinks[v];
                        Require(candidate.apertures.Any(a => a.kind == "window" && a.center.Equals(link.openingCenter) &&
                            a.size.Equals(link.openingSize) && a.rotation.Equals(link.openingRotation)),"VAULT_APERTURE_MISMATCH " + house.name);
                    }
                    ValidateApertures(candidate,house);
                    result.apertureDesignValid = true;
                    int[] oldTriangles = new int[3];
                    for (int l = 0; l < 3; l++)
                    {
                        Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(expected + "_LOD" + l + ".asset");
                        Require(mesh != null,"SAVED_VISUAL_LOD_MISSING");
                        for (int s = 0; s < mesh.subMeshCount; s++) oldTriangles[l] += (int)mesh.GetIndexCount(s)/3;
                    }
                    result.savedLodTriangles = oldTriangles; result.candidateLodTriangles = candidate.triangles;
                    Require(candidate.triangles[0] <= 8000 && candidate.triangles[1] <= 3000 && candidate.triangles[2] <= 1200,
                        "UNCHANGED_MOBILE_GEOMETRY_BUDGET_EXCEEDED " + house.name);
                }
                finally { AarisBattleRoyaleHouseGeometry.Destroy(candidate); }
                index++; report.completedHouses++; Save();
            }
            catch (Exception error) { Finish("failed", error.GetBaseException().Message); }
        }
        static string[] ScenePaths()
        {
            string[] chunks = Directory.GetFiles(ChunkFolder,"*.unity").Where(p =>
                Regex.IsMatch(Path.GetFileName(p),"^Aaris_(District_[A-Za-z]+|ForestLookout)_Detail\\.unity$"))
                .Select(p => p.Replace('\\','/')).OrderBy(p => p,StringComparer.Ordinal).ToArray();
            Require(chunks.Length == 13,"EXPECTED_THIRTEEN_DETAIL_SCENES");
            return new[] { MainScene }.Concat(chunks).OrderBy(p => p,StringComparer.Ordinal).ToArray();
        }
        static void Pin(string path)
        {
            if (pinned.ContainsKey(path)) return;
            Require(File.Exists(path),"PINNED_INPUT_MISSING " + path);
            pinned.Add(path,HashFile(path));
        }
        static void PinAndValidateInputs()
        {
            string[] scenes = ScenePaths();
            Require(preview.sourceFiles != null && preview.sourceFiles.Length == 14 &&
                preview.sourceFiles.Select(f => f.path).OrderBy(p => p,StringComparer.Ordinal).SequenceEqual(scenes),
                "PREVIEW_SOURCE_SCENE_SET_DIFFERS");
            foreach (string path in scenes) { Pin(path); Pin(path + ".meta"); }
            foreach (var source in preview.sourceFiles)
                Require(source.sha256 == pinned[source.path],"PREVIEW_SOURCE_SCENE_BYTES_CHANGED " + source.path);
            string sourceFingerprint = HashText(string.Join("\n",scenes.Select(p => p + "\t" + pinned[p])));
            Require(sourceFingerprint == preview.sourceFingerprint,"PREVIEW_SOURCE_FINGERPRINT_MISMATCH");
            foreach (string path in AuthoringCode.Concat(new[] {
                "Assets/AarisWorld/Editor/AarisHouseDesignPreservationQA.cs",
                "Assets/AarisWorld/Editor/AarisHouseTraversalQA.cs",
                "Assets/AarisWorld/Editor/AarisArchitectureMaterials.cs",
                "Assets/AarisWorld/Scripts/AarisArchitecturalCover.cs" }))
            { Pin(path); Pin(path + ".meta"); }
            foreach (var house in preview.houses)
            {
                Require(house.specification != null && house.geometryKey == HashText(JsonUtility.ToJson(house.specification) +
                    AarisBattleRoyaleHouseGeometry.Revision).Substring(0,20),"PREVIEW_GEOMETRY_KEY_MISMATCH " + house.name);
            }
            string candidateFingerprint = HashText(preview.sourceFingerprint + "\n" +
                JsonUtility.ToJson(new PreviewRows { houses = preview.houses, foundationMargins = preview.foundationMargins }) + "\n" +
                string.Concat(AuthoringCode.Select(p => pinned[p])));
            Require(candidateFingerprint == preview.previewFingerprint,"PREVIEW_CANDIDATE_CODE_OR_ROWS_CHANGED");
            foreach (var house in previous.houses)
            {
                Require(AarisBattleRoyaleHouseGeometry.Styles.Contains(house.style) && Regex.IsMatch(house.geometryKey ?? "","^[0-9a-f]{20}$"),
                    "INVALID_SAVED_GEOMETRY_LINEAGE " + house.name);
                string prefix = AarisArchitectureMaterials.Root + "/Geometry_" + previous.previewFingerprint.Substring(0,12) +
                    "/" + house.style + "_" + house.geometryKey;
                foreach (string suffix in new[] { "_Collision.asset", "_LOD0.asset", "_LOD1.asset", "_LOD2.asset" })
                { Pin(prefix+suffix); Pin(prefix+suffix+".meta"); }
            }
            Require(InputsMatch(out string changed),"INPUT_CHANGED_DURING_START " + changed);
        }
        static bool InputsMatch(out string changed)
        {
            changed = "";
            try
            {
                foreach (var input in pinned)
                    if (!File.Exists(input.Key) || HashFile(input.Key) != input.Value) { changed = input.Key; return false; }
                return pinned.Count > 0;
            }
            catch (Exception) { changed = "INPUT_REHASH_FAILED"; return false; }
        }
        static string HashFile(string path)
        {
            using (var sha = SHA256.Create()) using (var input = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }
        static string HashText(string text)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();
        }
        static bool SameNativePose(Transform value, AarisBattleRoyaleHouseBaker.House house)
        {
            return Vector3.Distance(value.position,house.position) < .001f && Quaternion.Angle(value.rotation,house.rotation) < .01f &&
                Vector3.Distance(value.lossyScale,house.scale) < .001f;
        }
        static bool SameFootprint(AarisBattleRoyaleHouseGeometry.Specification a, AarisBattleRoyaleHouseGeometry.Specification b)
        {
            return a != null && b != null && a.style == b.style && a.width.Equals(b.width) && a.depth.Equals(b.depth) &&
                a.scale.Equals(b.scale) && a.localOrigin.Equals(b.localOrigin) && a.frontGround.Equals(b.frontGround) &&
                a.backGround.Equals(b.backGround) && a.stairGround.Equals(b.stairGround);
        }
        static bool SameSolid(AarisBattleRoyaleHouseGeometry.Solid a, AarisBattleRoyaleHouseGeometry.Solid b)
        { return a.center.Equals(b.center) && a.size.Equals(b.size) && a.rotation.Equals(b.rotation); }
        static int VerifySavedSupports(List<AarisBattleRoyaleHouseGeometry.Solid> saved,
            AarisBattleRoyaleHouseGeometry.Result candidate, AarisBattleRoyaleHouseGeometry.Specification spec, string name)
        {
            var retained = new HashSet<int>();
            foreach (var stair in candidate.stairs)
            {
                Vector3 from = stair.points[0], to = stair.points[stair.points.Length-1];
                Quaternion rotation = Quaternion.LookRotation(to-from,Vector3.up);
                Vector3 centre = (from+to)*.5f - rotation*Vector3.up*(.07f/spec.scale);
                int index = saved.FindIndex(s => Vector3.Distance(s.center,centre)*spec.scale < .001f &&
                    Mathf.Abs(s.size.x*spec.scale-stair.clearWidth) < .001f && Mathf.Abs(s.size.y*spec.scale-.14f) < .001f &&
                    Mathf.Abs(s.size.z*spec.scale-((to-from).magnitude*spec.scale+.04f)) < .001f);
                Require(index >= 0,"SAVED_STAIR_RAMP_NOT_IDENTIFIED " + name + "/" + stair.kind);
                Require(candidate.solids.Any(s => SameSolid(s,saved[index])),"SAVED_STAIR_RAMP_SOLID_CHANGED " + name + "/" + stair.kind);
                retained.Add(index);
            }
            // Read real saved analytic solids. Identify walkable floor, apron
            // and landing support at every route vertex, then require its complete
            // centre/size/rotation to remain byte-equivalent in the new recipe.
            for (int i = 0; i < saved.Count; i++)
            {
                var solid = saved[i];
                if (Vector3.Dot(solid.rotation*Vector3.up,Vector3.up) < Mathf.Cos(32f*Mathf.Deg2Rad)-.00001f) continue;
                foreach (var route in candidate.traversalRoutes)
                foreach (Vector3 point in route.points)
                {
                    Vector3 p = Quaternion.Inverse(solid.rotation)*(point-solid.center);
                    if (Mathf.Abs(p.y-solid.size.y*.5f)*spec.scale > .025f ||
                        Mathf.Abs(p.x) >= solid.size.x*.5f-.001f || Mathf.Abs(p.z) >= solid.size.z*.5f-.001f) continue;
                    Require(candidate.solids.Any(s => SameSolid(s,solid)),"SAVED_FLOOR_OR_LANDING_SOLID_CHANGED " + name + "/" + i);
                    retained.Add(i);
                }
            }
            Require(retained.Count >= candidate.stairs.Length+1,"INSUFFICIENT_SAVED_SUPPORT_EVIDENCE " + name);
            return retained.Count;
        }
        static void ValidateApertures(AarisBattleRoyaleHouseGeometry.Result candidate, AarisBattleRoyaleHouseBaker.House house)
        {
            Require(house.apertures != null && house.apertures.Length == candidate.apertures.Length,"PREVIEW_APERTURE_COUNT_CHANGED " + house.name);
            float scale = house.specification.scale;
            int entries = 0;
            for (int i = 0; i < candidate.apertures.Length; i++)
            {
                var a = candidate.apertures[i]; var p = house.apertures[i];
                Require(a.kind == p.kind && a.center.Equals(p.center) && a.size.Equals(p.size) && a.rotation.Equals(p.rotation),
                    "PREVIEW_APERTURE_RECIPE_CHANGED " + house.name + "/" + i);
                float width = a.size.x*scale, height = a.size.y*scale;
                bool ok;
                switch (a.kind)
                {
                    case "doorway": entries++; goto case "balcony_exit";
                    case "balcony_exit": ok = Mathf.Abs(width-1.28f)<.001f && Mathf.Abs(height-2.25f)<.001f; break;
                    case "interior_passage": ok = Mathf.Abs(width-1.35f)<.001f && Mathf.Abs(height-2.25f)<.001f; break;
                    case "window":
                        float bottom = (a.center.y-a.size.y*.5f-house.specification.localOrigin.y)*scale;
                        float floor = Mathf.Round((bottom-.70f)/3.1f)*3.1f;
                        ok = (Mathf.Abs(width-1.40f)<.001f || Mathf.Abs(width-1.50f)<.001f) &&
                            Mathf.Abs(height-2.10f)<.001f && Mathf.Abs(bottom-floor-.70f)<.001f;
                        break;
                    case "stair_exit": case "roof_exit": ok = Mathf.Abs(width-1.72f)<.001f && Mathf.Abs(height-2.70f)<.001f; break;
                    case "ruin_breach": ok = Mathf.Abs(width-1.90f)<.001f && Mathf.Abs(height-3.10f)<.001f; break;
                    default: ok = false; break;
                }
                Require(ok,"DOMESTIC_OR_SPECIAL_APERTURE_CONTRACT_FAILED " + house.name + "/" + i);
            }
            Require(entries == 2,"TWO_GROUND_EXITS_NOT_PRESERVED " + house.name);
        }
        static string SceneState()
        {
            var value = new System.Text.StringBuilder(); value.Append(SceneManager.GetActiveScene().handle).Append('|').Append(SceneManager.sceneCount);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            { Scene s = SceneManager.GetSceneAt(i); value.Append('|').Append(s.handle).Append(':').Append(s.path).Append(':').Append(s.rootCount).Append(':').Append(s.isDirty); }
            return value.ToString();
        }
        static void Interrupt() { if (busy) Finish("failed", "EDITOR_RELOAD_OR_QUIT_INTERRUPTED_PARITY"); }
        static void Finish(string status, string reason)
        {
            report.sceneStateUnchanged = SceneState() == sceneBefore; report.status = status; report.reason = reason;
            report.completedUtc = DateTime.UtcNow.ToString("o");
            if (!report.sceneStateUnchanged) { report.status = "failed"; report.reason += ";SCENE_STATE_CHANGED"; }
            report.pinnedInputsUnchanged = InputsMatch(out string changed);
            if (!report.pinnedInputsUnchanged) { report.status = "failed"; report.reason += ";INPUT_BYTES_CHANGED " + changed; }
            if (report.status == "passed")
            {
                try
                {
                    Require(ScenePaths().SequenceEqual(preview.sourceFiles.Select(f => f.path).OrderBy(p => p,StringComparer.Ordinal)),
                        "SAVED_SCENE_SET_CHANGED_DURING_SCAN");
                    foreach (var check in checks)
                    {
                        var house = preview.houses.Single(h => h.name == check.house && h.scene == check.scene);
                        Require(GlobalObjectId.TryParse(check.colliderId,out GlobalObjectId id),"FINAL_COLLIDER_ID_INVALID");
                        var collider = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as MeshCollider;
                        Require(collider != null && SameNativePose(collider.transform,house) && collider.sharedMesh != null &&
                            AarisArchitectureAmbientVisibility.Fingerprint(collider.sharedMesh,true) == check.savedCollisionHash,
                            "LIVE_COLLIDER_CHANGED_DURING_SCAN " + check.house);
                    }
                }
                catch (Exception error) { report.status = "failed"; report.reason += ";" + error.GetBaseException().Message; }
            }
            if (report.inputs == null)
                report.inputs = pinned.OrderBy(p => p.Key,StringComparer.Ordinal).Select(p => new InputFile { path = p.Key, sha256 = p.Value }).ToArray();
            busy = false; Save();
            if (report.status == "passed") Debug.Log("HOUSE_DESIGN_PRESERVATION_PASS houses=" + report.completedHouses);
            else Debug.LogError("HOUSE_DESIGN_PRESERVATION_FAIL " + report.reason);
        }
        static void RejectStart(string reason)
        {
            string runId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ") + "_rejected_" + Guid.NewGuid().ToString("N").Substring(0,8);
            string target = Folder + "/" + runId; Directory.CreateDirectory(target);
            var rejected = new Report { status = "failed", runId = runId, reason = reason, startedUtc = DateTime.UtcNow.ToString("o"),
                completedUtc = DateTime.UtcNow.ToString("o"), unityVersion = Application.unityVersion,
                candidateRevision = AarisBattleRoyaleHouseGeometry.Revision, checks = Array.Empty<CheckResult>(), inputs = Array.Empty<InputFile>() };
            File.WriteAllText(target + "/report.json",JsonUtility.ToJson(rejected,true)); WriteLatest(target);
            Debug.LogError("HOUSE_DESIGN_PRESERVATION_START_FAILED " + reason);
        }
        static void WriteLatest(string target) { File.WriteAllText(Folder + "/latest-report-path.txt",target + "/report.json\n"); }
        static void Save() { report.checks = checks.ToArray(); File.WriteAllText(directory + "/report.json", JsonUtility.ToJson(report,true)); }
        static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
    }
}
#endif
