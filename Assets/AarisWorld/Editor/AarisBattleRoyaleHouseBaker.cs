#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Reauthors the 83 saved residential roots without replacing roots, collider components,
    /// obstacle references, district chunks or original imported assets. Preview never saves.
    /// Apply requires a matching reviewed native capture of its saved input version, fresh preview,
    /// clean loaded scenes and a private backup. It never resets Git or deletes previous assets.
    /// </summary>
    public static class AarisBattleRoyaleHouseBaker
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string ChunkFolder = "Assets/AarisWorld/Scenes/Chunks";
        const string AssetFolder = "Assets/AarisWorld/Generated/BattleRoyaleHomes";
        const string WorkFolder = "/tmp/aaris-world-upgrade";
        const string PreviewFile = WorkFolder + "/house-preview.json";
        const string RequestFile = WorkFolder + "/house-apply-request.json";
        const string ReceiptFile = WorkFolder + "/house-apply-receipt.json";
        const string DurableReceiptFile = AssetFolder + "/AuthoringManifest.json";
        const string OpenMeshGuid = "54220d323b5b8c210a866d77e95144b7";
        static readonly string[] HouseTypes = { "a_frame_cabin", "bungalow_house", "pitched_roof_cottage", "detached_two_storey_house", "garage_apartment", "two_bedroom_garage_house", "row_three_townhouses" };
        static readonly Regex ChunkName = new Regex("^Aaris_(District_[A-Za-z]+|ForestLookout)_Detail\\.unity$");

        [Serializable] public sealed class SourceFile { public string path, sha256; }
        [Serializable] public sealed class House
        {
            public string name, scene, style, sourceMesh, colliderId, geometryKey;
            public int floors, solidBoxes, exits;
            public Vector3 position, scale, sourceWorldSize, targetWorldSize;
            public Quaternion rotation;
            public Bounds sourceLocalBounds, targetLocalBounds;
            public AarisBattleRoyaleHouseGeometry.Specification specification;
            public int[] triangles;
            public AarisBattleRoyaleHouseGeometry.Aperture[] apertures;
            public AarisBattleRoyaleHouseGeometry.StairRoute[] stairs;
            public AarisBattleRoyaleHouseGeometry.TraversalRoute[] traversalRoutes;
            public AarisArchitecturalTraversal.VaultLink[] vaultLinks;
            public string vaultReport;
        }
        [Serializable] public sealed class Manifest
        {
            public string status, revision, createdUtc, sourceFingerprint, previewFingerprint, backupFolder;
            // The reviewed input to this Apply; not visual approval of the output.
            public string reviewedSourceReport, reviewedSourcePhase;
            public string evidenceScope = "Offline geometry authoring only; Unity screenshots, traversal, shader validation and target-device performance require separate review.";
            public int residentialRoots, singleStorey, twoStorey, detailScenes, uniqueGeometry;
            public SourceFile[] sourceFiles;
            public House[] houses;
            public AarisArchitectureFoundationMargins.Evidence foundationMargins;
        }
        [Serializable] public sealed class ApplyRequest
        {
            // Keep the existing request contract. "Before" means before THIS revision:
            // original phase=before, or a fully verified current phase=after capture.
            // Both booleans attest review of that exact report, never an older baseline.
            public string beforeReport, previewFingerprint;
            public bool principalReviewedBefore, criticReviewedBefore;
        }
        [Serializable] sealed class BeforeReceipt
        {
            public string status, phase, sourceFingerprint, outputDirectory;
            public int completedFrames, plannedFrames, invalidFrames, observedErrors, observedShaderErrors, observedCSharpErrors;
            public bool sourceSceneBytesUnchanged;
            public Frame[] frames;
        }
        [Serializable] sealed class Frame { public string file, sha256, validation; public int pngBytes; }
        sealed class Entry
        {
            internal GameObject root;
            internal MeshFilter[] filters;
            internal MeshRenderer[] renderers;
            internal MeshFilter farFilter;
            internal MeshRenderer farRenderer;
            internal MeshCollider collider;
            internal House row;
        }
        sealed class Context : IDisposable
        {
            internal Scene main;
            internal readonly List<Scene> opened = new List<Scene>();
            internal readonly List<Entry> entries = new List<Entry>();
            internal readonly Scene previous;
            internal Context() { previous = SceneManager.GetActiveScene(); }
            public void Dispose()
            {
                // Never discard an unsaved result after an interrupted Apply; leave it for diagnosis.
                for (int i = opened.Count - 1; i >= 0; i--)
                    if (opened[i].IsValid() && opened[i].isLoaded && !opened[i].isDirty) EditorSceneManager.CloseScene(opened[i],true);
                if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
            }
        }
        static void Require(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("AARIS_HOUSE_BAKE_UNSAFE: " + reason); }
        static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        static string Hash(byte[] bytes)
        {
            using (var digest = SHA256.Create()) return BitConverter.ToString(digest.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        static string FileHash(string path) { return Hash(File.ReadAllBytes(path)); }
        internal static Manifest PreviousReceipt()
        {
            // A present failed/interrupted private receipt remains authoritative.
            // Never hide it behind an older successful checkpoint. The durable
            // recipe is used only when ephemeral session storage is absent;
            // every existing Inspect identity/provenance gate still runs.
            string path = File.Exists(ReceiptFile) ? ReceiptFile : DurableReceiptFile;
            return File.Exists(path) ? JsonUtility.FromJson<Manifest>(File.ReadAllText(path)) : null;
        }
        static void WriteAtomic(string path, string contents)
        {
            string absolute = Path.GetFullPath(path);
            string parent = Path.GetDirectoryName(absolute);
            Directory.CreateDirectory(parent);
            // A hidden sibling keeps the rename on one filesystem and prevents
            // Unity from importing an incomplete temporary JSON asset.
            string temporary = Path.Combine(parent,"." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(contents);
                using (var file = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                { file.Write(bytes,0,bytes.Length); file.Flush(true); }
                if (File.Exists(absolute)) File.Replace(temporary,absolute,null);
                else File.Move(temporary,absolute);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        static void WriteSuccessfulReceipt(Manifest manifest)
        {
            Require(manifest.status == "authored_pending_native_visual_and_traversal_review", "only a saved authoring result may become a durable recipe");
            string metaPath = DurableReceiptFile + ".meta", originalGuid = null;
            if (File.Exists(metaPath))
            {
                Match match = Regex.Match(File.ReadAllText(metaPath),@"(?m)^guid:\s*([0-9a-f]{32})\s*$");
                Require(match.Success,"existing authoring manifest metadata is invalid"); originalGuid = match.Groups[1].Value;
            }
            string json = JsonUtility.ToJson(manifest,true);
            WriteAtomic(ReceiptFile,json);
            WriteAtomic(DurableReceiptFile,json);
            AssetDatabase.ImportAsset(DurableReceiptFile,ImportAssetOptions.ForceSynchronousImport);
            string guid = AssetDatabase.AssetPathToGUID(DurableReceiptFile);
            Require(!string.IsNullOrEmpty(guid) && (originalGuid == null || guid == originalGuid),
                "authoring manifest import changed its existing metadata GUID");
            Require(FileHash(ReceiptFile) == FileHash(DurableReceiptFile),"durable authoring manifest bytes differ from saved receipt");
        }
        static string[] ScenePaths()
        {
            var chunks = Directory.GetFiles(ChunkFolder,"*.unity").Where(p => ChunkName.IsMatch(Path.GetFileName(p))).Select(p => p.Replace('\\','/')).OrderBy(p => p,StringComparer.Ordinal).ToArray();
            Require(chunks.Length == 13,"expected exactly 13 existing additive detail scenes");
            return new[] { MainScene }.Concat(chunks).OrderBy(p => p,StringComparer.Ordinal).ToArray();
        }
        static SourceFile[] Sources() { return ScenePaths().Select(p => new SourceFile { path = p, sha256 = FileHash(p) }).ToArray(); }
        static string SourceFingerprint(SourceFile[] files)
        { return Hash(Encoding.UTF8.GetBytes(string.Join("\n",files.OrderBy(f => f.path,StringComparer.Ordinal).Select(f => f.path + "\t" + f.sha256)))); }
        static uint StableHash(string value)
        { unchecked { uint hash = 2166136261; foreach (char c in value) { hash ^= c; hash *= 16777619; } return hash; } }
        static int UpperFloorPriority(Entry entry)
        {
            // Retain the settlement's architectural roles. A narrow forest cabin
            // should not gain a second floor while its neighboring townhouse loses one.
            string name = entry.row.name;
            if (name.Contains("_TownHall_")) return 600;
            if (name.Contains("_detached_two_storey_house_")) return 550;
            if (name.Contains("_garage_apartment_")) return 500;
            if (name.Contains("_row_three_townhouses_")) return 450;
            if (name.Contains("_OpenDetached_")) return 400;
            if (name.Contains("_two_bedroom_garage_house_")) return 300;
            if (name.Contains("_bungalow_house_")) return 150;
            if (name.Contains("_pitched_roof_cottage_")) return 100;
            return 0;
        }
        static HashSet<Entry> SelectUpperFloors(List<Entry> entries)
        {
            // Hamilton allocation keeps the exact 33/83 balance, spread across
            // districts instead of letting one random district dominate high ground.
            var districts = entries.GroupBy(e => e.row.scene)
                .OrderBy(g => g.Key,StringComparer.Ordinal).ToArray();
            var quotas = districts.ToDictionary(g => g.Key,g => g.Count()*33/83);
            int remaining = 33-quotas.Values.Sum();
            foreach (var district in districts.OrderByDescending(g => g.Count()*33%83)
                .ThenBy(g => g.Key,StringComparer.Ordinal).Take(remaining)) quotas[district.Key]++;
            var chosen = new HashSet<Entry>();
            foreach (var district in districts)
                foreach (Entry entry in district.OrderByDescending(UpperFloorPriority)
                    .ThenByDescending(e => e.row.sourceLocalBounds.size.x*e.row.sourceLocalBounds.size.z*Mathf.Abs(e.row.scale.x*e.row.scale.z))
                    .ThenBy(e => StableHash(e.row.scene+"/"+e.row.name))
                    .ThenBy(e => e.row.name,StringComparer.Ordinal).Take(quotas[district.Key])) chosen.Add(entry);
            Require(chosen.Count == 33,"district floor allocation must keep 33 two-storey homes");
            return chosen;
        }
        static int[] SingleStoreyCandidates(Entry entry)
        {
            string name = entry.row.name;
            // Original roles constrain silhouette/material families. Neighbor
            // variation may choose only within the appropriate family.
            if (name.Contains("_a_frame_cabin_")) return new[] { 2 }; // ForestCabin, including timber surfaces.
            if (name.Contains("_pitched_roof_cottage_")) return new[] { 1, 4 };
            if (name.Contains("_bungalow_house_")) return new[] { 4, 1, 0 };
            if (name.Contains("_two_bedroom_garage_house_")) return new[] { 1, 4, 0 };
            if (name.Contains("_OpenDetached_") || AssetDatabase.AssetPathToGUID(entry.row.sourceMesh) == OpenMeshGuid)
                return new[] { 0, 3, 1, 4 }; // Courtyard/ruined variety belongs to the detached compounds.
            return new[] { 1, 4, 0 }; // Remaining low-rise residential roles retain house silhouettes.
        }
        static void CleanScenes()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode,"must run outside Play Mode");
            for (int i = 0; i < SceneManager.sceneCount; i++) Require(!SceneManager.GetSceneAt(i).isDirty,"loaded scene has unsaved changes: " + SceneManager.GetSceneAt(i).path);
        }
        static Scene Open(Context context, string path)
        {
            Scene scene = SceneManager.GetSceneByPath(path);
            if (scene.IsValid() && scene.isLoaded) return scene;
            scene = EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
            context.opened.Add(scene); return scene;
        }
        static bool Residential(GameObject root)
        {
            foreach (string type in HouseTypes) if (Regex.IsMatch(root.name,"_" + type + @"_\d{2}$")) return true;
            if (root.name.Contains("_OpenDetached_") || root.name.EndsWith("_TownHall_01",StringComparison.Ordinal)) return true;
            var filter = root.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh != null && AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(filter.sharedMesh)) == OpenMeshGuid;
        }
        static bool SamePose(Transform a, Transform b)
        { return Vector3.Distance(a.position,b.position) < .001f && Quaternion.Angle(a.rotation,b.rotation) < .01f && Vector3.Distance(a.lossyScale,b.lossyScale) < .001f; }
        static Bounds WorldBounds(Transform transform, Bounds local)
        {
            Bounds result = new Bounds(transform.TransformPoint(local.center),Vector3.zero);
            for (int i = 0; i < 8; i++) result.Encapsulate(transform.TransformPoint(local.center + Vector3.Scale(local.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1))));
            return result;
        }
        static float TerrainHeight(Vector3 point)
        {
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                if (terrain.terrainData == null) continue;
                Vector3 p = point - terrain.transform.position, size = terrain.terrainData.size;
                if (p.x >= 0 && p.z >= 0 && p.x <= size.x && p.z <= size.z) return terrain.SampleHeight(point) + terrain.transform.position.y;
            }
            throw new InvalidOperationException("AARIS_HOUSE_BAKE_UNSAFE: house has no terrain support");
        }
        static Context Inspect()
        {
            CleanScenes();
            var context = new Context();
            try
            {
                context.main = Open(context,MainScene);
                var byName = context.main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true)).GroupBy(t => t.name).ToDictionary(g => g.Key,g => g.ToArray());
                AarisNearbyColliders nearby = context.main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AarisNearbyColliders>(true)).Single();
                var obstacles = new SerializedObject(nearby).FindProperty("obstacles");
                Require(obstacles != null && obstacles.isArray,"persistent obstacle array missing");
                Manifest last = PreviousReceipt();
                foreach (string path in ScenePaths().Where(p => p != MainScene))
                {
                    Scene scene = Open(context,path);
                    foreach (GameObject root in scene.GetRootGameObjects())
                    {
                        if (!Residential(root)) continue;
                        var lod = root.GetComponent<LODGroup>();
                        Require(lod != null && lod.lodCount == 3,"expected authored three-LOD root " + root.name);
                        Require(root.GetComponentsInChildren<Collider>(true).Length == 0,"detail scene unexpectedly owns collision " + root.name);
                        LOD[] levels = lod.GetLODs();
                        var filters = new MeshFilter[3]; var renderers = new MeshRenderer[3];
                        for (int i = 0; i < 3; i++)
                        {
                            Require(levels[i].renderers.Length == 1,"unexpected renderer count " + root.name);
                            renderers[i] = levels[i].renderers[0] as MeshRenderer;
                            Require(renderers[i] != null,"non-mesh house renderer " + root.name);
                            filters[i] = renderers[i].GetComponent<MeshFilter>();
                            Require(filters[i] != null && filters[i].sharedMesh != null,"missing source mesh " + root.name);
                            Require(SamePose(root.transform,filters[i].transform),"LOD local pose differs " + root.name);
                        }
                        // CreateAsset/import can rename Mesh.name to the asset filename.
                        // Only saved asset provenance identifies an already authored home.
                        string assignedPath = AssetDatabase.GetAssetPath(filters[0].sharedMesh);
                        Require(!string.IsNullOrEmpty(assignedPath),"source LOD mesh must be a saved asset " + root.name);
                        bool authored = assignedPath.StartsWith(AssetFolder + "/",StringComparison.Ordinal);
                        House original = authored && last != null && last.houses != null ? last.houses.SingleOrDefault(h => h.name == root.name && h.scene == path) : null;
                        Require(!authored || (original != null && last.status == "authored_pending_native_visual_and_traversal_review" &&
                            last.residentialRoots == 83 && last.detailScenes == 13 && last.houses.Length == 83 &&
                            Regex.IsMatch(last.previewFingerprint ?? "","^[0-9a-f]{64}$") &&
                            Regex.IsMatch(original.geometryKey ?? "","^[0-9a-f]{20}$") &&
                            AarisBattleRoyaleHouseGeometry.Styles.Contains(original.style)),
                            "authored house requires its complete previous receipt " + root.name);
                        string coverName = "__AarisPersistentCover_" + root.name;
                        Require(byName.ContainsKey(coverName) && byName[coverName].Length == 1,"persistent cover not unique " + root.name);
                        MeshCollider collider = byName[coverName][0].GetComponent<MeshCollider>();
                        Require(collider != null && collider.sharedMesh != null && SamePose(root.transform,collider.transform),"persistent collision pose changed " + root.name);
                        int references = 0;
                        for (int i = 0; i < obstacles.arraySize; i++) if (obstacles.GetArrayElementAtIndex(i).objectReferenceValue == collider) references++;
                        Require(references == 1,"obstacle identity is not indexed exactly once " + root.name);
                        var fallback = collider.GetComponent<AarisChunkFallbackVisibility>();
                        Require(fallback != null,"persistent far fallback missing " + root.name);
                        var fallbackData = new SerializedObject(fallback);
                        Require(fallbackData.FindProperty("chunkScenePath").stringValue == path,"fallback chunk mismatch " + root.name);
                        var farRenderer = fallbackData.FindProperty("silhouetteRenderers").GetArrayElementAtIndex(0).objectReferenceValue as MeshRenderer;
                        var farFilter = farRenderer == null ? null : farRenderer.GetComponent<MeshFilter>();
                        Require(farFilter != null && farFilter.sharedMesh == filters[2].sharedMesh && SamePose(farRenderer.transform,renderers[2].transform),"far LOD identity mismatch " + root.name);
                        Vector3 scale = root.transform.lossyScale;
                        Require(scale.x > 0 && Mathf.Abs(scale.x-scale.y) < .001f && Mathf.Abs(scale.x-scale.z) < .001f && Vector3.Dot(root.transform.up,Vector3.up) > .9999f,"unsupported house scale/tilt " + root.name);
                        if (authored)
                        {
                            string previousBase = AssetFolder + "/Geometry_" + last.previewFingerprint.Substring(0,12) +
                                "/" + original.style + "_" + original.geometryKey;
                            for (int i = 0; i < 3; i++)
                                Require(AssetDatabase.GetAssetPath(filters[i].sharedMesh) == previousBase + "_LOD" + i + ".asset",
                                    "saved authored LOD differs from previous receipt " + root.name + "/" + i);
                            Require(AssetDatabase.GetAssetPath(collider.sharedMesh) == previousBase + "_Collision.asset",
                                "saved authored collision differs from previous receipt " + root.name);
                            Require(!string.IsNullOrEmpty(original.sourceMesh) &&
                                !original.sourceMesh.StartsWith(AssetFolder + "/",StringComparison.Ordinal),
                                "previous receipt must retain the original imported source mesh " + root.name);
                        }
                        Mesh sourceMesh = authored ? AssetDatabase.LoadAssetAtPath<Mesh>(original.sourceMesh) : filters[0].sharedMesh;
                        Require(sourceMesh != null,"preserved original source mesh missing " + root.name);
                        Require(!authored || (Vector3.Distance(sourceMesh.bounds.center,original.sourceLocalBounds.center) < .001f &&
                            Vector3.Distance(sourceMesh.bounds.size,original.sourceLocalBounds.size) < .001f),
                            "preserved original source bounds changed " + root.name);
                        string colliderId = GlobalObjectId.GetGlobalObjectIdSlow(collider).ToString();
                        Require(!authored || (original.colliderId == colliderId && Vector3.Distance(original.position,root.transform.position) < .001f && Quaternion.Angle(original.rotation,root.transform.rotation) < .01f && Vector3.Distance(original.scale,scale) < .001f),"authored root or collider identity drifted " + root.name);
                        var row = new House { name = root.name, scene = path, sourceMesh = AssetDatabase.GetAssetPath(sourceMesh), colliderId = colliderId, position = root.transform.position, rotation = root.transform.rotation, scale = scale, sourceLocalBounds = sourceMesh.bounds, sourceWorldSize = WorldBounds(root.transform,sourceMesh.bounds).size };
                        context.entries.Add(new Entry { root = root, filters = filters, renderers = renderers, farRenderer = farRenderer, farFilter = farFilter, collider = collider, row = row });
                    }
                }
                Require(context.entries.Count == 83,"residential root count must remain 83, found " + context.entries.Count);
                context.entries.Sort((a,b) => StringComparer.Ordinal.Compare(a.row.scene + "/" + a.row.name,b.row.scene + "/" + b.row.name));
                var two = SelectUpperFloors(context.entries);
                int doubleIndex = 0;
                var assigned = new List<Entry>();
                foreach (Entry entry in context.entries)
                {
                    Bounds source = entry.row.sourceLocalBounds;
                    float scale = entry.row.scale.x;
                    float width = Mathf.Floor(source.size.x * scale * 20f) / 20f, depth = Mathf.Floor(source.size.z * scale * 20f) / 20f;
                    bool upper = two.Contains(entry);
                    int[] candidates;
                    int preferred;
                    if (upper)
                    {
                        // Preserve the existing upper-floor cycle, footprint filters
                        // and tie order. Single-storey role changes cannot affect its score.
                        candidates = new[] { 5, 6, 7 };
                        preferred = 5 + (doubleIndex++ % 3);
                        if (preferred == 5 && (depth < 8.1f || width < 8.0f)) preferred = 7;
                        if (preferred == 6 && width < 6.9f) preferred = 7;
                        preferred -= 5;
                    }
                    else
                    {
                        candidates = SingleStoreyCandidates(entry);
                        preferred = (int)(StableHash(entry.row.scene + "/" + entry.row.name) % (uint)candidates.Length);
                    }
                    int style = -1;
                    float bestScore = float.MaxValue;
                    for (int offset = 0; offset < candidates.Length; offset++)
                    {
                        int candidate = candidates[(preferred + offset) % candidates.Length];
                        if (((candidate == 0 || candidate == 5) && (depth < 8.1f || width < 8.0f)) || (candidate == 6 && width < 6.9f)) continue;
                        float score = 0;
                        foreach (Entry neighbor in assigned)
                        {
                            if (neighbor.row.specification.style != candidate) continue;
                            float distance = Vector3.Distance(entry.row.position,neighbor.row.position);
                            if (distance < 100f) score += 100f-distance;
                        }
                        if (score < bestScore) { bestScore = score; style = candidate; }
                        if (score == 0) break;
                    }
                    Require(style >= 0,"no footprint-compatible design within original residential role " + entry.row.name);
                    bool external = style == 0 || style == 5;
                    float w = width - .42f - (external ? 1.92f : 0), d = depth - .42f, cx = external ? -.96f : 0;
                    Vector3 centre = entry.root.transform.TransformPoint(new Vector3(source.center.x,0,source.center.z));
                    Vector3 front = centre + entry.root.transform.rotation * new Vector3(cx-w*.215f,0,-d*.5f-1.1f);
                    float backDoor = (style >= 6 ? -1f : 1f)*w*.215f;
                    Vector3 back = centre + entry.root.transform.rotation * new Vector3(cx+backDoor,0,d*.5f+1.1f);
                    float frontY = TerrainHeight(front), backY = TerrainHeight(back);
                    float floorY = Mathf.Max(TerrainHeight(centre),Mathf.Max(frontY,backY)) + .035f;
                    foreach (float x in new[] {-1f,1f})
                        foreach (float z in new[] {-1f,1f})
                            floorY = Mathf.Max(floorY,TerrainHeight(centre + entry.root.transform.rotation*new Vector3(cx+x*w*.5f,0,z*d*.5f))+.035f);
                    Require(floorY-frontY <= .60f && floorY-backY <= .60f,"terrain entry slope requires custom review " + entry.row.name);
                    float stairGround = 0;
                    if (external)
                    {
                        Vector3 stairFoot = centre + entry.root.transform.rotation*AarisBattleRoyaleHouseGeometry.StairFoot(width,depth,style);
                        stairGround = TerrainHeight(stairFoot)+.02f-floorY;
                        Require(stairGround >= -.34f && stairGround <= .25f,"exterior stair terrain clearance requires custom review " + entry.row.name);
                    }
                    Vector3 origin = entry.root.transform.InverseTransformPoint(new Vector3(centre.x,floorY,centre.z));
                    // Appearance varies by persistent house identity, never by
                    // frame timing, Unity Random state or neighboring load order.
                    int variant = (int)(StableHash(entry.row.scene + "/" + entry.row.name) % 6u);
                    var spec = new AarisBattleRoyaleHouseGeometry.Specification { style = style, variant = variant, width = width, depth = depth, scale = scale, localOrigin = origin, frontGround = frontY-floorY, backGround = backY-floorY, stairGround = stairGround };
                    entry.row.style = AarisBattleRoyaleHouseGeometry.Styles[style]; entry.row.floors = style < 5 ? 1 : 2; entry.row.specification = spec;
                    entry.row.geometryKey = Hash(Encoding.UTF8.GetBytes(JsonUtility.ToJson(spec) + AarisBattleRoyaleHouseGeometry.Revision)).Substring(0,20);
                    assigned.Add(entry);
                }
                return context;
            }
            catch { context.Dispose(); throw; }
        }
        static Manifest Prepare(Context context)
        {
            var manifest = new Manifest { status = "preview_only", revision = AarisBattleRoyaleHouseGeometry.Revision, createdUtc = DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture), sourceFiles = Sources(), residentialRoots = context.entries.Count, detailScenes = 13, singleStorey = 50, twoStorey = 33, uniqueGeometry = context.entries.Select(e => e.row.geometryKey).Distinct().Count() };
            manifest.sourceFingerprint = SourceFingerprint(manifest.sourceFiles);
            foreach (Entry entry in context.entries)
            {
                var geometry = AarisBattleRoyaleHouseGeometry.Build(entry.row.specification);
                try
                {
                    ValidateOpenings(entry,geometry);
                    entry.row.targetLocalBounds = geometry.bounds; entry.row.targetWorldSize = WorldBounds(entry.root.transform,geometry.bounds).size;
                    entry.row.triangles = geometry.triangles; entry.row.solidBoxes = geometry.solids.Length;
                    entry.row.apertures = geometry.apertures; entry.row.stairs = geometry.stairs; entry.row.traversalRoutes = geometry.traversalRoutes;
                    entry.row.vaultLinks = AarisArchitecturalVaultBaker.BuildLinks(entry.row.name,
                        entry.root.transform.localToWorldMatrix,entry.row.specification,geometry,out string vaultReport);
                    entry.row.vaultReport = vaultReport;
                    entry.row.exits = geometry.apertures.Count(a => a.kind == "doorway");
                }
                finally { AarisBattleRoyaleHouseGeometry.Destroy(geometry); }
            }
            manifest.houses = context.entries.Select(e => e.row).ToArray();
            manifest.foundationMargins = AarisArchitectureFoundationMargins.Preview(context.main, manifest.houses);
            manifest.previewFingerprint = Hash(Encoding.UTF8.GetBytes(manifest.sourceFingerprint + "\n" +
                JsonUtility.ToJson(new Rows { houses = manifest.houses, foundationMargins = manifest.foundationMargins }) + "\n" + CodeFingerprint()));
            return manifest;
        }
        [Serializable] sealed class Rows
        {
            public House[] houses;
            public AarisArchitectureFoundationMargins.Evidence foundationMargins;
        }
        static string CodeFingerprint()
        {
            return FileHash("Assets/AarisWorld/Editor/AarisBattleRoyaleHouseBaker.cs") + FileHash("Assets/AarisWorld/Editor/AarisBattleRoyaleHouseGeometry.cs")
                + FileHash("Assets/AarisWorld/Editor/AarisArchitectureAmbientVisibility.cs")
                + FileHash("Assets/AarisWorld/Surfaces/AarisWeatheredArchitecture.shader")
                + FileHash("Assets/AarisWorld/Editor/AarisArchitecturalVaultBaker.cs")
                + FileHash("Assets/AarisWorld/Scripts/AarisArchitecturalTraversal.cs")
                + FileHash("Assets/AarisWorld/Editor/AarisArchitectureFoundationMargins.cs");
        }
        static void ValidateOpenings(Entry entry, AarisBattleRoyaleHouseGeometry.Result geometry)
        {
            int groundExits = 0;
            foreach (var opening in geometry.apertures)
            {
                float width = opening.size.x * entry.row.scale.x, height = opening.size.y * entry.row.scale.x;
                // Art proportions are a versioned design contract, independent
                // of stair widths. Native traversal still exercises the full
                // 1.80 m / .31 m capsule and its +/- .30 m shoulder offsets.
                bool domestic = opening.kind == "doorway" || opening.kind == "balcony_exit";
                bool passage = opening.kind == "interior_passage";
                bool window = opening.kind == "window";
                bool stair = opening.kind == "stair_exit" || opening.kind == "roof_exit";
                bool breach = opening.kind == "ruin_breach";
                Require(domestic || passage || window || stair || breach,"unrecognized aperture contract " + entry.row.name);
                float expectedWidth = passage ? AarisBattleRoyaleHouseGeometry.InteriorDoorWidth :
                    domestic ? AarisBattleRoyaleHouseGeometry.DoorWidth : stair ? 1.72f : breach ? 1.90f : 0f;
                float expectedHeight = domestic || passage ? AarisBattleRoyaleHouseGeometry.DoorHeight :
                    window ? AarisBattleRoyaleHouseGeometry.WindowHeight : stair ? 2.70f : AarisBattleRoyaleHouseGeometry.FloorHeight;
                Require((window ? width >= 1.399f && width <= 1.501f : Mathf.Abs(width-expectedWidth) < .001f) &&
                    Mathf.Abs(height-expectedHeight) < .001f,"aperture design dimensions failed " + entry.row.name);
                Require(width + .001f >= .62f + .60f && height + .001f >= 1.80f + .30f,"standing capsule clearance failed " + entry.row.name);
                if (opening.kind == "doorway") groundExits++;
                foreach (float across in new[] { -.40f,0f,.40f })
                    for (int vertical = 0; vertical < 11; vertical++)
                        foreach (float normal in new[] { -.20f,0f,.20f })
                    {
                        float up = -.44f + vertical*.088f;
                        Vector3 point = opening.center + opening.rotation * new Vector3(opening.size.x*across,opening.size.y*up,normal/entry.row.scale.x);
                        foreach (var solid in geometry.solids)
                        {
                            Vector3 local = Quaternion.Inverse(solid.rotation) * (point-solid.center);
                            Vector3 half = solid.size*.5f-Vector3.one*.001f;
                            Require(!(Mathf.Abs(local.x)<half.x && Mathf.Abs(local.y)<half.y && Mathf.Abs(local.z)<half.z),"solid seals aperture " + entry.row.name);
                        }
                    }
            }
            Require(groundExits >= 2,"each house needs two independent walk-through exits " + entry.row.name);
            Require(entry.row.floors == 1 || geometry.stairs.Length >= 1,"two-storey house missing ramp route " + entry.row.name);
            foreach (var route in geometry.stairs)
            {
                for (int sample = 1; sample <= 5; sample++)
                {
                    Vector3 foot = Vector3.Lerp(route.points[0],route.points[route.points.Length-1],sample/6f);
                    Vector3 head = foot + Vector3.up*(1.82f/entry.row.scale.x);
                    foreach (var solid in geometry.solids)
                    {
                        Vector3 local = Quaternion.Inverse(solid.rotation)*(head-solid.center), half = solid.size*.5f-Vector3.one*.015f;
                        Require(!(Mathf.Abs(local.x)<half.x && Mathf.Abs(local.y)<half.y && Mathf.Abs(local.z)<half.z),"stair headroom blocked " + entry.row.name);
                    }
                }
            }
        }
        [MenuItem("Aaris/World/Residential Upgrade/1 Preview Saved Houses")]
        public static void Preview()
        {
            using (var context = Inspect())
            {
                Manifest manifest = Prepare(context);
                Directory.CreateDirectory(WorkFolder); File.WriteAllText(PreviewFile,JsonUtility.ToJson(manifest,true));
                Require(SourceFingerprint(Sources()) == manifest.sourceFingerprint,"preview changed saved source bytes");
                Debug.Log("AARIS_HOUSE_PREVIEW_READY homes=83 single=50 two=33 fingerprint=" + manifest.previewFingerprint);
            }
        }
        static Material[] Materials(int style)
        {
            var materials = new[] { AssetDatabase.LoadAssetAtPath<Material>(AssetFolder+"/Wall.mat"), AssetDatabase.LoadAssetAtPath<Material>(AssetFolder+"/Roof.mat"), AssetDatabase.LoadAssetAtPath<Material>(AssetFolder+"/Trim.mat") };
            if (style == 2)
            {
                Material timber = AssetDatabase.LoadAssetAtPath<Material>(AssetFolder+"/Timber.mat");
                if (timber != null) materials[0] = timber;
            }
            if (style == AarisBattleRoyaleHouseGeometry.BreachedMasonryStyle)
            {
                Material brick = AssetDatabase.LoadAssetAtPath<Material>(AssetFolder+"/Brick.mat");
                materials = new[] { brick, materials[2] };
            }
            Require(materials.All(m => m != null && m.shader != null && m.shader.isSupported),"shared house materials/shader missing or unsupported");
            return materials;
        }
        static string Backup(SourceFile[] source)
        {
            string folder = WorkFolder + "/house-backups/" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ",CultureInfo.InvariantCulture);
            Require(!Directory.Exists(folder),"backup destination already exists");
            foreach (SourceFile item in source)
            {
                string target = Path.Combine(folder,item.path); Directory.CreateDirectory(Path.GetDirectoryName(target)); File.Copy(item.path,target,false);
                Require(FileHash(target) == item.sha256,"backup hash mismatch");
                if (File.Exists(item.path+".meta")) File.Copy(item.path+".meta",target+".meta",false);
            }
            return folder;
        }
        static void EnsureAssetFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\','/'); EnsureAssetFolder(parent);
            AssetDatabase.CreateFolder(parent,Path.GetFileName(folder));
        }
        [MenuItem("Aaris/World/Residential Upgrade/2 Apply Reviewed Saved Houses")]
        public static void Apply()
        {
            Require(File.Exists(RequestFile) && File.Exists(PreviewFile),"review request and fresh preview are required");
            var request = JsonUtility.FromJson<ApplyRequest>(File.ReadAllText(RequestFile));
            Require(request != null && request.principalReviewedBefore && request.criticReviewedBefore,"both reviewers must inspect the exact native pre-revision source images");
            Require(!string.IsNullOrEmpty(request.beforeReport) && File.Exists(request.beforeReport),"native pre-revision source report missing");
            var before = JsonUtility.FromJson<BeforeReceipt>(File.ReadAllText(request.beforeReport));
            // The native survey has one map view, eight house types and two interiors.
            // First Apply uses the original Before. A later Apply may use a clean
            // current After as evidence of its INPUT version. The source fingerprint
            // below must still match the current saved scenes exactly; no receipt,
            // phase label, image, error count or original Before file is rewritten.
            Require(before != null && before.status == "captured" && (before.phase == "before" || before.phase == "after") && before.sourceSceneBytesUnchanged && before.completedFrames >= 11 && before.completedFrames == before.plannedFrames && before.invalidFrames == 0 && before.observedErrors == 0 && before.observedCSharpErrors == 0 && before.observedShaderErrors == 0,"native pre-revision source receipt is incomplete or invalid");
            Require(before.frames != null && before.frames.Length == before.completedFrames,"native pre-revision frame manifest missing");
            foreach (Frame frame in before.frames)
            {
                string path = Path.IsPathRooted(frame.file) ? frame.file : Path.Combine(before.outputDirectory,frame.file);
                Require(File.Exists(path) && new FileInfo(path).Length == frame.pngBytes && FileHash(path) == frame.sha256,"native pre-revision image bytes changed");
            }
            Manifest previous = JsonUtility.FromJson<Manifest>(File.ReadAllText(PreviewFile));
            Require(previous != null && previous.previewFingerprint == request.previewFingerprint,"review request does not name saved Preview");
            using (var context = Inspect())
            {
                Manifest current = Prepare(context);
                Require(current.previewFingerprint == previous.previewFingerprint && current.sourceFingerprint == before.sourceFingerprint,"fresh Preview/reviewed-input/source fingerprint mismatch");
                current.reviewedSourceReport = Path.GetFullPath(request.beforeReport);
                current.reviewedSourcePhase = before.phase;
                Material[][] palette = Enumerable.Range(0,8).Select(Materials).ToArray();
                current.backupFolder = Backup(current.sourceFiles);
                string geometryFolder = AssetFolder + "/Geometry_" + current.previewFingerprint.Substring(0,12);
                Require(!AssetDatabase.IsValidFolder(geometryFolder),"geometry destination already exists; inspect previous receipt before retrying");
                EnsureAssetFolder(geometryFolder);
                var cache = new Dictionary<string,AarisBattleRoyaleHouseGeometry.Result>();
                bool housesSavedAwaitingHlod = false;
                try
                {
                    foreach (Entry entry in context.entries)
                    {
                        if (!cache.TryGetValue(entry.row.geometryKey,out var geometry))
                        {
                            geometry = AarisBattleRoyaleHouseGeometry.Build(entry.row.specification,
                                mergeBrickMaterials: true);
                            ValidateOpenings(entry,geometry);
                            string prefix = geometryFolder + "/" + entry.row.style + "_" + entry.row.geometryKey;
                            for (int i = 0; i < 3; i++) AssetDatabase.CreateAsset(geometry.levels[i],prefix+"_LOD"+i+".asset");
                            AssetDatabase.CreateAsset(geometry.collision,prefix+"_Collision.asset");
                            cache.Add(entry.row.geometryKey,geometry);
                        }
                        for (int i = 0; i < 3; i++)
                        {
                            entry.filters[i].sharedMesh = geometry.levels[i]; entry.renderers[i].sharedMaterials = palette[entry.row.specification.style];
                            EditorUtility.SetDirty(entry.filters[i]); EditorUtility.SetDirty(entry.renderers[i]);
                        }
                        entry.farFilter.sharedMesh = geometry.levels[2]; entry.farRenderer.sharedMaterials = palette[entry.row.specification.style];
                        entry.collider.sharedMesh = geometry.collision;
                        var cover = entry.collider.GetComponent<AarisArchitecturalCover>();
                        if (cover == null) cover = entry.collider.gameObject.AddComponent<AarisArchitecturalCover>();
                        cover.SetShapes(geometry.solids.Select(s => new AarisArchitecturalCover.BoxShape(s.center,s.size,s.rotation)).ToArray());
                        var traversal = entry.collider.GetComponent<AarisArchitecturalTraversal>();
                        if (traversal == null) traversal = entry.collider.gameObject.AddComponent<AarisArchitecturalTraversal>();
                        traversal.SetRoutes(geometry.traversalRoutes.Select(r => new AarisArchitecturalTraversal.Route { kind = r.kind, points = r.points, clearWidth = r.clearWidth }).ToArray());
                        traversal.SetVaultLinks(entry.row.vaultLinks);
                        var lod = entry.root.GetComponent<LODGroup>();
                        // Match the saved district bands. Width is a fraction
                        // of the interval from the previous lower threshold.
                        LOD[] levels = lod.GetLODs();
                        lod.fadeMode = LODFadeMode.CrossFade;
                        lod.animateCrossFading = false;
                        levels[0].screenRelativeTransitionHeight = .1045f;
                        levels[0].fadeTransitionWidth = .01228364f;
                        levels[1].screenRelativeTransitionHeight = .04275f;
                        levels[1].fadeTransitionWidth = .07287449f;
                        levels[2].screenRelativeTransitionHeight = 0f;
                        levels[2].fadeTransitionWidth = 0f;
                        lod.SetLODs(levels); lod.RecalculateBounds();
                        Require(GlobalObjectId.GetGlobalObjectIdSlow(entry.collider).ToString() == entry.row.colliderId,"collider identity changed");
                        Require(SamePose(entry.root.transform,entry.collider.transform) && SamePose(entry.farRenderer.transform,entry.renderers[2].transform),"authored world pose changed");
                        EditorUtility.SetDirty(entry.farFilter); EditorUtility.SetDirty(entry.farRenderer); EditorUtility.SetDirty(entry.collider); EditorUtility.SetDirty(cover); EditorUtility.SetDirty(traversal); EditorUtility.SetDirty(lod);
                        EditorSceneManager.MarkSceneDirty(entry.root.scene);
                    }
                    var margins = AarisArchitectureFoundationMargins.Apply(context.main, current.houses, geometryFolder, palette[0][2]);
                    Require(margins.existingPads == current.foundationMargins.existingPads &&
                        margins.housesWithoutPads == current.foundationMargins.housesWithoutPads &&
                        margins.triangles == current.foundationMargins.triangles &&
                        margins.pads.Select(p => p.objectId).SequenceEqual(current.foundationMargins.pads.Select(p => p.objectId)),
                        "applied foundation margins differ from reviewed Preview");
                    current.foundationMargins = margins;
                    EditorSceneManager.MarkSceneDirty(context.main);
                    AssetDatabase.SaveAssets();
                    foreach (string path in ScenePaths())
                    {
                        Scene scene = SceneManager.GetSceneByPath(path);
                        if (scene.IsValid() && scene.isLoaded && scene.isDirty) Require(EditorSceneManager.SaveScene(scene),"scene save failed " + path);
                    }
                    housesSavedAwaitingHlod = true;
                    current.status = "houses_saved_pending_hlod_refresh";
                    WriteAtomic(ReceiptFile,JsonUtility.ToJson(current,true));
                    // Current individual far meshes must not leave district HLOD shading
                    // on an older recipe. This bounded refresh rejects geometry/budget
                    // changes that need their own reviewed HLOD regeneration.
                    AarisArchitectureHlodRefresh.SynchronizeAfterHouseRefresh();
                    housesSavedAwaitingHlod = false;
                    current.status = "authored_pending_native_visual_and_traversal_review";
                    WriteSuccessfulReceipt(current);
                    Debug.Log("AARIS_HOUSE_APPLY_SAVED homes=83 single=50 two=33; native visual, traversal and shader review still required");
                }
                catch (Exception)
                {
                    current.status = housesSavedAwaitingHlod ? "houses_saved_hlod_refresh_failed_inspect_private_hlod_backups" :
                        "interrupted_inspect_unsaved_scenes_and_private_backup";
                    WriteAtomic(ReceiptFile,JsonUtility.ToJson(current,true));
                    throw;
                }
                finally { foreach (var geometry in cache.Values) AarisBattleRoyaleHouseGeometry.Destroy(geometry); }
            }
        }
    }
}
#endif
