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
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Optional native Umbra bake for the reviewed persistent world plus all 13 detail scenes.
    /// Never starts automatically, deletes old data, resets Git, or saves an incomplete bake.
    /// A successful bake remains pending a fresh identical-camera culling comparison.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisArchitectureOcclusionBaker
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Chunks = "Assets/AarisWorld/Scenes/Chunks";
        const string Work = "/tmp/aaris-world-upgrade/occlusion";
        const string RequestPath = Work + "/request.json";
        const string ReceiptPath = Work + "/receipt.json";
        const string HouseReceipt = "/tmp/aaris-world-upgrade/house-apply-receipt.json";
        const string HouseAssets = "Assets/AarisWorld/Generated/BattleRoyaleHomes";
        const string AreaPrefix = "__AarisArchitectureOcclusion_";
        static readonly Regex ChunkName = new Regex("^Aaris_(District_[A-Za-z]+|ForestLookout)_Detail\\.unity$");
        static readonly Regex SafeName = new Regex("^[A-Za-z0-9_-]{1,80}$");
        static readonly PropertyInfo SettingsProperty = typeof(StaticOcclusionCulling).GetProperty(
            "occlusionCullingSettings", BindingFlags.Static | BindingFlags.NonPublic);

        [Serializable] public sealed class Request
        {
            public string run, comparisonRun, reviewedAfterReport, expectedSourceFingerprint, cameraPlan;
            public bool principalApprovedHouseGeometry, criticApprovedHouseGeometry;
            public bool principalApprovedCullingComparison, criticApprovedCullingComparison;
        }
        [Serializable] public sealed class Source { public string path, sha256; }
        [Serializable] public sealed class DataReference { public string scene, asset, guid, sha256; public int bytes; }
        [Serializable] public sealed class FlagRecord { public string objectId; public int original, authored; }
        [Serializable] public sealed class AreaRecord { public string name, district; public Bounds worldBounds; }
        [Serializable] public sealed class Pair
        {
            public string shot, offFile, onFile, offSha256, onSha256;
            public bool offUseOcclusionCulling, onUseOcclusionCulling;
            public float meanAbsoluteRgbDifference, changedPixelFraction;
            public int width, height;
            public string graphicsDevice, renderSettings;
            public bool renderSettingsStable;
        }
        [Serializable] public sealed class Receipt
        {
            public string status, reason, run, comparisonRun, beganUtc, finishedUtc, backupFolder, beforeFingerprint, bakedFingerprint;
            public string evidenceScope = "Native occlusion bake and camera evidence only; no Android GPU/frame-time or RAM certification.";
            public int sceneCount, residentialRoots, flaggedRenderers, areas, nativeDataBytes, observedErrors, completedPairs, plannedPairs;
            public bool sawNativeRunning, sharedReferenceVerified, comparisonSourceBytesUnchanged;
            public Source[] beforeSources, bakedSources;
            public DataReference[] dataReferences;
            public FlagRecord[] flags;
            public AreaRecord[] volumes;
            public Pair[] comparison;
        }
        [Serializable] sealed class ReviewReport
        {
            public string status, phase, sourceFingerprint;
            public bool sourceSceneBytesUnchanged;
            public int completedFrames, observedErrors, invalidFrames;
        }
        [Serializable] sealed class Shot
        {
            public string id;
            public Vector3 position, rotation;
            public float fieldOfView = 58, orthographicSize;
            public bool orthographic;
        }
        [Serializable] sealed class CameraPlan { public int width, height; public Shot[] shots; }
        sealed class Home { internal GameObject root; internal MeshRenderer far; internal string district; }

        static bool busy, comparing;
        static Request request;
        static Receipt receipt;
        static DateTime beganUtc;
        static double nextPoll;
        static Scene previousActive;
        static readonly List<Scene> added = new List<Scene>();
        static readonly Dictionary<Renderer,bool> rendererStates = new Dictionary<Renderer,bool>();
        static CameraPlan cameraPlan;
        static string comparisonDirectory;
        static int shotIndex;
        static readonly List<Pair> pairs = new List<Pair>();
        static Dictionary<string,Hash128> dependencies;

        static AarisArchitectureOcclusionBaker()
        {
            EditorApplication.update += Poll;
            Application.logMessageReceived += OnLog;
            AssemblyReloadEvents.beforeAssemblyReload += Interrupted;
            EditorApplication.quitting += Interrupted;
        }
        static void Check(bool valid, string reason)
        { if (!valid) throw new InvalidOperationException("AARIS_OCCLUSION_" + reason); }
        static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant(); }
        static string HashFile(string path) { return Hash(File.ReadAllBytes(path)); }
        static string[] Paths()
        {
            string[] paths = Directory.GetFiles(Chunks,"*.unity").Where(p => ChunkName.IsMatch(Path.GetFileName(p))).Select(p => p.Replace('\\','/')).ToArray();
            Check(paths.Length == 13,"EXPECTED_13_CHUNKS");
            return paths.Concat(new[] { Main }).OrderBy(p => p,StringComparer.Ordinal).ToArray();
        }
        static Source[] Sources() { return Paths().Select(p => new Source { path=p,sha256=HashFile(p) }).ToArray(); }
        static string Fingerprint(Source[] files)
        { return Hash(Encoding.UTF8.GetBytes(string.Join("\n",files.OrderBy(f => f.path,StringComparer.Ordinal).Select(f => f.path+"\t"+f.sha256)))); }
        static void WriteReceipt()
        { Directory.CreateDirectory(Work); File.WriteAllText(ReceiptPath,JsonUtility.ToJson(receipt,true)); }
        static Request ReadRequest()
        {
            Check(File.Exists(RequestPath),"REQUEST_REQUIRED");
            Request value = JsonUtility.FromJson<Request>(File.ReadAllText(RequestPath));
            Check(value != null && SafeName.IsMatch(value.run ?? ""),"INVALID_RUN"); return value;
        }
        static void OpenWorld()
        {
            Check(!busy && !StaticOcclusionCulling.isRunning && !EditorApplication.isCompiling && !EditorApplication.isPlayingOrWillChangePlaymode,"EDITOR_BUSY");
            string[] paths = Paths();
            for (int i=0;i<SceneManager.sceneCount;i++)
            {
                Scene scene=SceneManager.GetSceneAt(i);
                Check(!scene.isDirty,"PRESERVE_UNSAVED_SCENE");
                Check(paths.Contains(scene.path) || string.IsNullOrEmpty(scene.path) && scene.rootCount==0,"UNRELATED_SCENE_OPEN");
            }
            previousActive=SceneManager.GetActiveScene(); added.Clear(); rendererStates.Clear();
            foreach (string path in new[] { Main }.Concat(paths.Where(p=>p!=Main)))
            {
                Scene scene=SceneManager.GetSceneByPath(path);
                if (!scene.IsValid() || !scene.isLoaded) added.Add(EditorSceneManager.OpenScene(path,OpenSceneMode.Additive));
            }
            SceneManager.SetActiveScene(SceneManager.GetSceneByPath(Main));
        }
        static void RestoreCleanSceneSetup()
        {
            foreach (var item in rendererStates) if (item.Key!=null) item.Key.enabled=item.Value;
            rendererStates.Clear();
            if (previousActive.IsValid() && previousActive.isLoaded) SceneManager.SetActiveScene(previousActive);
            for (int i=added.Count-1;i>=0;i--)
                if (added[i].IsValid() && added[i].isLoaded && !added[i].isDirty) EditorSceneManager.CloseScene(added[i],true);
            added.Clear();
        }
        static List<Home> Homes()
        {
            Check(File.Exists(HouseReceipt),"APPLIED_HOUSE_RECEIPT_REQUIRED");
            var manifest=JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(HouseReceipt));
            Check(manifest!=null && manifest.status=="authored_pending_native_visual_and_traversal_review" &&
                manifest.houses!=null && manifest.houses.Length==83 &&
                Regex.IsMatch(manifest.previewFingerprint??"","^[0-9a-f]{64}$"),"APPLIED_HOUSE_RECEIPT_INVALID");
            Check(manifest.houses.All(h=>h!=null && h.specification!=null &&
                h.specification.style>=0 && h.specification.style<AarisBattleRoyaleHouseGeometry.Styles.Length &&
                h.style==AarisBattleRoyaleHouseGeometry.Styles[h.specification.style] &&
                Regex.IsMatch(h.geometryKey??"","^[0-9a-f]{20}$")) &&
                manifest.houses.Select(h=>h.scene+"/"+h.name).Distinct(StringComparer.Ordinal).Count()==83,
                "APPLIED_HOUSE_IDENTITIES_INVALID");
            var authored=manifest.houses.ToDictionary(h=>h.scene+"/"+h.name,StringComparer.Ordinal);
            string geometryFolder=HouseAssets+"/Geometry_"+manifest.previewFingerprint.Substring(0,12);
            Scene main=SceneManager.GetSceneByPath(Main);
            var names=main.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<Transform>(true)).GroupBy(t=>t.name).ToDictionary(g=>g.Key,g=>g.ToArray());
            var homes=new List<Home>();
            foreach (string path in Paths().Where(p=>p!=Main))
                foreach (GameObject root in SceneManager.GetSceneByPath(path).GetRootGameObjects())
                {
                    var filter=root.GetComponent<MeshFilter>();
                    // Unity can replace an asset's in-memory name on import. The
                    // successful apply receipt identifies its exact saved path.
                    if (!authored.TryGetValue(path+"/"+root.name,out AarisBattleRoyaleHouseBaker.House saved))
                    {
                        Check(filter==null || filter.sharedMesh==null ||
                            !AssetDatabase.GetAssetPath(filter.sharedMesh).StartsWith(HouseAssets+"/Geometry_",StringComparison.Ordinal),
                            "UNRECEIPTED_AUTHORED_HOME");
                        continue;
                    }
                    string prefix=geometryFolder+"/"+saved.style+"_"+saved.geometryKey;
                    Check(filter!=null && filter.sharedMesh!=null &&
                        AssetDatabase.GetAssetPath(filter.sharedMesh)==prefix+"_LOD0.asset","AUTHORED_MESH_PATH_CHANGED");
                    var group=root.GetComponent<LODGroup>();
                    Check(group!=null && group.lodCount==3,"AUTHORED_LODS_MISSING");
                    LOD[] levels=group.GetLODs();
                    for (int level=0;level<3;level++)
                    {
                        Check(levels[level].renderers!=null && levels[level].renderers.Length==1 && levels[level].renderers[0]!=null,
                            "AUTHORED_LOD_RENDERER_CHANGED");
                        var levelFilter=levels[level].renderers[0].GetComponent<MeshFilter>();
                        Check(levelFilter!=null && levelFilter.sharedMesh!=null &&
                            AssetDatabase.GetAssetPath(levelFilter.sharedMesh)==prefix+"_LOD"+level+".asset",
                            "AUTHORED_LOD_MESH_PATH_CHANGED");
                    }
                    string cover="__AarisPersistentCover_"+root.name;
                    Check(names.ContainsKey(cover) && names[cover].Length==1,"PERSISTENT_COVER_NOT_UNIQUE");
                    var collider=names[cover][0].GetComponent<MeshCollider>();
                    Check(collider!=null && collider.sharedMesh!=null &&
                        GlobalObjectId.GetGlobalObjectIdSlow(collider).ToString()==saved.colliderId &&
                        AssetDatabase.GetAssetPath(collider.sharedMesh)==prefix+"_Collision.asset","AUTHORED_COLLISION_CHANGED");
                    var fallback=names[cover][0].GetComponent<AarisChunkFallbackVisibility>();
                    Check(fallback!=null,"FAR_PROXY_MISSING");
                    var data=new SerializedObject(fallback);
                    var far=data.FindProperty("silhouetteRenderers").GetArrayElementAtIndex(0).objectReferenceValue as MeshRenderer;
                    Check(far!=null && data.FindProperty("chunkScenePath").stringValue==path,"FAR_PROXY_CHUNK_MISMATCH");
                    var farFilter=far.GetComponent<MeshFilter>();
                    Check(farFilter!=null && farFilter.sharedMesh!=null &&
                        AssetDatabase.GetAssetPath(farFilter.sharedMesh)==prefix+"_LOD2.asset","FAR_PROXY_MESH_PATH_CHANGED");
                    string district=Path.GetFileNameWithoutExtension(path).Replace("Aaris_District_","").Replace("_Detail","");
                    homes.Add(new Home { root=root,far=far,district=district });
                }
            Check(homes.Count==83,"EXPECTED_83_AUTHORED_HOMES"); return homes;
        }
        static DataReference Reference(Scene scene)
        {
            SceneManager.SetActiveScene(scene);
            // Unity6000.3 exposes the data object only through this verified editor binding.
            Check(SettingsProperty!=null,"EDITOR_SETTINGS_BINDING_MISSING");
            Object settings=SettingsProperty.GetValue(null) as Object;
            Check(settings!=null,"EDITOR_SETTINGS_UNAVAILABLE");
            var serialized=new SerializedObject(settings);
            var property=serialized.FindProperty("m_OcclusionCullingData");
            Check(property!=null,"DATA_REFERENCE_PROPERTY_MISSING");
            Object data=property.objectReferenceValue;
            string path=data!=null ? AssetDatabase.GetAssetPath(data) : "";
            return new DataReference { scene=scene.path,asset=path,guid=string.IsNullOrEmpty(path)?"":AssetDatabase.AssetPathToGUID(path),
                sha256=File.Exists(path)?HashFile(path):"",bytes=File.Exists(path)?checked((int)new FileInfo(path).Length):0 };
        }
        static string Backup(Source[] source)
        {
            string folder=Work+"/backups/"+request.run+"_"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
            Check(!Directory.Exists(folder),"BACKUP_ALREADY_EXISTS");
            var files=new HashSet<string>(source.Select(s=>s.path),StringComparer.Ordinal);
            foreach (string scene in Paths())
            {
                DataReference data=Reference(SceneManager.GetSceneByPath(scene));
                if (!string.IsNullOrEmpty(data.asset)) files.Add(data.asset);
            }
            foreach (string path in files)
            {
                Check(File.Exists(path),"SOURCE_ASSET_MISSING");
                string target=Path.Combine(folder,path); Directory.CreateDirectory(Path.GetDirectoryName(target)); File.Copy(path,target,false);
                Check(HashFile(path)==HashFile(target),"BACKUP_HASH_MISMATCH");
                if (File.Exists(path+".meta")) File.Copy(path+".meta",target+".meta",false);
            }
            SceneManager.SetActiveScene(SceneManager.GetSceneByPath(Main)); return folder;
        }

        [MenuItem("Aaris/World Art/Occlusion/1 Bake reviewed world asynchronously")]
        public static void Begin()
        {
            Check(!busy && !StaticOcclusionCulling.isRunning,"OPERATION_STILL_RUNNING");
            request=ReadRequest();
            Check(request.principalApprovedHouseGeometry && request.criticApprovedHouseGeometry,"HOUSE_VISUAL_REVIEW_REQUIRED");
            Check(File.Exists(request.reviewedAfterReport),"REVIEWED_AFTER_REPORT_MISSING");
            ReviewReport review=JsonUtility.FromJson<ReviewReport>(File.ReadAllText(request.reviewedAfterReport));
            Check(review!=null && review.status=="captured" && review.phase=="after" && review.sourceSceneBytesUnchanged && review.completedFrames>=12 && review.observedErrors==0 && review.invalidFrames==0,"NATIVE_AFTER_REVIEW_INCOMPLETE");
            Source[] source=Sources(); string fingerprint=Fingerprint(source);
            Check(fingerprint==review.sourceFingerprint && fingerprint==request.expectedSourceFingerprint,"REVIEWED_SOURCE_CHANGED");
            OpenWorld();
            beganUtc=DateTime.UtcNow;
            receipt=new Receipt { status="preparing_native_bake",run=request.run,beganUtc=beganUtc.ToString("O"),sceneCount=14,beforeSources=source,beforeFingerprint=fingerprint };
            try
            {
                List<Home> homes=Homes(); receipt.residentialRoots=homes.Count;
                receipt.backupFolder=Backup(source);
                // Native occlusion output is expected to change during a rebake;
                // imported geometry/material dependencies must remain stable.
                var scenePaths=new HashSet<string>(Paths(),StringComparer.Ordinal);
                dependencies=AssetDatabase.GetDependencies(Paths(),true)
                    .Where(p=>!scenePaths.Contains(p) && AssetDatabase.GetMainAssetTypeAtPath(p)?.Name!="OcclusionCullingData")
                    .Distinct().ToDictionary(p=>p,p=>AssetDatabase.GetAssetDependencyHash(p));
                var flagRecords=new List<FlagRecord>();
                foreach (Home home in homes)
                {
                    var renderers=home.root.GetComponent<LODGroup>().GetLODs().SelectMany(l=>l.renderers).Concat(new Renderer[] { home.far }).Distinct();
                    foreach (Renderer renderer in renderers)
                    {
                        Check(renderer!=null,"MISSING_RENDERER");
                        StaticEditorFlags original=GameObjectUtility.GetStaticEditorFlags(renderer.gameObject);
                        StaticEditorFlags authored=original|StaticEditorFlags.OccluderStatic|StaticEditorFlags.OccludeeStatic;
                        flagRecords.Add(new FlagRecord { objectId=GlobalObjectId.GetGlobalObjectIdSlow(renderer.gameObject).ToString(),original=(int)original,authored=(int)authored });
                        GameObjectUtility.SetStaticEditorFlags(renderer.gameObject,authored);
                        EditorSceneManager.MarkSceneDirty(renderer.gameObject.scene);
                    }
                }
                receipt.flags=flagRecords.ToArray(); receipt.flaggedRenderers=flagRecords.Count;
                var volumes=new List<AreaRecord>();
                Scene main=SceneManager.GetSceneByPath(Main); SceneManager.SetActiveScene(main);
                foreach (var district in homes.GroupBy(h=>h.district))
                {
                    Bounds bounds=new Bounds(); bool first=true;
                    foreach (Home home in district)
                        foreach (Renderer renderer in home.root.GetComponent<LODGroup>().GetLODs()[0].renderers)
                        { if (first) { bounds=renderer.bounds; first=false; } else bounds.Encapsulate(renderer.bounds); }
                    bounds.Expand(new Vector3(50f,20f,50f));
                    Check(bounds.size.x>0 && bounds.size.z>0 && bounds.size.x<800 && bounds.size.z<800 && bounds.size.y<300,"UNBOUNDED_DISTRICT_VOLUME");
                    string name=AreaPrefix+district.Key;
                    GameObject[] matches=main.GetRootGameObjects().Where(g=>g.name==name).ToArray();
                    Check(matches.Length<=1,"DUPLICATE_VOLUME");
                    GameObject volume=matches.Length==1?matches[0]:new GameObject(name);
                    Check(volume.GetComponents<Component>().All(c=>c is Transform || c is OcclusionArea) && volume.transform.childCount==0,"UNRELATED_VOLUME_CONTENT");
                    volume.transform.SetPositionAndRotation(bounds.center,Quaternion.identity); volume.transform.localScale=Vector3.one;
                    OcclusionArea area=volume.GetComponent<OcclusionArea>();
                    if(area==null) area=volume.AddComponent<OcclusionArea>();
                    area.center=Vector3.zero; area.size=bounds.size;
                    EditorUtility.SetDirty(area); volumes.Add(new AreaRecord { name=name,district=district.Key,worldBounds=bounds });
                }
                receipt.volumes=volumes.ToArray(); receipt.areas=volumes.Count;
                EditorSceneManager.MarkSceneDirty(main);
                StaticOcclusionCulling.smallestOccluder=5f; StaticOcclusionCulling.smallestHole=.25f; StaticOcclusionCulling.backfaceThreshold=100f;
                receipt.status="native_bake_running"; WriteReceipt(); busy=true; comparing=false;
                Check(StaticOcclusionCulling.GenerateInBackground(),"NATIVE_BAKE_NOT_STARTED");
                receipt.sawNativeRunning=StaticOcclusionCulling.isRunning; WriteReceipt();
            }
            catch (Exception error) { Fail(error); throw; }
        }
        static void Poll()
        {
            if (!busy || EditorApplication.timeSinceStartup<nextPoll) return;
            nextPoll=EditorApplication.timeSinceStartup+.5;
            try
            {
                Check(!EditorApplication.isPlayingOrWillChangePlaymode,"PLAY_MODE_INTERRUPTED_REVIEW");
                Check(receipt.observedErrors==0,"UNITY_ERRORS_DURING_OPERATION");
                if (comparing) { CaptureNextPair(); return; }
                if (StaticOcclusionCulling.isRunning) { receipt.sawNativeRunning=true; WriteReceipt(); return; }
                CompleteBake();
            }
            catch (Exception error) { Fail(error); Debug.LogError("AARIS_OCCLUSION_OPERATION_FAILED "+error.GetType().Name); }
        }
        static void CompleteBake()
        {
            Check(!StaticOcclusionCulling.isRunning,"NATIVE_BAKE_STILL_RUNNING");
            foreach (var dependency in dependencies) Check(AssetDatabase.GetAssetDependencyHash(dependency.Key)==dependency.Value,"SOURCE_DEPENDENCY_CHANGED_DURING_BAKE");
            Scene main=SceneManager.GetSceneByPath(Main); SceneManager.SetActiveScene(main);
            receipt.nativeDataBytes=StaticOcclusionCulling.umbraDataSize;
            Check(receipt.nativeDataBytes>0,"NATIVE_DATA_EMPTY");
            AssetDatabase.SaveAssets();
            var references=Paths().Select(p=>Reference(SceneManager.GetSceneByPath(p))).ToArray();
            Check(references.All(r=>r.bytes>0 && !string.IsNullOrEmpty(r.guid)) && references.Select(r=>r.guid).Distinct().Count()==1,"SHARED_14_SCENE_DATA_REFERENCE_FAILED");
            Check(references.All(r=>File.GetLastWriteTimeUtc(r.asset)>=beganUtc.AddSeconds(-2)),"NO_FRESH_NATIVE_DATA_WRITE");
            receipt.dataReferences=references; receipt.sharedReferenceVerified=true;
            SceneManager.SetActiveScene(main);
            // Only a completed, nonempty and shared native bake is now saved.
            foreach (string path in Paths())
                Check(EditorSceneManager.SaveScene(SceneManager.GetSceneByPath(path)),"FINAL_SCENE_SAVE_FAILED");
            foreach (DataReference data in references)
                Check(Regex.IsMatch(File.ReadAllText(data.scene),@"m_OcclusionCullingData:\s*\{[^}]*guid:\s*"+Regex.Escape(data.guid)),"SAVED_REFERENCE_MISMATCH");
            receipt.bakedSources=Sources(); receipt.bakedFingerprint=Fingerprint(receipt.bakedSources);
            receipt.status="baked_pending_native_culling_comparison"; receipt.finishedUtc=DateTime.UtcNow.ToString("O");
            WriteReceipt(); busy=false; RestoreCleanSceneSetup();
            Debug.Log("AARIS_OCCLUSION_BAKED_SHARED_14_SCENES bytes="+receipt.nativeDataBytes+"; fresh camera comparison still required");
        }
        static void OnLog(string message,string stack,LogType type)
        { if (busy && receipt!=null && (type==LogType.Error || type==LogType.Exception || type==LogType.Assert)) receipt.observedErrors++; }
        static void Interrupted()
        { if (busy) Fail(new InvalidOperationException("EDITOR_RELOAD_OR_QUIT")); }
        static void Fail(Exception error)
        {
            if (busy && !comparing && StaticOcclusionCulling.isRunning) StaticOcclusionCulling.Cancel();
            busy=false;
            if (receipt!=null) { receipt.status="failed_unsaved_scenes_and_evidence_preserved"; receipt.reason=error.Message; receipt.finishedUtc=DateTime.UtcNow.ToString("O"); WriteReceipt(); }
            // Restore only temporary renderer switches. Never close dirty scenes or erase native evidence.
            foreach (var item in rendererStates) if (item.Key!=null) item.Key.enabled=item.Value;
            rendererStates.Clear();
        }
        [MenuItem("Aaris/World Art/Occlusion/Cancel this native operation")]
        public static void Cancel() { if (busy) Fail(new InvalidOperationException("OPERATOR_CANCELLED")); }

        [MenuItem("Aaris/World Art/Occlusion/2 Capture fresh culling on-off pairs")]
        public static void Compare()
        {
            Check(!busy && !StaticOcclusionCulling.isRunning,"OPERATION_STILL_RUNNING");
            request=ReadRequest();
            Check(File.Exists(ReceiptPath),"BAKE_RECEIPT_REQUIRED");
            receipt=JsonUtility.FromJson<Receipt>(File.ReadAllText(ReceiptPath));
            Check(receipt!=null && receipt.sharedReferenceVerified && receipt.run==request.run && receipt.bakedFingerprint==Fingerprint(Sources()),"CURRENT_SHARED_BAKE_REQUIRED");
            Check(File.Exists(request.cameraPlan),"NATIVE_CAMERA_PLAN_REQUIRED");
            cameraPlan=JsonUtility.FromJson<CameraPlan>(File.ReadAllText(request.cameraPlan));
            Check(cameraPlan!=null && cameraPlan.shots!=null && cameraPlan.shots.Length>=12 && cameraPlan.shots.Length<=128,"INVALID_CAMERA_PLAN");
            Check(cameraPlan.width>=640 && cameraPlan.width<=1920 && cameraPlan.height>=360 && cameraPlan.height<=1080,"INVALID_CAPTURE_SIZE");
            Check(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null,"NATIVE_GRAPHICS_REQUIRED");
            OpenWorld();
            try
            {
                foreach (Home home in Homes())
                { rendererStates.Add(home.far,home.far.enabled); home.far.enabled=false; }
                string comparisonRun=string.IsNullOrEmpty(request.comparisonRun)?request.run:request.comparisonRun;
                Check(SafeName.IsMatch(comparisonRun),"INVALID_COMPARISON_RUN");
                comparisonDirectory=Work+"/comparison/"+comparisonRun;
                Check(!Directory.Exists(comparisonDirectory),"COMPARISON_EVIDENCE_ALREADY_EXISTS"); Directory.CreateDirectory(comparisonDirectory);
                receipt.comparisonRun=comparisonRun;
                pairs.Clear(); shotIndex=0; receipt.completedPairs=0; receipt.plannedPairs=cameraPlan.shots.Length;
                receipt.observedErrors=0; receipt.status="capturing_native_culling_pairs";
                busy=true; comparing=true; WriteReceipt();
            }
            catch (Exception error) { Fail(error); throw; }
        }
        static void CaptureNextPair()
        {
            Check(Fingerprint(Sources())==receipt.bakedFingerprint,"SAVED_SOURCE_CHANGED_DURING_COMPARISON");
            if (shotIndex>=cameraPlan.shots.Length)
            {
                receipt.comparison=pairs.ToArray(); receipt.comparisonSourceBytesUnchanged=true;
                receipt.status="native_culling_pairs_pending_human_review"; WriteReceipt();
                busy=false; comparing=false; RestoreCleanSceneSetup();
                Debug.Log("AARIS_OCCLUSION_PAIRS_CAPTURED count="+pairs.Count+"; no automatic visual or performance approval"); return;
            }
            Shot shot=cameraPlan.shots[shotIndex];
            Check(shot!=null && SafeName.IsMatch(shot.id??""),"INVALID_SHOT_ID");
            Check(Valid(shot.position) && Valid(shot.rotation) && shot.fieldOfView>=20 && shot.fieldOfView<=100 && (!shot.orthographic || shot.orthographicSize>0),"INVALID_CAMERA_PARAMETERS");
            string output=comparisonDirectory;
            var pair=new Pair { shot=shot.id,offFile=output+"/"+shot.id+"_off.png",onFile=output+"/"+shot.id+"_on.png",offUseOcclusionCulling=false,onUseOcclusionCulling=true,width=cameraPlan.width,height=cameraPlan.height };
            Check(!File.Exists(pair.offFile) && !File.Exists(pair.onFile),"PAIR_ALREADY_EXISTS");
            pair.graphicsDevice=SystemInfo.graphicsDeviceName; pair.renderSettings=RenderSettingsFingerprint();
            Color32[] off=Capture(shot,false,pair.offFile),on=Capture(shot,true,pair.onFile);
            pair.renderSettingsStable=pair.renderSettings==RenderSettingsFingerprint();
            Check(pair.renderSettingsStable,"RENDER_SETTINGS_CHANGED_DURING_PAIR");
            long difference=0; int changed=0;
            for (int i=0;i<off.Length;i++)
            {
                int delta=Math.Abs(off[i].r-on[i].r)+Math.Abs(off[i].g-on[i].g)+Math.Abs(off[i].b-on[i].b);
                difference+=delta; if (delta>24) changed++;
            }
            pair.meanAbsoluteRgbDifference=(float)difference/(off.Length*3); pair.changedPixelFraction=(float)changed/off.Length;
            pair.offSha256=HashFile(pair.offFile); pair.onSha256=HashFile(pair.onFile);
            pairs.Add(pair); shotIndex++; receipt.completedPairs=shotIndex; receipt.comparison=pairs.ToArray(); WriteReceipt();
        }
        static Color32[] Capture(Shot shot,bool culling,string path)
        {
            var go=new GameObject("__AarisTemporaryOcclusionReviewCamera") { hideFlags=HideFlags.HideAndDontSave };
            var camera=go.AddComponent<Camera>(); camera.enabled=false; camera.useOcclusionCulling=culling;
            camera.nearClipPlane=.06f; camera.farClipPlane=5000; camera.allowHDR=true; camera.clearFlags=CameraClearFlags.Skybox;
            camera.fieldOfView=shot.fieldOfView; camera.orthographic=shot.orthographic; camera.orthographicSize=shot.orthographicSize;
            camera.transform.SetPositionAndRotation(shot.position,Quaternion.Euler(shot.rotation));
            RenderTexture previous=RenderTexture.active, target=RenderTexture.GetTemporary(cameraPlan.width,cameraPlan.height,24,RenderTextureFormat.ARGB32);
            var texture=new Texture2D(cameraPlan.width,cameraPlan.height,TextureFormat.RGB24,false);
            try
            {
                camera.targetTexture=target; camera.Render(); RenderTexture.active=target;
                texture.ReadPixels(new Rect(0,0,cameraPlan.width,cameraPlan.height),0,0,false); texture.Apply(false);
                byte[] png=texture.EncodeToPNG(); File.WriteAllBytes(path,png);
                Color32[] pixels=texture.GetPixels32(); double sum=0,squared=0; int count=0,magenta=0;
                int stride=Math.Max(1,pixels.Length/12000);
                for (int i=0;i<pixels.Length;i+=stride)
                {
                    Color32 p=pixels[i]; double luminance=p.r*.2126+p.g*.7152+p.b*.0722;
                    sum+=luminance; squared+=luminance*luminance; count++;
                    if (p.r>195 && p.g<95 && p.b>195) magenta++;
                }
                double deviation=Math.Sqrt(Math.Max(0,squared/count-(sum/count)*(sum/count)));
                Check(png.Length>=5000 && deviation>=6 && (float)magenta/count<.001f,"INVALID_NATIVE_FRAME_RETAINED"); return pixels;
            }
            finally
            {
                camera.targetTexture=null; RenderTexture.active=previous;
                Object.DestroyImmediate(texture); RenderTexture.ReleaseTemporary(target); Object.DestroyImmediate(go);
            }
        }
        static bool Valid(Vector3 p)
        { return !float.IsNaN(p.x) && !float.IsInfinity(p.x) && !float.IsNaN(p.y) && !float.IsInfinity(p.y) && !float.IsNaN(p.z) && !float.IsInfinity(p.z); }
        static string RenderSettingsFingerprint()
        {
            var pipeline=GraphicsSettings.currentRenderPipeline;
            var urp=pipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            return QualitySettings.GetQualityLevel()+"|"+(pipeline!=null?pipeline.name:"builtin")+"|"+
                (urp!=null?urp.renderScale.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+"|"+urp.shadowDistance.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+"|"+urp.msaaSampleCount+"|"+urp.supportsHDR:"n/a");
        }
        [MenuItem("Aaris/World Art/Occlusion/3 Record reviewed culling comparison")]
        public static void RecordReviewedComparison()
        {
            Check(!busy && !StaticOcclusionCulling.isRunning,"OPERATION_STILL_RUNNING"); request=ReadRequest();
            Check(request.principalApprovedCullingComparison && request.criticApprovedCullingComparison,"BOTH_NATIVE_PAIR_REVIEWS_REQUIRED");
            receipt=JsonUtility.FromJson<Receipt>(File.ReadAllText(ReceiptPath));
            Check(receipt!=null && receipt.run==request.run && receipt.status=="native_culling_pairs_pending_human_review" && receipt.observedErrors==0 && receipt.completedPairs==receipt.plannedPairs && receipt.completedPairs>=12 && receipt.comparisonSourceBytesUnchanged && receipt.bakedFingerprint==Fingerprint(Sources()),"FRESH_COMPLETE_COMPARISON_REQUIRED");
            foreach (Pair pair in receipt.comparison)
                Check(pair.renderSettingsStable && !pair.offUseOcclusionCulling && pair.onUseOcclusionCulling && File.Exists(pair.offFile) && File.Exists(pair.onFile) && HashFile(pair.offFile)==pair.offSha256 && HashFile(pair.onFile)==pair.onSha256,"REVIEWED_IMAGE_BYTES_OR_SETTINGS_CHANGED");
            receipt.status="native_shared_bake_and_culling_pairs_reviewed"; receipt.finishedUtc=DateTime.UtcNow.ToString("O"); WriteReceipt();
            Debug.Log("AARIS_OCCLUSION_NATIVE_VISUAL_REVIEW_RECORDED; target-device cost remains unmeasured");
        }
    }
}
#endif
